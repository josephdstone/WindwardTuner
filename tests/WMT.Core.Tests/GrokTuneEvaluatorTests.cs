using System.Net;
using System.Text;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Vehicles;
using Xunit;

namespace WMT.Core.Tests;

public class GrokTuneEvaluatorTests
{
    static TuneTable Grid(double v = 50) => new()
    {
        Def = new("t", "Test", "x", "rpm", "y", "load", "z", null, null),
        XBins = [1000, 2000, 3000, 4000], YBins = [20, 40, 60, 120],
        Z = Enumerable.Repeat(v, 16).ToArray(), Digits = 1, Min = 10, Max = 80
    };

    static VeTuneResult Analysis(TuneTable ve)
    {
        var s = new List<AnalyzeSampleEx>();
        for (int i = 0; i < 400; i++) s.Add(new(i * 0.05, 2000, 40, 14.7 * 1.10, 14.7, 90, 10, null, 100, 0, 100, 40));
        for (int i = 0; i < 400; i++) s.Add(new(20 + i * 0.05, 3000, 40, 14.7 * 1.08, 14.7, 90, 10, null, 100, 0, 100, 40));
        for (int i = 0; i < 400; i++) s.Add(new(40 + i * 0.05, 2000, 60, 14.7 * 1.06, 14.7, 90, 10, null, 100, 0, 100, 40));
        return VeTuneEngine.Analyze(ve, s);
    }

    static GrokEvalRequest Req(TuneTable? ve = null)
    {
        ve ??= Grid();
        return new(new VehicleProfile { Name = "Test", Redline = 7000, Car = new() { Cylinders = 4, Aspiration = Aspiration.Turbo } }, ve, Analysis(ve), 15);
    }

    [Fact]
    public void Parses_structured_json_including_markdown_fences()
    {
        var parsed = GrokTuneEvaluator.Parse("""
            ```json
            {"summary":"Looks conservative.","warnings":["Check fuel pressure"],"adjustments":[{"row":1,"col":1,"action":"adjust","adjustedValue":52.5,"reason":"half step"}]}
            ```
            """);
        Assert.Equal("Looks conservative.", parsed.Summary);
        Assert.Equal("Check fuel pressure", parsed.Warnings![0]);
        Assert.Equal("adjust", parsed.Adjustments![0].Action);
        Assert.Equal(52.5, parsed.Adjustments[0].AdjustedValue);
    }

    [Fact]
    public void Extreme_ai_values_are_clamped_to_percent_cap_and_ini_bounds()
    {
        var req = Req();
        var parsed = GrokTuneEvaluator.Parse("""
            {"summary":"wild","warnings":[],"adjustments":[
              {"row":1,"col":1,"action":"adjust","adjustedValue":400,"reason":"too high"},
              {"row":1,"col":2,"action":"adjust","adjustedValue":-20,"reason":"too low"},
              {"row":99,"col":99,"action":"adjust","adjustedValue":12,"reason":"invented"}
            ]}
            """);
        var ev = GrokTuneEvaluator.ApplyGuardrails(req, parsed, false, null);
        var hi = ev.Adjustments.Single(a => a.Row == 1 && a.Col == 1);
        var lo = ev.Adjustments.Single(a => a.Row == 1 && a.Col == 2);
        Assert.True(hi.Clamped);
        Assert.Equal(57.5, hi.FinalValue, 1); // 50 * 1.15
        Assert.True(lo.FinalValue >= 42.5 - 0.05); // 50 * 0.85, also above INI min 10
        Assert.DoesNotContain(ev.Adjustments, a => a.Row == 99);
        Assert.All(ev.Adjustments, a => Assert.InRange(a.FinalValue, 10, 80));
    }

    [Fact]
    public void Approve_adjust_and_reject_apply_only_accepted_cells()
    {
        var ve = Grid();
        var req = Req(ve);
        var cell = req.Analysis.Cells.Single(c => c.Row == 1 && c.Col == 1);
        var parsed = GrokTuneEvaluator.Parse($$"""
            {"summary":"mix","warnings":["noise"],"adjustments":[
              {"row":1,"col":1,"action":"approve","reason":"ok"},
              {"row":1,"col":2,"action":"reject","reason":"noisy"},
              {"row":2,"col":1,"action":"adjust","adjustedValue":{{(cell.Current + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)}},"reason":"nudge"}
            ]}
            """);
        var ev = GrokTuneEvaluator.ApplyGuardrails(req, parsed, true, null);
        Assert.Contains(ev.Adjustments, a => a.Action == GrokCellAction.Approve && a.Row == 1 && a.Col == 1);
        Assert.Contains(ev.Adjustments, a => a.Action == GrokCellAction.Reject && a.FinalValue == a.Current);
        var ed = new TableEditor(ve);
        int n = GrokTuneEvaluator.ApplyAccepted(ed, ev.Adjustments.Where(a => a.Action != GrokCellAction.Reject && a.Row == 1 && a.Col == 1));
        Assert.Equal(1, n);
        Assert.Equal(cell.Proposed, ed.Table[1, 1]);
        Assert.Equal(50, ed.Table[1, 2]);
    }

