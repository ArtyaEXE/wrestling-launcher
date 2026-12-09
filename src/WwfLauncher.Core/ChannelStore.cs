using System.Globalization;

namespace WwfLauncher.Core;

/// <summary>
/// Состояние установки: указатели current/previous и неизменяемые каталоги версий.
/// Раскладка: installRoot\channels\&lt;channel&gt; и installRoot\versions\&lt;channel&gt;\&lt;version&gt;.
/// </summary>
public sealed class ChannelStore
{
    public string InstallRoot { get; }

    public ChannelStore(string installRoot) => InstallRoot = installRoot;

    public string StagingDir => Path.Combine(InstallRoot, "staging");

    public string ChannelDir(string channel) => Path.Combine(InstallRoot, "channels", channel);

    public string VersionDir(string channel, int version) =>
        Path.Combine(InstallRoot, "versions", channel, version.ToString(CultureInfo.InvariantCulture));

    public int? Current(string channel) => ReadPointer(Path.Combine(ChannelDir(channel), "current.txt"));

    public int? Previous(string channel) => ReadPointer(Path.Combine(ChannelDir(channel), "previous.txt"));

    public string? CurrentVersionDir(string channel)
    {
        var version = Current(channel);
        if (version is null)
            return null;
        var dir = VersionDir(channel, version.Value);
        return Directory.Exists(dir) ? dir : null;
    }

    public void Activate(string channel, int version)
    {
        var dir = ChannelDir(channel);
        Directory.CreateDirectory(dir);
        var current = Current(channel);
        if (current is not null && current.Value != version)
            WriteAtomic(Path.Combine(dir, "previous.txt"), current.Value.ToString(CultureInfo.InvariantCulture));
        WriteAtomic(Path.Combine(dir, "current.txt"), version.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Возврат к предыдущей версии канала; текущая становится предыдущей.</summary>
    public bool Rollback(string channel)
    {
        var previous = Previous(channel);
        if (previous is null)
            return false;
        Activate(channel, previous.Value);
        return true;
    }

    private static int? ReadPointer(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path).Trim();
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }
}
