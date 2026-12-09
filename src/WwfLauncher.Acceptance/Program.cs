using System.Diagnostics;
using System.Text.Json;
using WwfLauncher.Core;

namespace WwfLauncher.Acceptance;

/// <summary>
/// Приёмка P1 без интерфейса: установка Test №1 в выбранную папку, запуск без консоли,
/// публикация/установка Test №2, обновление и проверка того, что Stable сохранил сборку и профиль.
/// </summary>
internal static class Program
{
    private static int _failures;

    private static int Main(string[] args)
    {
        var baseFolder = args.Length > 0 ? args[0] : Path.Combine(LauncherPaths.LocalRoot, "acceptance", "Games");
        var sourceRoot = args.Length > 1 ? args[1] : LauncherPaths.DefaultSourceRoot;

        try
        {
            if (args.FirstOrDefault() == "--github-test")
                GitHubTestAcceptance.RunAsync().GetAwaiter().GetResult();
            else
                Run(baseFolder, sourceRoot);
        }
        catch (Exception ex)
        {
            Console.WriteLine("ИСКЛЮЧЕНИЕ: " + ex);
            _failures++;
        }

        Console.WriteLine(_failures == 0 ? "ИТОГ: OK" : $"ИТОГ: ошибок {_failures}");
        return _failures == 0 ? 0 : 1;
    }

