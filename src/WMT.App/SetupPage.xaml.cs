using System.Globalization;
using WMT.Core.Ini;
using WMT.Core.Vehicles;

namespace WMT.App;

public partial class SetupPage : ContentPage
{
    readonly AppModel _m;
    bool _loading;
    static readonly (string Label, OxygenMode Mode)[] O2 = [("Wideband (AFR)", OxygenMode.WidebandAfr), ("Wideband (Lambda)", OxygenMode.WidebandLambda), ("Narrowband (volts)", OxygenMode.NarrowBandVolts)];

    public SetupPage(AppModel m)
    {
        InitializeComponent(); _m = m;
        O2Picker.ItemsSource = O2.Select(o => o.Label).ToList();
        ThemePicker.ItemsSource = new[] { "Auto (follow device)", "Night", "Daylight (high contrast)" };
        ThemePicker.SelectedIndex = (int)m.Mode;
        m.VehicleChanged += Load; m.Changed += () => LockNote.IsVisible = m.Running;
        Load();
    }

    void Load()
    {
        _loading = true;
        var v = _m.Vehicle;
        VehiclePicker.ItemsSource = _m.Vehicles.Select(x => x.Name).ToList();
        VehiclePicker.SelectedIndex = _m.Vehicles.ToList().FindIndex(x => x.Id == v.Id);
        NameEntry.Text = v.Name; NotesEntry.Text = v.Notes; TargetEntry.Text = v.Target;
        O2Picker.SelectedIndex = Array.FindIndex(O2, o => o.Mode == v.Oxygen);
        CelsiusSwitch.IsToggled = v.Celsius;
        var inv = CultureInfo.InvariantCulture;
        RpmMaxEntry.Text = v.RpmMax.ToString("F0", inv); RedlineEntry.Text = v.Redline.ToString("F0", inv); MapMaxEntry.Text = v.MapMaxKpa.ToString("F0", inv);
        Problem.Text = "";
        IniStatus.Text = $"INI: {(_m.HasIni ? "imported" + (v.Signature.Length > 0 ? " (" + v.Signature + ")" : "") : "not imported")}   ·   Tune: {(_m.HasMsq ? "imported" : "optional, not imported")}";
        LockNote.IsVisible = _m.Running;
        TunePicker.ItemsSource = _m.TuneVersions.Select(t => $"{t.Created:d MMM HH:mm} · {t.Label} · {t.Source}").ToList();
        _loading = false;
    }

    async Task Guard(Action a)
    {
        try { a(); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or IOException or System.Xml.XmlException or FormatException or NotSupportedException or UnresolvedSymbolException)
        { await DisplayAlert("Can't do that", e.Message, "OK"); Load(); }
    }

    async void OnVehiclePicked(object? s, EventArgs e)
    {
        if (_loading || VehiclePicker.SelectedIndex < 0) return;
        var id = _m.Vehicles[VehiclePicker.SelectedIndex].Id;
        if (id != _m.Vehicle.Id) await Guard(() => _m.SwitchVehicle(id));
    }

    async void OnNew(object? s, EventArgs e)
    {
        if (_m.Running) { await DisplayAlert("Stop first", "Stop the connection before creating a project.", "OK"); return; }
        await Navigation.PushModalAsync(new NewProjectPage(_m));
    }

    async void OnDuplicate(object? s, EventArgs e) => await Guard(() => _m.DuplicateVehicle());

    async void OnDelete(object? s, EventArgs e)
    {
        if (await DisplayAlert("Delete vehicle?", $"This permanently deletes '{_m.Vehicle.Name}' with its imported INI, tune, logs and saved tune copies. Export anything you want to keep first.", "Delete", "Keep"))
            await Guard(() => _m.DeleteVehicle());
    }

    async void OnSave(object? s, EventArgs e)
    {
        var inv = CultureInfo.InvariantCulture;
        if (!double.TryParse(RpmMaxEntry.Text, NumberStyles.Float, inv, out var max) || !double.TryParse(RedlineEntry.Text, NumberStyles.Float, inv, out var red) || !double.TryParse(MapMaxEntry.Text, NumberStyles.Float, inv, out var map))
        { Problem.Text = "RPM and MAP limits must be numbers."; return; }
        var v = _m.Vehicle with
        {
            Name = NameEntry.Text?.Trim() ?? "", Notes = NotesEntry.Text ?? "", Target = TargetEntry.Text?.Trim() ?? "",
            Oxygen = O2[Math.Max(0, O2Picker.SelectedIndex)].Mode, Celsius = CelsiusSwitch.IsToggled, RpmMax = max, Redline = red, MapMaxKpa = map
        };
        var errs = v.Validate();
        if (errs.Count > 0) { Problem.Text = errs[0]; return; }
        Problem.Text = ""; await Guard(() => _m.SaveVehicle(v));
    }

