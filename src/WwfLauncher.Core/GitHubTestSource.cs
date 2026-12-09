using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace WwfLauncher.Core;

public sealed record GitHubTestUpdate(GitHubTestPackage Package);

public sealed class GitHubTestSource(HttpClient http, string repository, string publicKey)
{
    private string RepoPath()
    {
        var parts = repository.Split('/');
        if (parts.Length != 2 || parts.Any(part => part.Length == 0 || part is "." or ".."
            || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.')))
            throw new InvalidOperationException("Репозиторий Test должен быть в формате владелец/репозиторий.");
        return $"{parts[0]}/{parts[1]}";
    }

    public async Task<GitHubTestUpdate?> FindAsync(int minimum, CancellationToken ct)
    {
        var releases = $"https://github.com/{RepoPath()}/releases";
        using var request = new HttpRequestMessage(HttpMethod.Get, releases + ".atom");
        SetHeaders(request, "application/atom+xml");
        using var response = EnsureSuccess(await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct));
        var bytes = await ReadLimitedAsync(response.Content, 4 * 1024 * 1024, ct);
        using var input = new MemoryStream(bytes);
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 4 * 1024 * 1024,
        });
        var feed = XDocument.Load(reader);
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var tagPrefix = releases + "/tag/";
        var version = feed.Descendants(atom + "entry").Elements(atom + "link")
            .Select(link => (string?)link.Attribute("href"))
            .Where(href => href is not null && href.StartsWith(tagPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(href => ParseTag(href![tagPrefix.Length..]))
            .DefaultIfEmpty(0)
            .Max();
        if (version <= minimum)
            return null;

        using var signedContent = await DownloadAssetAsync(version, GitHubTestPackage.SignatureName, ct);
        var jws = Encoding.UTF8.GetString(await ReadLimitedAsync(signedContent.Content, 32 * 1024, ct));
        using var key = RSA.Create();
        key.ImportFromPem(publicKey);
        var package = GitHubTestPackage.Verify(jws, key, repository, version);
        return new GitHubTestUpdate(package);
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
            using var response = await DownloadAssetAsync(package.Version, GitHubTestPackage.ArchiveName, ct);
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

    private async Task<HttpResponseMessage> DownloadAssetAsync(int version, string name, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://github.com/{RepoPath()}/releases/download/test-{version}/{name}");
        SetHeaders(request, "application/octet-stream");
        var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.Redirect)
            return EnsureSuccess(response);

        var location = response.Headers.Location;
        response.Dispose();
        if (location is not { IsAbsoluteUri: true, Scheme: "https" } || !location.IsDefaultPort
            || !location.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub вернул неподдерживаемый адрес скачивания.");

        using var redirected = new HttpRequestMessage(HttpMethod.Get, location);
        SetHeaders(redirected, "application/octet-stream");
        try
        {
            return EnsureSuccess(await http.SendAsync(redirected, HttpCompletionOption.ResponseHeadersRead, ct));
        }
        catch (HttpRequestException)
        {
            throw new IOException("Не удалось скачать файл с GitHub.");
        }
    }

    private static HttpResponseMessage EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode)
            return response;
        var status = (int)response.StatusCode;
        response.Dispose();
        throw new IOException(status is 401 or 403 or 404
            ? $"GitHub отклонил запрос ({status}). Проверьте, что Test опубликован в открытом репозитории."
            : $"GitHub вернул HTTP {status}.");
    }

    private static void SetHeaders(HttpRequestMessage request, string accept)
    {
        request.Headers.UserAgent.ParseAdd("WwfLauncher/0.2");
        request.Headers.Accept.ParseAdd(accept);
    }

    private static int ParseTag(string? tag) =>
        tag is not null && tag.StartsWith("test-", StringComparison.Ordinal)
        && int.TryParse(tag.AsSpan(5), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version : 0;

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
