namespace WwfLauncher.Core;

/// <summary>Локальный источник опубликованных версий: &lt;root&gt;\&lt;channel&gt;\&lt;version&gt;\manifest.json.</summary>
public sealed class SourceCatalog
{
    public string SourceRoot { get; }

    public SourceCatalog(string sourceRoot) => SourceRoot = sourceRoot;

    public string ChannelDir(string channel) => Path.Combine(SourceRoot, channel);

    public string PackageDir(string channel, int version) =>
        Path.Combine(ChannelDir(channel), version.ToString());

    public IReadOnlyList<PackageManifest> List(string channel)
    {
        var dir = ChannelDir(channel);
        if (!Directory.Exists(dir))
            return Array.Empty<PackageManifest>();

        var result = new List<PackageManifest>();
        foreach (var versionDir in Directory.EnumerateDirectories(dir))
        {
            var manifestPath = Path.Combine(versionDir, "manifest.json");
            if (!File.Exists(manifestPath))
                continue;
            try
            {
                var manifest = PackageManifest.Deserialize(File.ReadAllText(manifestPath));
                if (manifest.Channel != channel)
                    continue;
                result.Add(manifest);
            }
            catch (Exception)
            {
                // Битый каталог не должен скрывать остальные версии.
            }
        }
        return result.OrderBy(m => m.Version).ToList();
    }

    public PackageManifest? Latest(string channel)
    {
        var all = List(channel);
        return all.Count == 0 ? null : all[^1];
    }

    public PackageManifest? Get(string channel, int version) =>
        List(channel).FirstOrDefault(m => m.Version == version);
}
