using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReelDownloader;

/// <summary>Where the app keeps tools, settings and logs.</summary>
internal static class AppPaths
{
    /// <summary>Exe folder when writable (portable mode), else %LOCALAPPDATA%\ReelDownloader.</summary>
    public static readonly string DataDir = ResolveDataDir();

    public static string Tools        => Path.Combine(DataDir, "tools");
    public static string Settings     => Path.Combine(DataDir, "settings.json");
    public static string CrashLog     => Path.Combine(DataDir, "crash.log");
    public static string DefaultOutput => Path.Combine(DataDir, "downloads");

    private static string ResolveDataDir()
    {
        string exeDir = AppContext.BaseDirectory;
        try
        {
            string probe = Path.Combine(exeDir, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return exeDir;
        }
        catch
        {
            string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ReelDownloader");
            Directory.CreateDirectory(local);
            return local;
        }
    }
}

public enum OutputFormat { Mp4, WebM }

public class AppSettings
{
    // Persisted UI state
    public OutputFormat Format       { get; set; } = OutputFormat.Mp4;
    public bool         Restore      { get; set; }
    public int          Scale        { get; set; } = 2;
    public bool         Caption      { get; set; }

    // Preferences
    public string OutputDir    { get; set; } = "";
    public string EsrganModel  { get; set; } = "realesr-animevideov3";
    public string CaptionModel { get; set; } = "gpt-4o";

    /// <summary>WebM: re-encode to VP9 even when the source codec (AV1/VP9) can be copied losslessly.</summary>
    public bool WebmForceVp9 { get; set; }

    /// <summary>OpenAI key, DPAPI-encrypted for the current Windows user.</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>Legacy plaintext key from v1 — read once, migrated, never written.</summary>
    [JsonPropertyName("OpenAiApiKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LegacyApiKey { get; set; }

    [JsonIgnore]
    public string OpenAiApiKey
    {
        get
        {
            if (string.IsNullOrEmpty(ApiKeyProtected)) return "";
            try
            {
                var raw = ProtectedData.Unprotect(Convert.FromBase64String(ApiKeyProtected), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(raw);
            }
            catch { return ""; }
        }
        set
        {
            ApiKeyProtected = string.IsNullOrWhiteSpace(value) ? null
                : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()), null, DataProtectionScope.CurrentUser));
        }
    }

    [JsonIgnore]
    public string ResolvedOutputDir => string.IsNullOrWhiteSpace(OutputDir) ? AppPaths.DefaultOutput : OutputDir;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static AppSettings Load()
    {
        AppSettings s = new();
        try
        {
            if (File.Exists(AppPaths.Settings))
                s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.Settings), JsonOpts) ?? new();
        }
        catch { /* corrupt file → defaults */ }

        if (!string.IsNullOrWhiteSpace(s.LegacyApiKey))
        {
            s.OpenAiApiKey = s.LegacyApiKey;
            s.LegacyApiKey = null;
            s.Save();
        }
        if (s.Scale is not (2 or 4)) s.Scale = 2;
        return s;
    }

    public void Save()
    {
        try
        {
            string tmp = AppPaths.Settings + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, AppPaths.Settings, overwrite: true);
        }
        catch { /* best effort */ }
    }
}
