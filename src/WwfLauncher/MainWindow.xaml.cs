using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WwfLauncher.Core;

namespace WwfLauncher;

public partial class MainWindow : Window
{
    private readonly Installer _installer = new();
    private readonly GameRunner _runner;
    private readonly Card _stable;
    private readonly Card _test;
    private LauncherSettings _settings = new();
    private bool _busy;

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
        };

        Loaded += (_, _) => Initialize();
        Activated += (_, _) =>
        {
            if (!_busy && _settings.SetupCompleted && ChannelsPanel.Visibility == Visibility.Visible)
                Refresh();
        };
    }

    private void Initialize()
    {
        _settings = LauncherSettings.Load();
        if (!_settings.SetupCompleted || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            ShowSetup();
        else
            Refresh();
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
            SetStatus($"Папка установки: {target}");
            Refresh();
        }
        catch (Exception ex)
        {
            SetupErrorText.Text = "Не удалось создать папку: " + ex.Message;
        }
    }

    private void ChangeFolderClick(object sender, RoutedEventArgs e) => ShowSetup();

    private void RefreshClick(object sender, RoutedEventArgs e) => Refresh();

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
    }

    private void UpdateCard(Card card, ChannelStore store, SourceCatalog catalog)
    {
        var installed = store.Current(card.Channel);
        var latest = catalog.Latest(card.Channel);
        var installedManifest = installed is null ? null : catalog.Get(card.Channel, installed.Value);

        card.Installed.Text = installed is null
            ? "Не установлено"
            : $"Установлено: версия {installed}" + (installedManifest is null ? string.Empty : $" · {installedManifest.BuildId}");
        card.Available.Text = latest is null
            ? $"В источнике нет версий: {catalog.ChannelDir(card.Channel)}"
            : $"Доступно: версия {latest.Version} · {latest.BuildId}";

        var notes = latest?.Notes ?? installedManifest?.Notes;
        card.Notes.Text = notes ?? string.Empty;
        card.NotesPanel.Visibility = string.IsNullOrWhiteSpace(notes) ? Visibility.Collapsed : Visibility.Visible;

        if (_runner.IsRunning(card.Channel))
            card.Status.Text = "Игра запущена.";
        else if (installed is not null && store.CurrentVersionDir(card.Channel) is null)
            card.Status.Text = "Файлы установленной версии не найдены.";
        else
            card.Status.Text = string.Empty;

        if (latest is null)
        {
            card.Install.Content = "Нет версий";
            card.Install.IsEnabled = false;
        }
        else if (installed == latest.Version)
        {
            card.Install.Content = "Установлена свежая версия";
            card.Install.IsEnabled = false;
        }
        else
        {
            card.Install.Content = installed is null ? $"Установить версию {latest.Version}" : $"Обновить до версии {latest.Version}";
            card.Install.IsEnabled = !_busy;
        }

        card.Available.Visibility = installed is not null && installed == latest?.Version ? Visibility.Collapsed : Visibility.Visible;
        card.Status.Visibility = string.IsNullOrEmpty(card.Status.Text) ? Visibility.Collapsed : Visibility.Visible;
        card.Install.Visibility = installed is not null && installed == latest?.Version ? Visibility.Collapsed : Visibility.Visible;
        card.Install.Style = (Style)FindResource(installed is null ? (object)"PrimaryButton" : typeof(Button));
        card.Play.Visibility = installed is null ? Visibility.Collapsed : Visibility.Visible;
        card.Play.IsEnabled = !_busy && installed is not null && store.CurrentVersionDir(card.Channel) is not null;
        card.Folder.IsEnabled = !_busy;
    }

    private async void StableInstallClick(object sender, RoutedEventArgs e) => await InstallAsync(Channels.Stable);

    private async void TestInstallClick(object sender, RoutedEventArgs e) => await InstallAsync(Channels.Test);

    private async Task InstallAsync(string channel)
    {
        if (_busy || string.IsNullOrWhiteSpace(_settings.InstallRoot))
            return;

        var catalog = new SourceCatalog(_settings.EffectiveSourceRoot);
        var latest = catalog.Latest(channel);
        if (latest is null)
        {
            SetStatus($"В источнике нет версий канала {Channels.Display(channel)}.");
            return;
        }

        var store = new ChannelStore(_settings.InstallRoot);
        var display = Channels.Display(channel);
        SetBusy(true);
        try
        {
            var progress = new Progress<InstallProgress>(p =>
                SetStatus($"{display} {latest.Version}: {p.Stage}", p.Fraction));
            await Task.Run(() => _installer.InstallAsync(latest, catalog.PackageDir(channel, latest.Version), store, progress));
            SetStatus($"{display}: установлена версия {latest.Version} ({latest.BuildId}).");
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
            var info = _runner.Launch(channel, Path.Combine(versionDir, "wwf_game.exe"), profile);
            SetStatus($"{Channels.Display(channel)}: игра запущена, PID {info.ProcessId}. Журнал: {info.LogPath}");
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
            _stable.Install.IsEnabled = false;
            _stable.Play.IsEnabled = false;
            _stable.Folder.IsEnabled = false;
            _test.Install.IsEnabled = false;
            _test.Play.IsEnabled = false;
            _test.Folder.IsEnabled = false;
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
