using System.Text;

namespace WwfLauncher.Core;

/// <summary>
/// Локальный отчёт для разбора: пути, версии, проверка установленных файлов и хвосты журналов.
/// Секреты и ключи пары в отчёт не попадают.
/// </summary>
public static class DiagnosticsReport
{
    public static string Write(string installRoot, string sourceRoot, string diagnosticsRoot, string outputDir)
    {
        Directory.CreateDirectory(outputDir);
        var path = Path.Combine(outputDir, $"report-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        var text = new StringBuilder();
        text.AppendLine("WWF · отчёт лаунчера");
        text.AppendLine($"время UTC: {DateTimeOffset.UtcNow:O}");
        text.AppendLine($"папка установки: {installRoot}");
        text.AppendLine($"локальный источник: {sourceRoot}");
        text.AppendLine($"профили: {LauncherPaths.ProfilesRoot}");
        text.AppendLine($"журналы: {diagnosticsRoot}");
        text.AppendLine();

        var store = new ChannelStore(installRoot);
        foreach (var channel in new[] { Channels.Stable, Channels.Test })
        {
            var version = store.Current(channel);
            var previous = store.Previous(channel);
            text.AppendLine($"{Channels.Display(channel)}: текущая={version?.ToString() ?? "нет"}, предыдущая={previous?.ToString() ?? "нет"}");
            if (version is null)
                continue;

            try
            {
                var report = VersionVerifier.Verify(store, channel);
                text.AppendLine(report.Ok
                    ? $"  проверка файлов: {report.Checked} файлов, повреждений нет"
                    : $"  проверка файлов: проблем {report.Problems.Count}: {string.Join("; ", report.Problems.Take(5))}");
            }
            catch (Exception ex)
            {
                text.AppendLine("  проверка файлов не выполнена: " + ex.Message);
            }
        }

        text.AppendLine();
        text.AppendLine("последние журналы запусков:");
        if (Directory.Exists(diagnosticsRoot))
        {
            foreach (var log in Directory.EnumerateFiles(diagnosticsRoot, "*.log")
                         .OrderByDescending(File.GetLastWriteTimeUtc).Take(5))
            {
                text.AppendLine($"--- {Path.GetFileName(log)}");
                foreach (var line in Tail(log, 20))
                    text.AppendLine("  " + line);
            }
        }

        var crash = Path.Combine(LauncherPaths.SettingsDir, "crash.log");
        if (File.Exists(crash))
        {
            text.AppendLine();
            text.AppendLine("журнал падений лаунчера:");
            foreach (var line in Tail(crash, 40))
                text.AppendLine("  " + line);
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return path;
    }

    private static IEnumerable<string> Tail(string path, int lines)
    {
        try
        {
            return File.ReadLines(path).TakeLast(lines);
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }
}
