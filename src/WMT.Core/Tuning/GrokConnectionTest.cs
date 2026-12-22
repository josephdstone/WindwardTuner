using System.Diagnostics;
using WMT.Core.Diagnostics;
using WMT.Core.Settings;

namespace WMT.Core.Tuning;

public sealed record GrokConnectionTestResult(
    bool Ok,
    string Status,
    string Model,
    int LatencyMs,
    bool UsedMock,
    string? Reply = null);

/// <summary>Live or mock ping used by Setup → Test Grok settings. Never returns a blank status.</summary>
public static class GrokConnectionTest
{
    public const string PingSystem = "You are a connection check for Windward Tuner. Reply with exactly: pong";
    public const string PingUser = "ping";

    public static async Task<GrokConnectionTestResult> RunAsync(IGrokChatClient client, GrokSettings settings, CancellationToken ct = default)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? GrokSettingsStore.DefaultModel : settings.Model.Trim();
        if (settings.DemoMode)
        {
            return new(true,
                "GROK MOCK ON. No network call was made. Turn mock OFF and save a key to test the live xAI API. ECU Demo does not block a live ping.",
                model, 0, true, "pong");
        }

        var key = GrokSettingsStore.ResolveApiKey(settings);
        if (key.Length == 0)
        {
            return Fail(model, "No API key. Paste one in Setup, set XAI_API_KEY, or turn Grok mock evaluation ON.");
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var reply = await client.CompleteAsync(PingSystem, PingUser, settings, ct);
            sw.Stop();
            if (string.IsNullOrWhiteSpace(reply))
                return Fail(model, "Grok returned an empty reply. Check the model id and endpoint, then try again.", (int)sw.ElapsedMilliseconds);

            var snippet = Trim(reply.Replace('\n', ' ').Trim(), 80);
            var status = $"Grok connection OK. Model {model}. {sw.ElapsedMilliseconds} ms. Reply: {snippet}";
            return new(true, status, model, (int)sw.ElapsedMilliseconds, false, reply);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            CrashLog.Write("GrokTest", null, "Timed out contacting xAI.");
            return Fail(model, "Grok request timed out. Check the network and Timeout, then try again.", (int)sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            CrashLog.Write("GrokTest", ex, "Grok connection test failed.");
            var msg = GrokSecrets.Redact(ex.Message, key);
            if (string.IsNullOrWhiteSpace(msg)) msg = ex.GetType().Name;
            return Fail(model, "Grok test failed: " + Trim(msg, 280), (int)sw.ElapsedMilliseconds);
        }
    }

    static GrokConnectionTestResult Fail(string model, string status, int latencyMs = 0) =>
        new(false, string.IsNullOrWhiteSpace(status) ? "Grok test failed with no details." : status, model, latencyMs, false);

    static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
