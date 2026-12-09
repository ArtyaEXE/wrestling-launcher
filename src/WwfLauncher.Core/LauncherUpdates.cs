using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace WwfLauncher.Core;

public sealed record LauncherUpdateInfo(Version Version, string Directory);

/// <summary>
/// Самообновление оболочки из локального канала: копия новой версии проверяется и ставится
/// маленьким скриптом после выхода лаунчера (заменить работающий EXE нельзя).
/// </summary>
public static class LauncherUpdates
{
    private static readonly string[] RequiredFiles =
    {
        "WwfLauncher.exe",
        "WwfLauncher.dll",
        "WwfLauncher.runtimeconfig.json",
    };
    public static string SourceRoot
    {
        get
        {
            var custom = Environment.GetEnvironmentVariable("WWF_LAUNCHER_UPDATE_SOURCE");
            return string.IsNullOrWhiteSpace(custom)
                ? Path.Combine(LauncherPaths.LocalRoot, "launcher-updates")
                : Path.GetFullPath(custom);
        }
    }

    public static Version CurrentVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version ?? new Version(0, 0, 0, 0);

    public static LauncherUpdateInfo? FindNewer(string sourceRoot)
    {
        if (!Directory.Exists(sourceRoot))
            return null;

        LauncherUpdateInfo? best = null;
        foreach (var dir in Directory.EnumerateDirectories(sourceRoot))
        {
            var manifestPath = Path.Combine(dir, "launcher-update.json");
            if (!File.Exists(manifestPath))
                continue;
            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
                var versionText = document.RootElement.GetProperty("version").GetString();
                if (!Version.TryParse(versionText, out var version))
                    continue;
                if (version <= CurrentVersion)
                    continue;
                if (best is null || version > best.Version)
                    best = new LauncherUpdateInfo(version, dir);
            }
            catch (Exception)
            {
                // Битый каталог обновления не должен мешать остальным.
            }
        }
        return best;
    }

    /// <summary>Копирует обновление в отдельный каталог и сверяет каждый файл по SHA-256.</summary>
    public static string Stage(LauncherUpdateInfo update, string stagingRoot)
    {
        var manifestPath = Path.Combine(update.Directory, "launcher-update.json");
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var files = document.RootElement.GetProperty("files").EnumerateArray().ToList();
        if (files.Count == 0)
            throw new InvalidDataException("Пустое обновление лаунчера.");

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var path = file.GetProperty("path").GetString() ?? "";
            if (!paths.Add(path))
                throw new InvalidDataException("Путь повторяется в обновлении: " + path);
        }

        // Неполный комплект не должен доходить до замены каталога: без этих файлов лаунчер не стартует.
        foreach (var required in RequiredFiles)
        {
            if (!paths.Contains(required))
                throw new InvalidDataException($"В обновлении нет обязательного файла: {required}");
        }

        if (Directory.Exists(stagingRoot))
            Directory.Delete(stagingRoot, recursive: true);
        Directory.CreateDirectory(stagingRoot);

        foreach (var file in files)
        {
            var relative = file.GetProperty("path").GetString() ?? "";
            var size = file.GetProperty("size").GetInt64();
            var hash = (file.GetProperty("sha256").GetString() ?? "").ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(relative) || relative.Contains("..") || Path.IsPathRooted(relative)
                || relative.Contains(':'))
                throw new InvalidDataException("Недопустимый путь в обновлении: " + relative);

            var source = Path.Combine(update.Directory, relative.Replace('/', Path.DirectorySeparatorChar));
            var destination = Path.Combine(stagingRoot, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(source, destination);
            var info = new FileInfo(destination);
            if (info.Length != size)
                throw new InvalidDataException("Размер не совпал: " + relative);
            if (!string.Equals(Hashing.Sha256File(destination), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Хеш не совпал: " + relative);
        }

        return stagingRoot;
    }

    /// <summary>
    /// Запускает скрипт, который дождётся выхода лаунчера, заменит каталог приложения и запустит новую версию.
    /// Переименование повторяется: после закрытия окна файлы могут быть заняты ещё несколько мгновений.
    /// </summary>
    public static void LaunchUpdater(string appDirectory, string stagedDirectory, int waitPid)
    {
        var workDir = Path.Combine(LauncherPaths.LocalRoot, "launcher-update");
        Directory.CreateDirectory(workDir);
        var scriptPath = Path.Combine(workDir, "apply-update.ps1");
        var logPath = Path.Combine(workDir, "apply.log");
        File.WriteAllText(scriptPath, Script, new UTF8Encoding(true));

        var startInfo = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            // Рабочий каталог не должен лежать внутри заменяемой папки: иначе её нельзя переименовать.
            WorkingDirectory = workDir,
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-WindowStyle");
        startInfo.ArgumentList.Add("Hidden");
        startInfo.ArgumentList.Add("-File");
        startInfo.ArgumentList.Add(scriptPath);
        startInfo.ArgumentList.Add("-WaitPid");
        startInfo.ArgumentList.Add(waitPid.ToString());
        startInfo.ArgumentList.Add("-Target");
        startInfo.ArgumentList.Add(appDirectory);
        startInfo.ArgumentList.Add("-Staging");
        startInfo.ArgumentList.Add(stagedDirectory);
        startInfo.ArgumentList.Add("-Log");
        startInfo.ArgumentList.Add(logPath);
        Process.Start(startInfo);
    }

    private const string Script = """
        param([int]$WaitPid, [string]$Target, [string]$Staging, [string]$Log)
        function Write-Log([string]$m) {
            try { Add-Content -LiteralPath $Log -Value ("[{0:O}] {1}" -f (Get-Date).ToUniversalTime(), $m) -Encoding UTF8 } catch { }
        }
        function Restore-Old([string]$Target, [string]$Old, $Proc) {
            Write-Log 'новая версия не подтвердилась, возвращаю предыдущую'
            if ($Proc -and -not $Proc.HasExited) { try { $Proc.Kill() } catch { } }
            Start-Sleep -Milliseconds 800
            try {
                if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Recurse -Force -ErrorAction SilentlyContinue }
                Move-Item -LiteralPath $Old -Destination $Target -ErrorAction Stop
                Write-Log 'предыдущая версия возвращена'
            } catch {
                Write-Log ('не удалось вернуть предыдущую версию: ' + $_.Exception.Message)
                return
            }
            try {
                Start-Process -FilePath (Join-Path $Target 'WwfLauncher.exe') -ErrorAction Stop
                Write-Log 'предыдущая версия запущена'
            } catch {
                Write-Log ('прежний EXE не запустился: ' + $_.Exception.Message)
            }
        }
        Write-Log "ожидание выхода лаунчера PID=$WaitPid"
        $deadline = (Get-Date).AddSeconds(90)
        while ((Get-Date) -lt $deadline) {
            if (-not (Get-Process -Id $WaitPid -ErrorAction SilentlyContinue)) { break }
            Start-Sleep -Milliseconds 300
        }
        Start-Sleep -Seconds 1
        $old = $Target + '.old-' + (Get-Date -Format 'yyyyMMddHHmmss')
        $moved = $false
        for ($i = 0; $i -lt 20; $i++) {
            try {
                if (Test-Path -LiteralPath $Target) { Move-Item -LiteralPath $Target -Destination $old -ErrorAction Stop }
                $moved = $true
                break
            } catch {
                Write-Log ('не удалось переименовать каталог: ' + $_.Exception.Message)
                Start-Sleep -Milliseconds 500
            }
        }
        if (-not $moved) { Write-Log 'обновление прервано: каталог занят'; exit 1 }
        $placed = $false
        for ($i = 0; $i -lt 10; $i++) {
            try {
                Move-Item -LiteralPath $Staging -Destination $Target -ErrorAction Stop
                $placed = $true
                break
            } catch {
                Write-Log ('не удалось поставить новую версию: ' + $_.Exception.Message)
                Start-Sleep -Milliseconds 500
            }
        }
        if (-not $placed) {
            Write-Log 'обновление прервано: возвращаю прежний каталог'
            if (Test-Path -LiteralPath $old) { Move-Item -LiteralPath $old -Destination $Target -ErrorAction SilentlyContinue }
            exit 1
        }
        Write-Log 'новая версия установлена, пробую запустить'
        $proc = $null
        try {
            $proc = Start-Process -FilePath (Join-Path $Target 'WwfLauncher.exe') -PassThru -ErrorAction Stop
        } catch {
            Write-Log ('запуск новой версии не удался: ' + $_.Exception.Message)
            Restore-Old $Target $old $null
            exit 1
        }
        $confirmed = $false
        $confirmDeadline = (Get-Date).AddSeconds(45)
        while ((Get-Date) -lt $confirmDeadline) {
            Start-Sleep -Milliseconds 500
            try { $proc.Refresh() } catch { break }
            if ($proc.HasExited) {
                $code = 'неизвестен'
                try { $code = $proc.ExitCode } catch { }
                Write-Log "новая версия завершилась, код $code"
                break
            }
            if ($proc.MainWindowHandle -ne 0) { $confirmed = $true; break }
        }
        if (-not $confirmed) {
            Restore-Old $Target $old $proc
            exit 1
        }
        Write-Log 'новая версия открыла окно, обновление подтверждено'
        Start-Sleep -Seconds 2
        Remove-Item -LiteralPath $old -Recurse -Force -ErrorAction SilentlyContinue
        Write-Log 'готово'
        """;
}
