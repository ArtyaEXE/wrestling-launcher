using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using WwfLauncher.Core;

namespace WwfLauncher.Publish;

internal static class GitHubTestPublish
{
    public static int Prepare(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version <= 0)
            throw new ArgumentException("--github-test <репозиторий> <версия> <локальный каталог версии> <выходной каталог>");

        var packageDir = Path.GetFullPath(args[3]);
        var destination = Path.GetFullPath(args[4]);
        var keyPath = Environment.GetEnvironmentVariable("WWF_GITHUB_TEST_PRIVATE_KEY")
                      ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                          "WWFReleaseSigning", "test-private.pem");
        if (!File.Exists(keyPath))
            throw new InvalidOperationException("Закрытый ключ издателя не найден.");
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(keyPath));
        if (rsa.KeySize < 2048)
            throw new InvalidOperationException("Для подписи нужен RSA-ключ не менее 2048 бит.");

        var manifestPath = Path.Combine(packageDir, Installer.ManifestFileName);
        var manifest = PackageManifest.Deserialize(File.ReadAllText(manifestPath));
        Installer.ValidateManifest(manifest);
        if (manifest.Channel != Channels.Test || manifest.Version != version || manifest.Seed.Count != 0
            || manifest.Exe != "wwf_game.exe"
            || !string.Equals(manifest.ContentHash, Hashing.ContentHash(manifest.Files), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Нужен пакет Test указанной версии без файлов профиля.");
        if (manifest.Files.Any(file => string.Equals(Path.GetFileName(file.Path), "coop-partner.txt", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("В публичный релиз нельзя включать личный код пары.");
        if (!manifest.Files.Any(file => file.Path == "coop-relay.txt") ||
            !Uri.TryCreate(File.ReadAllText(Path.Combine(packageDir, "payload", "coop-relay.txt")).Trim(), UriKind.Absolute, out var relay) ||
            relay.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(relay.Host))
            throw new InvalidDataException("В пакете нужен coop-relay.txt с HTTPS-адресом релея.");

        Directory.CreateDirectory(destination);
        var archivePath = Path.Combine(destination, GitHubTestPackage.ArchiveName);
        var signaturePath = Path.Combine(destination, GitHubTestPackage.SignatureName);
        if (File.Exists(archivePath) || File.Exists(signaturePath))
            throw new IOException("В выходной папке уже есть файлы релиза. Укажите пустую папку.");

        var temporary = archivePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                archive.CreateEntryFromFile(manifestPath, Installer.ManifestFileName);
                foreach (var file in manifest.Files)
                {
                    var relative = file.Path.Replace('\\', '/');
                    var payload = Path.Combine(packageDir, "payload", relative);
                    if (new FileInfo(payload).Length != file.Size
                        || !string.Equals(Hashing.Sha256File(payload), file.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"Содержимое готового пакета изменилось: {relative}.");
                    archive.CreateEntryFromFile(payload, "payload/" + relative);
                }
            }

            var description = new GitHubTestPackage(args[1], version, manifest.BuildId,
                new FileInfo(temporary).Length, Hashing.Sha256File(temporary), DateTimeOffset.UtcNow.AddDays(30));
            var jws = description.Sign(rsa);
            GitHubTestPackage.Verify(jws, rsa, args[1], version);
            File.Move(temporary, archivePath);
            File.WriteAllText(signaturePath, jws);
            Console.WriteLine($"test-{version}: {manifest.BuildId}");
            Console.WriteLine($"SHA-256: {description.ArchiveSha256}");
            Console.WriteLine($"Файлы релиза: {destination}");
            return 0;
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static int GenerateKey(string[] args)
    {
        if (args.Length != 3)
            throw new ArgumentException("--new-signing-key <приватный PEM> <публичный PEM>");
        if (File.Exists(args[1]) || File.Exists(args[2]))
            throw new IOException("Указанный файл ключа уже существует.");
        using var key = RSA.Create(3072);
        File.WriteAllText(args[1], key.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(args[2], key.ExportSubjectPublicKeyInfoPem());
        Console.WriteLine("Созданы ключ подписи и открытый ключ проверки.");
        return 0;
    }
}
