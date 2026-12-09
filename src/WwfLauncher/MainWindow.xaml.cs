using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WwfLauncher.Core;

namespace WwfLauncher;

public partial class MainWindow : Window
{
    private static readonly HttpClient GitHubHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly Installer _installer = new();
    private readonly GameRunner _runner;
    private readonly Card _stable;
    private readonly Card _test;
    private LauncherUpdateInfo? _launcherUpdate;
    private LauncherSettings _settings = new();
    private bool _busy;
    private bool _checkingGitHub;
    private GitHubTestUpdate? _githubTestUpdate;

    private sealed class Card
    {
        public required string Channel { get; init; }
        public required TextBlock Installed { get; init; }
        public required TextBlock Available { get; init; }
        public required TextBlock Status { get; init; }
        public required Expander NotesPanel { get; init; }
        public required TextBlock Notes { get; init; }
        public required Button Install { get; init; }
        public required Button Play { get; init; }
        public required Button Folder { get; init; }
        public required Button Verify { get; init; }
        public required Button Rollback { get; init; }
    }

    public MainWindow()
    {
        InitializeComponent();
        _runner = new GameRunner(LauncherPaths.DiagnosticsRoot);
        _runner.Exited += OnGameExited;

        _stable = new Card
        {
            Channel = Channels.Stable,
            Installed = StableInstalledText,
            Available = StableAvailableText,
            Status = StableStatusText,
            NotesPanel = StableNotesPanel,
            Notes = StableNotesText,
            Install = StableInstallButton,
            Play = StablePlayButton,
            Folder = StableFolderButton,
            Verify = StableVerifyButton,
            Rollback = StableRollbackButton,
        };
        _test = new Card
        {
            Channel = Channels.Test,
            Installed = TestInstalledText,
            Available = TestAvailableText,
            Status = TestStatusText,
            NotesPanel = TestNotesPanel,
            Notes = TestNotesText,
            Install = TestInstallButton,
            Play = TestPlayButton,
            Folder = TestFolderButton,
            Verify = TestVerifyButton,
            Rollback = TestRollbackButton,
        };

        Loaded += (sender, args) =>
        {
            Initialize();
            if (GitHubTestConnection.HasToken)
                RefreshClick(sender, args);
        };
        Activated += (_, _) =>
        {
            if (!_busy && _settings.SetupCompleted && ChannelsPanel.Visibility == Visibility.Visible)
                Refresh();
        };
    }

    private void Initialize()
    {
        _settings = LauncherSettings.Load();
        SafeVideoCheck.IsChecked = _settings.SafeVideo;
        UpdateLauncherState();
        if (!_settings.SetupCompleted || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            ShowSetup();
        else
            Refresh();
    }

    private void SafeVideoChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
            return;
        _settings.SafeVideo = SafeVideoCheck.IsChecked == true;
        _settings.Save();
    }

    private void ShowSetup()
    {
        SetupPanel.Visibility = Visibility.Visible;
        ChannelsPanel.Visibility = Visibility.Collapsed;
        SummaryText.Text = string.Empty;

        var current = _settings.InstallRoot;
        if (string.IsNullOrWhiteSpace(current))
        {
            BaseFolderBox.Text = Path.Combine(LauncherPaths.LocalRoot, "games");
            FolderNameBox.Text = LauncherPaths.DefaultFolderName;
        }
        else
        {
            BaseFolderBox.Text = Directory.GetParent(current)?.FullName ?? current;
            FolderNameBox.Text = Path.GetFileName(current);
        }
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var error = ValidateSetup(out var target);
        SetupErrorText.Text = error ?? string.Empty;
        PreviewText.Text = target is null ? string.Empty : $"Игра будет установлена в: {target}";
        ConfirmSetupButton.IsEnabled = error is null;
    }

    private string? ValidateSetup(out string? target)
    {
        target = null;
        var baseFolder = BaseFolderBox.Text.Trim();
        var name = FolderNameBox.Text.Trim();

        if (string.IsNullOrEmpty(baseFolder))
            return "Укажите папку размещения.";
        if (!Path.IsPathRooted(baseFolder))
            return "Нужен полный путь к папке размещения.";
        if (string.IsNullOrEmpty(name))
            return "Укажите имя папки.";
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return "Имя папки содержит недопустимые символы.";
        if (name is "." or "..")
            return "Недопустимое имя папки.";

        target = LauncherSettings.ResolveInstallRoot(baseFolder, name);
        return null;
    }

