using System.Globalization;
using WwfLauncher.Core;

namespace WwfLauncher.Publish;

/// <summary>
/// publish-local-test: собирает готовую сборку игры в неизменяемую версию локального источника (§4.1).
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            return args.FirstOrDefault() switch
            {
                "--github-test" => GitHubTestPublish.Prepare(args),
                "--new-signing-key" => GitHubTestPublish.GenerateKey(args),
                _ => Run(Options.Parse(args)),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ошибка: " + ex.Message);
            return 1;
        }
    }

    private static int Run(Options options)
    {
        if (!ChannelNames.IsKnown(options.Channel))
            throw new ArgumentException("канал должен быть test или stable");

        var gameBuild = Path.GetFullPath(options.GameBuild);
        if (!Directory.Exists(gameBuild))
            throw new DirectoryNotFoundException($"Нет каталога сборки игры: {gameBuild}");

        var arcadeRoot = options.Arcade is null ? ResolveArcadeRoot(gameBuild) : Path.GetFullPath(options.Arcade);
        if (!Directory.Exists(arcadeRoot))
            throw new DirectoryNotFoundException($"Нет каталога игры для ресурсов: {arcadeRoot}");
        var xlat = Path.Combine(gameBuild, "xlat");
        var payloadEntries = new List<(string Source, string Relative)>();

        AddFile(payloadEntries, Path.Combine(gameBuild, "wwf_game.exe"), "wwf_game.exe");
        AddFile(payloadEntries, Path.Combine(gameBuild, "SDL2.dll"), "SDL2.dll");
        AddFile(payloadEntries, Path.Combine(xlat, "rom.bin"), "data/program/rom.bin");
        AddFile(payloadEntries, Path.Combine(xlat, "symbols.txt"), "data/program/symbols.txt");
        AddDirectory(payloadEntries, Path.Combine(xlat, "gen"), "data/gen", required: true);
        AddDirectory(payloadEntries, Path.Combine(arcadeRoot, "third_party", "orig", "IMG"), "data/images", required: true);
        AddDirectory(payloadEntries, Path.Combine(arcadeRoot, "build", "sounds"), "data/sounds", required: false);

        // Сведения о сборке пишет tools\build-test.cmd. HEAD рабочего дерева к моменту
        // публикации может уже указывать на другую ревизию, поэтому он — только запасной вариант.
        var buildInfoFile = Path.Combine(gameBuild, "build-info.txt");
        var sourceBuild = BuildInfo.Read(buildInfoFile);
        if (sourceBuild is not null)
            payloadEntries.Add((buildInfoFile, "source-build-info.txt"));

        var sourceRoot = Path.GetFullPath(options.SourceRoot ?? LauncherPaths.DefaultSourceRoot);
        var catalog = new SourceCatalog(sourceRoot);
        var version = options.Version ?? NextVersion(catalog, options.Channel);

        var packageDir = catalog.PackageDir(options.Channel, version);
        if (Directory.Exists(packageDir))
            throw new InvalidOperationException($"Версия {version} уже опубликована: {packageDir}");

        var channelDir = catalog.ChannelDir(options.Channel);
        var temp = Path.Combine(channelDir, ".tmp-" + Guid.NewGuid().ToString("N"));
        var payloadDir = Path.Combine(temp, "payload");
        Directory.CreateDirectory(payloadDir);

        var commit = options.Commit ?? sourceBuild?.Commit ?? GitInfo.ResolveCommit(arcadeRoot) ?? "unknown";
        var commitSource = options.Commit is not null ? "аргумент --commit"
            : sourceBuild is not null ? "сведения о сборке"
            : "запасной вариант: HEAD рабочего дерева";
        var createdUtc = DateTimeOffset.UtcNow;

        // Штамп сборки различает публикации одной ревизии и попадает в проверенный комплект.
        var buildInfo = Path.Combine(temp, "build-info.txt");
        File.WriteAllLines(buildInfo, new[]
        {
            "product=WWF-WrestleMania",
            $"channel={options.Channel}",
            $"version={version}",
            $"commit={commit}",
            $"createdUtc={createdUtc:O}",
            $"notes={options.Notes}",
        });
        payloadEntries.Add((buildInfo, "build-info.txt"));

        var files = new List<PackageFile>(payloadEntries.Count);
        long total = 0;
        try
        {
            foreach (var (source, relative) in payloadEntries)
            {
                var destination = Path.Combine(payloadDir, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(source, destination);
                var info = new FileInfo(destination);
                files.Add(new PackageFile
                {
                    Path = relative,
                    Size = info.Length,
                    Sha256 = Hashing.Sha256File(destination),
                });
                total += info.Length;
            }

            var contentHash = Hashing.ContentHash(files);
            var manifest = new PackageManifest
            {
                Channel = options.Channel,
                Version = version,
                Commit = commit,
                CommitSource = commitSource,
                BuiltUtc = sourceBuild?.BuiltUtc ?? string.Empty,
                BuildId = $"{commit}-{contentHash[..8]}",
                CreatedUtc = createdUtc,
                Exe = "wwf_game.exe",
                Notes = options.Notes,
                ContentHash = contentHash,
                Files = files,
            };
            File.WriteAllText(Path.Combine(temp, "manifest.json"), manifest.Serialize());
            Directory.Move(temp, packageDir);

            Console.WriteLine($"{Channels.Display(options.Channel)}: версия {version} опубликована");
            Console.WriteLine($"  пакет:      {packageDir}");
            Console.WriteLine($"  файлов:     {files.Count}");
            Console.WriteLine($"  объём:      {total:N0} байт");
            Console.WriteLine($"  build ID:   {manifest.BuildId}");
            Console.WriteLine($"  коммит:     {commit} ({commitSource})");
            if (!string.IsNullOrEmpty(manifest.BuiltUtc))
                Console.WriteLine($"  сборка:     {manifest.BuiltUtc}");
            Console.WriteLine($"  EXE SHA-256: {files.First(f => f.Path == "wwf_game.exe").Sha256}");
            Console.WriteLine($"  содержимое: {contentHash}");
            if (!string.IsNullOrWhiteSpace(manifest.Notes))
                Console.WriteLine($"  заметки:    {manifest.Notes}");
            return 0;
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static int NextVersion(SourceCatalog catalog, string channel)
    {
        var versions = catalog.List(channel);
        return versions.Count == 0 ? 1 : versions[^1].Version + 1;
    }

    private static string ResolveArcadeRoot(string gameBuild)
    {
        // <arcade>\build\game -> <arcade>; иначе сборка взята из другого дерева.
        var build = Directory.GetParent(gameBuild);
        if (build is null || !string.Equals(build.Name, "build", StringComparison.OrdinalIgnoreCase)
            || build.Parent is null)
        {
            throw new ArgumentException(
                "Сборка игры должна лежать в <arcade>\\build\\game, чтобы найти data\\images и data\\sounds второй половины пакета.");
        }
        return build.Parent.FullName;
    }

    private static void AddFile(List<(string, string)> entries, string source, string relative, bool required = true)
    {
        if (!File.Exists(source))
        {
            if (required)
                throw new FileNotFoundException($"Нет обязательного файла сборки: {source}");
            return;
        }
        entries.Add((source, relative));
    }

    private static void AddDirectory(List<(string, string)> entries, string source, string prefix, bool required)
    {
        if (!Directory.Exists(source))
        {
            if (required)
                throw new DirectoryNotFoundException($"Нет обязательного каталога сборки: {source}");
            return;
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file).Replace('\\', '/');
            entries.Add((file, prefix + "/" + relative));
        }
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class Options
    {
        public string Channel { get; private set; } = Channels.Test;
        public string GameBuild { get; private set; } = "";
        public string? SourceRoot { get; private set; }
        public int? Version { get; private set; }
        public string Notes { get; private set; } = "";
        public string? Commit { get; private set; }
        public string? Arcade { get; private set; }

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                switch (arg)
                {
                    case "--channel":
                        options.Channel = Next(args, ref i, arg);
                        break;
                    case "--game-build":
                        options.GameBuild = Next(args, ref i, arg);
                        break;
                    case "--source":
                        options.SourceRoot = Next(args, ref i, arg);
                        break;
                    case "--version":
                        options.Version = int.Parse(Next(args, ref i, arg), CultureInfo.InvariantCulture);
                        break;
                    case "--notes":
                        options.Notes = Next(args, ref i, arg);
                        break;
                    case "--commit":
                        options.Commit = Next(args, ref i, arg);
                        break;
                    case "--arcade":
                        options.Arcade = Next(args, ref i, arg);
                        break;
                    case "--help":
                    case "-h":
                        throw new ArgumentException(
                            "publish-local-test --channel test|stable --game-build <arcade>\\build\\game [--arcade <arcade>] [--source <dir>] [--version N] [--notes \"текст\"] [--commit sha]");
                    default:
                        throw new ArgumentException($"неизвестный аргумент: {arg}");
                }
            }

            if (string.IsNullOrWhiteSpace(options.GameBuild))
                throw new ArgumentException("укажите --game-build <arcade>\\build\\game");
            return options;
        }

        private static string Next(string[] args, ref int index, string name)
        {
            if (index + 1 >= args.Length)
                throw new ArgumentException($"для {name} нужно значение");
            return args[++index];
        }
    }
}
