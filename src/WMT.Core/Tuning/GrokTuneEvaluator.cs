using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WMT.Core.Diagnostics;
using WMT.Core.Settings;
using WMT.Core.Vehicles;

namespace WMT.Core.Tuning;

public enum GrokCellAction { Approve, Adjust, Reject }

public sealed record GrokCellAdjustment(int Row, int Col, GrokCellAction Action, double? AdjustedValue, string Reason, double Current, double AutoTune, double FinalValue, bool Clamped);

public sealed record GrokTuneEvaluation(
    bool Ok,
    string Status,
    string Summary,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<GrokCellAdjustment> Adjustments,
    string? RawJson = null,
    bool UsedMock = false);

public sealed record GrokEvalRequest(
    VehicleProfile Vehicle,
    TuneTable Table,
    VeTuneResult Analysis,
    double MaxChangePercent = 15);

/// <summary>Chat-completions transport. Tests inject a fake; production uses <see cref="XaiChatClient"/>.</summary>
public interface IGrokChatClient
{
    Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default);
}

public interface IGrokTuneEvaluator
{
    Task<GrokTuneEvaluation> EvaluateAsync(GrokEvalRequest request, GrokSettings settings, CancellationToken ct = default);
}

/// <summary>
/// Asks Grok to review a <see cref="VeTuneEngine"/> pass, then clamps every suggested cell to the INI limits
/// and the per-pass percent cap. Nothing here writes a table or talks to the ECU.
/// </summary>
public sealed class GrokTuneEvaluator(IGrokChatClient client) : IGrokTuneEvaluator
{
    public const string SystemPrompt = """
        You are a conservative, safety-first EFI calibrator reviewing an offline VE auto-tune pass.
        Never invent cells that were not proposed. Never suggest a change larger than the stated per-pass cap.
        Prefer rejecting noisy, low-confidence, or mechanically suspicious cells over aggressive fuelling changes.
        Return STRICT JSON only, no markdown, with this shape:
        {"summary":"plain English overview","warnings":["..."],"adjustments":[{"row":0,"col":0,"action":"approve|adjust|reject","adjustedValue":50.0,"reason":"..."}]}
        action=approve keeps the auto-tune proposal. action=adjust uses adjustedValue. action=reject keeps the current VE.
        """;