    private static void Run(string baseFolder, string sourceRoot)
    {
        var installRoot = LauncherSettings.ResolveInstallRoot(baseFolder, LauncherPaths.DefaultFolderName);
        var expected = Path.Combine(baseFolder, LauncherPaths.DefaultFolderName);
        Check("имя папки подставлено автоматически",
            string.Equals(installRoot, expected, StringComparison.OrdinalIgnoreCase), installRoot);

        var store = new ChannelStore(installRoot);
        var catalog = new SourceCatalog(sourceRoot);
        var installer = new Installer();
        var runner = new GameRunner(LauncherPaths.DiagnosticsRoot);

        var test1 = Required(catalog, Channels.Test, 1);
        var test2 = Required(catalog, Channels.Test, 2);
        var stable1 = Required(catalog, Channels.Stable, 1);

        CheckPathBoundaries(installer, store, installRoot);

        Install(installer, catalog, store, test1);
        Check("Test №1 установлен", store.Current(Channels.Test) == 1, VersionText(store, Channels.Test));
        Check("манифест версии сохранён для проверки файлов",
            File.Exists(Path.Combine(store.VersionDir(Channels.Test, 1), Installer.ManifestFileName)),
            store.VersionDir(Channels.Test, 1));

        var test1Exe = Path.Combine(store.VersionDir(Channels.Test, 1), "wwf_game.exe");
        Check("EXE Test №1 на месте", File.Exists(test1Exe), test1Exe);

        var testLaunch1 = LaunchAndStop(runner, store, Channels.Test);
        Check("Test №1 запускается без консоли", testLaunch1.Alive, testLaunch1.Detail);
        Check("журнал запуска записался", testLaunch1.LogOk, testLaunch1.LogPath);

        var stableProfile = Profiles.Ensure(LauncherPaths.ProfilesRoot, Channels.Stable);
        const string markerName = "acceptance-marker.txt";
        var marker = Path.Combine(stableProfile, markerName);
        File.WriteAllText(marker, "настройки Stable до обновления Test\n");

        Install(installer, catalog, store, stable1);
        Check("Stable установлен", store.Current(Channels.Stable) == 1, VersionText(store, Channels.Stable));

        var stableExe = Path.Combine(store.VersionDir(Channels.Stable, 1), "wwf_game.exe");
        var stableExeHash = Hashing.Sha256File(stableExe);

        var stableLaunch = LaunchAndStop(runner, store, Channels.Stable);
        Check("Stable запускается без консоли", stableLaunch.Alive, stableLaunch.Detail);

        // Сбой активации: файлы Test №2 уже на месте, указатель не переключён.
        var blocker = Path.Combine(store.ChannelDir(Channels.Test), "current.txt.tmp");
        Directory.CreateDirectory(blocker);
        var failed = false;
        try
        {
            Install(installer, catalog, store, test2);
        }
        catch (Exception)
        {
            failed = true;
        }

        Check("сбой активации поймал ошибку", failed, "активация остановлена");
        Check("прежняя версия осталась текущей", store.Current(Channels.Test) == 1, VersionText(store, Channels.Test));
        Check("файлы Test №2 скопированы и помечены целыми",
            Directory.Exists(store.VersionDir(Channels.Test, 2))
            && File.Exists(Path.Combine(store.VersionDir(Channels.Test, 2), Installer.CompleteMarker)),
            store.VersionDir(Channels.Test, 2));

        var afterFailure = LaunchAndStop(runner, store, Channels.Test);
        Check("прежняя версия запускается после сбоя", afterFailure.Alive, afterFailure.Detail);

        Directory.Delete(blocker);
        Install(installer, catalog, store, test2);
        Check("повтор завершил установку Test №2", store.Current(Channels.Test) == 2, VersionText(store, Channels.Test));
        Check("Test №1 сохранён на диске", Directory.Exists(store.VersionDir(Channels.Test, 1)),
            store.VersionDir(Channels.Test, 1));
        Check("предыдущая версия Test — №1", store.Previous(Channels.Test) == 1,
            store.Previous(Channels.Test)?.ToString() ?? "нет");

        var testLaunch2 = LaunchAndStop(runner, store, Channels.Test);
        Check("Test №2 запускается без консоли", testLaunch2.Alive, testLaunch2.Detail);

        Check("Stable сохранил версию", store.Current(Channels.Stable) == 1, VersionText(store, Channels.Stable));
        Check("Stable сохранил профиль", File.Exists(marker) && File.ReadAllText(marker).Contains("до обновления"),
            marker);
        var stableExeAfter = Path.Combine(store.VersionDir(Channels.Stable, 1), "wwf_game.exe");
        Check("файлы Stable не подменены", File.Exists(stableExeAfter), store.VersionDir(Channels.Stable, 1));
        Check("EXE Stable не изменился",
            File.Exists(stableExeAfter) && Hashing.Sha256File(stableExeAfter) == stableExeHash,
            stableExeHash);

        // P2: проверка и восстановление файлов
        var cleanReport = VersionVerifier.Verify(store, Channels.Test);
        Check("проверка файлов чистая", cleanReport.Ok, $"проверено {cleanReport.Checked}");

        var victim = Path.Combine(store.VersionDir(Channels.Test, 2), "data", "program", "rom.bin");
        var rom = File.ReadAllBytes(victim);
        rom[0] ^= 0xFF;
        File.WriteAllBytes(victim, rom);
        var damaged = VersionVerifier.Verify(store, Channels.Test);
        Check("повреждённый файл найден", !damaged.Ok && damaged.Problems.Any(p => p.StartsWith("хеш")),
            damaged.Problems.FirstOrDefault() ?? "проблем нет");
        var repaired = VersionVerifier.Repair(test2, catalog.PackageDir(Channels.Test, 2), store);
        Check("восстановление вернуло файл", repaired == 1 && VersionVerifier.Verify(store, Channels.Test).Ok,
            $"восстановлено файлов: {repaired}");

        // P2: восстановление отклоняет чужую сборку того же номера до первой записи
        var otherBuild = new PackageManifest
        {
            Channel = Channels.Test,
            Version = test2.Version,
            Commit = test2.Commit,
            BuildId = "0000000-00000000",
            ContentHash = new string('0', 64),
            Exe = test2.Exe,
            Files = test2.Files,
        };
        var test2Exe = Path.Combine(store.VersionDir(Channels.Test, 2), "wwf_game.exe");
        var exeBeforeRejectedRepair = Hashing.Sha256File(test2Exe);
        var otherBuildRejected = false;
        try
        {
            VersionVerifier.Repair(otherBuild, catalog.PackageDir(Channels.Test, 2), store);
        }
        catch (InvalidOperationException)
        {
            otherBuildRejected = true;
        }
        Check("восстановление отклоняет другой build ID", otherBuildRejected, "отказ до записи");
        Check("файлы не изменены после отказа",
            Hashing.Sha256File(test2Exe) == exeBeforeRejectedRepair, exeBeforeRejectedRepair);
        Check("комплект после отказа остаётся исправным", VersionVerifier.Verify(store, Channels.Test).Ok,
            "проверка чистая");

        // P2: неполный пакет самообновления не должен пройти подготовку
        var incompleteUpdateDir = Path.Combine(LauncherPaths.LocalRoot, "acceptance-incomplete-update");
        Directory.CreateDirectory(incompleteUpdateDir);
        var readmePath = Path.Combine(incompleteUpdateDir, "readme.txt");
        File.WriteAllText(readmePath, "x");
        var incompleteManifest = new
        {
            version = "9.9.9.9",
            files = new[]
            {
                new { path = "readme.txt", size = 1L, sha256 = Hashing.Sha256File(readmePath) },
            },
        };
        File.WriteAllText(Path.Combine(incompleteUpdateDir, "launcher-update.json"),
            JsonSerializer.Serialize(incompleteManifest));
        var incompleteRejected = false;
        try
        {
            LauncherUpdates.Stage(new LauncherUpdateInfo(new Version(9, 9, 9, 9), incompleteUpdateDir),
                Path.Combine(LauncherPaths.LocalRoot, "acceptance-stage"));
        }
        catch (InvalidDataException)
        {
            incompleteRejected = true;
        }
        Check("неполный пакет обновления отвергнут", incompleteRejected, "нет WwfLauncher.exe");

        // P2: сбой запуска новой версии возвращает прежний лаунчер
        var updTarget = Path.Combine(LauncherPaths.LocalRoot, "acceptance-upd-target");
        var updStaging = Path.Combine(LauncherPaths.LocalRoot, "acceptance-upd-staging");
        if (Directory.Exists(updTarget)) Directory.Delete(updTarget, recursive: true);
        if (Directory.Exists(updStaging)) Directory.Delete(updStaging, recursive: true);
        Directory.CreateDirectory(updTarget);
        File.WriteAllText(Path.Combine(updTarget, "WwfLauncher.exe"), "старая версия");
        File.WriteAllText(Path.Combine(updTarget, "old-marker.txt"), "старый маркер");
        Directory.CreateDirectory(updStaging);
        File.WriteAllText(Path.Combine(updStaging, "WwfLauncher.exe"), "это не исполняемый файл");
        File.WriteAllText(Path.Combine(updStaging, "new-marker.txt"), "новый маркер");

        LauncherUpdates.LaunchUpdater(updTarget, updStaging, 999999);
        var applyLog = Path.Combine(LauncherPaths.LocalRoot, "launcher-update", "apply.log");
        var rollbackDeadline = DateTime.UtcNow.AddSeconds(90);
        var rollbackLogged = false;
        while (DateTime.UtcNow < rollbackDeadline)
        {
            if (File.Exists(applyLog)
                && File.ReadAllText(applyLog).Contains("предыдущая версия возвращена", StringComparison.Ordinal))
            {
                rollbackLogged = true;
                break;
            }
            Thread.Sleep(500);
        }
        Check("самообновление вернуло прежний лаунчер при сбое запуска",
            rollbackLogged
            && File.ReadAllText(Path.Combine(updTarget, "WwfLauncher.exe")) == "старая версия",
            updTarget);
        Check("неполная новая версия не осталась", !File.Exists(Path.Combine(updTarget, "new-marker.txt")),
            updTarget);
        Check("журнал обновления записал откат",
            File.Exists(applyLog) && File.ReadAllText(applyLog).Contains("возвращаю предыдущую", StringComparison.Ordinal),
            applyLog);


        // P2: откат и возврат
        Check("есть предыдущая версия", store.Previous(Channels.Test) == 1,
            store.Previous(Channels.Test)?.ToString() ?? "нет");
        Check("откат выполнен", store.Rollback(Channels.Test) && store.Current(Channels.Test) == 1,
            VersionText(store, Channels.Test));
        var rollbackLaunch = LaunchAndStop(runner, store, Channels.Test);
        Check("откат запускается", rollbackLaunch.Alive, rollbackLaunch.Detail);
        Check("возврат на версию 2", store.Rollback(Channels.Test) && store.Current(Channels.Test) == 2,
            VersionText(store, Channels.Test));

        // P2: обновление при запущенной игре
        store.Rollback(Channels.Test);
        var running = runner.Launch(Channels.Test,
            Path.Combine(store.VersionDir(Channels.Test, 1), "wwf_game.exe"),
            Profiles.Ensure(LauncherPaths.ProfilesRoot, Channels.Test));
        Check("игра версии 1 запущена", WaitAlive(running.ProcessId, TimeSpan.FromSeconds(10)),
            $"PID {running.ProcessId}");
        Install(installer, catalog, store, test2);
        Check("обновление активировано при запущенной игре", store.Current(Channels.Test) == 2,
            VersionText(store, Channels.Test));
        Check("запущенная игра не остановлена обновлением", IsAlive(running.ProcessId), $"PID {running.ProcessId}");
        runner.Stop(Channels.Test);
        Thread.Sleep(500);

        // P2: восстановление после полной потери файлов версии
        var lostVersionDir = store.VersionDir(Channels.Test, 2);
        Directory.Delete(lostVersionDir, recursive: true);
        var lost = VersionVerifier.Verify(store, Channels.Test);
        Check("пропажа файлов версии найдена", lost.MissingFiles && !lost.Ok,
            lost.Problems.FirstOrDefault() ?? "проблем нет");
        Install(installer, catalog, store, test2);
        Check("полная установка заново восстановила комплект", VersionVerifier.Verify(store, Channels.Test).Ok,
            store.VersionDir(Channels.Test, 2));

        // P2: перенос папки установки с посторонними файлами
        var moved = installRoot + "-moved";
        var foreignSource = Path.Combine(installRoot, "чужой-файл.txt");
        File.WriteAllText(foreignSource, "этот файл не относится к установке");
        Directory.CreateDirectory(moved);
        var foreignTarget = Path.Combine(moved, "оставить-на-месте.txt");
        File.WriteAllText(foreignTarget, "файл уже лежал в новой папке");

        var moveResult = GameMover.Move(installRoot, moved);
        Check("перенос скопировал и сверил файлы", moveResult.Files > 0 && Directory.Exists(moved),
            $"{moveResult.Files} файлов");
        Check("посторонний файл остался в старой папке", File.Exists(foreignSource), foreignSource);
        Check("посторонний файл не скопирован", !File.Exists(Path.Combine(moved, "чужой-файл.txt")),
            Path.Combine(moved, "чужой-файл.txt"));
        Check("посторонний файл в новой папке не тронут",
            File.Exists(foreignTarget) && File.ReadAllText(foreignTarget).Contains("уже лежал"), foreignTarget);
        Check("перенос перечислил посторонние файлы", moveResult.ForeignInSource.Contains("чужой-файл.txt"),
            string.Join(", ", moveResult.ForeignInSource));

        var movedStore = new ChannelStore(moved);
        Check("после переноса версии целы", VersionVerifier.Verify(movedStore, Channels.Test).Ok, moved);
        Check("указатели каналов перенесены",
            movedStore.Current(Channels.Test) == 2 && movedStore.Current(Channels.Stable) == 1,
            $"test={movedStore.Current(Channels.Test)}, stable={movedStore.Current(Channels.Stable)}");

        GameMover.DeleteManaged(installRoot);
        Check("данные игры в старой папке удалены",
            !Directory.Exists(Path.Combine(installRoot, "channels")) && !Directory.Exists(Path.Combine(installRoot, "versions")),
            installRoot);
        Check("посторонний файл остался после удаления старых данных", File.Exists(foreignSource), foreignSource);
        installRoot = moved;

        Console.WriteLine($"  Test №1: {test1.BuildId} · EXE {test1.Files.First(f => f.Path == "wwf_game.exe").Sha256}");
        Console.WriteLine($"  Test №2: {test2.BuildId} · EXE {test2.Files.First(f => f.Path == "wwf_game.exe").Sha256}");
        Console.WriteLine($"  Stable:  {stable1.BuildId} · EXE {stable1.Files.First(f => f.Path == "wwf_game.exe").Sha256}");
        Console.WriteLine($"  папка установки: {installRoot}");
        Console.WriteLine($"  профили: {LauncherPaths.ProfilesRoot}");
        Console.WriteLine($"  журналы: {LauncherPaths.DiagnosticsRoot}");
    }

