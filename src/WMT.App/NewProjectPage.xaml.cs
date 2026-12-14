using System.Globalization;
using WMT.Core.Ini;
using WMT.Core.Vehicles;

namespace WMT.App;

/// <summary>Create a project from scratch by answering questions about the car. Unverified (no MAUI build in the authoring sandbox); the logic it calls is unit-tested.</summary>
public partial class NewProjectPage : ContentPage
{
    readonly AppModel _m;
    FileResult? _ini, _msq;
    readonly List<VehicleProfile> _copyable;
    static readonly (string Label, OxygenMode Mode)[] O2 = [("Wideband (AFR)", OxygenMode.WidebandAfr), ("Wideband (Lambda)", OxygenMode.WidebandLambda), ("Narrowband (volts)", OxygenMode.NarrowBandVolts)];

    public NewProjectPage(AppModel m)
    {
        InitializeComponent(); _m = m;
        CylPicker.ItemsSource = Enumerable.Range(1, 12).Select(i => i.ToString()).ToList(); CylPicker.SelectedIndex = 3;
        AspPicker.ItemsSource = new[] { "Naturally aspirated", "Turbocharged", "Supercharged" }; AspPicker.SelectedIndex = 0;
        FuelPicker.ItemsSource = new[] { "Gasoline (14.7:1)", "E10 (14.1:1)", "E85 (9.8:1)" }; FuelPicker.SelectedIndex = 0;
        O2Picker.ItemsSource = O2.Select(o => o.Label).ToList(); O2Picker.SelectedIndex = 0;
        _copyable = m.Vehicles.Where(v => v.Signature.Length > 0).ToList();
        var opts = new List<string> { "No tune yet (add one later)", "Import a base tune and INI now" };
        if (_copyable.Count > 0) opts.Add("Copy another project's tune");
        BasePicker.ItemsSource = opts; BasePicker.SelectedIndex = 0;
        CopyPicker.ItemsSource = _copyable.Select(v => v.Name).ToList();
    }

    void OnBaseChanged(object? s, EventArgs e) { FilesBox.IsVisible = BasePicker.SelectedIndex == 1; CopyPicker.IsVisible = BasePicker.SelectedIndex == 2; }
    async void OnPickIni(object? s, EventArgs e) { _ini = await FilePicker.Default.PickAsync(); IniName.Text = _ini?.FileName ?? ""; }
    async void OnPickMsq(object? s, EventArgs e) { _msq = await FilePicker.Default.PickAsync(); MsqName.Text = _msq?.FileName ?? ""; }
    async void OnCancel(object? s, EventArgs e) => await Navigation.PopModalAsync();

    async void OnCreate(object? s, EventArgs e)
    {
        var inv = CultureInfo.InvariantCulture;
        if (!double.TryParse(SizeEntry.Text, NumberStyles.Float, inv, out var liters) || !double.TryParse(InjEntry.Text, NumberStyles.Float, inv, out var cc)
            || !int.TryParse(IdleEntry.Text, out var idle) || !double.TryParse(RedlineEntry.Text, NumberStyles.Float, inv, out var red) || !double.TryParse(RpmMaxEntry.Text, NumberStyles.Float, inv, out var max))
        { Problem.Text = "Engine size, injector size and the RPM boxes must be numbers."; return; }
        int.TryParse(YearEntry.Text, out var year);
        var spec = new VehicleProfile
        {
            Name = NameEntry.Text?.Trim() ?? "", Celsius = CelsiusSwitch.IsToggled, Oxygen = O2[Math.Max(0, O2Picker.SelectedIndex)].Mode, RpmMax = max, Redline = red,
            Car = new CarSpec
            {
                Make = MakeEntry.Text?.Trim() ?? "", Model = ModelEntry.Text?.Trim() ?? "", Year = year, Cylinders = CylPicker.SelectedIndex + 1, DisplacementLiters = liters,
                Aspiration = (Aspiration)Math.Max(0, AspPicker.SelectedIndex), InjectorCcPerMin = cc, Fuel = (FuelType)Math.Max(0, FuelPicker.SelectedIndex), OddFire = OddFireSwitch.IsToggled, IdleRpm = idle
            }
        };
        var errs = spec.Validate();
        if (errs.Count > 0) { Problem.Text = errs[0]; return; }
        if (BasePicker.SelectedIndex == 1 && (_ini == null || _msq == null)) { Problem.Text = "Choose both the INI and the tune file, or pick another starting option."; return; }
        if (BasePicker.SelectedIndex == 2 && CopyPicker.SelectedIndex < 0) { Problem.Text = "Choose which project to copy."; return; }
        Problem.Text = "";
        try
        {
            await using var ini = BasePicker.SelectedIndex == 1 ? await _ini!.OpenReadAsync() : null;
            await using var msq = BasePicker.SelectedIndex == 1 ? await _msq!.OpenReadAsync() : null;
            var copy = BasePicker.SelectedIndex == 2 ? _copyable[CopyPicker.SelectedIndex] : null;
            await _m.CreateProjectAsync(spec, copy, ini, msq);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or InvalidDataException or IOException or System.Xml.XmlException or FormatException or UnresolvedSymbolException)
        { Problem.Text = ex.Message; return; }

        if (_m.HasMsq) await OfferStarter();
        await Navigation.PopModalAsync();
    }

    /// <summary>Show exactly what the car answers would change in the base tune, and apply only if the user agrees.</summary>
    async Task OfferStarter()
    {
        try
        {
            var plan = _m.PlanStarter();
            var lines = plan.Changes.Count == 0 ? "No settings need changing." : string.Join("\n", plan.Changes.Select(c => $"{c.Setting}: {c.Before} → {c.After}"));
            var text = lines + "\n\n" + string.Join("\n", plan.Warnings) + (plan.NotApplicable.Count > 0 ? "\n\nNot in this tune: " + string.Join(", ", plan.NotApplicable) : "");
            if (plan.Changes.Count > 0 && await DisplayAlert("Fill in the basics?", text, "Apply as new version", "Skip")) _m.ApplyStarter(plan);
            else if (plan.Changes.Count == 0) await DisplayAlert("Tune matches your answers", text, "OK");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or System.Xml.XmlException) { await DisplayAlert("Couldn't fill in the basics", ex.Message, "OK"); }
    }
}
