namespace WwfLauncher.Core;

/// <summary>Профили каналов: рабочий каталог игры, настройки и сохранения живут здесь и не зависят от папки установки.</summary>
public static class Profiles
{
    public static string Dir(string profilesRoot, string channel) => Path.Combine(profilesRoot, channel);

    public static string Ensure(string profilesRoot, string channel)
    {
        var dir = Dir(profilesRoot, channel);
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <summary>Первая установка подкладывает игровые настройки из пакета, не перезаписывая существующие.</summary>
    public static void Seed(string profileDir, string versionDir, IEnumerable<string> seed)
    {
        foreach (var relative in seed)
        {
            var source = Path.Combine(versionDir, relative);
            if (!File.Exists(source))
                continue;
            var destination = Path.Combine(profileDir, Path.GetFileName(relative));
            if (!File.Exists(destination))
                File.Copy(source, destination);
        }
    }
}