    async void OnTargetChanged(object? s, EventArgs e)
    {
        if (_loading || _m.Running) return;
        var t = TargetEntry.Text?.Trim() ?? "";
        if (t != _m.Vehicle.Target) await Guard(() => _m.SaveVehicle(_m.Vehicle with { Target = t }));
    }

    TuneEntry? PickedTune => TunePicker.SelectedIndex >= 0 && TunePicker.SelectedIndex < _m.TuneVersions.Count ? _m.TuneVersions[TunePicker.SelectedIndex] : null;

    async void OnReadTune(object? s, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_m.Vehicle.Target)) { await DisplayAlert("Choose an adapter first", "Set and save this vehicle's adapter above.", "OK"); return; }
        if (!_m.HasIni) { await DisplayAlert("Import the INI first", "The INI tells the app how to read this car's memory.", "OK"); return; }
        ReadBtn.IsEnabled = false; ReadProgress.IsVisible = true; ReadProgress.Progress = 0; ReadStatus.Text = "Connecting...";
        var prog = new Progress<WMT.Core.Tuning.TuneReadProgress>(p => { ReadProgress.Progress = p.BytesTotal == 0 ? 0 : (double)p.BytesDone / p.BytesTotal; ReadStatus.Text = $"Reading page {p.Page} of {p.PageCount}"; });
        try
        {
            var o = await _m.ReadTuneFromEcuAsync(prog);
            ReadStatus.Text = o.Ok ? $"Done. {o.Result!.CrcVerified} of {o.Result.Definition.Pages.Count} pages verified against the ECU's checksum." + (o.Result.Warnings.Count > 0 ? " " + string.Join(" ", o.Result.Warnings) : "") : "Failed: " + o.Error;
        }
        catch (InvalidOperationException ex) { ReadStatus.Text = ex.Message; }
        finally { ReadBtn.IsEnabled = true; ReadProgress.IsVisible = false; Load(); }
    }

    async void OnUseTune(object? s, EventArgs e) { if (PickedTune is { } t) await Guard(() => _m.UseTune(t)); }
    async void OnDeleteTune(object? s, EventArgs e)
    {
        if (PickedTune is { } t && await DisplayAlert("Delete this tune?", "Only this saved version is removed.", "Delete", "Keep")) await Guard(() => _m.DeleteTune(t));
    }
    async void OnCompareTune(object? s, EventArgs e)
    {
        if (PickedTune is not { } t) return;
        try
        {
            var ch = _m.CompareWithCurrent(t);
            var text = ch.Count == 0 ? "No differences from the current tune." : string.Join("\n", ch.Take(40).Select(c => $"{c.Name}: {c.Summary}")) + (ch.Count > 40 ? $"\n...and {ch.Count - 40} more" : "");
            await DisplayAlert($"{ch.Count} differences from current", text, "OK");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Xml.XmlException) { await DisplayAlert("Can't compare", ex.Message, "OK"); }
    }

    void OnThemeChanged(object? s, EventArgs e) { if (!_loading && ThemePicker.SelectedIndex >= 0) _m.Mode = (ThemeMode)ThemePicker.SelectedIndex; }

    async void OnScan(object? s, EventArgs e)
    {
        try
        {
            var names = await BleScanner.ScanAsync(TimeSpan.FromSeconds(6));
            if (names.Count == 0) { await DisplayAlert("Nothing found", "Power the adapter (engine key on), keep it close, and try again.", "OK"); return; }
            var pick = await DisplayActionSheet("Choose your adapter", "Cancel", null, names.ToArray());
            if (pick is { Length: > 0 } && pick != "Cancel") { TargetEntry.Text = pick; await Guard(() => _m.SaveVehicle(_m.Vehicle with { Target = pick })); }
        }
        catch (WMT.Core.Protocol.FatalLinkException ex) { await DisplayAlert("Bluetooth", ex.Message, "OK"); }
    }

    // INI and tune are the user's own files (the INI is licensed for genuine MS3 use), so they are imported at runtime per vehicle, never bundled.
    async Task Import(Func<Stream, Task> import)
    {
        var f = await FilePicker.Default.PickAsync();
        if (f == null) return;
        try { await using var src = await f.OpenReadAsync(); await import(src); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException or IOException or System.Xml.XmlException or FormatException or NotSupportedException or UnresolvedSymbolException)
        { await DisplayAlert("Can't import", e.Message, "OK"); Load(); }
    }
    async void OnImportIni(object? s, EventArgs e) => await Import(_m.ImportIniAsync);
    async void OnImportMsq(object? s, EventArgs e) => await Import(_m.ImportMsqAsync);
}