    public async Task<GrokTuneEvaluation> EvaluateAsync(GrokEvalRequest request, GrokSettings settings, CancellationToken ct = default)
    {
        if (request.Analysis.Cells.Count == 0)
            return Fail("Run Analyse first. Grok needs VeTuneEngine proposals to review.");

        string json;
        bool mock = settings.DemoMode;
        try
        {
            if (mock)
                json = MockGrokChatClient.BuildResponse(request);
            else
            {
                if (GrokSettingsStore.ResolveApiKey(settings).Length == 0)
                    return Fail("No Grok API key. Add one in Setup, set XAI_API_KEY, or turn Demo / mock evaluation on.");
                var payload = BuildPayload(request);
                json = await client.CompleteAsync(SystemPrompt, payload, settings, ct);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            CrashLog.Write("GrokEval", null, "Timed out.");
            return Fail("Grok request timed out. The auto-tune proposals are unchanged.");
        }
        catch (HttpRequestException ex)
        {
            CrashLog.Write("GrokEval", ex, "HTTP/network error.");
            return Fail("Grok network error: " + Trim(GrokSecrets.Redact(ex.Message)) + ". The auto-tune proposals are unchanged.");
        }
        catch (Exception ex)
        {
            CrashLog.Write("GrokEval", ex, "Evaluation request failed.");
            return Fail("Grok evaluation failed: " + Trim(GrokSecrets.Redact(ex.Message)));
        }

        if (string.IsNullOrWhiteSpace(json))
            return Fail("Grok returned an empty response. Auto-tune proposals are unchanged.");

        try
        {
            return ApplyGuardrails(request, Parse(json), mock, json);
        }
        catch (Exception ex)
        {
            CrashLog.Write("GrokEval", ex, "Malformed Grok JSON.");
            return Fail("Grok returned malformed JSON. " + Trim(GrokSecrets.Redact(ex.Message)) + " Auto-tune proposals are unchanged.");
        }
    }

    public static string BuildPayload(GrokEvalRequest req)
    {
        var v = req.Vehicle; var t = req.Table; var a = req.Analysis;
        var sb = new StringBuilder(4096);
        sb.AppendLine("VE auto-tune review payload. Compact JSON follows.");
        sb.AppendLine(JsonSerializer.Serialize(new
        {
            vehicle = new
            {
                name = v.Name,
                make = v.Car.Make,
                model = v.Car.Model,
                cylinders = v.Car.Cylinders,
                displacementL = v.Car.DisplacementLiters,
                aspiration = v.Car.Aspiration.ToString(),
                fuel = v.Car.Fuel.ToString(),
                injectorsCc = v.Car.InjectorCcPerMin,
                redline = v.Redline,
                idleRpm = v.Car.IdleRpm
            },
            table = new
            {
                title = t.Def.Title,
                units = t.Units,
                min = t.Min,
                max = t.Max,
                digits = t.Digits,
                rpm = t.XBins,
                load = t.YBins,
                ve = CompactGrid(t)
            },
            pass = new
            {
                used = a.Used,
                total = a.Total,
                maxChangePercent = req.MaxChangePercent,
                rejects = a.Rejected,
                missing = a.MissingColumns
            },
            proposals = a.Cells.Select(c => new
            {
                row = c.Row,
                col = c.Col,
                rpm = t.XBins[c.Col],
                load = t.YBins[c.Row],
                current = c.Current,
                proposed = c.Proposed,
                deltaPct = c.Current == 0 ? 0 : Math.Round((c.Proposed - c.Current) / c.Current * 100, 2),
                hits = c.Hits,
                occupancySeconds = Math.Round(c.OccupancySeconds, 3),
                stddev = Math.Round(c.StdDev, 4),
                confidence = c.Confidence.ToString(),
                neighbourDelta = Math.Round(c.NeighbourDelta, 4)
            }),
            anomalies = DetectAnomalies(req)
        }, PayloadJson));
        return sb.ToString();
    }

    public static IReadOnlyList<string> DetectAnomalies(GrokEvalRequest req)
    {
        var list = new List<string>();
        var a = req.Analysis; var t = req.Table;
        if (a.Rejected.GetValueOrDefault("high injector duty") > 0)
            list.Add($"High injector duty rejects: {a.Rejected["high injector duty"]}.");
        if (a.Rejected.GetValueOrDefault("EGO saturated") > 0)
            list.Add($"EGO saturation rejects: {a.Rejected["EGO saturated"]}.");
        if (a.Rejected.GetValueOrDefault("fuel cut") > 0)
            list.Add($"Fuel-cut / implausible lean samples rejected: {a.Rejected["fuel cut"]}.");
        foreach (var c in a.Cells)
        {
            if (t.YBins[c.Row] >= 100 && c.MeanRatio > 1.05)
                list.Add($"Lean under boost at row {c.Row} col {c.Col} (load {t.YBins[c.Row]:0} kPa, AFR ratio {c.MeanRatio:0.000}).");
            if (c.NeighbourDelta >= 0.12)
                list.Add($"Sharp neighbour cliff at row {c.Row} col {c.Col} (neighbour delta {c.NeighbourDelta:0.00}).");
            if (c.StdDev >= 0.08)
                list.Add($"Noisy cell row {c.Row} col {c.Col} (stddev {c.StdDev:0.000}).");
        }
        return list.Distinct().Take(24).ToList();
    }

    public static GrokTuneEvaluation ApplyGuardrails(GrokEvalRequest req, ParsedGrokJson parsed, bool mock, string? raw)
    {
        var map = req.Analysis.Cells.ToDictionary(c => (c.Row, c.Col));
        var adj = new List<GrokCellAdjustment>();
        var seen = new HashSet<(int, int)>();
        foreach (var item in parsed.Adjustments ?? [])
        {
            if (item.Row < 0 || item.Col < 0 || item.Row >= req.Table.Rows || item.Col >= req.Table.Cols) continue;
            if (!map.TryGetValue((item.Row, item.Col), out var cell)) continue; // never invent cells the engine did not propose
            if (!seen.Add((item.Row, item.Col))) continue;
            var action = ParseAction(item.Action);
            double wanted = action switch
            {
                GrokCellAction.Reject => cell.Current,
                GrokCellAction.Adjust => item.AdjustedValue ?? cell.Proposed,
                _ => cell.Proposed
            };
            var (final, clamped) = Clamp(req.Table, cell.Current, wanted, req.MaxChangePercent);
            if (action == GrokCellAction.Adjust && Math.Abs(final - cell.Proposed) < Math.Pow(10, -req.Table.Digits) / 2)
                action = GrokCellAction.Approve;
            adj.Add(new(item.Row, item.Col, action, item.AdjustedValue, item.Reason ?? "", cell.Current, cell.Proposed, final, clamped));
        }
        foreach (var cell in req.Analysis.Cells)
        {
            if (seen.Contains((cell.Row, cell.Col))) continue;
            var (final, clamped) = Clamp(req.Table, cell.Current, cell.Proposed, req.MaxChangePercent);
            adj.Add(new(cell.Row, cell.Col, GrokCellAction.Approve, null, "Grok omitted this cell; auto-tune proposal kept after safety clamp.", cell.Current, cell.Proposed, final, clamped));
        }
        var warnings = (parsed.Warnings ?? []).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
        foreach (var a in DetectAnomalies(req)) if (!warnings.Contains(a)) warnings.Add(a);
        if (adj.Any(x => x.Clamped)) warnings.Add("One or more Grok values were clamped to the INI min/max and the per-pass percent cap.");
        return new(true, mock ? "Demo / mock Grok evaluation complete. No network call was made." : "Grok evaluation complete. Review each cell before applying.",
            string.IsNullOrWhiteSpace(parsed.Summary) ? "Grok returned no summary." : parsed.Summary.Trim(),
            warnings, adj, raw, mock);
    }

    public static (double Value, bool Clamped) Clamp(TuneTable table, double current, double wanted, double maxChangePercent)
    {
        double cap = Math.Max(0, maxChangePercent) / 100.0;
        double lo = current * (1 - cap), hi = current * (1 + cap);
        if (current < 0) (lo, hi) = (hi, lo);
        if (table.Min is { } tmin) lo = Math.Max(lo, tmin);
        if (table.Max is { } tmax) hi = Math.Min(hi, tmax);
        if (lo > hi) (lo, hi) = (table.Min ?? wanted, table.Max ?? wanted);
        double clamped = Math.Clamp(wanted, lo, hi);
        clamped = Math.Round(clamped, table.Digits, MidpointRounding.AwayFromZero);
        if (table.Min is { } min2) clamped = Math.Max(clamped, min2);
        if (table.Max is { } max2) clamped = Math.Min(clamped, max2);
        return (clamped, Math.Abs(clamped - wanted) > 1e-9);
    }

    public static int ApplyAccepted(TableEditor ed, IEnumerable<GrokCellAdjustment> accepted)
    {
        int n = 0;
        foreach (var s in accepted.Where(s => s.Action != GrokCellAction.Reject && s.FinalValue != s.Current))
        { ed.Set(CellRange.One(s.Row, s.Col), s.FinalValue); n++; }
        return n;
    }

    public static ParsedGrokJson Parse(string json)
    {
        var text = Unwrap(json);
        var parsed = JsonSerializer.Deserialize<ParsedGrokJson>(text, ParseJson) ?? throw new InvalidDataException("Empty JSON.");
        parsed.Warnings ??= [];
        parsed.Adjustments ??= [];
        return parsed;
    }

    static string Unwrap(string json)
    {
        var t = json.Trim();
        if (t.StartsWith("```"))
        {
            int nl = t.IndexOf('\n');
            if (nl > 0) t = t[(nl + 1)..];
            int fence = t.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) t = t[..fence];
        }
        int a = t.IndexOf('{'), b = t.LastIndexOf('}');
        if (a < 0 || b <= a) throw new InvalidDataException("No JSON object found.");
        return t[a..(b + 1)];
    }