    /// <summary>Границы путей из манифеста: абсолютные пути, `..` и буквы диска не должны приниматься.</summary>
    private static void CheckPathBoundaries(Installer installer, ChannelStore store, string installRoot)
    {
        var packageDir = Path.Combine(installRoot, "no-package");
        var badPaths = new[] { "../escape.txt", "..\\escape.txt", "C:\\Windows\\evil.txt", "/etc/passwd", "data/../../escape.txt" };
        foreach (var bad in badPaths)
        {
            var rejected = false;
            try
            {
                installer.InstallAsync(BadManifest(bad), packageDir, store).GetAwaiter().GetResult();
            }
            catch (InvalidDataException)
            {
                rejected = true;
            }
            Check($"манифест с путём «{bad}» отвергнут", rejected, bad);
        }

        var outside = Path.Combine(Path.GetDirectoryName(installRoot)!, "escape.txt");
        Check("файл вне корня не появился",
            !File.Exists(Path.Combine(installRoot, "escape.txt")) && !File.Exists(outside),
            outside);
    }

    private static PackageManifest BadManifest(string badPath) => new()
    {
        Channel = Channels.Test,
        Version = 99,
        Exe = "wwf_game.exe",
        Files =
        {
            new PackageFile { Path = badPath, Size = 1, Sha256 = new string('a', 64) },
            new PackageFile { Path = "wwf_game.exe", Size = 1, Sha256 = new string('b', 64) },
        },
    };

