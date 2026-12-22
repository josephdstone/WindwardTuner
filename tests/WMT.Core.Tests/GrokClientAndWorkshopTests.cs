using System.Net;
using System.Text;
using WMT.Cluster;
using WMT.Core.Diagnostics;
using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Core.Vehicles;
using Xunit;

namespace WMT.Core.Tests;

public class GrokClientAndWorkshopTests
{
    [Fact]
    public async Task Xai_client_surfaces_http_error_status_and_body()
    {
        var handler = new StubHandler("""{"code":"invalid-argument","error":"Model not found: grok-4"}""", HttpStatusCode.BadRequest);
        var client = new XaiChatClient(new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "secret-key-value", DemoMode = false, Model = "grok-4.3" }));
        Assert.Contains("HTTP 400", ex.Message);
        Assert.Contains("Model not found", ex.Message);
        Assert.DoesNotContain("secret-key-value", ex.Message);
    }

    [Fact]
    public async Task Xai_client_rejects_empty_and_malformed_bodies()
    {
        var empty = new XaiChatClient(new HttpClient(new StubHandler("", HttpStatusCode.OK)));
        var emptyEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            empty.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "k", DemoMode = false }));
        Assert.Contains("empty", emptyEx.Message, StringComparison.OrdinalIgnoreCase);

        var bad = new XaiChatClient(new HttpClient(new StubHandler("not-json", HttpStatusCode.OK)));
        var badEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            bad.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "k", DemoMode = false }));
        Assert.Contains("non-JSON", badEx.Message, StringComparison.OrdinalIgnoreCase);

        var blankMsg = new XaiChatClient(new HttpClient(new StubHandler("""{"choices":[{"message":{"content":""}}]}""", HttpStatusCode.OK)));
        var blankEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            blankMsg.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "k", DemoMode = false }));
        Assert.Contains("empty message", blankEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Xai_client_reads_array_content_and_missing_key_throws()
    {
        var handler = new StubHandler("""{"choices":[{"message":{"content":[{"type":"text","text":"pong"}]}}]}""");
        var client = new XaiChatClient(new HttpClient(handler));
        var text = await client.CompleteAsync("sys", "user", new GrokSettings { ApiKey = "k", DemoMode = false });
        Assert.Equal("pong", text);

        Environment.SetEnvironmentVariable(GrokSettingsStore.ApiKeyEnvVar, null);
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new XaiChatClient(new HttpClient(handler)).CompleteAsync("sys", "user", new GrokSettings { ApiKey = "", DemoMode = false }));
        Assert.Contains("Missing API key", missing.Message);
    }

    [Fact]
    public async Task Connection_test_covers_success_http_error_empty_malformed_and_missing_key()
    {
        var live = new GrokSettings { DemoMode = false, ApiKey = "k", Model = "grok-4.3" };

        var ok = await GrokConnectionTest.RunAsync(new ScriptedClient("pong", null), live);
        Assert.True(ok.Ok);
        Assert.Contains("connection OK", ok.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("grok-4.3", ok.Status);
        Assert.Contains("ms", ok.Status);

        var http = await GrokConnectionTest.RunAsync(new ScriptedClient(null, new HttpRequestException("HTTP 401: invalid api key")), live);
        Assert.False(http.Ok);
        Assert.Contains("HTTP 401", http.Status);
        Assert.False(string.IsNullOrWhiteSpace(http.Status));

        var empty = await GrokConnectionTest.RunAsync(new ScriptedClient("  ", null), live);
        Assert.False(empty.Ok);
        Assert.Contains("empty", empty.Status, StringComparison.OrdinalIgnoreCase);

        var malformed = await GrokConnectionTest.RunAsync(new ScriptedClient(null, new InvalidDataException("Grok returned non-JSON: oops")), live);
        Assert.False(malformed.Ok);
        Assert.Contains("non-JSON", malformed.Status);

        Environment.SetEnvironmentVariable(GrokSettingsStore.ApiKeyEnvVar, null);
        var missing = await GrokConnectionTest.RunAsync(new ScriptedClient("pong", null), live with { ApiKey = "" });
        Assert.False(missing.Ok);
        Assert.Contains("API key", missing.Status);

        var demo = await GrokConnectionTest.RunAsync(new ScriptedClient("should-not-run", null), new GrokSettings { DemoMode = true });
        Assert.True(demo.Ok);
        Assert.True(demo.UsedMock);
        Assert.Contains("GROK MOCK ON", demo.Status);
    }

    [Fact]
    public async Task Workshop_sets_busy_then_visible_status_for_test_and_evaluate()
    {
        var shop = new GrokWorkshop(new ScriptedClient("pong", null));
        var states = new List<(bool Busy, string Status)>();
        shop.Changed += () => states.Add((shop.Busy, shop.Status));

        var test = await shop.TestAsync(new GrokSettings { DemoMode = false, ApiKey = "k", Model = "grok-4.3" });
        Assert.True(test.Ok);
        Assert.False(shop.Busy);
        Assert.Contains(states, s => s.Busy && s.Status.Contains("Testing", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("connection OK", shop.Status, StringComparison.OrdinalIgnoreCase);
        Assert.False(shop.StatusIsError);

        var failShop = new GrokWorkshop(new ScriptedClient(null, new HttpRequestException("HTTP 500: upstream")));
        var failed = await failShop.TestAsync(new GrokSettings { DemoMode = false, ApiKey = "k" });
        Assert.False(failed.Ok);
        Assert.True(failShop.StatusIsError);
        Assert.Contains("HTTP 500", failShop.Status);

        var eval = await shop.EvaluateAsync(null, new GrokSettings { DemoMode = true });
        Assert.False(eval.Ok);
        Assert.Contains("Analyse", eval.Status);
        Assert.False(string.IsNullOrWhiteSpace(shop.Status));
    }

    [Fact]
    public async Task Evaluator_empty_client_response_is_user_facing()
    {
        var req = Req();
        var ev = await new GrokTuneEvaluator(new ScriptedClient("", null)).EvaluateAsync(req, new GrokSettings { DemoMode = false, ApiKey = "k" });
        Assert.False(ev.Ok);
        Assert.Contains("empty", ev.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Retired_grok4_model_is_normalized_and_secrets_are_redacted()
    {
        var n = GrokSettingsStore.Normalize(new GrokSettings { Model = "grok-4" });
        Assert.Equal(GrokSettingsStore.DefaultModel, n.Model);
        Assert.Equal("grok-4.3", GrokSettingsStore.DefaultModel);

        var redacted = GrokSecrets.Redact("Authorization Bearer secret-key-value failed for secret-key-value", "secret-key-value");
        Assert.DoesNotContain("secret-key-value", redacted);
        Assert.Contains("[redacted]", redacted);
    }

    [Fact]
    public void Crash_log_redacts_keys()
    {
        var path = Path.Combine(Path.GetTempPath(), "wmt-crash-" + Guid.NewGuid().ToString("N"), "crash.log");
        CrashLog.SetPathOverride(path);
        try
        {
            CrashLog.Write("GrokTest", new InvalidOperationException("bad key xai-secretkeyvalue"), "Bearer xai-secretkeyvalue");
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("xai-secretkeyvalue", text);
            Assert.Contains("GrokTest", text);
        }
        finally
        {
            CrashLog.SetPathOverride(null);
            var dir = Path.GetDirectoryName(path);
            if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Cluster_runtime_test_and_evaluate_update_visible_status()
    {
        var root = Path.Combine(Path.GetTempPath(), "wmt-rt-" + Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(root, "grok-settings.json");
        Directory.CreateDirectory(root);
        try
        {
            var store = new GrokSettingsStore(settingsPath);
            store.Save(new GrokSettings { DemoMode = true, Model = "grok-4.3" });
            var rt = new ClusterRuntime(store, new ScriptedClient("pong", null), Path.Combine(root, "vehicles"));
            rt.ReloadTable();
            Assert.NotNull(rt.Ecu);
            Assert.NotNull(rt.Editor);

            var seen = new List<string>();
            rt.Changed += () => { if (!string.IsNullOrWhiteSpace(rt.GrokStatus)) seen.Add(rt.GrokStatus); };

            var test = await rt.TestGrokSettingsAsync(rt.GrokSettingsFromForm(null, "grok-4.3", null, "15", demoMode: true));
            Assert.Contains("GROK MOCK ON", test);
            Assert.False(string.IsNullOrWhiteSpace(rt.LastMessage));
            Assert.Contains(seen, s => s.Contains("Testing", StringComparison.OrdinalIgnoreCase));

            await rt.EvaluateWithGrokAsync();
            Assert.NotNull(rt.GrokEval);
            Assert.False(rt.GrokEval!.Ok);
            Assert.Contains("Analyse", rt.GrokEval.Status);
            Assert.False(string.IsNullOrWhiteSpace(rt.LastMessage));

            rt.SaveGrokSettings(new GrokSettings { DemoMode = false, ApiKey = "", Model = "grok-4.3" });
            Environment.SetEnvironmentVariable(GrokSettingsStore.ApiKeyEnvVar, null);
            var missing = await rt.TestGrokSettingsAsync();
            Assert.Contains("API key", missing);
            Assert.True(rt.GrokStatusIsError);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Turning_grok_mock_off_pings_live_xai_even_while_ecu_demo_is_running()
    {
        var root = Path.Combine(Path.GetTempPath(), "wmt-live-" + Guid.NewGuid().ToString("N"));
        var settingsPath = Path.Combine(root, "grok-settings.json");
        Directory.CreateDirectory(root);
        var client = new CountingClient("pong");
        ClusterRuntime? rt = null;
        Task? run = null;
        try
        {
            var store = new GrokSettingsStore(settingsPath);
            store.Save(new GrokSettings { DemoMode = true, Model = "grok-4.3" });
            rt = new ClusterRuntime(store, client, Path.Combine(root, "vehicles"));
            rt.ReloadTable();

            run = rt.StartAsync("demo");
            await WaitUntil(() => rt.DemoRunning, TimeSpan.FromSeconds(3));
            Assert.True(rt.DemoRunning);

            rt.ApplyGrokForm("live-key", "grok-4.3", null, "15", demoMode: false);
            Assert.False(rt.GrokSettings.DemoMode);
            var live = await rt.TestGrokSettingsAsync(rt.GrokSettingsFromForm("live-key", "grok-4.3", null, "15", demoMode: false));
            Assert.DoesNotContain("GROK MOCK ON", live);
            Assert.Contains("connection OK", live, StringComparison.OrdinalIgnoreCase);
            Assert.True(client.Calls >= 1);
            Assert.False(rt.LastGrokTest!.UsedMock);
            Assert.False(client.LastDemoMode);

            rt.SaveGrokSettings(rt.GrokSettingsFromForm("live-key", "grok-4.3", null, "15", demoMode: false));
            Assert.False(store.Load().DemoMode);
            Assert.Equal("live-key", store.Load().ApiKey);

            client.Reply = """{"summary":"live review","warnings":[],"adjustments":[]}""";
            // Live ping already ran while ECU Demo was streaming. Let the logger collect rows, then close the file before reading it on Windows.
            await WaitUntil(() => rt.LastLogPath != null, TimeSpan.FromSeconds(8));
            await Task.Delay(2000);
            Assert.True(rt.DemoRunning);
            await rt.StopAsync();
            await run;
            Assert.False(rt.DemoRunning);
            await WaitUntil(() => LogHasRows(rt.LastLogPath), TimeSpan.FromSeconds(8));
            // Short demo logs are still cold and in warmup; loosen those gates so Evaluate has proposals to review.
            rt.AnalyseLogs([rt.LastLogPath!], new VeTuneOptions { MinCoolantC = 0, MinOccupancySeconds = 0.05, MinWeight = 0.5, EnrichmentActive = 1000 });
            Assert.NotNull(rt.Analysis);
            Assert.True(rt.Analysis!.Cells.Count > 0, $"{rt.Analysis.Used}/{rt.Analysis.Total} used. Rejects: {string.Join(", ", rt.Analysis.Rejected.Select(kv => kv.Key + " " + kv.Value))}. Missing: {string.Join(", ", rt.Analysis.MissingColumns)}");
            int beforeEval = client.Calls;
            await rt.EvaluateWithGrokAsync();
            Assert.True(client.Calls > beforeEval);
            Assert.NotNull(rt.GrokEval);
            Assert.True(rt.GrokEval!.Ok);
            Assert.False(rt.GrokEval.UsedMock);
            Assert.DoesNotContain("mock", rt.GrokEval.Status, StringComparison.OrdinalIgnoreCase);

            rt.ApplyGrokForm("live-key", "grok-4.3", null, "15", demoMode: true);
            var mock = await rt.TestGrokSettingsAsync(rt.GrokSettingsFromForm("live-key", "grok-4.3", null, "15", demoMode: true));
            Assert.Contains("GROK MOCK ON", mock);
            Assert.True(rt.LastGrokTest!.UsedMock);
            int afterMock = client.Calls;
            await rt.EvaluateWithGrokAsync();
            Assert.Equal(afterMock, client.Calls);
            Assert.True(rt.GrokEval!.UsedMock);

            rt.SaveGrokSettings(rt.GrokSettingsFromForm("live-key", "grok-4.3", null, "15", demoMode: true));
            Assert.True(store.Load().DemoMode);
            Assert.False(rt.Running);
            Assert.False(rt.DemoRunning);
        }
        finally
        {
            if (rt != null) await rt.StopAsync();
            if (run != null) try { await run; } catch { /* session already reported the stop */ }
            TryDeleteDir(root);
        }
    }

    [Fact]
    public async Task Demo_toggle_stop_leaves_runtime_idle()
    {
        var root = Path.Combine(Path.GetTempPath(), "wmt-demo-toggle-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        ClusterRuntime? rt = null;
        Task? run = null;
        Task? run2 = null;
        try
        {
            rt = new ClusterRuntime(new GrokSettingsStore(Path.Combine(root, "grok-settings.json")), new CountingClient("pong"), Path.Combine(root, "vehicles"));
            run = rt.StartAsync("demo");
            await WaitUntil(() => rt.DemoRunning, TimeSpan.FromSeconds(3));
            Assert.True(rt.Running);
            await rt.StopAsync();
            await run;
            Assert.False(rt.Running);
            Assert.False(rt.DemoRunning);

            run2 = rt.StartAsync("demo");
            await WaitUntil(() => rt.DemoRunning, TimeSpan.FromSeconds(3));
            await rt.StopAsync();
            await run2;
            Assert.False(rt.DemoRunning);
        }
        finally
        {
            if (rt != null) await rt.StopAsync();
            if (run != null) try { await run; } catch { /* session already reported the stop */ }
            if (run2 != null) try { await run2; } catch { /* session already reported the stop */ }
            TryDeleteDir(root);
        }
    }

    static void TryDeleteDir(string root)
    {
        for (int i = 0; i < 25; i++)
        {
            try
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(40);
            }
        }
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    static async Task WaitUntil(Func<bool> pred, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (!pred())
        {
            if (DateTime.UtcNow - start > timeout) throw new TimeoutException("Condition was not reached.");
            await Task.Delay(40);
        }
    }

    static bool LogHasRows(string? path)
    {
        if (path == null || !File.Exists(path)) return false;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            int lines = 0;
            while (sr.ReadLine() != null) lines++;
            return lines > 24;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    static GrokEvalRequest Req()
    {
        var ve = new TuneTable
        {
            Def = new("t", "Test", "x", "rpm", "y", "load", "z", null, null),
            XBins = [1000, 2000, 3000, 4000], YBins = [20, 40, 60, 120],
            Z = Enumerable.Repeat(50.0, 16).ToArray(), Digits = 1, Min = 10, Max = 80
        };
        var s = new List<AnalyzeSampleEx>();
        for (int i = 0; i < 400; i++) s.Add(new(i * 0.05, 2000, 40, 14.7 * 1.10, 14.7, 90, 10, null, 100, 0, 100, 40));
        for (int i = 0; i < 400; i++) s.Add(new(20 + i * 0.05, 3000, 40, 14.7 * 1.08, 14.7, 90, 10, null, 100, 0, 100, 40));
        for (int i = 0; i < 400; i++) s.Add(new(40 + i * 0.05, 2000, 60, 14.7 * 1.06, 14.7, 90, 10, null, 100, 0, 100, 40));
        return new(new VehicleProfile { Name = "Test", Redline = 7000, Car = new() { Cylinders = 4 } }, ve, VeTuneEngine.Analyze(ve, s), 15);
    }

    sealed class ScriptedClient(string? json, Exception? error) : IGrokChatClient
    {
        public Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default)
            => error != null ? Task.FromException<string>(error) : Task.FromResult(json ?? "");
    }

    sealed class CountingClient(string reply) : IGrokChatClient
    {
        public string Reply { get; set; } = reply;
        public int Calls { get; private set; }
        public bool LastDemoMode { get; private set; }
        public Task<string> CompleteAsync(string systemPrompt, string userPayload, GrokSettings settings, CancellationToken ct = default)
        {
            Calls++;
            LastDemoMode = settings.DemoMode;
            return Task.FromResult(Reply);
        }
    }

    sealed class StubHandler(string response, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(response, Encoding.UTF8, "application/json") });
    }
}
