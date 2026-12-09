namespace WwfLauncher.Core;

/// <summary>Раскладка пользовательских каталогов лаунчера по плану (§3).</summary>
public static class LauncherPaths
{
    /// <summary>
    /// Корень пользовательских данных. По умолчанию %LOCALAPPDATA%\WWF; WWF_LAUNCHER_HOME переносит его
    /// для приёмки и переносимых запусков, не меняя смысла путей.
    /// </summary>
    public static string LocalRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("WWF_LAUNCHER_HOME");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WWF")
                : Path.GetFullPath(custom);
        }
    }

    public static string SettingsDir => Path.Combine(LocalRoot, "launcher");
    public static string SettingsFile => Path.Combine(SettingsDir, "settings.json");
    public static string DefaultSourceRoot => Path.Combine(LocalRoot, "source");
    public static string ProfilesRoot => Path.Combine(LocalRoot, "profiles");
    public static string DiagnosticsRoot => Path.Combine(LocalRoot, "diagnostics");
    public static string DefaultInstallRoot => Path.Combine(LocalRoot, "games", "WWF-WrestleMania");
    public static string DefaultFolderName => "WWF-WrestleMania";
}
