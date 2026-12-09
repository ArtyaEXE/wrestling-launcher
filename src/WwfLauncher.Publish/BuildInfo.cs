namespace WwfLauncher.Publish;

/// <summary>
/// Сведения о сборке, записанные tools\build-test.cmd рядом с готовым EXE.
/// Формат — строки key=value; неизвестные ключи игнорируются.
/// </summary>
internal sealed record BuildInfo(string Commit, string BuiltUtc, bool Dirty)
{
    public static BuildInfo? Read(string path)
    {
        if (!File.Exists(path))
            return null;

        string? commit = null;
        var builtUtc = string.Empty;
        var dirty = false;
        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;
            var key = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            switch (key.ToLowerInvariant())
            {
                case "commit":
                    commit = value;
                    break;
                case "builtutc":
                case "built":
                    builtUtc = value;
                    break;
                case "dirty":
                    dirty = value is "1" or "true" or "yes";
                    break;
            }
        }

        if (string.IsNullOrWhiteSpace(commit))
            return null;
        return new BuildInfo(dirty ? commit + "-dirty" : commit, builtUtc, dirty);
    }
}
