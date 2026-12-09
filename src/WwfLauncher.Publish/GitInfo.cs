namespace WwfLauncher.Publish;

/// <summary>Коммит дерева сборки читается прямо из .git, без запуска git.exe.</summary>
internal static class GitInfo
{
    public static string? ResolveCommit(string repoRoot)
    {
        try
        {
            var dotGit = Path.Combine(repoRoot, ".git");
            string gitDir;
            if (Directory.Exists(dotGit))
            {
                gitDir = dotGit;
            }
            else if (File.Exists(dotGit))
            {
                var text = File.ReadAllText(dotGit).Trim();
                if (!text.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    return null;
                var path = text["gitdir:".Length..].Trim();
                gitDir = Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(repoRoot, path));
            }
            else
            {
                return null;
            }

            var head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
            if (!head.StartsWith("ref: ", StringComparison.Ordinal))
                return head.Length >= 7 ? head[..7] : null;

            var reference = head[4..].Trim();
            var refFile = Path.Combine(gitDir, reference.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(refFile))
            {
                var sha = File.ReadAllText(refFile).Trim();
                return sha.Length >= 7 ? sha[..7] : sha;
            }

            var packed = Path.Combine(gitDir, "packed-refs");
            if (File.Exists(packed))
            {
                foreach (var line in File.ReadLines(packed))
                {
                    if (line.StartsWith('#'))
                        continue;
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && parts[1] == reference)
                        return parts[0].Length >= 7 ? parts[0][..7] : parts[0];
                }
            }
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
