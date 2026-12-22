using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ValleyLauncher.App.Theme;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.ViewModels;

public abstract class PageViewModel : ObservableObject
{
    protected PageViewModel(string navTitle, string icon, string title, string subtitle)
    {
        NavTitle = navTitle;
        Icon = icon;
        Title = title;
        Subtitle = subtitle;
    }

    /// <summary>侧栏里显示的名字。</summary>
    public string NavTitle { get; }

    /// <summary>Segoe MDL2 Assets 字形。</summary>
    public string Icon { get; }

    public string Title { get; }

    public string Subtitle { get; }

    /// <summary>侧栏徽标数字；没有徽标时为 0。</summary>
    public virtual int BadgeCount => 0;

    public virtual bool HasBadge => BadgeCount > 0;
}



public sealed class ModsPageViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private readonly IModScanner _scanner;
    private readonly IModEnabler _enabler;
    private readonly IModInstaller _installer;
    private InstallPlan? _pendingPlan;
    internal Func<string?>? CheckGame { get; set; }
    internal Func<bool>? IsRunning { get; set; }

    internal bool CheckTarget(out string? error, bool write = true, InstallPlan? plan = null)
    {
        error = CheckGame?.Invoke();
        if (error is null && (IsScanning || !Directory.Exists(_settings.ModsPath) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_settings.ModsPath)),
                Path.TrimEndingDirectorySeparator(_result.ModsPath), StringComparison.OrdinalIgnoreCase)))
            error = "模组目录不可用或已更改，请重新选择游戏目录并扫描。";
        if (error is null && write && IsRunning?.Invoke() == true)
            error = "游戏正在运行。请退出游戏后再调整模组或安装，已下载的文件会保留。";
        if (error is null && write && !ReferenceEquals(plan, _pendingPlan))
            error = "安装预览正在使用或已过期，请关闭后重新预览。";
        if (error is null) return true;
        ShowFailure(error);
        return false;
    }

    internal void ResetDirectory()
    {
        CancelImportSafely();
        foreach (var row in Rows) row.PropertyChanged -= RowPropertyChanged;
        Rows.Clear();
        _query = "";
        _filterIndex = 0;
        Raise(nameof(Query));
        Raise(nameof(ShowSearchHint));
        Raise(nameof(FilterIndex));
        ActionMessage = null;
        ActionFailed = false;
        Scan();
    }

    private ModScanResult _result = ModScanResult.Empty(string.Empty);
    private string _query = string.Empty;
    private int _filterIndex;
    private bool _isScanning;
    private string? _actionMessage;
    private bool _actionFailed;

    public ModsPageViewModel(AppSettings settings, IModScanner scanner, IModEnabler enabler, IModInstaller installer)
        : base("我的模组", "\uE8F1", "我的模组", "已安装模组的列表、启停、安装与问题检查。")
    {
        _settings = settings;
        _scanner = scanner;
        _enabler = enabler;
        _installer = installer;
        RescanCommand = new RelayCommand(Scan);
        ClearFilterCommand = new RelayCommand(() =>
        {
            Query = string.Empty;
            FilterIndex = 0;
        });
        EnableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(true), () => SelectedCount > 0);
        DisableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(false), () => SelectedCount > 0);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedCount > 0);
        DismissMessageCommand = new RelayCommand(() => { ActionMessage = null; });
    }

    public ObservableCollection<ModRowViewModel> Rows { get; } = [];

    public RelayCommand RescanCommand { get; }

    public RelayCommand ClearFilterCommand { get; }

    public RelayCommand EnableSelectedCommand { get; }

    public RelayCommand DisableSelectedCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand DismissMessageCommand { get; }

    /// <summary>操作失败和安装、方案等操作的结果提示。</summary>
    public string? ActionMessage
    {
        get => _actionMessage;
        private set
        {
            if (Set(ref _actionMessage, value))
            {
                Raise(nameof(HasActionMessage));
            }
        }
    }

    public bool HasActionMessage => !string.IsNullOrEmpty(_actionMessage);

    /// <summary>提示条是否按"失败"样式显示。</summary>
    public bool ActionFailed
    {
        get => _actionFailed;
        private set => Set(ref _actionFailed, value);
    }

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    public bool HasSelection => SelectedCount > 0;

    public bool IsAllSelected
    {
        get => Rows.Count > 0 && Rows.All(r => r.IsSelected);
        set
        {
            var target = value;
            foreach (var row in Rows)
            {
                row.IsSelected = target;
            }

            RaiseSelectionChanged();
        }
    }

    private void RowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModRowViewModel.IsSelected))
        {
            RaiseSelectionChanged();
        }
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (Set(ref _isScanning, value))
            {
                Raise(nameof(IsEmpty));
            }
        }
    }

    public string Query
    {
        get => _query;
        set
        {
            if (Set(ref _query, value ?? string.Empty))
            {
                Raise(nameof(ShowSearchHint));
                RefreshRows();
            }
        }
    }

    /// <summary>搜索框为空时显示占位提示。</summary>
    public bool ShowSearchHint => string.IsNullOrEmpty(_query);

    /// <summary>筛选标签带上数量，扫描后重建。</summary>
    public ObservableCollection<string> FilterLabels { get; } = [];

    /// <summary>0 全部 / 1 已启用 / 2 已禁用 / 3 有问题。</summary>
    public int FilterIndex
    {
        get => _filterIndex;
        set
        {
            if (value >= 0 && Set(ref _filterIndex, value))
            {
                RefreshRows();
            }
        }
    }

    public string CountsText =>
        _result.Count == 0
            ? "还没有扫描到模组"
            : $"{_result.Count} 个模组 · {_result.EnabledCount} 启用 · {_result.DisabledCount} 禁用 · {_result.IssueCount} 需要处理";

    /// <summary>给主页读的当前扫描快照。</summary>
    public ModScanResult Snapshot() => _result;

    internal event Action? ScanCompleted;
    internal event Action<ModScanResult>? SwitchesChanged;
    internal event Action? InstallationCompleted;

    public string TotalLabel => _result.Count.ToString();

    public string EnabledLabel => _result.EnabledCount.ToString();

    public string DisabledLabel => _result.DisabledCount.ToString();

    public string IssueLabel => _result.IssueCount.ToString();

    public bool IsEmpty => !IsScanning && Rows.Count == 0;

    public string EmptyText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_settings.ModsPath))
            {
                return "还没有找到 Mods 目录，先去设置里选一下游戏路径。";
            }

            if (_result.Count == 0)
            {
                return $"Mods 目录里还没有模组。\n{_settings.ModsPath}\n把模组放进这个文件夹，然后点右上角「重新扫描」。";
            }

            return "没有符合条件的模组。";
        }
    }

    /// <summary>手动扫描、安装、切换目录和应用方案都从磁盘重新读取完整快照。</summary>
    public void Scan() => Scan(null, false);

    private void Scan(IReadOnlyCollection<ScannedMod>? toggled, bool enabled)
    {
        IsScanning = true;
        try
        {
            _result = toggled is { Count: > 0 }
                ? _scanner.RefreshSwitches(_result, toggled, enabled)
                : _scanner.Scan(_settings.ModsPath);
        }
        finally
        {
            IsScanning = false;
        }

        Raise(nameof(CountsText));
        Raise(nameof(TotalLabel));
        Raise(nameof(EnabledLabel));
        Raise(nameof(DisabledLabel));
        Raise(nameof(IssueLabel));
        Raise(nameof(EmptyText));
        RebuildFilterLabels();
        Raise(nameof(FilterIndex));
        RefreshRows();
        if (toggled is { Count: > 0 }) SwitchesChanged?.Invoke(_result);
        ScanCompleted?.Invoke();
    }

    private void RebuildFilterLabels()
    {
        string[] labels = [$"全部 {_result.Count}", $"已启用 {_result.EnabledCount}",
            $"已禁用 {_result.DisabledCount}", $"有问题 {_result.IssueCount}"];
        for (var i = 0; i < labels.Length; i++)
        {
            if (i >= FilterLabels.Count) FilterLabels.Add(labels[i]);
            else if (FilterLabels[i] != labels[i]) FilterLabels[i] = labels[i];
        }
    }

    // 禁用只改变最后一级目录前的点，不能因此改变排序或重建列表项。
    private static string StablePath(ScannedMod mod) =>
        Path.Combine(Path.GetDirectoryName(mod.FolderPath) ?? "", Path.GetFileName(mod.FolderPath).TrimStart('.'));

    private static string SortName(ScannedMod mod) => string.IsNullOrWhiteSpace(mod.Manifest?.Name)
        ? mod.DisplayName.TrimStart('.') : mod.DisplayName;

    private void RefreshRows()
    {
        IEnumerable<ScannedMod> source = _result.Mods;

        source = _filterIndex switch
        {
            1 => source.Where(m => !m.IsDisabled),
            2 => source.Where(m => m.IsDisabled),
            3 => source.Where(m => m.HasIssue),
            _ => source
        };

        if (!string.IsNullOrWhiteSpace(_query))
        {
            var q = _query.Trim();
            source = source.Where(m =>
                m.DisplayName.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                m.Author.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                m.UniqueId.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        // 扫描器仍为安装和冲突检查优先返回启用项。这里单独按名称排，重名用 ID 和路径区分。
        var ordered = source.OrderBy(SortName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(m => m.UniqueId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(StablePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.FolderPath, StringComparer.OrdinalIgnoreCase);
        var available = Rows.ToLookup(row => StablePath(row.Mod), StringComparer.OrdinalIgnoreCase);
        var target = new List<ModRowViewModel>();
        var kept = new HashSet<ModRowViewModel>();
        foreach (var mod in ordered)
        {
            var candidates = available[StablePath(mod)];
            var row = candidates.FirstOrDefault(x => string.Equals(x.Mod.FolderPath, mod.FolderPath,
                StringComparison.OrdinalIgnoreCase)) ?? (candidates.Count() == 1 ? candidates.First() : null);
            if (row is null || kept.Contains(row) ||
                !string.Equals(row.Mod.UniqueId, mod.UniqueId, StringComparison.OrdinalIgnoreCase))
            {
                row = new ModRowViewModel(mod, ToggleRow);
                row.PropertyChanged += RowPropertyChanged;
            }
            else row.Update(mod);
            kept.Add(row);
            target.Add(row);
        }

        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (kept.Contains(Rows[i])) continue;
            Rows[i].PropertyChanged -= RowPropertyChanged;
            Rows.RemoveAt(i);
        }
        for (var i = 0; i < target.Count; i++)
        {
            if (i < Rows.Count && Rows[i] == target[i]) continue;
            var index = available.Contains(StablePath(target[i].Mod)) ? Rows.IndexOf(target[i]) : -1;
            if (index >= 0) Rows.Move(index, i);
            else Rows.Insert(i, target[i]);
        }

        Raise(nameof(IsEmpty));
        Raise(nameof(EmptyText));
        RaiseSelectionChanged();
    }

    /// <summary>行的启停开关：执行重命名，成功就重扫，失败把原因显示出来。</summary>
    private bool ToggleRow(ModRowViewModel row, bool enabled)
    {
        if (!Rows.Contains(row))
        {
            ShowFailure("这条记录已经过期，请在新列表中操作。");
            return false;
        }
        if (!CheckTarget(out _)) return false;
        if (_enabler.TrySetEnabled(row.Mod, enabled, out var error))
        {
            FinishToggle(null, [row.Mod], enabled);
            return true;
        }

        ActionFailed = true;
        ActionMessage = error ?? "切换失败。";
        return false;
    }

    private void SetSelectedEnabled(bool enabled)
    {
        var targets = Rows.Where(r => r.IsSelected).ToList();
        if (targets.Count == 0 || !CheckTarget(out _))
        {
            return;
        }

        var done = 0;
        var changed = new List<ScannedMod>();
        var failures = new List<string>();
        foreach (var row in targets)
        {
            if (row.IsEnabled == enabled) { done++; continue; }
            if (_enabler.TrySetEnabled(row.Mod, enabled, out var error))
            {
                done++;
                changed.Add(row.Mod);
            }
            else
            {
                failures.Add($"{row.Name}：{error}");
            }
        }

        var verb = enabled ? "启用" : "禁用";
        FinishToggle(failures.Count == 0 ? null : $"已{verb} {done} 个，{failures.Count} 个失败 —— {failures[0]}", changed, enabled);
    }

    private void FinishToggle(string? failure, IReadOnlyCollection<ScannedMod> changed, bool enabled)
    {
        ActionFailed = failure is not null;
        ActionMessage = failure;
        if (changed.Count > 0) Scan(changed, enabled);
    }

    private void ClearSelection()
    {
        foreach (var row in Rows)
        {
            row.IsSelected = false;
        }

        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        Raise(nameof(SelectedCount));
        Raise(nameof(HasSelection));
        Raise(nameof(IsAllSelected));
        EnableSelectedCommand.RaiseCanExecuteChanged();
        DisableSelectedCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
    }

    /// <summary>重扫一次但保留刚设置的提示文字。</summary>
    private void ScanKeepingMessage()
    {
        var message = ActionMessage;
        var failed = ActionFailed;
        Scan();
        ActionMessage = message;
        ActionFailed = failed;
    }

    // ── 导入安装 ─────────────────────────────────────────────

    /// <summary>界面上要显示一条失败提示（导入过程中出意外时也用这个）。</summary>
    public void ShowFailure(string message)
    {
        ActionFailed = true;
        ActionMessage = message;
    }

    /// <summary>界面上要显示一条普通提示（比如切换方案之后）。</summary>
    public void ShowMessage(string message)
    {
        ActionFailed = false;
        ActionMessage = message;
    }

    /// <summary>解压完但还没写入时，把暂存区清掉；本身不该抛异常。</summary>
    public void CancelImportSafely()
    {
        if (_pendingPlan is not { } plan)
        {
            return;
        }

        _pendingPlan = null;

        try
        {
            _installer.Discard(plan);
        }
        catch
        {
            // 清不掉暂存区不影响主流程，最多留点垃圾。
        }
    }

    /// <summary>解压 + 生成安装计划。失败时返回 null，并把这个原因显示在提示条上。</summary>
    public InstallPlan? PrepareImport(IReadOnlyList<string> archives, out string? error)
    {
        if (archives.Count == 0)
        {
            error = "没有选中任何压缩包。";
            return null;
        }

        if (!CheckTarget(out error)) return null;
        var plan = _installer.CreatePlan(_settings.ModsPath ?? string.Empty, archives, out error);
        if (plan is null)
        {
            ActionFailed = true;
            ActionMessage = error ?? "没能从压缩包里读出模组。";
            return null;
        }

        _pendingPlan = plan;
        return plan;
    }

    public InstallResult ApplyImport(InstallPlan plan)
    {
        if (!CheckTarget(out var error, plan: plan) ||
            !string.Equals(plan.ModsPath, _settings.ModsPath, StringComparison.OrdinalIgnoreCase))
        {
            CancelImport(plan);
            ShowFailure(error ?? "安装目录已更改，请重新预览。");
            return new InstallResult { Status = InstallStatus.Failed, Errors = [ActionMessage!] };
        }

        InstallResult result;
        try
        {
            result = _installer.Execute(plan);
            _pendingPlan = null;
        }
        catch
        {
            CancelImportSafely();
            throw;
        }
        ActionFailed = !result.Success;
        ActionMessage = result.Summary;
        if (result.Warnings.Count > 0 && !result.Success)
            ActionMessage += " " + result.Warnings[0];
        ScanKeepingMessage();
        InstallationCompleted?.Invoke();
        return result;
    }

    public void CancelImport(InstallPlan plan)
    {
        if (ReferenceEquals(plan, _pendingPlan)) CancelImportSafely();
    }
}

public sealed partial class TasksPageViewModel : PageViewModel
{
    private readonly string _dataDirectory;
    private readonly Func<string?> _gamePath;
    private readonly AppSettings _settings;

    public TasksPageViewModel(string dataDirectory, Func<string?> gamePath, AppSettings settings)
        : base("任务记录", "\uE896", "任务记录", "回看模组安装和游戏启动的记录。")
    {
        _dataDirectory = dataDirectory;
        _gamePath = gamePath;
        _settings = settings;
        RefreshCommand = new RelayCommand(Refresh);
        Refresh();
    }

    public RelayCommand RefreshCommand { get; }

    public ObservableCollection<TaskRow> Installs { get; } = new();

    public ObservableCollection<TaskRow> Launches { get; } = new();

    public string InstallEmptyText => "还没有安装记录。";

    public string LaunchEmptyText => "还没有启动记录。";

    public bool HasInstalls => Installs.Count > 0;

    public bool HasLaunches => Launches.Count > 0;

    public void Refresh()
    {
        try
        {
            LoadInstalls();
            LoadLaunches();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            QueueMessageIsError = true;
            QueueMessage = "记录暂时无法读取，请稍后刷新。";
        }
    }

    private void LoadInstalls()
    {
        Installs.Clear();

        var game = _gamePath();
        if (string.IsNullOrEmpty(game))
        {
            Raise(nameof(HasInstalls));
            return;
        }

        var root = Path.Combine(game, "ValleyLauncherBackups");
        if (!Directory.Exists(root))
        {
            Raise(nameof(HasInstalls));
            return;
        }

        foreach (var dir in Directory.GetDirectories(root)
            .Where(d => !Path.GetFileName(d).StartsWith('.'))
            .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Take(12))
        {
            var log = Path.Combine(dir, "install.log");
            var lines = File.Exists(log) ? File.ReadAllLines(log) : [];
            var wrote = lines.Count(l => l.StartsWith("安装 ") || l.StartsWith("更新 "));
            var failed = lines.Count(l => l.StartsWith("失败："));
            var skipped = lines.Count(l => l.StartsWith("跳过 "));
            var name = Path.GetFileName(dir);
            var time = name.Length >= 15 && DateTime.TryParseExact(name[..15], "yyyyMMdd-HHmmss",
                null, System.Globalization.DateTimeStyles.None, out var stamp) ? stamp.ToString("yyyy-MM-dd HH:mm:ss") : name;
            var result = lines.Length == 0 ? "未找到完整日志" :
                failed + skipped == 0 ? "安装完成" : $"失败 {failed} 个，跳过 {skipped} 个";
            Installs.Add(new TaskRow(time, $"写入 {wrote} 个", result, wrote > 0 && failed + skipped == 0));
        }

        Raise(nameof(HasInstalls));
    }

    private void LoadLaunches()
    {
        Launches.Clear();

        var log = Path.Combine(_dataDirectory, "launch.log");
        if (!File.Exists(log))
        {
            Raise(nameof(HasLaunches));
            return;
        }

        var lines = File.ReadAllLines(log);
        foreach (var line in lines.TakeLast(12).Reverse())
        {
            var text = line.Trim();
            if (text.Length == 0)
            {
                continue;
            }

            // 日志格式：[2026-11-08 03:26:22] 已启动 StardewModdingAPI.exe（pid 19772）…
            var time = string.Empty;
            var body = text;
            if (text.StartsWith('['))
            {
                var close = text.IndexOf(']');
                if (close > 0)
                {
                    time = text[1..close].Trim();
                    body = text[(close + 1)..].Trim();
                }
            }

            var action = body switch
            {
                _ when body.StartsWith("已启动") => "启动",
                _ when body.StartsWith("启动前") => "日志整理",
                _ when body.StartsWith("游戏已经在运行") => "运行中",
                _ when body.StartsWith("拒绝启动") => "未启动",
                _ => "启动失败"
            };
            var ok = action is "启动" or "运行中" || action == "日志整理" && !body.Contains("（忽略）");
            Launches.Add(new TaskRow(time, action, body, ok));
        }

        Raise(nameof(HasLaunches));
    }
}

/// <summary>「任务记录」页里的一行：时间、动作、结果。</summary>
public sealed record TaskRow(string Time, string Action, string Result, bool Success);

public sealed record LaunchRow(string Time, string Action, string Detail, bool Success);

/// <summary>设置页：外观四个维度在这里切换，改动即时生效并写回 settings.json。</summary>
public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private readonly IThemeApplier _theme;
    private readonly Action _persist;
    private readonly Action _refresh;
    private readonly IGameLocator _locator;
    private readonly string _dataDirectory;
    private GameInstallation _game;
    private string? _logMessage;
    private string _gamePathText = string.Empty;

    public SettingsPageViewModel(AppSettings settings, IThemeApplier theme, Action persist, Action refresh, IGameLocator locator, string dataDirectory)
        : base("设置", "\uE713", "设置", "游戏、外观和高级选项，都在这里。")
    {
        _settings = settings;
        _theme = theme;
        _persist = persist;
        _refresh = refresh;
        _locator = locator;
        _dataDirectory = dataDirectory;

        BrowseGameCommand = new RelayCommand(BrowseGame);
        AutoDetectGameCommand = new RelayCommand(AutoDetectGame);

        // 先把游戏目录读出来，后面的命令 lambda 才能安全引用 _game。
        _game = InspectOrAutoDetect();
        _gamePathText = GamePath;

        ApplyGamePathCommand = new RelayCommand(ApplyGamePath, () => _gamePathText.Trim().Length > 0);
        CheckSmapiUpdateCommand = new RelayCommand(() => CheckSmapiUpdate());
        RefreshLaunchRecordsCommand = new RelayCommand(RefreshLaunchRecords);
        RefreshLaunchRecords();

        OpenModsFolderCommand = new RelayCommand(() => OpenFolder(_game.ModsPath ?? string.Empty));
        OpenBackupFolderCommand = new RelayCommand(() => OpenFolder(BackupPath));
        OpenAppLogCommand = new RelayCommand(() => OpenLog(Path.Combine(_dataDirectory, "launch.log"), "启动日志"));
        OpenSmapiLogCommand = new RelayCommand(() => OpenLog(SmapiLogPath, "SMAPI 日志"));
    }

    public RelayCommand BrowseGameCommand { get; }

    public RelayCommand AutoDetectGameCommand { get; }

    public GameInstallation Game => _game;

    // ── 游戏目录 ───────────────────────────────────────────
    public string GamePath => _game.IsValid ? _game.GamePath! : "（尚未选择星露谷目录）";

    public string ModsPath => _game.ModsPath ?? "（游戏目录下没有 Mods 文件夹）";

    public string GameStatusText => _game.IsValid
        ? $"游戏 {_game.GameVersion ?? "版本未知"}" + (_game.ModsPath is null ? " · 没有 Mods 目录" : " · 找到 Mods 目录")
        : _game.Error ?? "未找到游戏";

    public string SmapiStatusText => _game.HasSmapi
        ? $"SMAPI {_game.SmapiVersion ?? "版本未知"}"
        : "未检测到 SMAPI";

    public bool HasSmapi => _game.HasSmapi;

    private GameInstallation InspectOrAutoDetect()
    {
        var known = _locator.Inspect(_settings.GamePath);
        if (known.IsValid)
        {
            // 游戏目录有效时，Mods 目录以游戏目录为准；设置里存的旧路径（比如指向别处的调试路径）会被纠正。
            if (!string.Equals(_settings.ModsPath, known.ModsPath, StringComparison.OrdinalIgnoreCase))
            {
                _settings.ModsPath = known.ModsPath;
                _persist();
            }

            return known;
        }

        var detected = _locator.AutoDetect();
        if (detected is not null)
        {
            _settings.GamePath = detected.GamePath;
            _settings.ModsPath = detected.ModsPath;
            _persist();
            return detected;
        }

        return known;
    }

    private void BrowseGame()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "选择 Stardew Valley 安装目录",
            Multiselect = false,
        };

        if (Directory.Exists(_settings.GamePath))
        {
            dialog.InitialDirectory = _settings.GamePath;
        }

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ApplyGame(dialog.FolderName);
    }

    private void AutoDetectGame()
    {
        if (_locator.AutoDetect() is not { } found)
        {
            LogMessage = "常见位置里没有找到，手动选一下吧。";
            return;
        }

        ApplyGame(found.GamePath!);
    }

    internal event Action? GameChanged;
    internal Func<string?>? PersistenceError { get; set; }
    internal Func<bool>? BeforeGameChange { get; set; }

    private void ApplyGame(string path)
    {
        var result = _locator.Inspect(path);
        if (!result.IsValid)
        {
            LogMessage = $"这个目录不能用：{result.Error}";
            return;
        }
        var oldGame = _settings.GamePath;
        var oldMods = _settings.ModsPath;
        var changed = !string.Equals(oldGame, result.GamePath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(oldMods, result.ModsPath, StringComparison.OrdinalIgnoreCase);
        if (changed && BeforeGameChange?.Invoke() == false)
        {
            RaiseGame();
            return;
        }

        _settings.GamePath = result.GamePath;
        _settings.ModsPath = result.ModsPath;
        _persist();
        if (PersistenceError?.Invoke() is { } error)
        {
            _settings.GamePath = oldGame;
            _settings.ModsPath = oldMods;
            RaiseGame();
            LogMessage = error;
            return;
        }

        _game = result;
        RaiseGame();
        if (changed) GameChanged?.Invoke();
        LogMessage = $"游戏目录已更新：{result.GamePath}";
    }

    private void RaiseGame()
    {
        _gamePathText = GamePath;
        Raise(nameof(Game));
        Raise(nameof(GamePath));
        Raise(nameof(GamePathText));
        Raise(nameof(ModsPath));
        Raise(nameof(GameStatusText));
        Raise(nameof(SmapiStatusText));
        Raise(nameof(HasSmapi));
        Raise(nameof(BackupPath));
    }

    // ── 游戏目录：可以直接手打路径 ───────────────────────────
    public string GamePathText
    {
        get => _gamePathText;
        set
        {
            if (_gamePathText == value)
            {
                return;
            }

            _gamePathText = value;
            Raise(nameof(GamePathText));
            ApplyGamePathCommand.RaiseCanExecuteChanged();
        }
    }

    public RelayCommand ApplyGamePathCommand { get; }

    private void ApplyGamePath()
    {
        var text = _gamePathText.Trim().Trim('"');
        if (text.Length == 0)
        {
            LogMessage = "先把游戏目录填上，比如 D:\\Steam\\steamapps\\common\\Stardew Valley";
            return;
        }

        if (!System.IO.Directory.Exists(text))
        {
            LogMessage = $"这个路径不存在：{text}";
            return;
        }

        ApplyGame(text);
    }

    // ── SMAPI 更新检查 ─────────────────────────────────────
    public RelayCommand CheckSmapiUpdateCommand { get; }

    private async void CheckSmapiUpdate()
    {
        LogMessage = "正在查询 SMAPI 最新版本…";
        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ValleyLauncher/0.1");
            var json = await http.GetStringAsync("https://api.github.com/repos/Pathoschild/SMAPI/releases/latest");
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            tag = tag?.TrimStart('v', 'V');

            if (string.IsNullOrWhiteSpace(tag))
            {
                LogMessage = "没能从 GitHub 读到最新版本号。";
                return;
            }

            var current = _game.SmapiVersion;
            if (current is not null)
            {
                if (SemanticVersion.TryParse(current, out var currentVer)
                    && SemanticVersion.TryParse(tag, out var latestVer))
                {
                    if (latestVer > currentVer)
                    {
                        LogMessage = $"SMAPI 有新版本：{tag}（本机 {current}）。去 smapi.io 下载新版覆盖即可。";
                    }
                    else if (currentVer > latestVer)
                    {
                        LogMessage = $"本机 SMAPI（{current}）已高于最新正式版（{tag}）。";
                    }
                    else
                    {
                        LogMessage = $"SMAPI 已是最新版本（{tag}）。";
                    }
                }
                else if (string.Equals(current, tag, StringComparison.OrdinalIgnoreCase))
                {
                    LogMessage = $"SMAPI 已是最新版本（{tag}）。";
                }
                else
                {
                    LogMessage = $"SMAPI 有新版本：{tag}（本机 {current}）。去 smapi.io 下载新版覆盖即可。";
                }
            }
            else
            {
                LogMessage = $"SMAPI 最新版本是 {tag}。";
            }
        }
        catch (Exception ex)
        {
            LogMessage = "检查更新失败（可能是没联网或被挡了）：" + ex.Message;
        }
    }

    // ── 启动记录（从 launch.log 读）────────────────────────
    public System.Collections.ObjectModel.ObservableCollection<LaunchRow> LaunchRecords { get; } = new();

    public RelayCommand RefreshLaunchRecordsCommand { get; }

    private void RefreshLaunchRecords()
    {
        LaunchRecords.Clear();
        var logPath = Path.Combine(_dataDirectory, "launch.log");
        if (!File.Exists(logPath))
        {
            return;
        }

        var lines = File.ReadAllLines(logPath);
        foreach (var line in lines.Reverse().Take(8))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var bracket = trimmed.IndexOf(']');
            var time = bracket > 0 ? trimmed[1..bracket] : trimmed;
            var body = bracket > 0 ? trimmed[(bracket + 1)..].Trim() : string.Empty;
            var ok = body.Contains("已启动", StringComparison.Ordinal);
            LaunchRecords.Add(new LaunchRow(time, ok ? "启动" : "失败", body, ok));
        }
    }

    // ── 布局 ───────────────────────────────────────────────
    public int LayoutIndex
    {
        get => (int)_settings.Layout;
        set
        {
            if (!Enum.IsDefined((LayoutKind)value) || value == (int)_settings.Layout)
            {
                return;
            }

            _settings.Layout = (LayoutKind)value;
            ApplyAndRaise(nameof(LayoutIndex));
        }
    }

    // ── 配色 ───────────────────────────────────────────────
    public int PaletteIndex
    {
        get => (int)_settings.Palette;
        set
        {
            if (!Enum.IsDefined((PaletteKind)value) || value == (int)_settings.Palette)
            {
                return;
            }

            _settings.Palette = (PaletteKind)value;
            ApplyAndRaise(nameof(PaletteIndex));
        }
    }

    // ── 深浅 ───────────────────────────────────────────────
    public int ThemeIndex
    {
        get => (int)_settings.Theme;
        set
        {
            if (value < 0 || value > 2 || value == (int)_settings.Theme)
            {
                return;
            }

            _settings.Theme = (AppearanceMode)value;
            ApplyAndRaise(nameof(ThemeIndex));
        }
    }

    // ── 背景 ───────────────────────────────────────────────
    public int BackgroundIndex
    {
        get => (int)_settings.Background;
        set
        {
            if (value < 0 || value > 1 || value == (int)_settings.Background)
            {
                return;
            }

            _settings.Background = (BackgroundMode)value;
            ApplyAndRaise(nameof(BackgroundIndex));
        }
    }


    // ── 侧边栏排版 ─────────────────────────────────────────
    /// <summary>
    /// 经典侧边栏：方案选择器 + 「工作空间」小标题回到左侧栏，
    /// 同时隐藏「我的模组」标题右边的方案胶囊，避免同一个功能出现两次。
    /// </summary>
    public bool ClassicSidebar
    {
        get => _settings.ClassicSidebar;
        set
        {
            if (_settings.ClassicSidebar == value)
            {
                return;
            }

            _settings.ClassicSidebar = value;
            _persist();
            _refresh();
            Raise(nameof(ClassicSidebar));
        }
    }

    // ── 目录与日志 ─────────────────────────────────────────
    /// <summary>备份/暂存都放在游戏目录下的这个文件夹。</summary>
    public string BackupPath => string.IsNullOrEmpty(_game.GamePath)
        ? "（还没设置游戏目录）"
        : Path.Combine(_game.GamePath, "ValleyLauncherBackups");

    public string DataPath => _dataDirectory;

    public string SmapiLogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "StardewValley", "ErrorLogs", "SMAPI-latest.txt");

    public RelayCommand OpenModsFolderCommand { get; }

    public RelayCommand OpenBackupFolderCommand { get; }

    public RelayCommand OpenAppLogCommand { get; }

    public RelayCommand OpenSmapiLogCommand { get; }

    public string? LogMessage
    {
        get => _logMessage;
        private set
        {
            if (Set(ref _logMessage, value))
            {
                Raise(nameof(HasLogMessage));
            }
        }
    }

    public bool HasLogMessage => !string.IsNullOrEmpty(LogMessage);

    private void OpenFolder(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            LogMessage = "这个目录还不存在，可能还没有装过模组或还没有设置游戏目录。";
            return;
        }

        Open(path);
        LogMessage = null;
    }

    private void OpenLog(string path, string what)
    {
        if (!File.Exists(path))
        {
            LogMessage = $"还没有 {what}，先去装一次模组或者启动一次游戏，它就会出现。";
            return;
        }

        Open(path);
        LogMessage = null;
    }

    private void Open(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            LogMessage = $"打不开：{ex.Message}";
        }
    }

    private void ApplyAndRaise(string property)
    {
        _theme.Apply();
        _persist();
        _refresh();
        Raise(property);
    }
}
