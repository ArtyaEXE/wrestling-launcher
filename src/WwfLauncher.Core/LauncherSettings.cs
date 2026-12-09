using System.Text.Json;
using System.Text.Json.Serialization;

namespace WwfLauncher.Core;

public sealed class LauncherSettings
{
    public string? InstallRoot { get; set; }
    public string? SourceRoot { get; set; }
    public bool SetupCompleted { get; set; }
    public bool SafeVideo { get; set; }

    [JsonIgnore]
    public string EffectiveSourceRoot => string.IsNullOrWhiteSpace(SourceRoot) ? LauncherPaths.DefaultSourceRoot : SourceRoot;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static LauncherSettings Load()
    {
        try
        {
            if (File.Exists(LauncherPaths.SettingsFile))
            {
                var json = File.ReadAllText(LauncherPaths.SettingsFile);
                return JsonSerializer.Deserialize<LauncherSettings>(json, Options) ?? new LauncherSettings();
            }
        }
        catch (Exception)
        {
            // Повреждённый файл настроек не должен мешать запуску: начинаем с чистых настроек.
        }
        return new LauncherSettings();
    }

    public void Save()
    {
        Directory.CreateDirectory(LauncherPaths.SettingsDir);
        var tmp = LauncherPaths.SettingsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Options));
        File.Move(tmp, LauncherPaths.SettingsFile, overwrite: true);
    }

    /// <summary>Именно этот путь увидит игрок: выбранная папка, если она уже называется как игра, иначе вложенная папка с именем.</summary>
    public static string ResolveInstallRoot(string baseFolder, string folderName)
    {
        var trimmed = folderName.Trim();
        var name = string.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(baseFolder)), trimmed,
            StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : trimmed;
        return string.IsNullOrEmpty(name) ? baseFolder : Path.Combine(baseFolder, name);
    }
}