    static GrokCellAction ParseAction(string? s) => (s ?? "").Trim().ToLowerInvariant() switch
    {
        "adjust" => GrokCellAction.Adjust,
        "reject" => GrokCellAction.Reject,
        _ => GrokCellAction.Approve
    };

    static double[][] CompactGrid(TuneTable t)
    {
        var g = new double[t.Rows][];
        for (int r = 0; r < t.Rows; r++)
        {
            g[r] = new double[t.Cols];
            for (int c = 0; c < t.Cols; c++) g[r][c] = t[r, c];
        }
        return g;
    }

    static GrokTuneEvaluation Fail(string status) => new(false, string.IsNullOrWhiteSpace(status) ? "Grok evaluation failed with no details." : status, "", [], []);
    static string Trim(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length <= 240 ? s : s[..240]);

    static readonly JsonSerializerOptions PayloadJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    static readonly JsonSerializerOptions ParseJson = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public sealed class ParsedGrokJson
    {
        public string? Summary { get; set; }
        public List<string>? Warnings { get; set; }
        public List<ParsedAdj>? Adjustments { get; set; }
    }

    public sealed class ParsedAdj
    {
        public int Row { get; set; }
        public int Col { get; set; }
        public string? Action { get; set; }
        public double? AdjustedValue { get; set; }
        public string? Reason { get; set; }
    }
}

