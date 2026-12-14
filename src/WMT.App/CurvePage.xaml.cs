using WMT.Core.Settings;
using WMT.Core.Tuning;
using WMT.Ui;

namespace WMT.App;

/// <summary>
/// Edits one 2D curve: drag a point up or down, or type exact values. "Apply" puts the changes into the settings working copy
/// (saved later as a NEW tune version); "Cancel" discards them. Nothing is sent to the ECU.
/// (Unverified: written without a MAUI build. The curve model and drawing it uses are unit-tested and rendered.)
/// </summary>
public partial class CurvePage : ContentPage
{
    readonly AppModel _m; readonly SettingsEditor _settings; readonly CurveEditor _ed; readonly CurveScene _scene = new();

    public CurvePage(AppModel m, SettingsEditor settings, CurveEditor ed)
    {
        InitializeComponent(); _m = m; _settings = settings; _ed = ed;
        _scene.Curve = ed; _scene.Theme = m.CurrentTheme; Canvas.Drawable = _scene; BackgroundColor = Color.FromRgba(m.CurrentTheme.Bg0.ToRgbaString());
    }

    void OnTouch(object? s, TouchEventArgs e)
    {
        if (e.Touches.Length > 0 && _scene.TryPointAt(e.Touches[0], out int sr, out int pt)) { _scene.SelSeries = sr; _scene.SelPoint = pt; Canvas.Invalidate(); }
    }

    void OnDrag(object? s, TouchEventArgs e)
    {
        if (e.Touches.Length == 0 || _scene.SelPoint < 0) return;
        _ed.SetY(_scene.SelSeries, _scene.SelPoint, _scene.YAt(e.Touches[0].Y)); Canvas.Invalidate();   // clamped to the INI's limits
    }

    async void OnValue(object? s, EventArgs e) => await Prompt(isX: false);
    async void OnX(object? s, EventArgs e) => await Prompt(isX: true);

    async Task Prompt(bool isX)
    {
        if (_scene.SelPoint < 0) { await DisplayAlert("Pick a point", "Tap a point on the curve first.", "OK"); return; }
        var cur = isX ? _ed.X[_scene.SelPoint] : _ed.Y[_scene.SelSeries][_scene.SelPoint];
        var a = await DisplayPromptAsync(isX ? _ed.Def.XLabel : (_scene.SelSeries < _ed.Def.YLabels.Count ? _ed.Def.YLabels[_scene.SelSeries] : "Value"), "Values outside the allowed range are limited to it.", "Set", "Cancel", initialValue: cur.ToString(System.Globalization.CultureInfo.InvariantCulture), keyboard: Keyboard.Numeric);
        if (a == null) return;
        if (!double.TryParse(a, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) { await DisplayAlert("Not changed", "Enter a number.", "OK"); return; }
        if (isX) _ed.SetX(_scene.SelPoint, v); else _ed.SetY(_scene.SelSeries, _scene.SelPoint, v);
        Canvas.Invalidate();
    }

    void OnUndo(object? s, EventArgs e) { _ed.Undo(); Canvas.Invalidate(); }
    void OnReset(object? s, EventArgs e) { _ed.Reset(); Canvas.Invalidate(); }
    async void OnCancel(object? s, EventArgs e) => await Navigation.PopModalAsync();
    async void OnApply(object? s, EventArgs e) { _settings.CommitCurve(_ed); await Navigation.PopModalAsync(); }
}
