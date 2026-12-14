namespace WMT.App;

public partial class DashboardPage : ContentPage
{
    readonly AppModel _m;
    DateTime _lastA11y;

    public DashboardPage(AppModel m)
    {
        InitializeComponent(); _m = m;
        Canvas.Drawable = m.Scene;
        m.Changed += Refresh; Refresh();
    }

    void Refresh()
    {
        BackgroundColor = Color.FromRgba(_m.CurrentTheme.Bg0.ToRgbaString());
        Canvas.Invalidate();
        // screen readers can't see canvas content: expose a plain-language summary, at most once a second
        if (_m.Scene.State is { } st && (DateTime.UtcNow - _lastA11y).TotalSeconds >= 1)
        { _lastA11y = DateTime.UtcNow; SemanticProperties.SetDescription(Canvas, st.Summary); }
        PrimaryBtn.Text = _m.Running ? "Stop" : "Connect";
        DemoBtn.IsEnabled = !_m.Running;
    }

    async void OnPrimary(object? s, EventArgs e)
    {
        if (_m.Running) { _m.Stop(); return; }
        if (string.IsNullOrWhiteSpace(_m.Vehicle.Target)) { await DisplayAlert("Setup needed", "Open the Setup tab to choose this vehicle's adapter and import its INI.", "OK"); return; }
        await _m.StartAsync(_m.Vehicle.Target);
        if (_m.LastMessage is { } msg && !msg.StartsWith("Stopped")) await DisplayAlert("Connection", msg, "OK");
    }

    // Simulated ECU through the real pipeline; needs no INI, adapter or permissions. Labelled DEMO everywhere.
    async void OnDemo(object? s, EventArgs e) => await _m.StartAsync("demo");
}
