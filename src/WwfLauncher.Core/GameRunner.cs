using System.Diagnostics;

namespace WwfLauncher.Core;

public sealed record LaunchInfo(int ProcessId, string LogPath, string WorkingDirectory);

/// <summary>
/// Запуск игры без окна консоли: UseShellExecute=false, CreateNoWindow=true, вывод в журнал (§3, «Оконный запуск без консоли»).
/// </summary>
public sealed class GameRunner
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Process> _running = new(StringComparer.OrdinalIgnoreCase);

    public string DiagnosticsRoot { get; }

    public GameRunner(string diagnosticsRoot) => DiagnosticsRoot = diagnosticsRoot;

    /// <summary>Вызывается из потока завершения процесса; второй аргумент — код выхода, если он известен.</summary>
    public event Action<string, int?>? Exited;

    public bool IsRunning(string channel)
    {
        lock (_lock)
            return _running.TryGetValue(channel, out var process) && !process.HasExited;
    }

    /// <summary>Принудительное завершение запущенной игры этого канала (для приёмки и диагностики).</summary>
    public void Stop(string channel)
    {
        Process? process;
        lock (_lock)
            _running.TryGetValue(channel, out process);

        if (process is null || process.HasExited)
            return;

        process.Kill(entireProcessTree: true);
        process.WaitForExit(10_000);
    }

    public LaunchInfo Launch(string channel, string exePath, string workingDirectory, bool safeVideo = false)    {
        if (!File.Exists(exePath))
            throw new FileNotFoundException($"Исполняемый файл игры не найден: {exePath}");

        lock (_lock)
        {
            if (_running.TryGetValue(channel, out var existing) && !existing.HasExited)
                throw new InvalidOperationException($"Игра канала {Channels.Display(channel)} уже запущена.");
        }

        Directory.CreateDirectory(DiagnosticsRoot);
        var logPath = Path.Combine(DiagnosticsRoot,
            $"{channel}-{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log");
        var writer = new StreamWriter(new FileStream(logPath, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true,
        };

        var startInfo = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment.Remove("WWF_GITHUB_TOKEN");
        startInfo.ArgumentList.Add("--main-menu");
        if (safeVideo)
            startInfo.ArgumentList.Add("--safe-video");

        writer.WriteLine($"[{DateTimeOffset.UtcNow:O}] канал: {Channels.Display(channel)}");
        writer.WriteLine($"exe: {exePath}");
        writer.WriteLine($"рабочий каталог: {workingDirectory}");
        writer.WriteLine($"аргументы: {string.Join(' ', startInfo.ArgumentList)}");

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) TryWrite(writer, e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) TryWrite(writer, "stderr: " + e.Data); };
        process.Exited += (_, _) =>
        {
            int? code = null;
            try
            {
                code = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
            }

            TryWrite(writer, $"[{DateTimeOffset.UtcNow:O}] игра завершилась, код: {(code is null ? "неизвестен" : code.ToString())}");
            writer.Dispose();
            lock (_lock)
                _running.Remove(channel);
            Exited?.Invoke(channel, code);
        };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        lock (_lock)
            _running[channel] = process;

        return new LaunchInfo(process.Id, logPath, workingDirectory);
    }

    private static void TryWrite(StreamWriter writer, string line)
    {
        try
        {
            writer.WriteLine(line);
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }
}