    private void SetupChanged(object sender, TextChangedEventArgs e)
    {
        // XAML выставляет Text у FolderNameBox до того, как созданы остальные элементы.
        if (SetupErrorText is null || ConfirmSetupButton is null || PreviewText is null)
            return;
        UpdatePreview();
    }

    private void BrowseFolderClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Папка размещения игры" };
        if (Directory.Exists(BaseFolderBox.Text))
            dialog.InitialDirectory = BaseFolderBox.Text;
        if (dialog.ShowDialog(this) == true)
        {
            BaseFolderBox.Text = dialog.FolderName;
            var leaf = Path.GetFileName(Path.TrimEndingDirectorySeparator(dialog.FolderName));
            if (!string.Equals(leaf, LauncherPaths.DefaultFolderName, StringComparison.OrdinalIgnoreCase))
                FolderNameBox.Text = string.IsNullOrEmpty(FolderNameBox.Text) ? LauncherPaths.DefaultFolderName : FolderNameBox.Text;
            UpdatePreview();
        }
    }

    private void ConfirmSetupClick(object sender, RoutedEventArgs e)
    {
        var error = ValidateSetup(out var target);
        if (error is not null || target is null)
        {
            SetupErrorText.Text = error ?? "Проверьте путь установки.";
            return;
        }

        try
        {
            Directory.CreateDirectory(target);
            _settings.InstallRoot = target;
            _settings.SetupCompleted = true;
            _settings.Save();

            // Уже установленную игру распознаём по указателям каналов: переносить файлы не нужно.
            var existing = Directory.Exists(Path.Combine(target, "channels"));
            SetStatus(existing
                ? $"Подключена существующая установка: {target}"
                : $"Папка установки: {target}");
            Refresh();
            if (GitHubTestConnection.HasToken)
                RefreshClick(sender, e);
        }
        catch (Exception ex)
        {
            SetupErrorText.Text = "Не удалось создать папку: " + ex.Message;
        }
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e) => ShowSetup();

    private void GitHubAccessClick(object sender, RoutedEventArgs e)
    {
        var password = new PasswordBox { Margin = new Thickness(0, 12, 0, 12) };
        var save = new Button { Content = "Сохранить", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };
        var forget = new Button { Content = "Забыть токен", Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Отмена", IsCancel = true };
        var buttons = new WrapPanel();
        buttons.Children.Add(save);
        buttons.Children.Add(forget);
        buttons.Children.Add(cancel);
        var layout = new StackPanel { Margin = new Thickness(20) };
        layout.Children.Add(new TextBlock
        {
            Text = "Токен GitHub для чтения релизов ArtyaEXE/wrestling",
            TextWrapping = TextWrapping.Wrap,
        });
        layout.Children.Add(password);
        layout.Children.Add(buttons);

        var dialog = new Window
        {
            Owner = this, Title = "Доступ к Test", Width = 490, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Background, ShowInTaskbar = false, Content = layout,
        };
        save.Click += (_, _) =>
        {
            try
            {
                GitHubTestConnection.StoreToken(password.Password);
                dialog.DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(dialog, ex.Message, "Токен не сохранён", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        forget.Click += (_, _) =>
        {
            try
            {
                GitHubTestConnection.ForgetToken();
                _githubTestUpdate = null;
                SetStatus("Сохранённый токен Test удалён.");
                dialog.DialogResult = false;
            }
            catch (Exception ex)
            {
                MessageBox.Show(dialog, ex.Message, "Токен не удалён", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        dialog.Loaded += (_, _) => password.Focus();
        if (dialog.ShowDialog() == true)
            RefreshClick(sender, e);
        else
            Refresh();
    }

    private async void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _checkingGitHub)
            return;
        if (string.IsNullOrWhiteSpace(_settings.InstallRoot))
        {
            Refresh();
            return;
        }

        if (!GitHubTestConnection.HasToken)
        {
            Refresh();
            SetStatus("Для приватных релизов нажмите «Доступ к Test…».");
            return;
        }

        _checkingGitHub = true;
        _githubTestUpdate = null;
        Refresh();
        SetStatus("Проверяю версии Test на GitHub.");
        try
        {
            var store = new ChannelStore(_settings.InstallRoot);
            var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
            var latestKnown = Math.Max(catalog.Latest(Channels.Test)?.Version ?? 0,
                Math.Max(store.Current(Channels.Test) ?? 0, store.Previous(Channels.Test) ?? 0));
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            _githubTestUpdate = await GitHubTestConnection.Open(GitHubHttp).FindAsync(latestKnown, deadline.Token);
            SetStatus(_githubTestUpdate is { } update
                ? $"На GitHub доступен Test {update.Package.Version}."
                : "На GitHub нет более новой версии Test.");
        }
        catch (OperationCanceledException)
        {
            SetStatus("GitHub не ответил вовремя.");
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось проверить Test на GitHub — " + ex.Message);
        }
        finally
        {
            _checkingGitHub = false;
            Refresh();
        }
    }

    private async void UpdateLauncherClick(object sender, RoutedEventArgs e)
    {
        if (_busy || _launcherUpdate is null)
            return;

        var update = _launcherUpdate;
        SetBusy(true);
        try
        {
            var staging = Path.Combine(LauncherPaths.LocalRoot, "launcher-update", "staging");
            await Task.Run(() => LauncherUpdates.Stage(update, staging));
            SetStatus($"Лаунчер обновится до {update.Version} и перезапустится.");
            LauncherUpdates.LaunchUpdater(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), staging,
                Environment.ProcessId);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            SetStatus("Обновление лаунчера не удалось — " + ex.Message);
            SetBusy(false);
        }
    }

    private void UpdateLauncherState()
    {
        _launcherUpdate = LauncherUpdates.FindNewer(LauncherUpdates.SourceRoot);
        if (_launcherUpdate is null)
        {
            LauncherUpdateButton.Visibility = Visibility.Collapsed;
            return;
        }

        LauncherUpdateButton.Content = $"Обновить лаунчер до {_launcherUpdate.Version}";
        LauncherUpdateButton.Visibility = Visibility.Visible;
        LauncherUpdateButton.IsEnabled = !_busy;
    }

    private void BrowseSourceClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Локальный источник версий",
            InitialDirectory = Directory.Exists(_settings.EffectiveSourceRoot) ? _settings.EffectiveSourceRoot : null,
        };
        if (dialog.ShowDialog(this) == true)
        {
            _settings.SourceRoot = dialog.FolderName;
            _settings.Save();
            Refresh();
        }
    }

    private void Refresh()
    {
        if (string.IsNullOrWhiteSpace(_settings.InstallRoot))
        {
            ShowSetup();
            return;
        }

        SetupPanel.Visibility = Visibility.Collapsed;
        ChannelsPanel.Visibility = Visibility.Visible;

        var store = new ChannelStore(_settings.InstallRoot);
        var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
        SummaryText.Text = $"Папка установки: {_settings.InstallRoot}";
        SummaryText.ToolTip = $"{SummaryText.Text}\nИсточник: {catalog.SourceRoot}\nПрофили: {LauncherPaths.ProfilesRoot}";

        UpdateCard(_stable, store, catalog);
        UpdateCard(_test, store, catalog);
        UpdateLauncherState();
    }

    private void UpdateCard(Card card, ChannelStore store, SourceCatalog catalog)
    {
        var installed = store.Current(card.Channel);
        var latest = catalog.Latest(card.Channel);
        var remote = RemoteTestNewerThanLocal(card.Channel, latest);
        var availableVersion = remote?.Package.Version ?? latest?.Version;
        var installedManifest = installed is null ? null : catalog.Get(card.Channel, installed.Value);

        card.Installed.Text = installed is null
            ? "Не установлено"
            : $"Установлено: версия {installed}" + (installedManifest is null ? string.Empty : $" · {installedManifest.BuildId}");
        card.Available.Text = remote is not null
            ? $"Доступно на GitHub: Test {remote.Package.Version} · {remote.Package.BuildId}"
            : latest is null
            ? $"В источнике нет версий: {catalog.ChannelDir(card.Channel)}"
            : $"Доступно: версия {latest.Version} · {latest.BuildId}";

        var notes = remote is null ? latest?.Notes ?? installedManifest?.Notes : null;
        card.Notes.Text = notes ?? string.Empty;
        card.NotesPanel.Visibility = string.IsNullOrWhiteSpace(notes) ? Visibility.Collapsed : Visibility.Visible;

        if (_runner.IsRunning(card.Channel))
            card.Status.Text = "Игра запущена.";
        else if (installed is not null && store.CurrentVersionDir(card.Channel) is null)
            card.Status.Text = "Файлы установленной версии не найдены.";
        else
            card.Status.Text = string.Empty;

        if (availableVersion is null)
        {
            card.Install.Content = "Нет версий";
            card.Install.IsEnabled = false;
        }
        else if (installed == availableVersion)
        {
            card.Install.Content = "Установлена свежая версия";
            card.Install.IsEnabled = false;
        }
        else
        {
            card.Install.Content = installed is null ? $"Установить версию {availableVersion}" : $"Обновить до версии {availableVersion}";
            card.Install.IsEnabled = !_busy;
        }

        card.Available.Visibility = installed is not null && installed == availableVersion ? Visibility.Collapsed : Visibility.Visible;
        card.Status.Visibility = string.IsNullOrEmpty(card.Status.Text) ? Visibility.Collapsed : Visibility.Visible;
        card.Install.Visibility = installed is not null && installed == availableVersion ? Visibility.Collapsed : Visibility.Visible;
        card.Install.Style = (Style)FindResource(installed is null ? (object)"PrimaryButton" : typeof(Button));
        card.Play.Visibility = installed is null ? Visibility.Collapsed : Visibility.Visible;
        card.Play.IsEnabled = !_busy && installed is not null && store.CurrentVersionDir(card.Channel) is not null;
        card.Folder.IsEnabled = !_busy;

        card.Verify.Visibility = installed is null ? Visibility.Collapsed : Visibility.Visible;
        card.Verify.IsEnabled = !_busy && installed is not null;

        var previous = store.Previous(card.Channel);
        card.Rollback.Visibility = previous is not null && !_busy ? Visibility.Visible : Visibility.Collapsed;
        card.Rollback.Content = previous is null ? "Откатить" : $"Откатить к {previous}";
        card.Rollback.IsEnabled = !_busy && previous is not null;
    }

    private async void StableInstallClick(object sender, RoutedEventArgs e) => await InstallAsync(Channels.Stable);

    private async void TestInstallClick(object sender, RoutedEventArgs e) => await InstallAsync(Channels.Test);

    private async Task InstallAsync(string channel)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
        var latest = catalog.Latest(channel);
        var remote = RemoteTestNewerThanLocal(channel, latest);
        if (latest is null && remote is null)
        {
            SetStatus($"В источнике нет версий канала {Channels.Display(channel)}.");
            return;
        }

        var store = new ChannelStore(_settings.InstallRoot);
        var display = Channels.Display(channel);
        SetBusy(true);
        try
        {
            if (remote is not null)
            {
                SetStatus($"Скачиваю и проверяю Test {remote.Package.Version} с GitHub.");
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
                latest = await Task.Run(() =>
                    GitHubTestConnection.Open(GitHubHttp).ImportAsync(remote, catalog, deadline.Token));
                _githubTestUpdate = null;
            }

            var package = latest ?? throw new InvalidOperationException("Нет готового пакета.");
            var progress = new Progress<InstallProgress>(p => SetStatus($"{display} {package.Version}: {p.Stage}", p.Fraction));
            await Task.Run(() => _installer.InstallAsync(package, catalog.PackageDir(channel, package.Version), store, progress));
            SetStatus($"{display}: установлена версия {package.Version} ({package.BuildId}).");
        }
        catch (OperationCanceledException)
        {
            SetStatus($"{display}: время загрузки вышло. Повторите попытку.");
        }
        catch (Exception ex)
        {
            SetStatus($"{display}: ошибка установки — {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private GitHubTestUpdate? RemoteTestNewerThanLocal(string channel, PackageManifest? local) =>
        channel == Channels.Test && _githubTestUpdate is { } remote
        && remote.Package.ExpiresUtc > DateTimeOffset.UtcNow && remote.Package.Version > (local?.Version ?? 0)
            ? remote : null;

    private void StablePlayClick(object sender, RoutedEventArgs e) => Play(Channels.Stable);

    private void TestPlayClick(object sender, RoutedEventArgs e) => Play(Channels.Test);

    private void Play(string channel)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var store = new ChannelStore(_settings.InstallRoot);
        var versionDir = store.CurrentVersionDir(channel);
        if (versionDir is null)
        {
            SetStatus("Сначала установите версию игры.");
            return;
        }

        var profile = Profiles.Ensure(LauncherPaths.ProfilesRoot, channel);
        var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
        if (store.Current(channel) is { } version && catalog.Get(channel, version) is { } manifest)
            Profiles.Seed(profile, versionDir, manifest.Seed);

        try
        {
            var info = _runner.Launch(channel, Path.Combine(versionDir, "wwf_game.exe"), profile, _settings.SafeVideo);
            SetStatus($"{Channels.Display(channel)}: игра запущена, PID {info.ProcessId}. Журнал: {info.LogPath}" +
                      (_settings.SafeVideo ? " (безопасный видео-режим)" : string.Empty));
        }
        catch (Exception ex)
        {
            SetStatus($"{Channels.Display(channel)}: не удалось запустить игру — {ex.Message}");
        }
        Refresh();
    }

    private void StableFolderClick(object sender, RoutedEventArgs e) => OpenChannelFolder(Channels.Stable);

    private void TestFolderClick(object sender, RoutedEventArgs e) => OpenChannelFolder(Channels.Test);

    private void OpenChannelFolder(string channel)
    {
        if (string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;
        var store = new ChannelStore(_settings.InstallRoot);
        var dir = store.CurrentVersionDir(channel) ?? _settings.InstallRoot;
        OpenFolder(dir);
    }

    private void OpenInstallFolderClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_settings.InstallRoot))
            OpenFolder(_settings.InstallRoot);
    }

    private void OpenLogsClick(object sender, RoutedEventArgs e) => OpenFolder(LauncherPaths.DiagnosticsRoot);

    private void ReportClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_settings.InstallRoot))
        {
            SetStatus("Сначала выберите папку установки.");
            return;
        }

        try
        {
            var path = DiagnosticsReport.Write(_settings.InstallRoot, _settings.EffectiveSourceRoot,
                LauncherPaths.DiagnosticsRoot, LauncherPaths.DiagnosticsRoot);
            SetStatus("Отчёт сохранён: " + path);
        }
        catch (Exception ex)
        {
            SetStatus("Не удалось собрать отчёт — " + ex.Message);
        }
    }

    private void StableVerifyClick(object sender, RoutedEventArgs e) => Verify(Channels.Stable);

    private void TestVerifyClick(object sender, RoutedEventArgs e) => Verify(Channels.Test);

    private async void Verify(string channel)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var display = Channels.Display(channel);
        var store = new ChannelStore(_settings.InstallRoot);
        var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
        VerifyReport report;
        try
        {
            report = await Task.Run(() => VersionVerifier.Verify(store, channel));
        }
        catch (Exception ex)
        {
            SetStatus($"{display}: проверка не выполнена — {ex.Message}");
            return;
        }

        if (report.Ok)
        {
            SetStatus($"{display}: проверено файлов {report.Checked}, повреждений нет.");
            return;
        }

        var manifest = store.Current(channel) is { } version ? catalog.Get(channel, version) : null;
        var canRepair = manifest is not null;
        var detail = string.Join("\n", report.Problems.Take(8));
        var action = report.MissingFiles ? "Установить версию заново из локального источника?" : "Восстановить недостающие и повреждённые файлы из локального источника?";
        var answer = MessageBox.Show(
            $"Проверка {display}, версия {report.Version}: проблем {report.Problems.Count}.\n\n{detail}" +
            (canRepair ? "\n\n" + action : "\n\nЛокальный источник недоступен, восстановление невозможно."),
            "Проверка файлов", canRepair ? MessageBoxButton.YesNo : MessageBoxButton.OK, MessageBoxImage.Warning);

        if (answer != MessageBoxResult.Yes || manifest is null)
        {
            SetStatus($"{display}: найдено проблем — {report.Problems.Count}.");
            return;
        }

        SetBusy(true);
        try
        {
            var packageDir = catalog.PackageDir(channel, manifest.Version);
            if (report.MissingFiles)
            {
                await Task.Run(() => _installer.InstallAsync(manifest, packageDir, store));
                SetStatus($"{display}: версия {manifest.Version} установлена заново.");
            }
            else
            {
                var repaired = await Task.Run(() => VersionVerifier.Repair(manifest, packageDir, store));
                SetStatus($"{display}: восстановлено файлов — {repaired}, проверка комплекта пройдена.");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"{display}: восстановление не удалось — {ex.Message}" +
                      (ex is IOException ? " (закройте запущенную игру и повторите)" : string.Empty));
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private void StableRollbackClick(object sender, RoutedEventArgs e) => Rollback(Channels.Stable);

    private void TestRollbackClick(object sender, RoutedEventArgs e) => Rollback(Channels.Test);

    private void Rollback(string channel)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var display = Channels.Display(channel);
        var store = new ChannelStore(_settings.InstallRoot);
        var previous = store.Previous(channel);
        if (previous is null || !store.Rollback(channel))
        {
            SetStatus($"{display}: предыдущей версии нет.");
            return;
        }

        SetStatus($"{display}: возврат к версии {previous}.");
        Refresh();
    }

    private async void MoveGameClick(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var current = _settings.InstallRoot;
        var dialog = new OpenFolderDialog
        {
            Title = "Новая папка размещения игры",
            InitialDirectory = Directory.GetParent(current)?.FullName ?? current,
        };
        if (dialog.ShowDialog(this) != true)
            return;

        var target = LauncherSettings.ResolveInstallRoot(dialog.FolderName, Path.GetFileName(current));
        if (string.Equals(target, current, StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Новая папка совпадает с текущей.");
            return;
        }

        var answer = MessageBox.Show($"Перенести игру в:\n{target}\n\nПрофили и настройки останутся в пользовательском каталоге.",
            "Перенос игры", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (answer != MessageBoxResult.OK)
            return;

        SetBusy(true);
        SetStatus("Перенос игры: подготовка", 0);
        try
        {
            var progress = new Progress<MoveProgress>(p => SetStatus($"Перенос игры: {p.Stage}", p.Fraction));
            var result = await Task.Run(() => GameMover.Move(current, target, progress));
            _settings.InstallRoot = target;
            _settings.Save();

            var leftover = result.ForeignInSource.Count == 0
                ? string.Empty
                : " В старой папке остались посторонние файлы: " + string.Join(", ", result.ForeignInSource) + ".";
            SetStatus($"Игра перенесена: {target}. Файлов сверено: {result.Files}.{leftover}");

            var deleteOld = MessageBox.Show(
                $"Перенести данные игры в новую папку?\n\nУдаляются только каталоги channels и versions. " +
                $"Посторонние файлы в старой папке останутся на месте.{leftover}",
                "Перенос игры", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (deleteOld == MessageBoxResult.Yes)
            {
                try
                {
                    GameMover.DeleteManaged(current);
                    SetStatus($"Игра перенесена: {target}. Данные игры в старой папке удалены.{leftover}");
                }
                catch (Exception ex)
                {
                    SetStatus($"Игра перенесена: {target}. Старые данные удалить не удалось — {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            SetStatus("Перенос игры не выполнен — " + ex.Message);
        }
        finally
        {
            SetBusy(false);
            Refresh();
        }
    }

    private void OnGameExited(string channel, int? code)
    {
        Dispatcher.Invoke(() =>
        {
            SetStatus($"{Channels.Display(channel)}: игра завершилась" + (code is null ? "." : $", код {code}."));
            Refresh();
        });
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StatusPanel.Visibility = busy || !string.IsNullOrEmpty(StatusText.Text) ? Visibility.Visible : Visibility.Collapsed;
        if (busy)
        {
            ProgressBar.Value = 0;
            LauncherUpdateButton.IsEnabled = false;
            _stable.Install.IsEnabled = false;
            _stable.Play.IsEnabled = false;
            _stable.Folder.IsEnabled = false;
            _stable.Verify.IsEnabled = false;
            _stable.Rollback.IsEnabled = false;
            _test.Install.IsEnabled = false;
            _test.Play.IsEnabled = false;
            _test.Folder.IsEnabled = false;
            _test.Verify.IsEnabled = false;
            _test.Rollback.IsEnabled = false;
        }
    }

    private void SetStatus(string text, double? fraction = null)
    {
        StatusText.Text = text;
        StatusPanel.Visibility = !string.IsNullOrEmpty(text) || fraction.HasValue ? Visibility.Visible : Visibility.Collapsed;
        if (fraction is { } value)
        {
            ProgressBar.Visibility = Visibility.Visible;
            ProgressBar.Value = Math.Clamp(value, 0, 1);
        }
    }

    private static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose();
    }
}
