using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WwfLauncher.Core;

namespace WwfLauncher.Acceptance;

internal static class GitHubTestAcceptance
{
    private const string Repo = "example/wrestling-test";
    private const string SyntheticToken = "fixture-read-token";
    private const string Redirect = "https://release-assets.githubusercontent.com/fixture";

    public static async Task RunAsync()
    {
        var root = Path.Combine(LauncherPaths.LocalRoot, "acceptance-github-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var catalog = new SourceCatalog(Path.Combine(root, "source"));
        var store = new ChannelStore(Path.Combine(root, "games"));
        var first = CreatePackage(root, Channels.Test, 1, "previous Test");
        var stable = CreatePackage(root, Channels.Stable, 1, "Stable");
        var second = CreatePackage(root, Channels.Test, 2, "downloaded Test");
        var installer = new Installer();
        await installer.InstallAsync(first.Manifest, first.Directory, store);
        await installer.InstallAsync(stable.Manifest, stable.Directory, store);
        var stableExe = Path.Combine(store.VersionDir(Channels.Stable, 1), "wwf_game.exe");
        var stableHash = Hashing.Sha256File(stableExe);
        var profile = Profiles.Ensure(Path.Combine(root, "profiles"), Channels.Stable);
        var settings = Path.Combine(profile, "display.txt");
        await File.WriteAllTextAsync(settings, "keep stable settings");

        var archive = Path.Combine(root, GitHubTestPackage.ArchiveName);
        ZipFile.CreateFromDirectory(second.Directory, archive);
        var archiveBytes = await File.ReadAllBytesAsync(archive);
        using var key = RSA.Create(2048);
        var description = new GitHubTestPackage(Repo, 2, second.Manifest.BuildId, archiveBytes.Length,
            Hashing.Sha256File(archive), DateTimeOffset.UtcNow.AddDays(1));
        var handler = new FixtureHandler(description.Sign(key), archiveBytes);
        using var http = new HttpClient(handler);
        var source = new GitHubTestSource(http, Repo, key.ExportSubjectPublicKeyInfoPem(), SyntheticToken);

        var update = await source.FindAsync(1, default);
        Require(update?.Package.Version == 2, "Подписанный test-2 обнаружен.");
        Require(await source.FindAsync(2, default) is null, "Публикация той же версии не предлагается повторно.");

        handler.Corrupt = true;
        await RejectAsync(() => source.ImportAsync(update!, catalog, default));
        Require(!Directory.Exists(catalog.PackageDir(Channels.Test, 2)) && store.Current(Channels.Test) == 1,
            "Изменённый архив не попал в каталог. Test №1 остался активен.");

        handler.Corrupt = false;
        var manifest = await source.ImportAsync(update!, catalog, default);
        await installer.InstallAsync(manifest, catalog.PackageDir(Channels.Test, 2), store);
        Require(store.Current(Channels.Test) == 2 && store.Previous(Channels.Test) == 1,
            "После скачивания штатный установщик включил Test №2 и сохранил №1.");
        Require(store.Current(Channels.Stable) == 1 && Hashing.Sha256File(stableExe) == stableHash
                && await File.ReadAllTextAsync(settings) == "keep stable settings", "Stable и профиль сохранились.");
        Require(handler.RedirectWithoutToken, "На адрес выдачи файла токен не передавался.");

        handler.Jws = (description with { ExpiresUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }).Sign(key);
        await RejectAsync(() => source.FindAsync(1, default));
        handler.Jws = (description with { Repository = "other/repository" }).Sign(key);
        await RejectAsync(() => source.FindAsync(1, default));
        using var wrongKey = RSA.Create(2048);
        handler.Jws = description.Sign(wrongKey);
        await RejectAsync(() => source.FindAsync(1, default));
        Console.WriteLine("[OK] Просроченные метаданные, чужой репозиторий и неверная подпись отклонены.");
    }

    private static (PackageManifest Manifest, string Directory) CreatePackage(string root, string channel, int version, string value)
    {
        var package = Path.Combine(root, $"fixture-{channel}-{version}");
        var payload = Path.Combine(package, "payload");
        Directory.CreateDirectory(Path.Combine(payload, "data", "program"));
        var exe = Path.Combine(payload, "wwf_game.exe");
        var data = Path.Combine(payload, "data", "program", "fixture.txt");
        File.WriteAllText(exe, value);
        File.WriteAllText(data, value + " data");
        var files = new List<PackageFile>
        {
            new() { Path = "wwf_game.exe", Size = new FileInfo(exe).Length, Sha256 = Hashing.Sha256File(exe) },
            new() { Path = "data/program/fixture.txt", Size = new FileInfo(data).Length, Sha256 = Hashing.Sha256File(data) },
        };
        var manifest = new PackageManifest { Channel = channel, Version = version,
            BuildId = $"fixture-{channel}-{version}", Files = files, ContentHash = Hashing.ContentHash(files) };
        File.WriteAllText(Path.Combine(package, Installer.ManifestFileName), manifest.Serialize());
        return (manifest, package);
    }

    private static async Task RejectAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("Повреждённый или неподходящий пакет был принят.");
    }

    private static void Require(bool pass, string message)
    {
        if (!pass)
            throw new InvalidOperationException(message);
        Console.WriteLine("[OK] " + message);
    }

    private sealed class FixtureHandler(string jws, byte[] archive) : HttpMessageHandler
    {
        public string Jws { get; set; } = jws;
        public bool Corrupt { get; set; }
        public bool RedirectWithoutToken { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Нет адреса запроса.");
            if (uri.Host == "api.github.com")
            {
                if (request.Headers.Authorization?.Parameter != SyntheticToken)
                    throw new InvalidOperationException("GitHub API должен получить токен фикстуры.");
                if (uri.AbsolutePath.EndsWith("/releases", StringComparison.Ordinal))
                    return Task.FromResult(Ok(new StringContent(JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            draft = false, tag_name = "test-2",
                            assets = new object[]
                            {
                                new { name = GitHubTestPackage.SignatureName, id = 11L, size = 0L },
                                new { name = GitHubTestPackage.ArchiveName, id = 12L, size = (long)archive.Length },
                            },
                        },
                    }), Encoding.UTF8, "application/json")));
                if (uri.AbsolutePath.EndsWith("/assets/11", StringComparison.Ordinal))
                    return Task.FromResult(Ok(new StringContent(Jws)));
                if (uri.AbsolutePath.EndsWith("/assets/12", StringComparison.Ordinal))
                {
                    var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                    response.Headers.Location = new Uri(Redirect);
                    return Task.FromResult(response);
                }
            }
            if (uri.AbsoluteUri == Redirect)
            {
                RedirectWithoutToken = request.Headers.Authorization is null;
                var bytes = archive.ToArray();
                if (Corrupt)
                    bytes[0] ^= 1;
                return Task.FromResult(Ok(new ByteArrayContent(bytes)));
            }
            throw new InvalidOperationException("Неожиданный HTTP-запрос фикстуры.");
        }

        private static HttpResponseMessage Ok(HttpContent content) => new(HttpStatusCode.OK) { Content = content };
    }
}
