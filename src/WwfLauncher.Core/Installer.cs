namespace WwfLauncher.Core;

public sealed record InstallProgress(string Stage, double Fraction);

/// <summary>
/// Установка опубликованной версии: проверка → копирование → сверка хешей → активация (§4, «Обрыв, повтор и откат»).
/// Повтор после сбоя активации завершает операцию: файлы уже проверены, остаётся переключить указатель.
/// </summary>
public sealed class Installer
{
    public const string CompleteMarker = ".complete";
    public const string ManifestFileName = "manifest.json";

    public async Task<int> InstallAsync(
        PackageManifest manifest,
        string packageDir,
        ChannelStore store,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        ValidateManifest(manifest);

        var payload = Path.Combine(packageDir, "payload");
        if (!Directory.Exists(payload))
            throw new InvalidDataException($"В пакете нет каталога payload: {packageDir}");

        var target = store.VersionDir(manifest.Channel, manifest.Version);

        // Незавершённая прошлая попытка: под проверенным маркером операция уже скопирована,
        // и повтор должен только завершить активацию.
        if (Directory.Exists(target))
        {
            if (File.Exists(Path.Combine(target, CompleteMarker)))
            {
                progress?.Report(new InstallProgress("Активация", 1));
                EnsureManifestCopy(packageDir, target);
                store.Activate(manifest.Channel, manifest.Version);
                return manifest.Version;
            }

            Directory.Delete(target, recursive: true);
        }

        CleanupStaging(store.StagingDir);

        progress?.Report(new InstallProgress("Проверка пакета", 0));

        foreach (var file in manifest.Files)
        {
            var source = Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(source))
                throw new InvalidDataException($"В пакете нет файла: {file.Path}");
            var size = new FileInfo(source).Length;
            if (size != file.Size)
                throw new InvalidDataException($"Размер не совпадает: {file.Path} (пакет {size}, манифест {file.Size})");
        }

        Directory.CreateDirectory(store.StagingDir);
        var staging = Path.Combine(store.StagingDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            var total = manifest.TotalBytes;
            long copied = 0;
            foreach (var file in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var source = Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar));
                var destination = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                EnsureUnder(staging, destination);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await CopyFileAsync(source, destination, ct);
                copied += file.Size;
                progress?.Report(new InstallProgress("Копирование", total == 0 ? 1 : copied / (double)total));
            }

            progress?.Report(new InstallProgress("Сверка хешей", 0));
            long verified = 0;
            foreach (var file in manifest.Files)
            {
                ct.ThrowIfCancellationRequested();
                var destination = Path.Combine(staging, file.Path.Replace('/', Path.DirectorySeparatorChar));
                var hash = await Hashing.Sha256FileAsync(destination, ct);
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Хеш не совпадает: {file.Path}");
                verified += file.Size;
                progress?.Report(new InstallProgress("Сверка хешей", total == 0 ? 1 : verified / (double)total));
            }

            progress?.Report(new InstallProgress("Активация", 0.95));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(staging, target);
            File.WriteAllText(Path.Combine(target, CompleteMarker), manifest.ContentHash);
            EnsureManifestCopy(packageDir, target);
            store.Activate(manifest.Channel, manifest.Version);
            progress?.Report(new InstallProgress("Готово", 1));
            return manifest.Version;
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    /// <summary>Проверка путей манифеста до любых операций записи: относительные, без выхода за корень.</summary>
    public static void ValidateManifest(PackageManifest manifest)
    {
        if (manifest.Files.Count == 0)
            throw new InvalidDataException("Манифест не содержит файлов.");

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            var normalized = NormalizeRelativePath(file.Path);
            if (!seen.Add(normalized))
                throw new InvalidDataException($"Путь повторяется в манифесте: {file.Path}");
            if (file.Size < 0)
                throw new InvalidDataException($"Отрицательный размер: {file.Path}");
            if (string.IsNullOrWhiteSpace(file.Sha256) || file.Sha256.Length != 64)
                throw new InvalidDataException($"Некорректный SHA-256: {file.Path}");
        }

        var exe = NormalizeRelativePath(manifest.Exe);
        if (!seen.Contains(exe))
            throw new InvalidDataException($"EXE канала отсутствует в списке файлов: {manifest.Exe}");
    }

    internal static string NormalizeRelativePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidDataException("Пустой путь в манифесте.");
        if (path.Contains('\0') || path.Contains(':'))
            throw new InvalidDataException($"Недопустимый путь в манифесте: {path}");
        if (Path.IsPathRooted(path))
            throw new InvalidDataException($"Абсолютный путь в манифесте: {path}");

        var parts = path.Replace('\\', '/').Split('/');
        var result = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Length == 0 || part == "." || part == "..")
                throw new InvalidDataException($"Выход за корень в манифесте: {path}");
            if (part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException($"Недопустимые символы в пути: {path}");
            if (part.EndsWith(' ') || part.EndsWith('.'))
                throw new InvalidDataException($"Имя заканчивается пробелом или точкой: {path}");
            if (IsReservedDeviceName(part))
                throw new InvalidDataException($"Зарезервированное имя в манифесте: {path}");
            result.Add(part);
        }

        return string.Join(Path.DirectorySeparatorChar, result);
    }

    internal static void EnsureUnder(string root, string path)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)
                       + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Путь выходит за каталог установки: {path}");
    }

    private static bool IsReservedDeviceName(string part)
    {
        var name = part.Split('.')[0].TrimEnd();
        if (name.Equals("CON", StringComparison.OrdinalIgnoreCase)
            || name.Equals("PRN", StringComparison.OrdinalIgnoreCase)
            || name.Equals("AUX", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NUL", StringComparison.OrdinalIgnoreCase))
            return true;

        if (name.Length == 4
            && (name.StartsWith("COM", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))
            && name[3] is >= '0' and <= '9')
            return true;

        return false;
    }

    private static void EnsureManifestCopy(string packageDir, string target)
    {
        var destination = Path.Combine(target, ManifestFileName);
        if (File.Exists(destination))
            return;
        var source = Path.Combine(packageDir, ManifestFileName);
        if (File.Exists(source))
            File.Copy(source, destination);
    }

    private static void CleanupStaging(string stagingRoot)
    {
        if (!Directory.Exists(stagingRoot))
            return;
        foreach (var dir in Directory.EnumerateDirectories(stagingRoot))
        {
            try
            {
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

    private static async Task CopyFileAsync(string source, string destination, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            1 << 20, FileOptions.Asynchronous);
        await input.CopyToAsync(output, 1 << 20, ct);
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