    [Fact]
    public async Task Missing_key_network_timeout_and_malformed_json_are_user_facing()
    {
        var req = Req();
        var live = new GrokSettings { DemoMode = false, ApiKey = "" };
        Environment.SetEnvironmentVariable(GrokSettingsStore.ApiKeyEnvVar, null);
        var missing = await new GrokTuneEvaluator(new ScriptedClient("{}", null)).EvaluateAsync(req, live);
        Assert.False(missing.Ok);
        Assert.Contains("API key", missing.Status);

        var net = await new GrokTuneEvaluator(new ScriptedClient(null, new HttpRequestException("offline"))).EvaluateAsync(req, live with { ApiKey = "x" });
        Assert.False(net.Ok);
        Assert.Contains("network", net.Status, StringComparison.OrdinalIgnoreCase);

        var timeout = await new GrokTuneEvaluator(new ScriptedClient(null, new OperationCanceledException())).EvaluateAsync(req, live with { ApiKey = "x" });
        Assert.False(timeout.Ok);
        Assert.Contains("timed out", timeout.Status, StringComparison.OrdinalIgnoreCase);

        var bad = await new GrokTuneEvaluator(new ScriptedClient("not json at all", null)).EvaluateAsync(req, live with { ApiKey = "x" });
        Assert.False(bad.Ok);
        Assert.Contains("malformed", bad.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Demo_mode_evaluates_without_a_key_and_payload_includes_vehicle_and_rejects()
    {
        var req = Req();
        var ev = await new GrokTuneEvaluator(new MockGrokChatClient()).EvaluateAsync(req, new GrokSettings { DemoMode = true });
        Assert.True(ev.Ok);
        Assert.True(ev.UsedMock);
        Assert.NotEmpty(ev.Adjustments);
        var payload = GrokTuneEvaluator.BuildPayload(req);
        Assert.Contains("cylinders", payload);
        Assert.Contains("proposals", payload);
        Assert.Contains("rejects", payload);
    }

    [Fact]
    public void Settings_store_round_trips_without_putting_the_key_in_status_text()
    {
        var path = Path.Combine(Path.GetTempPath(), "wmt-grok-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GrokSettingsStore(path);
            store.Save(new GrokSettings { ApiKey = "secret-key-value", Model = "grok-4.3", DemoMode = false });
            var loaded = store.Load();
            Assert.Equal("secret-key-value", loaded.ApiKey);
            var status = GrokSettingsStore.StatusText(loaded);
            Assert.DoesNotContain("secret-key-value", status);
            Assert.Contains("Key present", status);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public async Task Xai_client_posts_to_chat_completions_and_reads_message_content()
    {
        var handler = new StubHandler("""{"choices":[{"message":{"content":"{\"summary\":\"ok\",\"warnings\":[],\"adjustments\":[]}"}}]}""");
        var client = new XaiChatClient(new HttpClient(handler));
        var text = await client.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "k", DemoMode = false, Endpoint = "https://api.x.ai/v1/chat/completions" });
        Assert.Contains("summary", text);
        Assert.Equal("https://api.x.ai/v1/chat/completions", handler.LastUrl);
        Assert.Equal("Bearer k", handler.LastAuth);
        Assert.Contains("grok-4.3", handler.LastBody);
        Assert.DoesNotContain("\"api_key\"", handler.LastBody);
        Assert.DoesNotContain("Bearer", handler.LastBody);
    }

    sealed class ScriptedClient(string? json, Exception? error) : IGrokChatClient
    {
        public Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default)
            => error != null ? Task.FromException<string>(error) : Task.FromResult(json ?? "");
    }

    sealed class StubHandler(string response) : HttpMessageHandler
    {
        public string LastUrl = "", LastAuth = "", LastBody = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri!.ToString();
            LastAuth = request.Headers.Authorization?.ToString() ?? "";
            LastBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
