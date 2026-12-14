using WMT.Core.Settings;
using WMT.Core.Wizards;

namespace WMT.App;

/// <summary>
/// Guided changes to a short list of settings: answer a few questions, preview every before → after with the reason, then add them to the
/// unsaved changes (undoable, saved only as a new tune version). Nothing is sent to the ECU and tables are never touched.
/// (Unverified: written without a MAUI build. The wizard logic it drives is unit-tested.)
/// </summary>
public partial class WizardPage : ContentPage
{
    readonly AppModel _m; readonly SettingsEditor _ed;
    IWizard? _w; WizardPlan? _plan; readonly Dictionary<string, Func<string>> _answers = [];

    public WizardPage(AppModel m, SettingsEditor ed) { InitializeComponent(); _m = m; _ed = ed; ShowList(); }

    Color C(string key) => (Color)Application.Current!.Resources[key];

    void ShowList()
    {
        _w = null; _plan = null; Head.Text = "Wizards"; Body.Children.Clear(); GoBtn.IsVisible = false; BackBtn.Text = "Close";
        foreach (var w in WizardCatalog.All)
        {
            var b = new Button { Text = w.Title + "\n" + w.Summary, Style = (Style)Application.Current!.Resources["SecondaryButton"], HorizontalOptions = LayoutOptions.Fill };
            var wiz = w; b.Clicked += (_, _) => ShowQuestions(wiz); Body.Children.Add(b);
        }
        Body.Children.Add(new Label { Text = "Not included: the trigger wizard, sensor-table calibration and the injector/spark/idle test tools. They write to the ECU or its flash, and this app doesn't write to the ECU yet.", TextColor = C("TextDim"), Margin = new(0, 12) });
    }

    void ShowQuestions(IWizard w)
    {
        _w = w; _plan = null; Head.Text = w.Title; Body.Children.Clear(); _answers.Clear(); GoBtn.Text = "Preview"; GoBtn.IsVisible = true; BackBtn.Text = "Back";
        foreach (var q in w.Questions(_m.Vehicle, _ed))
        {
            Body.Children.Add(new Label { Text = q.Label, TextColor = C("TextPrimary"), Margin = new(0, 6, 0, 0) });
            if (q.Kind == QuestionKind.Choice)
            {
                var p = new Picker { ItemsSource = q.Choices!.ToList(), SelectedItem = q.Default, TextColor = C("TextPrimary") }; Body.Children.Add(p);
                _answers[q.Id] = () => p.SelectedItem as string ?? q.Default;
            }
            else
            {
                var e = new Entry { Text = q.Default, Keyboard = Keyboard.Numeric, TextColor = C("TextPrimary") }; Body.Children.Add(e);
                _answers[q.Id] = () => e.Text ?? "";
            }
            if (q.Hint != null) Body.Children.Add(new Label { Text = q.Hint, TextColor = C("TextDim") });
        }
    }

    async void OnGo(object? s, EventArgs e)
    {
        if (_w == null) return;
        if (_plan != null) { Apply(); return; }
        try { _plan = _w.Plan(_m.Vehicle, _answers.ToDictionary(k => k.Key, k => k.Value()), _ed); }
        catch (ArgumentException ex) { await DisplayAlert("Check your answers", ex.Message, "OK"); return; }
        Body.Children.Clear(); Head.Text = _w.Title + ": review";
        if (_plan.IsEmpty) Body.Children.Add(new Label { Text = "Nothing to change: the tune already matches these answers.", TextColor = C("TextDim") });
        foreach (var c in _plan.Changes)
            Body.Children.Add(new Label { Text = $"{c.Setting}:  {c.Before} → {c.After}\n{c.Why}", TextColor = C("TextPrimary"), Margin = new(0, 4) });
        foreach (var c in _plan.Arrays)
        {
            string L(double[] a) => string.Join("  ", a.Select(d => d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)));
            Body.Children.Add(new Label { Text = $"{c.Label} ({c.Units}):\nnow     {L(c.Before)}\nnew     {L(c.After)}\n{c.Why}", TextColor = C("TextPrimary"), Margin = new(0, 4) });
        }
        foreach (var n in _plan.Skipped) Body.Children.Add(new Label { Text = "Skipped: " + n, TextColor = C("TextDim") });
        foreach (var w in _plan.Warnings) Body.Children.Add(new Label { Text = "⚠ " + w, TextColor = C("Danger"), Margin = new(0, 4) });
        GoBtn.Text = _plan.IsEmpty ? "Done" : "Add to unsaved changes"; BackBtn.Text = "Back";
    }

    async void Apply()
    {
        if (_plan == null) return;
        var o = WizardCatalog.Apply(_plan, _ed);
        if (o.Errors.Count > 0) await DisplayAlert("Some changes were refused", string.Join("\n", o.Errors), "OK");
        await Navigation.PopModalAsync();
    }

    async void OnBack(object? s, EventArgs e)
    {
        if (_w != null && _plan != null) { ShowQuestions(_w); return; }
        if (_w != null) { ShowList(); return; }
        await Navigation.PopModalAsync();
    }
}
