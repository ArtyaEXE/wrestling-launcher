using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using WwfLauncher.Core;

namespace WwfLauncher;

internal static class GitHubTestConnection
{
    public const string DefaultRepository = "ArtyaEXE/wrestling";

    private static string TokenPath => Path.Combine(LauncherPaths.SettingsDir, "github-test-token.bin");

    public static string Repository => Environment.GetEnvironmentVariable("WWF_GITHUB_TEST_REPO") ?? DefaultRepository;

    public static bool HasToken =>
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WWF_GITHUB_TOKEN"))
        || (IsDefaultRepository && File.Exists(TokenPath));

    public static GitHubTestSource Open(HttpClient http)
    {
        var keyPath = Environment.GetEnvironmentVariable("WWF_GITHUB_TEST_PUBLIC_KEY");
        var key = !string.IsNullOrWhiteSpace(keyPath) ? File.ReadAllText(keyPath) : ReadBundledKey();
        var token = Environment.GetEnvironmentVariable("WWF_GITHUB_TOKEN");
        if (string.IsNullOrWhiteSpace(token) && IsDefaultRepository && File.Exists(TokenPath))
        {
            var encrypted = File.ReadAllBytes(TokenPath);
            var plaintext = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            try { token = Encoding.UTF8.GetString(plaintext); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        return new GitHubTestSource(http, Repository, key, token);
    }

    public static void StoreToken(string value)
    {
        var token = value.Trim();
        if (token.Length is < 20 or > 512 || token.Any(char.IsWhiteSpace))
            throw new ArgumentException("Введите токен GitHub без пробелов.");
        Directory.CreateDirectory(LauncherPaths.SettingsDir);
        var tokenFile = TokenPath;
        var temporary = tokenFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var plaintext = Encoding.UTF8.GetBytes(token);
        try
        {
            File.WriteAllBytes(temporary, ProtectedData.Protect(plaintext, null, DataProtectionScope.CurrentUser));
            File.Move(temporary, tokenFile, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
            File.Delete(temporary);
        }
    }

    public static void ForgetToken() => File.Delete(TokenPath);

    private static bool IsDefaultRepository =>
        string.Equals(Repository, DefaultRepository, StringComparison.OrdinalIgnoreCase);

    private static string ReadBundledKey()
    {
        if (!IsDefaultRepository)
            throw new InvalidOperationException("Для другого репозитория укажите WWF_GITHUB_TEST_PUBLIC_KEY.");
        var resource = Application.GetResourceStream(new Uri("/WwfLauncher;component/Assets/test-release-public.pem", UriKind.Relative))
            ?? throw new InvalidOperationException("В сборку не включён открытый ключ Test.");
        using var reader = new StreamReader(resource.Stream);
        return reader.ReadToEnd();
    }
}
