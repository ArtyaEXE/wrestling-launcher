using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WwfLauncher.Core;

public sealed record GitHubTestUpdate(GitHubTestPackage Package, long ArchiveId);

public sealed class GitHubTestSource(HttpClient http, string repository, string publicKey, string? token)
{
    public static string? ConfiguredRepository => Environment.GetEnvironmentVariable("WWF_GITHUB_TEST_REPO");

    public static GitHubTestSource FromEnvironment(HttpClient http)
    {
        var repo = ConfiguredRepository ?? throw new InvalidOperationException("Укажите WWF_GITHUB_TEST_REPO.");
        var keyPath = Environment.GetEnvironmentVariable("WWF_GITHUB_TEST_PUBLIC_KEY")
                      ?? throw new InvalidOperationException("Укажите путь WWF_GITHUB_TEST_PUBLIC_KEY.");
        return new GitHubTestSource(http, repo, File.ReadAllText(keyPath),
            Environment.GetEnvironmentVariable("WWF_GITHUB_TOKEN"));
    }

    private string RepoPath()
    {
        var parts = repository.Split('/');
        if (parts.Length != 2 || parts.Any(part => part.Length == 0 || part is "." or ".."
            || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.')))
            throw new InvalidOperationException("Репозиторий Test должен быть в формате владелец/репозиторий.");
        return $"repos/{parts[0]}/{parts[1]}";
    }

    public async Task<GitHubTestUpdate?> FindAsync(int minimum, CancellationToken ct)
    {
        var api = RepoPath();
        using var response = await SendAsync($"{api}/releases?per_page=50", "application/vnd.github+json", ct);
        using var document = JsonDocument.Parse(await ReadLimitedAsync(response.Content, 4 * 1024 * 1024, ct));
        var candidates = document.RootElement.EnumerateArray()
            .Where(release => !release.GetProperty("draft").GetBoolean())
            .Select(release => (Release: release, Version: ParseTag(release.GetProperty("tag_name").GetString())))
            .Where(release => release.Version > minimum)
            .OrderByDescending(release => release.Version);

        foreach (var (release, version) in candidates)
        {
            var assets = release.GetProperty("assets").EnumerateArray().ToList();
            var signature = FindAsset(assets, GitHubTestPackage.SignatureName);
            var archive = FindAsset(assets, GitHubTestPackage.ArchiveName);
            if (signature is null || archive is null)
                continue;

            using var signedContent = await DownloadAssetAsync(signature.Value.GetProperty("id").GetInt64(), ct);
            var jws = Encoding.UTF8.GetString(await ReadLimitedAsync(signedContent.Content, 32 * 1024, ct));
            using var key = RSA.Create();
            key.ImportFromPem(publicKey);
            var package = GitHubTestPackage.Verify(jws, key, repository, version);
            if (archive.Value.GetProperty("size").GetInt64() != package.ArchiveBytes)
                throw new InvalidDataException("Размер архива GitHub отличается от подписанного размера.");
            return new GitHubTestUpdate(package, archive.Value.GetProperty("id").GetInt64());
        }
        return null;
    }

    public async Task<PackageManifest> ImportAsync(GitHubTestUpdate update, SourceCatalog catalog, CancellationToken ct)
    {
        var package = update.Package;
        if (package.ExpiresUtc <= DateTimeOffset.UtcNow)
            throw new InvalidDataException("Сведения о релизе Test устарели. Проверьте версии ещё раз.");
        var target = catalog.PackageDir(Channels.Test, package.Version);
        if (Directory.Exists(target))
            throw new InvalidOperationException("Такая версия Test уже есть в локальном источнике.");

        var scratch = Path.Combine(catalog.ChannelDir(Channels.Test), ".github-" + Guid.NewGuid().ToString("N"));
        var archivePath = Path.Combine(scratch, GitHubTestPackage.ArchiveName);
        Directory.CreateDirectory(scratch);
        try
        {
            using var response = await DownloadAssetAsync(update.ArchiveId, ct);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = File.Create(archivePath))
                await GitHubTestPackage.CopyBoundedAsync(input, output, package.ArchiveBytes, ct);

            var hash = await Hashing.Sha256FileAsync(archivePath, ct);
            if (!string.Equals(hash, package.ArchiveSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Хеш скачанного Test не совпал с подписанным.");

            var extracted = Path.Combine(scratch, "unpacked");
            var manifest = await package.ExtractAsync(archivePath, extracted, ct);
            Directory.Move(extracted, target);
            return manifest;
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<HttpResponseMessage> DownloadAssetAsync(long id, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUri($"{RepoPath()}/releases/assets/{id}"));
        SetHeaders(request, "application/octet-stream", authorize: true);
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.Redirect)
            return EnsureSuccess(response);

        var location = response.Headers.Location;
        response.Dispose();
        if (location is not { IsAbsoluteUri: true, Scheme: "https" } || !location.IsDefaultPort
            || !location.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub вернул неподдерживаемый адрес скачивания.");

        using var redirected = new HttpRequestMessage(HttpMethod.Get, location);
        SetHeaders(redirected, "application/octet-stream", authorize: false);
        try
        {
            return EnsureSuccess(await http.SendAsync(redirected, HttpCompletionOption.ResponseHeadersRead, ct));
        }
        catch (HttpRequestException)
        {
            throw new IOException("Не удалось скачать файл с GitHub.");
        }
    }

    private async Task<HttpResponseMessage> SendAsync(string path, string accept, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ApiUri(path));
        SetHeaders(request, accept, authorize: true);
        return EnsureSuccess(await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct));
    }

    private static HttpResponseMessage EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return response;
        var status = (int)response.StatusCode;
        response.Dispose();
        throw new IOException(status is 401 or 403 or 404
            ? $"GitHub отклонил запрос ({status}). Проверьте доступ к репозиторию Test."
            : $"GitHub вернул HTTP {status}.");
    }

    private void SetHeaders(HttpRequestMessage request, string accept, bool authorize)
    {
        request.Headers.UserAgent.ParseAdd("WwfLauncher/0.2");
        request.Headers.Accept.ParseAdd(accept);
        if (authorize && !string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
    }

    private static Uri ApiUri(string path) => new($"https://api.github.com/{path}");

    private static int ParseTag(string? tag) =>
        tag is not null && tag.StartsWith("test-", StringComparison.Ordinal)
        && int.TryParse(tag.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version : 0;

    private static JsonElement? FindAsset(IEnumerable<JsonElement> assets, string name)
    {
        foreach (var asset in assets)
            if (string.Equals(asset.GetProperty("name").GetString(), name, StringComparison.Ordinal))
                return asset;
        return null;
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpContent content, int limit, CancellationToken ct)
    {
        using var output = new MemoryStream();
        await using var input = await content.ReadAsStreamAsync(ct);
        var buffer = new byte[8192];
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) != 0)
        {
            if (output.Length + read > limit)
                throw new InvalidDataException("Ответ GitHub больше допустимого размера.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
