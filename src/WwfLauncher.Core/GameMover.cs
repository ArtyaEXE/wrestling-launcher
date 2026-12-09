namespace WwfLauncher.Core;

public sealed record MoveProgress(string Stage, double Fraction);

/// <summary>
/// Перенос папки установки: сначала копия и полная сверка, только потом переключение пути (§3).
/// Профили и журналы лежат вне папки игры и перенос не затрагивают.
/// </summary>
public static class GameMover
{
    public static int Move(string sourceRoot, string targetRoot, IProgress<MoveProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (!Directory.Exists(sourceRoot))
            throw new DirectoryNotFoundException($"Нет папки установки: {sourceRoot}");
        if (string.Equals(Path.GetFullPath(sourceRoot).TrimEnd('\\'), Path.GetFullPath(targetRoot).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Новая папка совпадает с текущей.");

        if (Directory.Exists(targetRoot) && Directory.EnumerateFileSystemEntries(targetRoot).Any())
            throw new InvalidOperationException($"Новая папка не пуста: {targetRoot}");

        var sourceFull = Path.GetFullPath(sourceRoot).TrimEnd('\\') + '\\';
        var targetFull = Path.GetFullPath(targetRoot).TrimEnd('\\') + '\\';
        if (targetFull.StartsWith(sourceFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Новая папка не должна находиться внутри текущей.");

        var files = Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories).ToList();
        var total = files.Sum(f => new FileInfo(f).Length);
        Directory.CreateDirectory(targetRoot);

        try
        {
            long copied = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(sourceRoot, file);
                var destination = Path.Combine(targetRoot, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
                copied += new FileInfo(file).Length;
                progress?.Report(new MoveProgress("Копирование", total == 0 ? 1 : copied / (double)total));
            }

            progress?.Report(new MoveProgress("Сверка", 0));
            var checkedFiles = 0;
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(sourceRoot, file);
                var destination = Path.Combine(targetRoot, relative);
                if (!File.Exists(destination)
                    || new FileInfo(destination).Length != new FileInfo(file).Length
                    || !string.Equals(Hashing.Sha256File(file), Hashing.Sha256File(destination),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Копия не совпала: {relative}");
                checkedFiles++;
                progress?.Report(new MoveProgress("Сверка", files.Count == 0 ? 1 : checkedFiles / (double)files.Count));
            }

            progress?.Report(new MoveProgress("Готово", 1));
            return checkedFiles;
        }
        catch
        {
            TryDelete(targetRoot);
            throw;
        }
    }

    public static void DeleteOld(string root)
    {
        if (Directory.Exists(root))
            Directory.Delete(root, recursive: true);
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
