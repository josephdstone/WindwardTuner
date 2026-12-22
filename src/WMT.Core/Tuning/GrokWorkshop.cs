using WMT.Core.Diagnostics;
using WMT.Core.Settings;

namespace WMT.Core.Tuning;

/// <summary>
/// View-model state for Setup Test and Auto Tuner Evaluate. Busy/status updates are
/// raised before and after the network call so the UI can show progress immediately.
/// </summary>
public sealed class GrokWorkshop
{
    readonly IGrokChatClient _client;
    readonly IGrokTuneEvaluator _evaluator;

    public GrokWorkshop(IGrokChatClient client, IGrokTuneEvaluator? evaluator = null)
    {
        _client = client;
        _evaluator = evaluator ?? new GrokTuneEvaluator(client);
    }

    public bool Busy { get; private set; }
    public string Status { get; private set; } = "";
    public bool StatusIsError { get; private set; }
    public GrokConnectionTestResult? LastTest { get; private set; }
    public GrokTuneEvaluation? Evaluation { get; private set; }
    public event Action? Changed;

    public async Task<GrokConnectionTestResult> TestAsync(GrokSettings settings, CancellationToken ct = default)
    {
        Busy = true;
        StatusIsError = false;
        Status = settings.DemoMode ? "Testing Grok (demo / mock)…" : "Testing Grok connection…";
        Changed?.Invoke();
        try
        {
            LastTest = await GrokConnectionTest.RunAsync(_client, settings, ct);
            Status = string.IsNullOrWhiteSpace(LastTest.Status) ? "Grok test finished with no details." : LastTest.Status;
            StatusIsError = !LastTest.Ok;
            return LastTest;
        }
        catch (Exception ex)
        {
            CrashLog.Write("GrokWorkshop.Test", ex);
            LastTest = new(false, "Grok test failed: " + CrashLog.UserMessage(ex), settings.Model, 0, settings.DemoMode);
            Status = LastTest.Status;
            StatusIsError = true;
            return LastTest;
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public async Task<GrokTuneEvaluation> EvaluateAsync(GrokEvalRequest? request, GrokSettings settings, CancellationToken ct = default)
    {
        Busy = true;
        StatusIsError = false;
        Status = settings.DemoMode ? "Evaluating with Grok (demo / mock)…" : "Evaluating with Grok…";
        Changed?.Invoke();
        try
        {
            if (request == null)
            {
                Evaluation = FailEval("Analyse a drive log first. Grok reviews VeTuneEngine proposals.");
            }
            else
            {
                Evaluation = await _evaluator.EvaluateAsync(request, settings, ct);
                if (string.IsNullOrWhiteSpace(Evaluation.Status))
                    Evaluation = Evaluation with { Ok = false, Status = "Grok evaluation finished with no details. Auto-tune proposals are unchanged." };
            }
            Status = Evaluation.Status;
            StatusIsError = !Evaluation.Ok;
            return Evaluation;
        }
        catch (Exception ex)
        {
            CrashLog.Write("GrokWorkshop.Evaluate", ex);
            Evaluation = FailEval("Grok evaluation failed: " + CrashLog.UserMessage(ex) + ". Auto-tune proposals are unchanged.");
            Status = Evaluation.Status;
            StatusIsError = true;
            return Evaluation;
        }
        finally
        {
            Busy = false;
            Changed?.Invoke();
        }
    }

    public void ClearEvaluation()
    {
        Evaluation = null;
        Changed?.Invoke();
    }

    public void SetStatus(string status, bool error = false)
    {
        Status = string.IsNullOrWhiteSpace(status) ? "Grok status unavailable." : status;
        StatusIsError = error;
        Changed?.Invoke();
    }

    static GrokTuneEvaluation FailEval(string status) => new(false, status, "", [], []);
}
