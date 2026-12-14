namespace WMT.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var b = MauiApp.CreateBuilder();
        b.UseMauiApp<App>().ConfigureFonts(f =>
        {   // one alias per weight: platform canvases resolve fonts by name and some ignore weight
            f.AddFont("Inter-Regular.otf", "InterRegular");
            f.AddFont("Inter-Medium.otf", "InterMedium");
            f.AddFont("Inter-Bold.otf", "InterBold");
        });
        WMT.Ui.Theme.ConfigureFonts("InterRegular", "InterMedium", "InterBold");
        b.Services.AddSingleton<AppModel>();
        b.Services.AddTransient<DashboardPage>();
        b.Services.AddTransient<TunePage>();
        b.Services.AddTransient<SettingsPage>();
        b.Services.AddTransient<SetupPage>();
        return b.Build();
    }
}