/// <summary>OpenAI-compatible xAI Chat Completions client. The API key is read at call time and never stored in source.</summary>
public sealed class XaiChatClient : IGrokChatClient
{
    readonly HttpClient _http;

    public XaiChatClient(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default)
    {
        var key = GrokSettingsStore.ResolveApiKey(settings);
        if (key.Length == 0) throw new InvalidOperationException("Missing API key.");
        var endpoint = string.IsNullOrWhiteSpace(settings.Endpoint) ? GrokSettingsStore.DefaultEndpoint : settings.Endpoint.Trim();
        var model = string.IsNullOrWhiteSpace(settings.Model) ? GrokSettingsStore.DefaultModel : settings.Model.Trim();
        if (GrokSettingsStore.IsRetiredModel(model)) model = GrokSettingsStore.DefaultModel;
        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.TryAddWithoutValidation("User-Agent", "WindwardTuner-Cluster");
        var body = JsonSerializer.Serialize(new
        {
            model,
            temperature = 0.2,
            stream = false,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userPayload }
            }
        });
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds <= 0 ? 45 : settings.TimeoutSeconds, 5, 180)));
        HttpResponseMessage resp;
        try
        {
            resp = await _http.SendAsync(req, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new OperationCanceledException("Grok request timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(GrokSecrets.Redact("Network error: " + ex.Message, key), ex);
        }

        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                var detail = DescribeHttpError((int)resp.StatusCode, text, key);
                throw new HttpRequestException(detail);
            }
            if (string.IsNullOrWhiteSpace(text))
                throw new InvalidDataException("Grok returned an empty HTTP body.");
            return ReadMessageContent(text, key);
        }
    }

    public static string ReadMessageContent(string text, string? apiKey = null)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Grok returned non-JSON: " + TrimBody(GrokSecrets.Redact(text, apiKey)), ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Grok returned an unexpected JSON payload.");

            if (root.TryGetProperty("error", out var err))
            {
                var errText = err.ValueKind == JsonValueKind.String ? err.GetString()
                    : err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) ? m.GetString()
                    : err.ToString();
                if (!string.IsNullOrWhiteSpace(errText))
                    throw new HttpRequestException("xAI error: " + TrimBody(GrokSecrets.Redact(errText, apiKey)));
            }

            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                throw new InvalidDataException("Grok response had no choices. Body: " + TrimBody(GrokSecrets.Redact(text, apiKey)));

            var first = choices[0];
            if (!first.TryGetProperty("message", out var message))
                throw new InvalidDataException("Grok response choice had no message.");

            var content = ReadContent(message);
            if (string.IsNullOrWhiteSpace(content) && message.TryGetProperty("reasoning_content", out var reasoning))
                content = ReadContentValue(reasoning);
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidDataException("Grok returned an empty message.");
            return content;
        }
    }

    static string? ReadContent(JsonElement message)
    {
        if (!message.TryGetProperty("content", out var content)) return null;
        return ReadContentValue(content);
    }

    static string? ReadContentValue(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString();
        if (content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.String) sb.Append(part.GetString());
                else if (part.ValueKind == JsonValueKind.Object)
                {
                    if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String) sb.Append(t.GetString());
                    else if (part.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String) sb.Append(c.GetString());
                }
            }
            return sb.ToString();
        }
        return content.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : content.ToString();
    }

    static string DescribeHttpError(int status, string body, string key)
    {
        var detail = ExtractError(body);
        if (string.IsNullOrWhiteSpace(detail)) detail = string.IsNullOrWhiteSpace(body) ? "(empty body)" : body;
        detail = TrimBody(GrokSecrets.Redact(detail, key));
        var hint = status switch
        {
            401 or 403 => " Check the API key in Setup or XAI_API_KEY.",
            404 => " Check the endpoint URL.",
            400 when detail.Contains("Model not found", StringComparison.OrdinalIgnoreCase)
                => $" Set Model id to {GrokSettingsStore.DefaultModel} (grok-4 is retired).",
            429 => " Rate limited; wait and try again.",
            _ => ""
        };
        return $"HTTP {status}: {detail}.{hint}";
    }

    static string ExtractError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return body;
            if (root.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.String) return err.GetString() ?? body;
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m)) return m.GetString() ?? body;
            }
            if (root.TryGetProperty("code", out var code) && root.TryGetProperty("error", out var e2) && e2.ValueKind == JsonValueKind.String)
                return code.GetString() + ": " + e2.GetString();
        }
        catch (JsonException) { /* use raw body */ }
        return body;
    }

    static string TrimBody(string s) => string.IsNullOrEmpty(s) ? "" : (s.Length <= 240 ? s : s[..240]);
}

