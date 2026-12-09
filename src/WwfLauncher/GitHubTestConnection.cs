using System.IO;
using System.Net.Http;
using System.Windows;
using WwfLauncher.Core;

namespace WwfLauncher;

internal static class GitHubTestConnection
{
    public static GitHubTestSource Open(HttpClient http)
    {
        var uri = new Uri("/WwfLauncher;component/Assets/test-release-public.pem", UriKind.Relative);
        var resource = Application.GetResourceStream(uri)
            ?? throw new InvalidOperationException("В сборку не включён открытый ключ Test.");
        using var reader = new StreamReader(resource.Stream);
        return new GitHubTestSource(http, "ArtyaEXE/wrestling", reader.ReadToEnd());
    }
}
