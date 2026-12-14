using WMT.Core.Settings;

namespace WMT.App;

/// <summary>
/// The INI's menus and settings dialogs, the way TunerStudio lays them out, built from the project's own INI and tune.
/// Tap a value to change it. Changes are checked against the INI's limits, kept in memory, and saved only as a NEW tune version; the imported tune is never altered and nothing is sent to the ECU. Items that don't apply to this tune are greyed out.
/// (Unverified: written without a MAUI build. The menu/dialog logic it calls is unit-tested.)
/// </summary>
public partial class SettingsPage : ContentPage
{
    readonly AppModel _m;
    SettingsView? _view; string? _dialog;

    public SettingsPage(AppModel m)
    {
        InitializeComponent(); _m = m;
        m.VehicleChanged += () => { _view = null; _dialog = null; MenuPicker.ItemsSource = null; if (IsLoaded) OnAppearing(); };
    }

    bool _loading;

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_view != null || _loading) return;
        _loading = true;
        EditBar.IsVisible = false; Stack.Children.Clear(); BackBtn.IsVisible = false;
        Head.Text = "Loading settings…";
        try { _view = await Task.Run(() => _m.LoadSettings()); }   // parsing a large INI is not instant on an older phone: keep it off the UI thread
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException) { Head.Text = "Could not read settings"; Note(e.Message); _loading = false; return; }
        _loading = false;
        if (_view == null) { Head.Text = _m.Vehicle.Name; Note("Import this project's INI and tune in Setup to see its settings."); MenuPicker.IsVisible = false; return; }
        MenuPicker.IsVisible = true; WizBtn.IsVisible = _m.SettingsEditor != null; Head.Text = _m.Vehicle.Name;
        MenuPicker.ItemsSource = _view.Definition.Menus.Where(g => g.Items.Count > 0).Select(g => g.Title).ToList();
        if (MenuPicker.ItemsSource is System.Collections.ICollection { Count: > 0 }) MenuPicker.SelectedIndex = 0;
    }

    void Note(string text, bool warn = false) => Stack.Children.Add(new Label { Text = text, TextColor = (Color)Application.Current!.Resources[warn ? "Danger" : "TextDim"], Margin = new(0, 4) });

    void OnMenu(object? s, EventArgs e)
    {
        if (_view == null || MenuPicker.SelectedIndex < 0) return;
        _dialog = null; BackBtn.IsVisible = false;
        var group = _view.Definition.Menus.Where(g => g.Items.Count > 0).ElementAt(MenuPicker.SelectedIndex);
        Head.Text = group.Title; Stack.Children.Clear();
        foreach (var (item, state) in _view.Items(group))
        {
            if (item.IsSeparator) { Stack.Children.Add(new BoxView { HeightRequest = 1, Color = (Color)Application.Current!.Resources["Stroke"], Margin = new(0, 4) }); continue; }
            bool on = state != Availability.Hidden;
            bool known = _view.Definition.Dialogs.ContainsKey(item.Target!) || _m.Curves.ContainsKey(item.Target!);
            var btn = new Button { Text = item.Label + (known ? "" : "   ·   not in the app yet"), HorizontalOptions = LayoutOptions.Fill, IsEnabled = on,
                Style = (Style)Application.Current!.Resources["SecondaryButton"], Opacity = on ? 1 : 0.4 };
            var target = item.Target!; var label = item.Label;
            btn.Clicked += (_, _) => Open(target, label);
            Stack.Children.Add(btn);
        }
    }

    async void Open(string target, string label)
    {
        if (_view == null) return;
        if (_m.Curves.ContainsKey(target) && _m.SettingsEditor is { } se)
        {
            try { await Navigation.PushModalAsync(new CurvePage(_m, se, _m.OpenCurve(target))); }
            catch (InvalidDataException) { await DisplayAlert(label, "This tune doesn't contain this curve's data.", "OK"); }
            Refresh(); return;
        }
        if (!_view.Definition.Dialogs.ContainsKey(target))
        {
            // Tables live in the Tune tab; wizards and test tools are not built yet. Say so rather than show an empty page.
            await DisplayAlert(label, "This opens a table, wizard or test tool. Tables are in the Tune tab; the rest aren't built yet.", "OK");
            return;
        }
        _dialog = target; Head.Text = label; BackBtn.IsVisible = true; Stack.Children.Clear();
        foreach (var r in _view.Rows(target)) Stack.Children.Add(Row(r));
        if (Stack.Children.Count == 0) Note("Nothing in this dialog applies to this tune.");
    }

    View Row(SettingRow r)
    {
        var dim = (Color)Application.Current!.Resources["TextDim"]; var txt = (Color)Application.Current!.Resources["TextPrimary"];
        switch (r.Entry.Kind)
        {
            case EntryKind.Warning: return new Label { Text = "⚠ " + r.Entry.Label, TextColor = (Color)Application.Current!.Resources["Danger"], Margin = new(0, 6) };
            case EntryKind.Text: return new Label { Text = r.Entry.Label, TextColor = dim, FontAttributes = FontAttributes.Bold, Margin = new(0, 8, 0, 0) };
            case EntryKind.Button: return new Button { Text = r.Entry.Label, IsEnabled = false, Opacity = 0.4, Style = (Style)Application.Current!.Resources["SecondaryButton"] };   // commands are never sent
            default:
                var g = new Grid { ColumnDefinitions = new ColumnDefinitionCollection(new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)), ColumnSpacing = 8, MinimumHeightRequest = 44 };
                g.Add(new Label { Text = r.Entry.Label, TextColor = txt, VerticalOptions = LayoutOptions.Center });
                var edit = !r.Entry.DisplayOnly && _m.SettingsEditor != null && r.Value != "not in this tune" && !r.Value.StartsWith("table ");
                if (edit) { var tap = new TapGestureRecognizer(); tap.Tapped += async (_, _) => await EditAsync(r); g.GestureRecognizers.Add(tap); }
                g.Add(new Label { Text = (r.Value + " " + r.Units).Trim() + (edit ? " ›" : ""), TextColor = r.Availability == Availability.Unknown ? dim : (Color)Application.Current!.Resources["Accent"], FontAttributes = FontAttributes.Bold, VerticalOptions = LayoutOptions.Center, HorizontalTextAlignment = TextAlignment.End }, 1);
                return g;
        }
    }

    async Task EditAsync(SettingRow r)
    {
        var ed = _m.SettingsEditor; if (ed == null || r.Entry.Var == null) return;
        string? answer;
        if (r.Options != null)
        {
            var opts = r.Options.Where(o => o != "INVALID").ToArray();
            answer = await DisplayActionSheet(r.Entry.Label, "Cancel", null, opts); if (answer == null || answer == "Cancel") return;
        }
        else
        {
            var lim = ed.Limits(r.Entry.Var);
            var hint = lim is { } l ? $"Allowed: {(double.IsNaN(l.Min) ? "…" : l.Min.ToString())} to {(double.IsNaN(l.Max) ? "…" : l.Max.ToString())} {r.Units}".Trim() : r.Units;
            answer = await DisplayPromptAsync(r.Entry.Label, hint, "Set", "Cancel", initialValue: r.Value, keyboard: Keyboard.Numeric); if (answer == null) return;
        }
        var res = ed.Set(r.Entry.Var, answer.Trim());
        if (!res.Ok) { await DisplayAlert("Not changed", res.Error, "OK"); return; }
        Refresh();
    }

    void Refresh()
    {
        if (_dialog != null) { var d = _dialog; var t = Head.Text; Stack.Children.Clear(); foreach (var r in _view!.Rows(d)) Stack.Children.Add(Row(r)); }
        var ed = _m.SettingsEditor; EditBar.IsVisible = ed is { Dirty: true } || ed is { CanUndo: true };
        EditInfo.Text = ed == null ? "" : $"{ed.Changes.Count} unsaved change{(ed.Changes.Count == 1 ? "" : "s")}";
    }

    void OnUndo(object? s, EventArgs e) { _m.SettingsEditor?.Undo(); Refresh(); }

    async void OnReview(object? s, EventArgs e)
    {
        var ed = _m.SettingsEditor; if (ed == null) return;
        await DisplayAlert("Unsaved changes", ed.Changes.Count == 0 ? "None." : string.Join("\n", ed.Changes.Select(c => $"{c.Name}: {c.Before} → {c.After}")), "OK");
    }

    async void OnSave(object? s, EventArgs e)
    {
        var ed = _m.SettingsEditor; if (ed is not { Dirty: true }) { await DisplayAlert("Nothing to save", "No changes yet.", "OK"); return; }
        var list = string.Join("\n", ed.Changes.Select(c => $"{c.Name}: {c.Before} → {c.After}"));
        if (!await DisplayAlert("Save as a new tune version?", list + "\n\nThe current tune stays in your history. Nothing is sent to the ECU.", "Save", "Cancel")) return;
        try { _m.SaveSettingsEdits(); EditBar.IsVisible = false; }
        catch (Exception ex) when (ex is IOException or InvalidOperationException) { await DisplayAlert("Not saved", ex.Message, "OK"); }
    }

    async void OnWizards(object? s, EventArgs e)
    {
        if (_m.SettingsEditor is not { } se) return;
        await Navigation.PushModalAsync(new WizardPage(_m, se)); Refresh();
    }

    void OnBack(object? s, EventArgs e) => OnMenu(null, EventArgs.Empty);
}
