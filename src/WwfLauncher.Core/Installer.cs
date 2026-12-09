namespace WwfLauncher.Core;

public sealed record InstallProgress(string Stage, double Fraction);

/// <summary>
/// Установка опубликованной версии: проверка → копирование → сверка хешей → активация (§4, «Обрыв, повтор и откат»).
/// </summary>
public sealed class Installer
{
    public async Task<int> InstallAsync(
        PackageManifest manifest,
        string packageDir,
        ChannelStore store,
        IProgress<InstallProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (manifest.Files.Count == 0)
            throw new InvalidDataException("Манифест не содержит файлов.");

        var payload = Path.Combine(packageDir, "payload");
        if (!Directory.Exists(payload))
            throw new InvalidDataException($"В пакете нет каталога payload: {packageDir}");

        var target = store.VersionDir(manifest.Channel, manifest.Version);
        if (Directory.Exists(target))
            throw new InvalidOperationException($"Версия {manifest.Version} уже установлена: {target}");

        progress?.Report(new InstallProgress("Проверка пакета", 0));

        foreach (var file in manifest.Files)
        {
            var source = Path.Combine(payload, file.Path);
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
                var source = Path.Combine(payload, file.Path);
                var destination = Path.Combine(staging, file.Path);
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
                var destination = Path.Combine(staging, file.Path);
                var hash = await Hashing.Sha256FileAsync(destination, ct);
                if (!string.Equals(hash, file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Хеш не совпадает: {file.Path}");
                verified += file.Size;
                progress?.Report(new InstallProgress("Сверка хешей", total == 0 ? 1 : verified / (double)total));
            }

            progress?.Report(new InstallProgress("Активация", 0.95));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(staging, target);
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
