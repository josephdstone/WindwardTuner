using Avalonia;
using Avalonia.LinuxFramebuffer;
using WMT.ClusterUi;

namespace WMT.Cluster;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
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

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    static void SilenceConsole()
    {
        try { Console.CursorVisible = false; } catch { /* kiosk may have no console */ }
    }
}
