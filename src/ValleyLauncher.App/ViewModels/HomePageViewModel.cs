using System.Windows.Input;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.ViewModels;

/// <summary>
/// 主页：当前方案、游戏状态、启动入口。
/// 启动结果只写在这里的状态行里，不弹窗、不藏异常。
/// </summary>
public sealed class HomePageViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private readonly IGameLauncher _launcher;
    private readonly IGameLocator _locator;
    private readonly Func<ModScanResult> _scanSnapshot;

    private string _planName = "未命名方案";
    private string _planCountText = "0 个模组";
    private string _gameText = "游戏目录未设置";
    private string _modsText = "还没有扫描";
    private string _statusText = string.Empty;
    private bool _statusIsError;
    private bool _isGameRunning;
    private bool _hasIssues;
    private string _smapiText = "未检测到 SMAPI";

    public HomePageViewModel(
        AppSettings settings,
        IGameLauncher launcher,
        IGameLocator locator,
        Func<ModScanResult> scanSnapshot,
        Action? goIssues = null,
        Action? goMods = null,
        Action? goSettings = null,
        Action? goDiscover = null)
        : base("主页", "\uE80F", "我的山谷", string.Empty)
    {
        _settings = settings;
        _launcher = launcher;
        _locator = locator;
        _scanSnapshot = scanSnapshot;

        LaunchCommand = new RelayCommand(() => Launch(useSmapi: true));
        LaunchVanillaCommand = new RelayCommand(() => Launch(useSmapi: false));
        ShowIssuesCommand = new RelayCommand(() => goIssues?.Invoke());
        ManageModsCommand = new RelayCommand(() => goMods?.Invoke());
        OpenSettingsCommand = new RelayCommand(() => goSettings?.Invoke());
        DiscoverCommand = new RelayCommand(() => goDiscover?.Invoke());
    }

    public ICommand LaunchCommand { get; }

    public ICommand LaunchVanillaCommand { get; }

    public ICommand ShowIssuesCommand { get; }

    public ICommand ManageModsCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand DiscoverCommand { get; }
    public int TotalCount => _scanSnapshot().Count;
    public int EnabledCount => _scanSnapshot().EnabledCount;
    public int DisabledCount => _scanSnapshot().DisabledCount;
    public int IssueCount => _scanSnapshot().IssueCount;
    public string SmapiText => _smapiText;

    public string PlanName
    {
        get => _planName;
        private set => Set(ref _planName, value);
    }

    public string PlanCountText
    {
        get => _planCountText;
        private set => Set(ref _planCountText, value);
    }

    public string GameText
    {
        get => _gameText;
        private set => Set(ref _gameText, value);
    }

    public string ModsText
    {
        get => _modsText;
        private set => Set(ref _modsText, value);
    }

    private string _displayStatusText = string.Empty;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (Set(ref _statusText, value) && !string.IsNullOrEmpty(value))
            {
                _displayStatusText = value;
                Raise(nameof(DisplayStatusText));
            }
        }
    }

    public string DisplayStatusText => _displayStatusText;

    public bool StatusIsError
    {
        get => _statusIsError;
        private set => Set(ref _statusIsError, value);
    }

    private bool _needsGamePath;
    public bool NeedsGamePath
    {
        get => _needsGamePath;
        private set => Set(ref _needsGamePath, value);
    }

    public bool HasStatus => !string.IsNullOrEmpty(StatusText);

    public bool IsGameRunning
    {
        get => _isGameRunning;
        private set => Set(ref _isGameRunning, value);
    }

    public bool HasIssues
    {
        get => _hasIssues;
        private set => Set(ref _hasIssues, value);
    }

    /// <summary>Shell 在切到主页、扫描完模组、切换方案之后调用。</summary>
    internal void RefreshMods(string planName, int planCount)
    {
        PlanName = planName;
        PlanCountText = $"{planCount} 个模组";
        var mods = _scanSnapshot();
        ModsText = mods.Mods.Count == 0
            ? "还没有扫描到模组"
            : $"{mods.Count} 个模组 · {mods.EnabledCount} 启用 · {mods.IssueCount} 异常";

        HasIssues = mods.IssueCount > 0;
        Raise(nameof(TotalCount));
        Raise(nameof(EnabledCount));
        Raise(nameof(DisabledCount));
        Raise(nameof(IssueCount));
    }

    private int _refreshVersion;

    public void Refresh(string planName, int planCount)
    {
        _refreshVersion++;
        RefreshMods(planName, planCount);

        var game = _locator.Inspect(_settings.GamePath);
        ApplyGameState(game, _launcher.IsRunning(game));
    }

    /// <summary>切回主页时把目录探测和进程检查挪到后台线程，不阻塞切页动画。</summary>
    internal async Task RefreshAsync(string planName, int planCount)
    {
        var version = ++_refreshVersion;
        RefreshMods(planName, planCount);
        var path = _settings.GamePath;

        (GameInstallation Game, bool Running) result;
        try
        {
            result = await Task.Run(() =>
            {
                var game = _locator.Inspect(path);
                return (game, _launcher.IsRunning(game));
            });
        }
        catch
        {
            return;
        }

        if (version != _refreshVersion) return;
        ApplyGameState(result.Game, result.Running);
    }

    private void ApplyGameState(GameInstallation game, bool running)
    {
        if (NeedsGamePath && game.IsValid)
        {
            NeedsGamePath = false;
            StatusText = string.Empty;
        }
        GameText = game.IsValid
            ? $"游戏 {game.GameVersion ?? "版本未知"}"
            : "游戏目录未设置";
        _smapiText = game.HasSmapi ? $"SMAPI {game.SmapiVersion ?? "版本未知"}" : "未检测到 SMAPI";
        Raise(nameof(SmapiText));

        IsGameRunning = running;
        if (!IsGameRunning && (StatusText == "游戏正在运行。" || StatusText.StartsWith("已启动 ")))
            StatusText = string.Empty;
        if (IsGameRunning)
        {
            StatusText = "游戏正在运行。";
            StatusIsError = false;
        }

        Raise(nameof(HasStatus));
    }

    internal Func<bool>? ImportInProgress { get; set; }

    private void Launch(bool useSmapi)
    {
        if (ImportInProgress?.Invoke() == true)
        {
            StatusText = "正在安装模组，请在完成后启动游戏。";
            StatusIsError = true;
            Raise(nameof(HasStatus));
            return;
        }
        var game = _locator.Inspect(_settings.GamePath);
        var outcome = _launcher.Launch(game, useSmapi);

        NeedsGamePath = outcome.Status == LaunchStatus.NotFound && !game.IsValid;
        StatusText = outcome.Message;
        StatusIsError = !outcome.IsSuccess;
        IsGameRunning = outcome.IsSuccess;
        Raise(nameof(HasStatus));
    }
}
