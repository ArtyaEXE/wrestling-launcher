using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WwfLauncher.Core;

public sealed record GitHubTestPackage(
    string Repository, int Version, string BuildId, long ArchiveBytes, string ArchiveSha256,
    DateTimeOffset ExpiresUtc)
{
    public const string SignatureName = "wwf-test-release.jws";
    public const string ArchiveName = "wwf-test-win-x64.zip";
    private const string Header = "eyJhbGciOiJSUzI1NiJ9"; // {"alg":"RS256"}
    private const long MaxArchiveBytes = 2L * 1024 * 1024 * 1024 - 1;
    private const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;
    private const int MaxManifestBytes = 2 * 1024 * 1024;

    public string Sign(RSA key)
    {
        var package = Encode(JsonSerializer.SerializeToUtf8Bytes(this, PackageManifest.JsonOptions));
        var input = $"{Header}.{package}";
        return input + "." + Encode(key.SignData(
            Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
    }

    public static GitHubTestPackage Verify(string jws, RSA key, string repository, int version)
    {
        var parts = jws.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != Header || key.KeySize < 2048)
            throw new InvalidDataException("Некорректный формат подписи Test.");

        var input = Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}");
        if (!key.VerifyData(input, Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new InvalidDataException("Подпись релиза Test не прошла проверку.");

        var package = JsonSerializer.Deserialize<GitHubTestPackage>(Decode(parts[1]), PackageManifest.JsonOptions)
                      ?? throw new InvalidDataException("В подписанном описании нет пакета Test.");
        if (!string.Equals(package.Repository, repository, StringComparison.OrdinalIgnoreCase)
            || package.Version != version || version <= 0 || string.IsNullOrWhiteSpace(package.BuildId)
            || package.ArchiveBytes <= 0 || package.ArchiveBytes > MaxArchiveBytes
            || package.ArchiveSha256 is not { Length: 64 } || !package.ArchiveSha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("Подписанное описание не совпадает с релизом Test.");
        if (package.ExpiresUtc <= DateTimeOffset.UtcNow)
            throw new InvalidDataException("Срок действия описания релиза Test истёк.");

        return package;
    }

    public async Task<PackageManifest> ExtractAsync(string archivePath, string destination, CancellationToken ct)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var path = Installer.NormalizeRelativePath(entry.FullName).Replace('\\','/');
            if (!entries.TryAdd(path, entry))
                throw new InvalidDataException("Путь в архиве Test повторяется.");
        }

        if (!entries.Remove(Installer.ManifestFileName, out var manifestEntry) || manifestEntry.Length > MaxManifestBytes)
            throw new InvalidDataException("Манифест архива Test отсутствует или слишком велик.");
        using var reader = new StreamReader(manifestEntry.Open());
        var manifest = PackageManifest.Deserialize(await reader.ReadToEndAsync(ct));
        Installer.ValidateManifest(manifest);
        if (manifest.Channel != Channels.Test || manifest.Version != Version || manifest.BuildId != BuildId
            || manifest.Seed.Count != 0 || manifest.Exe != "wwf_game.exe" || manifest.TotalBytes > MaxExpandedBytes
            || !string.Equals(manifest.ContentHash, Hashing.ContentHash(manifest.Files), StringComparison.OrdinalIgnoreCase)
            || entries.Count != manifest.Files.Count)
            throw new InvalidDataException("Архив не соответствует подписанному релизу Test.");

        foreach (var file in manifest.Files)
        {
            ct.ThrowIfCancellationRequested();
            var relative = Installer.NormalizeRelativePath(file.Path).Replace('\\','/');
            if (!entries.TryGetValue("payload/" + relative, out var entry) || entry.Length != file.Size)
                throw new InvalidDataException($"Состав архива Test не совпадает: {relative}.");
            var path = Path.Combine(destination, "payload", relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            await using var output = File.Create(path);
            await CopyBoundedAsync(input, output, file.Size, ct);
        }
        await File.WriteAllTextAsync(Path.Combine(destination, Installer.ManifestFileName), manifest.Serialize(), ct);
        return manifest;
    }

    internal static async Task CopyBoundedAsync(Stream input, Stream output, long length, CancellationToken ct)
    {
        var buffer = new byte[128 * 1024];
        long copied = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            copied += read;
            if (copied > length)
                throw new InvalidDataException("Файл больше заявленного размера.");
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        if (copied != length)
            throw new InvalidDataException("Размер полученного файла не совпадает с заявленным.");
    }

    private static string Encode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Decode(string field)
    {
        if (field.Length == 0 || field.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_'))
            throw new InvalidDataException("Некорректное поле подписи Test.");
        var base64 = field.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='));
    }
}
