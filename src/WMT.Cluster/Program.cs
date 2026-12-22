using Avalonia;
using Avalonia.LinuxFramebuffer;
using Avalonia.Threading;
using WMT.ClusterUi;
using WMT.Core.Diagnostics;

namespace WMT.Cluster;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        InstallCrashHandlers();
        try
        {
            if (args.Contains("--preview"))
            {
                var dir = args.SkipWhile(a => a != "--preview").Skip(1).FirstOrDefault() ?? Path.Combine(Environment.CurrentDirectory, "preview");
                PreviewRenderer.RenderAll(dir);
                return 0;
            }

            var builder = BuildAvaloniaApp();
            if (OperatingSystem.IsLinux() && args.Contains("--drm"))
            {
                SilenceConsole();
                string? card = args.SkipWhile(a => a != "--card").Skip(1).FirstOrDefault();
                return builder.StartLinuxDrm(args, card: card, scaling: 1.0);
            }
            if (OperatingSystem.IsLinux() && args.Contains("--fbdev"))
            {
                SilenceConsole();
                return builder.StartLinuxFbDev(args);
            }
            return builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception ex)
        {
            CrashLog.Write("Program.Main", ex);
            return 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    static void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            CrashLog.Write("AppDomain.UnhandledException", e.ExceptionObject as Exception, e.IsTerminating ? "terminating" : "non-terminating");
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            CrashLog.Write("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        };
    }

    public static void InstallDispatcherHandler()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            CrashLog.Write("Dispatcher.UnhandledException", e.Exception);
            e.Handled = true;
        };
    }

    static void SilenceConsole()
    {
        try { Console.CursorVisible = false; } catch { /* kiosk may have no console */ }
    }
}
