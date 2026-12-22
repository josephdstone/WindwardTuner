using System.Text;
using WMT.Core.Tuning;

namespace WMT.Core.Diagnostics;

/// <summary>
/// Appends crash and recovered-error reports under the OS app-data folder
/// (<c>%LocalAppData%/WindwardTuner/crash.log</c> on Windows). Never throws to callers.
/// API keys and bearer tokens are stripped before anything is written.
/// </summary>
public static class CrashLog
{
    static readonly object Gate = new();
    static string? _pathOverride;

    public static string DirectoryPath
    {
        get
        {
            try
            {
                var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
                return Path.Combine(root, "WindwardTuner");
            }
            catch
            {
                return Path.Combine(Path.GetTempPath(), "WindwardTuner");
            }
        }
    }

    public static string FilePath => _pathOverride ?? Path.Combine(DirectoryPath, "crash.log");

    /// <summary>Tests redirect the log file. Pass null to restore the default location.</summary>
    public static void SetPathOverride(string? path) => _pathOverride = path;

    public static void Write(string source, Exception? ex, string? message = null)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            sb.Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            sb.Append(" [").Append(source).Append("] ");
            if (!string.IsNullOrWhiteSpace(message)) sb.Append(GrokSecrets.Redact(message)).Append(' ');
            if (ex != null) sb.Append(GrokSecrets.Redact(ex.ToString()));
            else sb.Append("(no exception)");
            sb.AppendLine();
            sb.AppendLine(new string('-', 72));
            lock (Gate) File.AppendAllText(FilePath, sb.ToString());
        }
        catch
        {
            // Logging must never become a second crash.
        }
    }

    public static string UserMessage(Exception ex) =>
        GrokSecrets.Redact(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
}
