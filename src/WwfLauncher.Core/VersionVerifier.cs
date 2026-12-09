namespace WwfLauncher.Core;

public sealed record VerifyReport(int Version, int Checked, IReadOnlyList<string> Problems, bool MissingFiles = false)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>Проверка и восстановление установленной версии по сохранённому рядом с файлами манифесту.</summary>
public static class VersionVerifier
{
    public static VerifyReport Verify(ChannelStore store, string channel)
    {
        var version = store.Current(channel);
        if (version is null)
            throw new InvalidOperationException($"Канал {Channels.Display(channel)} не установлен.");

        var dir = store.VersionDir(channel, version.Value);
        if (!Directory.Exists(dir))
            return new VerifyReport(version.Value, 0, new[] { "нет файлов установленной версии" }, MissingFiles: true);

        var manifestPath = Path.Combine(dir, Installer.ManifestFileName);
        if (!File.Exists(manifestPath))
            return new VerifyReport(version.Value, 0, new[] { "нет manifest.json установленной версии" },
                MissingFiles: true);

        var manifest = PackageManifest.Deserialize(File.ReadAllText(manifestPath));
        var problems = new List<string>();
        foreach (var file in manifest.Files)
        {
            var path = Path.Combine(dir, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
            {
                problems.Add("нет файла: " + file.Path);
                continue;
            }
            if (new FileInfo(path).Length != file.Size)
            {
                problems.Add("размер: " + file.Path);
                continue;
            }
            if (!string.Equals(Hashing.Sha256File(path), file.Sha256, StringComparison.OrdinalIgnoreCase))
                problems.Add("хеш: " + file.Path);
        }

        return new VerifyReport(version.Value, manifest.Files.Count, problems);
    }

    /// <summary>
    /// Восстанавливает недостающие и повреждённые файлы из пакета и заново проверяет весь комплект.
    /// Возвращает число восстановленных файлов; если после копирования проверка не проходит — исключение.
    /// </summary>
    public static int Repair(PackageManifest manifest, string packageDir, ChannelStore store)
    {
        var dir = store.VersionDir(manifest.Channel, manifest.Version);
        if (!Directory.Exists(dir))
            throw new InvalidOperationException("Каталог версии отсутствует — нужна полная установка из источника.");

        // Сначала сверяем, что источник — та же сборка, что установлена. Иначе восстановление
        // заменило бы исправные файлы чужими до того, как финальная проверка заметит разницу.
        var installedManifestPath = Path.Combine(dir, Installer.ManifestFileName);
        if (!File.Exists(installedManifestPath))
            throw new InvalidOperationException(
                "Нет манифеста установленной версии: проверка невозможна, установите версию заново.");

        var installed = PackageManifest.Deserialize(File.ReadAllText(installedManifestPath));
        if (!string.Equals(installed.BuildId, manifest.BuildId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(installed.ContentHash, manifest.ContentHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Источник содержит другую сборку версии {manifest.Version} (build ID {manifest.BuildId}, установлена {installed.BuildId}). " +
                "Восстановление отменено, файлы не изменены.");

        var payload = Path.Combine(packageDir, "payload");
        if (!Directory.Exists(payload))
            throw new DirectoryNotFoundException($"Нет пакета источника: {packageDir}");

        if (!File.Exists(Path.Combine(dir, Installer.ManifestFileName)))
            File.Copy(Path.Combine(packageDir, Installer.ManifestFileName),
                Path.Combine(dir, Installer.ManifestFileName), overwrite: true);

        var repaired = 0;
        foreach (var file in manifest.Files)
        {
            var destination = Path.Combine(dir, file.Path.Replace('/', Path.DirectorySeparatorChar));
            var source = Path.Combine(payload, file.Path.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(destination)
                && new FileInfo(destination).Length == file.Size
                && string.Equals(Hashing.Sha256File(destination), file.Sha256, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!File.Exists(source))
                throw new InvalidDataException($"В источнике нет файла для восстановления: {file.Path}");

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination, overwrite: true);
            if (!string.Equals(Hashing.Sha256File(destination), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"После восстановления хеш не совпал: {file.Path}");
            repaired++;
        }

        var report = Verify(store, manifest.Channel);
        if (!report.Ok)
            throw new InvalidDataException(
                "После восстановления проверка не прошла: " + string.Join("; ", report.Problems.Take(5)));

        return repaired;
    }
}