    private static PackageManifest Required(SourceCatalog catalog, string channel, int version) =>
        catalog.Get(channel, version)
        ?? throw new InvalidOperationException($"нет версии {version} канала {channel} в {catalog.SourceRoot}");

    private static void Install(Installer installer, SourceCatalog catalog, ChannelStore store, PackageManifest manifest)
    {
        installer.InstallAsync(manifest, catalog.PackageDir(manifest.Channel, manifest.Version), store)
            .GetAwaiter().GetResult();
    }

    private sealed record LaunchResult(bool Alive, bool LogOk, string LogPath, string Detail);

    private static LaunchResult LaunchAndStop(GameRunner runner, ChannelStore store, string channel)
    {
        var versionDir = store.CurrentVersionDir(channel)
                         ?? throw new InvalidOperationException($"нет установленной версии {channel}");
        var profile = Profiles.Ensure(LauncherPaths.ProfilesRoot, channel);
        var info = runner.Launch(channel, Path.Combine(versionDir, "wwf_game.exe"), profile);

        var alive = WaitAlive(info.ProcessId, TimeSpan.FromSeconds(10));
        runner.Stop(channel);
        Thread.Sleep(500);

        var logOk = File.Exists(info.LogPath) && File.ReadAllText(info.LogPath).Contains("канал:");
        return new LaunchResult(alive, logOk, info.LogPath,
            $"PID {info.ProcessId}, профиль {profile}, журнал {info.LogPath}");
    }

    private static bool WaitAlive(int pid, TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            if (!IsAlive(pid))
                return false;
            Thread.Sleep(500);
        }
        return IsAlive(pid);
    }

    private static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string VersionText(ChannelStore store, string channel) =>
        store.Current(channel)?.ToString() ?? "не установлено";

    private static void Check(string name, bool ok, string detail)
    {
        Console.WriteLine($"[{(ok ? "OK" : "FAIL")}] {name} — {detail}");
        if (!ok)
            _failures++;
    }
}
