using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.App.Theme;
using ValleyLauncher.App.Views;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Core.Profiles;
using ValleyLauncher.Core.Theming;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.App.ViewModels;

/// <summary>主窗口的视图模型：左栏页面清单 + 当前页 + 主题接线。</summary>
public sealed partial class ShellViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly ThemeManager _theme;
    private readonly SettingsStore _store;
    private readonly IProfileService _profiles;
    private readonly IModScanner _scanner;
    private readonly DiscoverPageViewModel _discoverPage;
    private ProfileState _profileState;
    private PageViewModel _currentPage;

    public ShellViewModel(AppSettings settings, ThemeManager theme, SettingsStore store, IGameLocator gameLocator, IModScanner scanner, IModEnabler enabler, IModInstaller installer, IProfileService profiles, IGameLauncher launcher, NexusServices nexus)
    {
        _settings = settings;
        _theme = theme;
        _store = store;
        _profiles = profiles;
        _scanner = scanner;
        Nexus = nexus;
        _profileState = profiles.Load();

        // 旧版没有目录字段。自动探测切换到另一个游戏前先记住旧游戏的归属。
        if (!_profileState.IsNew && _profileState.ModsPath is null && !string.IsNullOrWhiteSpace(settings.ModsPath)
            && Path.IsPathFullyQualified(settings.ModsPath))
        {
            _profileState.ModsPath = Path.TrimEndingDirectorySeparator(settings.ModsPath);
            _legacyDirectory = true;
        }

        SettingsPage = new SettingsPageViewModel(settings, theme, Persist, RefreshShell, gameLocator, Path.GetDirectoryName(store.FilePath)!);
        TasksPage = new TasksPageViewModel(Path.GetDirectoryName(store.FilePath)!, () => SettingsPage.Game.GamePath, settings);
        SettingsPage.AttachNexus(nexus);
        TasksPage.AttachDownloads(nexus.Downloads);

        ModsPage = new ModsPageViewModel(settings, scanner, enabler, installer)
        {
            IsRunning = () => launcher.IsRunning(SettingsPage.Game),
            CheckGame = () =>
            {
                var current = gameLocator.Inspect(settings.GamePath);
                return current.IsValid && string.Equals(current.ModsPath, settings.ModsPath, StringComparison.OrdinalIgnoreCase)
                    ? null : "请先在设置中选择有效的游戏目录。";
            }
        };

        SettingsPage.PersistenceError = () => _persistError ?? store.LastError;
        SettingsPage.GameChanged += OnGameChanged;
        ModsPage.InstallationCompleted += TasksPage.Refresh;

        _discoverPage = new DiscoverPageViewModel(
            nexus,
            () => CurrentPage = SettingsPage,
            () => CurrentPage = TasksPage,
            OpenExternal,
            CurrentModScan,
            TasksPage.InstallQueuedDownloadAsync,
            () => settings.NxmAutoInstall);
        ModsPage.ScanCompleted += _discoverPage.RefreshLocalInstallation;
        HomePage = new HomePageViewModel(
            settings,
            launcher,
            gameLocator,
            () => ModsPage.Snapshot(),
            () =>
            {
                ModsPage.FilterIndex = 3;
                CurrentPage = ModsPage;
            },
            goMods: () => CurrentPage = ModsPage,
            goSettings: () => CurrentPage = SettingsPage,
            goDiscover: () => CurrentPage = _discoverPage);

        PrimaryPages = new ObservableCollection<PageViewModel>
        {
            HomePage,
            _discoverPage,
            ModsPage,
            TasksPage,
        };

        SettingsPages = new ObservableCollection<PageViewModel> { SettingsPage };

        _currentPage = PrimaryPages[0];

        GameVersion = "1.6.15";
        SmapiVersion = "4.0.8";

        // 路径来自自动探测（已写回 settings），这里直接开扫。
        ModsPage.Scan();

        Profiles = new ObservableCollection<ModProfile>(_profileState.Profiles);

        NewProfileCommand = new RelayCommand(CreateProfileFromPrompt);
        DuplicateProfileCommand = new RelayCommand(DuplicateActiveProfile);
        RenameProfileCommand = new RelayCommand(RenameActiveProfile);
        DeleteProfileCommand = new RelayCommand(DeleteActiveProfile, () => _profileState.Profiles.Count > 1);
        CaptureProfileCommand = new RelayCommand(CaptureActiveProfile);

        InitializeProfiles();
        ModsPage.SwitchesChanged += SaveSwitches;
        ModsPage.ScanCompleted += RefreshPlanHeader;
        SettingsPage.BeforeGameChange = BindLegacyDirectory;
    }

    public ModsPageViewModel ModsPage { get; }

    public HomePageViewModel HomePage { get; }

    public ObservableCollection<PageViewModel> PrimaryPages { get; }

    public ObservableCollection<PageViewModel> SettingsPages { get; }

    public SettingsPageViewModel SettingsPage { get; }

    public TasksPageViewModel TasksPage { get; }

    public NexusServices Nexus { get; }

    public DiscoverPageViewModel DiscoverPage => _discoverPage;

    public bool IsJournalLayout => _settings.Layout == LayoutKind.Journal;

    /// <summary>
    /// 经典侧边栏：方案选择器和「工作空间」小标题回到左侧栏。
    /// 默认关闭，此时「我的模组」标题右边显示方案选择器。
    /// </summary>
    public bool IsClassicSidebar => _settings.ClassicSidebar;

    /// <summary>
    /// 「我的模组」标题右边的方案选择器只在山谷手册布局、且没开经典侧边栏时出现；
    /// 窗格/纸页布局的方案按钮一直在左侧栏，避免重复。
    /// </summary>
    public bool ShowPlanPill => IsJournalLayout && !_settings.ClassicSidebar;

    /// <summary>收到 nxm 时是否把窗口切到前台。</summary>
    public bool NxmBringToFront => _settings.NxmBringToFront;

    internal Action<Action>? ScheduleRefresh { get; set; }
    private int _navigationVersion;

    public PageViewModel CurrentPage
    {
        get => _currentPage;
        set
        {
            if (!Set(ref _currentPage, value))
            {
                return;
            }

            Raise(nameof(PrimarySelection));
            Raise(nameof(SettingsSelection));

            var version = ++_navigationVersion;
            if (ScheduleRefresh is null) RefreshPage(value);
            else ScheduleRefresh(() =>
            {
                if (_navigationVersion == version && CurrentPage == value) RefreshPage(value);
            });
        }
    }

    private void RefreshPage(PageViewModel page)
    {
        switch (page)
        {
            case HomePageViewModel: RefreshHome(); break;
            case DiscoverPageViewModel discover: discover.OnNavigatedTo(); break;
            case SettingsPageViewModel settings: settings.OnNavigatedTo(); break;
            case TasksPageViewModel tasks: tasks.OnNavigatedTo(); break;
        }
    }

    /// <summary>请求主窗口切回前台（nxm 授权后、自动下载完成时）。</summary>
    public event Action? BringToFrontRequested;

    /// <summary>把一条 nxm:// 链接交给发现页；无论窗口当前在哪一页都切过去。</summary>
    public void HandleNxmLink(NxmLink link)
    {
        CurrentPage = _discoverPage;
        _ = HandleNxmLinkAsync(link);
    }

    private async Task HandleNxmLinkAsync(NxmLink link)
    {
        await _discoverPage.OpenNxmAsync(link, _settings.NxmAutoInstall);

        if (_settings.NxmBringToFront)
        {
            BringToFrontRequested?.Invoke();
        }
    }

    private static void OpenExternal(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Opening a browser can fail; the button simply does nothing.
        }
    }

    /// <summary>主导航的选中项；在设置页时返回 null，让主导航没有高亮。</summary>
    public PageViewModel? PrimarySelection
    {
        get => _currentPage is SettingsPageViewModel ? null : _currentPage;
        set
        {
            if (value is not null)
            {
                CurrentPage = value;
            }
        }
    }

    /// <summary>底部「设置」的选中项；不在设置页时为 null。</summary>
    public PageViewModel? SettingsSelection
    {
        get => _currentPage is SettingsPageViewModel ? _currentPage : null;
        set
        {
            if (value is not null)
            {
                CurrentPage = value;
            }
        }
    }

    public string PlanName => _profileState.Active?.Name ?? "未命名方案";

    public int PlanCount => _profileState.Active?.Enabled.Count ?? 0;

    /// <summary>主页把方案名 / 模组统计 / 运行状态一起刷新。</summary>
    private void RefreshHome() => HomePage.Refresh(PlanName, PlanCount);

    public string GameVersion { get; }

    public string SmapiVersion { get; }

    /// <summary>侧栏方案下拉绑定的清单。</summary>
    public ObservableCollection<ModProfile> Profiles { get; }

    public ModProfile? ActiveProfile => _profileState.Active;

    public RelayCommand NewProfileCommand { get; }

    public RelayCommand DuplicateProfileCommand { get; }

    public RelayCommand RenameProfileCommand { get; }

    public RelayCommand DeleteProfileCommand { get; }

    public RelayCommand CaptureProfileCommand { get; }

    /// <summary>设置页改完外观后调一次，让绑定重新取一次值。</summary>
    private void RefreshShell()
    {
        Raise(nameof(IsJournalLayout));
        Raise(nameof(IsClassicSidebar));
        Raise(nameof(ShowPlanPill));
        Raise(nameof(CurrentPage));
    }

    private ModScanResult? CurrentModScan()
    {
        var scan = ModsPage.Snapshot();
        var path = _settings.ModsPath;
        return SettingsPage.Game.IsValid && Directory.Exists(path) && string.Equals(
            Path.TrimEndingDirectorySeparator(scan.ModsPath),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            StringComparison.OrdinalIgnoreCase)
                ? scan
                : null;
    }

    private string? _persistError;

    private void Persist()
    {
        _persistError = null;
        try
        {
            _store.Save(_settings);
        }
        catch (Exception ex)
        {
            _persistError = $"设置未保存。{ex.Message}";
        }
    }
}
