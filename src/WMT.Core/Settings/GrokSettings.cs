using System.Text.Json;
using System.Text.Json.Serialization;

namespace WMT.Core.Settings;

/// <summary>Local Grok evaluator preferences. The API key lives only in this on-disk file or in <c>XAI_API_KEY</c>; it is never compiled in.</summary>
public sealed record GrokSettings
{
    public string ApiKey { get; init; } = "";
    public string Model { get; init; } = GrokSettingsStore.DefaultModel;
    public string Endpoint { get; init; } = GrokSettingsStore.DefaultEndpoint;
    public bool DemoMode { get; init; } = true;
    public double MaxChangePercent { get; init; } = 15;
    public int TimeoutSeconds { get; init; } = 45;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(GrokSettings))]
internal partial class GrokSettingsJson : JsonSerializerContext;

/// <summary>Reads and writes Grok settings under the user's local app-data folder. Never logs or returns the raw key in status text.</summary>
public sealed class GrokSettingsStore
{
    /// <summary>Current xAI chat model. The retired <c>grok-4</c> slug returns HTTP 400 "Model not found".</summary>
    public const string DefaultModel = "grok-4.3";
    public const string DefaultEndpoint = "https://api.x.ai/v1/chat/completions";
    public const string ApiKeyEnvVar = "XAI_API_KEY";
    public static readonly string[] RetiredModels = ["grok-4", "grok-4-latest", "grok-4-0709"];

    readonly string _path;

    public GrokSettingsStore(string? path = null)
    {
        _path = path ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WindwardTuner", "grok-settings.json");
    }

    public string PathOnDisk => _path;

    public GrokSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new();
            return Normalize(JsonSerializer.Deserialize(File.ReadAllText(_path), GrokSettingsJson.Default.GrokSettings) ?? new());
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(GrokSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, GrokSettingsJson.Default.GrokSettings));
        File.Move(tmp, _path, true);
        TryRestrictPermissions(_path);
    }

    /// <summary>Settings key if present, otherwise the process environment. Empty means no live call can be made.</summary>
    public static string ResolveApiKey(GrokSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.ApiKey)) return settings.ApiKey.Trim();
        return Environment.GetEnvironmentVariable(ApiKeyEnvVar)?.Trim() ?? "";
    }

    public static string StatusText(GrokSettings settings)
    {
        if (settings.DemoMode) return "Demo / mock evaluation is on. No network call is made. Click Test to confirm, or turn Demo off to use the live API.";
        var key = ResolveApiKey(settings);
        if (key.Length == 0) return "No API key. Paste one here or set XAI_API_KEY, or turn Demo mode on.";
        var src = !string.IsNullOrWhiteSpace(settings.ApiKey) ? "saved locally" : "XAI_API_KEY";
        var retired = IsRetiredModel(settings.Model) ? $" Model {settings.Model} is retired; set Model id to {DefaultModel}." : "";
        return $"Key present ({src}). Model {settings.Model}. Endpoint {settings.Endpoint}.{retired} Click Test to ping xAI.";
    }

    public static bool IsRetiredModel(string? model) =>
        RetiredModels.Contains((model ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

    public static GrokSettings Normalize(GrokSettings settings)
    {
        var model = string.IsNullOrWhiteSpace(settings.Model) ? DefaultModel : settings.Model.Trim();
        if (IsRetiredModel(model)) model = DefaultModel;
        var endpoint = string.IsNullOrWhiteSpace(settings.Endpoint) ? DefaultEndpoint : settings.Endpoint.Trim();
        return settings with { Model = model, Endpoint = endpoint };
    }

    static void TryRestrictPermissions(string path)
    {
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception) { /* best-effort; Windows ACLs already belong to the current user profile */ }
    }
}
