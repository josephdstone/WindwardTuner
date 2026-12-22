using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using WMT.Core.Diagnostics;

namespace WMT.Cluster;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        try
        {
            Program.InstallDispatcherHandler();
            var runtime = new ClusterRuntime();
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                desktop.MainWindow = new MainWindow(runtime);
            else if (ApplicationLifetime is ISingleViewApplicationLifetime single)
                single.MainView = new MainSingleView(runtime);
        }
        catch (Exception ex)
        {
            CrashLog.Write("App.OnFrameworkInitializationCompleted", ex);
            throw;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
