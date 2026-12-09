namespace WwfLauncher.Core;

public sealed record MoveProgress(string Stage, double Fraction);

public sealed record MoveResult(int Files, IReadOnlyList<string> ForeignInSource);

/// <summary>
/// Перенос папки установки. Переносятся только управляемые каталоги (channels, versions):
/// посторонние файлы в старой папке остаются на месте, а посторонние файлы в новой не трогаются.
/// </summary>
public static class GameMover
{
    private static readonly string[] ManagedEntries = { "channels", "versions", "staging" };

    public static MoveResult Move(string sourceRoot, string targetRoot, IProgress<MoveProgress>? progress = null,
        CancellationToken ct = default)
    {
        var source = Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar);
        var target = Path.GetFullPath(targetRoot).TrimEnd(Path.DirectorySeparatorChar);

        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException($"Нет папки установки: {source}");
        if (string.Equals(source, target, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Новая папка совпадает с текущей.");
        if (target.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Новая папка не должна находиться внутри текущей.");

        foreach (var entry in ManagedEntries)
        {
            var destination = Path.Combine(target, entry);
            if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
                throw new InvalidOperationException($"В новой папке уже есть данные установки ({entry}): {target}");
        }

        var files = new List<string>();
        foreach (var entry in ManagedEntries)
        {
            var dir = Path.Combine(source, entry);
            if (Directory.Exists(dir))
                files.AddRange(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories));
        }
        if (files.Count == 0)
            throw new InvalidOperationException("В папке установки нет данных игры для переноса.");

        var foreign = Directory.EnumerateFileSystemEntries(source)
            .Where(path => !ManagedEntries.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .Cast<string>()
            .ToList();

        var total = files.Sum(f => new FileInfo(f).Length);
        Directory.CreateDirectory(target);
        long copied = 0;

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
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
            var relative = Path.GetRelativePath(source, file);
            var destination = Path.Combine(target, relative);
            if (!File.Exists(destination)
                || new FileInfo(destination).Length != new FileInfo(file).Length
                || !string.Equals(Hashing.Sha256File(file), Hashing.Sha256File(destination),
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Копия не совпала: {relative}");
            checkedFiles++;
            progress?.Report(new MoveProgress("Сверка", files.Count == 0 ? 1 : checkedFiles / (double)files.Count));
        }

        progress?.Report(new MoveProgress("Готово", 1));
        return new MoveResult(checkedFiles, foreign);
    }

    /// <summary>Удаляет из старой папки только управляемые каталоги; посторонние файлы остаются.</summary>
    public static void DeleteManaged(string root)
    {
        foreach (var entry in ManagedEntries)
        {
            var dir = Path.Combine(root, entry);
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }
}