/// <summary>Deterministic stand-in so the workshop UX can be exercised with no API key.</summary>
public sealed class MockGrokChatClient : IGrokChatClient
{
    public Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default)
        => Task.FromResult("""{"summary":"mock","warnings":[],"adjustments":[]}""");

    public static string BuildResponse(GrokEvalRequest req)
    {
        var warnings = GrokTuneEvaluator.DetectAnomalies(req).ToList();
        warnings.Insert(0, "Demo / mock evaluation: suggestions are generated locally, not by the live Grok API.");
        var adj = new List<object>();
        foreach (var c in req.Analysis.Cells)
        {
            string action; double? value = null; string reason;
            if (c.Confidence == Confidence.Low || c.StdDev >= 0.08)
            { action = "reject"; reason = "Low confidence or noisy AFR in this cell; keep the current VE."; }
            else if (req.Table.YBins[c.Row] >= 100 && c.MeanRatio > 1.04)
            {
                action = "adjust";
                value = Math.Round(c.Current * 1.04, req.Table.Digits);
                reason = "Lean under boost: add a smaller, conservative amount of fuel than the raw proposal.";
            }
            else if (Math.Abs(c.Proposed - c.Current) / Math.Max(0.1, c.Current) > 0.10 && c.Confidence != Confidence.High)
            {
                action = "adjust";
                value = Math.Round(c.Current + (c.Proposed - c.Current) * 0.5, req.Table.Digits);
                reason = "Medium confidence with a large delta: take half the auto-tune step.";
            }
            else
            { action = "approve"; reason = "Evidence looks consistent; keep the auto-tune proposal."; }
            adj.Add(new { row = c.Row, col = c.Col, action, adjustedValue = value, reason });
        }
        return JsonSerializer.Serialize(new
        {
            summary = $"Mock review of {req.Analysis.Cells.Count} proposed cells from {req.Analysis.Used}/{req.Analysis.Total} samples. Conservative changes only; nothing is written to the ECU.",
            warnings,
            adjustments = adj
        });
    }
}
