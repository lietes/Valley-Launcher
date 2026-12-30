using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using ValleyLauncher.App.Theme;
using ValleyLauncher.Core.Game;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Core.Theming;
using ValleyLauncher.Infrastructure.Game;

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



public sealed partial class ModsPageViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private readonly IModScanner _scanner;
    private readonly IModEnabler _enabler;
    private readonly IModInstaller _installer;
    private readonly IModDeleter _deleter;
    public bool IsImportBusy { get; private set; }
    internal Func<string?>? CheckGame { get; set; }
    internal Func<bool>? IsRunning { get; set; }
    internal Func<string?>? SmapiVersion { get; set; }
    internal ModScanResult ReadScan() => _scanner.Scan(_settings.ModsPath, smapiVersion: SmapiVersion?.Invoke());
    internal Func<MissingModRowViewModel, Task>? DownloadMissingModAsync { get; set; }
    internal Action<MissingModRowViewModel>? InspectMissingMod { get; set; }
    internal Action<string>? RemoveMissingMod { get; set; }
    internal Action? RemoveAllMissingMods { get; set; }
    internal Func<IReadOnlyList<ScannedMod>, bool>? ConfirmPermanentDelete { get; set; }
    internal Func<IReadOnlyList<ModSourceRecord>>? LoadModSources { get; set; }
    internal ModSourceIndex SourceIndex { get; } = new();
    internal Action<long>? OpenModInDiscover { get; set; }
    internal Action<string>? OpenFolderPath { get; set; }
    internal Func<long, CancellationToken, Task<string?>>? FetchLatestModVersion { get; set; }
    internal Func<IReadOnlyCollection<long>, CancellationToken, Task<IReadOnlyDictionary<long, string>>>? FetchLatestModVersionsBatch { get; set; }

    private static readonly TimeSpan ModUpdateCacheTtl = TimeSpan.FromMinutes(10);
    private readonly Dictionary<long, (string? Version, DateTimeOffset CheckedAt)> _modUpdateCache = new();
    private CancellationTokenSource? _modInfoUpdateCts;
    private CancellationTokenSource? _batchUpdateCts;

    public TasksPageViewModel? TasksPage { get; internal set; }

    internal bool CheckTarget(out string? error, bool write = true, bool completingImport = false)
    {
        error = IsImportBusy && !completingImport ? "正在处理安装，请稍后再试。" : CheckGame?.Invoke();
        if (error is null && (IsScanning || !Directory.Exists(_settings.ModsPath) ||
            !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(_settings.ModsPath)),
                Path.TrimEndingDirectorySeparator(_result.ModsPath), StringComparison.OrdinalIgnoreCase)))
            error = "模组目录不可用或已更改，请重新选择游戏目录并扫描。";
        if (error is null && write && IsRunning?.Invoke() == true)
            error = "游戏正在运行。请退出游戏后再调整模组或安装，已下载的文件会保留。";
        if (error is null) return true;
        ShowFailure(error);
        return false;
    }

    internal void ResetDirectory()
    {
        foreach (var row in Rows) row.PropertyChanged -= RowPropertyChanged;
        Rows.Clear();
        _expanded.Clear();
        _collapsedMatches.Clear();
        _query = "";
        _filterIndex = 0;
        Raise(nameof(Query));
        Raise(nameof(ShowSearchHint));
        Raise(nameof(FilterIndex));
        ActionMessage = null;
        ActionFailed = false;
        ActiveModInfo = null;
        IsMissingModsVisible = false;
        MissingViewMessage = null;
        MissingViewMessageIsError = false;
        Scan();
    }

    private ModScanResult _result = ModScanResult.Empty(string.Empty);
    private HashSet<string> _duplicateNames = [];
    private string _query = string.Empty;
    private int _filterIndex;
    private bool _isScanning;
    private string? _actionMessage;
    private bool _actionFailed;
    private ModInfoModalViewModel? _activeModInfo;
    private string _missingModsPlanName = string.Empty;
    private string? _missingModsPlanId;
    private bool _isMissingModsVisible;
    private string? _missingViewMessage;
    private string _displayMissingViewMessage = string.Empty;
    private bool _missingViewMessageIsError;
    private string _actionBarTone = "accent";
    private int _displaySelectedCount = 1;
    private string _displayActionMessage = string.Empty;
    private string _displayMissingSummary = string.Empty;
    private bool _showSelectionInBar;
    private bool _showMissingButtonInBar;
    private bool _showMissingSummaryInBar;
    private bool _showMessageInBar;

    public ModsPageViewModel(
        AppSettings settings,
        IModScanner scanner,
        IModEnabler enabler,
        IModInstaller installer,
        IModDeleter? deleter = null)
        : base("我的模组", "\uE8F1", "我的模组", "已安装模组的列表、启停、安装与问题检查。")
    {
        _settings = settings;
        _scanner = scanner;
        _enabler = enabler;
        _installer = installer;
        _deleter = deleter ?? new ValleyLauncher.Infrastructure.Mods.ModDeleter();
        ToggleFolderCommand = new RelayCommand<ModFolderRow>(ToggleFolder);
        ToggleAllFoldersCommand = new RelayCommand(ToggleAllFolders);
        OpenFolderRowCommand = new RelayCommand<ModFolderRow>(OpenFolderRow, f => f is not null);
        RenameFolderCommand = new RelayCommand<ModFolderRow>(RenameFolder, f => f is not null);
        DeleteFolderCommand = new RelayCommand<ModFolderRow>(DeleteFolder, f => f is not null);
        RescanCommand = new RelayCommand(() =>
        {
            _modUpdateCache.Clear();
            Scan();
        });
        OpenModsFolderCommand = new RelayCommand(() =>
        {
            if (OpenModsFolder?.Invoke() is { Length: > 0 } error)
            {
                ShowFailure(error);
            }
        });
        ClearFilterCommand = new RelayCommand(() =>
        {
            Query = string.Empty;
            FilterIndex = 0;
        });
        EnableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(true), () => SelectedCount > 0);
        DisableSelectedCommand = new RelayCommand(() => SetSelectedEnabled(false), () => SelectedCount > 0);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, () => SelectedCount > 0);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => SelectedCount > 0);
        ShowModInfoCommand = new RelayCommand<ModRowViewModel>(ShowModInfo, row => row is not null);
        CloseModInfoCommand = new RelayCommand(CloseModInfo);
        OpenRowFolderCommand = new RelayCommand<ModRowViewModel>(OpenRowFolder, row => row is not null);
        DeleteModCommand = new RelayCommand<ModRowViewModel>(DeleteMod, row => row is not null);
        DismissMessageCommand = new RelayCommand(() => { ActionMessage = null; });
        OpenMissingModsCommand = new RelayCommand(OpenMissingMods);
        CloseMissingModsCommand = new RelayCommand(CloseMissingMods);
        DownloadMissingModCommand = new RelayCommand<MissingModRowViewModel>(
            row =>
            {
                if (row is not null && DownloadMissingModAsync is not null)
                    _ = DownloadMissingModAsync(row);
            },
            row => row is not null && !row.IsBusy);
        InspectMissingModCommand = new RelayCommand<MissingModRowViewModel>(
            row =>
            {
                if (row is not null) InspectMissingMod?.Invoke(row);
            },
            row => row is { HasNexusSource: true });
        RemoveMissingModCommand = new RelayCommand<MissingModRowViewModel>(
            row =>
            {
                if (row is not null) RemoveMissingMod?.Invoke(row.UniqueId);
            },
            row => row is not null);
        RemoveAllMissingModsCommand = new RelayCommand(
            () => RemoveAllMissingMods?.Invoke(),
            () => HasMissingProfileMods);
        DismissMissingMessageCommand = new RelayCommand(() =>
        {
            MissingViewMessage = null;
            MissingViewMessageIsError = false;
        });
    }

    public ObservableCollection<ModRowViewModel> Rows { get; } = [];

    public ObservableCollection<MissingModRowViewModel> MissingProfileMods { get; } = [];

    public RelayCommand RescanCommand { get; }

    public RelayCommand OpenModsFolderCommand { get; }

    internal Func<string?>? OpenModsFolder { get; set; }

    public RelayCommand ClearFilterCommand { get; }

    public RelayCommand EnableSelectedCommand { get; }

    public RelayCommand DisableSelectedCommand { get; }

    public RelayCommand DeleteSelectedCommand { get; }

    public RelayCommand ClearSelectionCommand { get; }

    public RelayCommand<ModRowViewModel> ShowModInfoCommand { get; }

    public RelayCommand CloseModInfoCommand { get; }

    public RelayCommand<ModRowViewModel> OpenRowFolderCommand { get; }

    public RelayCommand<ModRowViewModel> DeleteModCommand { get; }

    public RelayCommand DismissMessageCommand { get; }

    public RelayCommand OpenMissingModsCommand { get; }

    public RelayCommand CloseMissingModsCommand { get; }

    public RelayCommand<MissingModRowViewModel> DownloadMissingModCommand { get; }

    public RelayCommand<MissingModRowViewModel> InspectMissingModCommand { get; }

    public RelayCommand<MissingModRowViewModel> RemoveMissingModCommand { get; }

    public RelayCommand RemoveAllMissingModsCommand { get; }

    public RelayCommand DismissMissingMessageCommand { get; }

    public int MissingProfileModCount => MissingProfileMods.Count;

    public bool HasMissingProfileMods => MissingProfileMods.Count > 0;

    public string MissingModsPlanName
    {
        get => _missingModsPlanName;
        private set
        {
            if (Set(ref _missingModsPlanName, value))
            {
                Raise(nameof(MissingModsSummaryText));
            }
        }
    }

    public string MissingModsSummaryText => MissingProfileModCount > 0
        ? $"当前方案缺失 {MissingProfileModCount} 个模组"
        : string.Empty;

    public bool IsMissingModsVisible
    {
        get => _isMissingModsVisible;
        set
        {
            if (Set(ref _isMissingModsVisible, value))
            {
                Raise(nameof(IsModListVisible));
                if (!value)
                {
                    MissingViewMessage = null;
                    MissingViewMessageIsError = false;
                }
            }
        }
    }

    public ModInfoModalViewModel? ActiveModInfo
    {
        get => _activeModInfo;
        private set
        {
            if (Set(ref _activeModInfo, value))
            {
                Raise(nameof(HasActiveModInfo));
                Raise(nameof(IsModListVisible));
            }
        }
    }

    public bool HasActiveModInfo => _activeModInfo is not null;

    public bool IsModListVisible => !_isMissingModsVisible && !HasActiveModInfo;

    public string? MissingViewMessage
    {
        get => _missingViewMessage;
        private set
        {
            if (Set(ref _missingViewMessage, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _displayMissingViewMessage = value;
                    Raise(nameof(DisplayMissingViewMessage));
                }
                Raise(nameof(HasMissingViewMessage));
            }
        }
    }

    public string DisplayMissingViewMessage => _displayMissingViewMessage;

    public bool HasMissingViewMessage => !string.IsNullOrWhiteSpace(_missingViewMessage);

    public bool MissingViewMessageIsError
    {
        get => _missingViewMessageIsError;
        private set => Set(ref _missingViewMessageIsError, value);
    }

    public void OpenMissingMods()
    {
        ActiveModInfo = null;
        IsMissingModsVisible = true;
    }

    public void CloseMissingMods() => IsMissingModsVisible = false;

    public void CloseModInfo()
    {
        CancelModInfoUpdateCheck();
        ActiveModInfo = null;
    }

    private void CancelModInfoUpdateCheck()
    {
        _modInfoUpdateCts?.Cancel();
        _modInfoUpdateCts?.Dispose();
        _modInfoUpdateCts = null;
    }

    public void ShowMissingViewMessage(string? message, bool isError = false)
    {
        MissingViewMessageIsError = isError;
        MissingViewMessage = message;
    }

    internal void RaiseMissingCommandsCanExecute()
    {
        DownloadMissingModCommand.RaiseCanExecuteChanged();
        InspectMissingModCommand.RaiseCanExecuteChanged();
        RemoveMissingModCommand.RaiseCanExecuteChanged();
        RemoveAllMissingModsCommand.RaiseCanExecuteChanged();
    }

    internal void UpdateMissingProfileMods(string planName, string? planId, IReadOnlyList<MissingModRowViewModel> rows)
    {
        var samePlan = string.Equals(_missingModsPlanId, planId, StringComparison.Ordinal);
        _missingModsPlanId = planId;
        MissingModsPlanName = planName;

        if (!samePlan)
        {
            MissingProfileMods.Clear();
            foreach (var row in rows) MissingProfileMods.Add(row);
            MissingViewMessage = null;
            MissingViewMessageIsError = false;
        }
        else
        {
            var existing = MissingProfileMods.ToDictionary(r => r.UniqueId, StringComparer.OrdinalIgnoreCase);
            var target = new List<MissingModRowViewModel>(rows.Count);
            foreach (var incoming in rows)
            {
                if (existing.TryGetValue(incoming.UniqueId, out var prev)
                    && prev.NexusModId == incoming.NexusModId
                    && prev.LastFileId == incoming.LastFileId)
                {
                    target.Add(prev);
                }
                else
                {
                    target.Add(incoming);
                }
            }

            for (var i = MissingProfileMods.Count - 1; i >= 0; i--)
            {
                if (!target.Contains(MissingProfileMods[i])) MissingProfileMods.RemoveAt(i);
            }

            for (var i = 0; i < target.Count; i++)
            {
                if (i < MissingProfileMods.Count && ReferenceEquals(MissingProfileMods[i], target[i])) continue;
                var idx = MissingProfileMods.IndexOf(target[i]);
                if (idx >= 0) MissingProfileMods.Move(idx, i);
                else MissingProfileMods.Insert(i, target[i]);
            }
        }

        Raise(nameof(MissingProfileModCount));
        Raise(nameof(HasMissingProfileMods));
        Raise(nameof(MissingModsSummaryText));
        SyncActionBarState();
        RaiseMissingCommandsCanExecute();
    }

    /// <summary>操作失败和安装、方案等操作的结果提示。</summary>
    public string? ActionMessage
    {
        get => _actionMessage;
        private set
        {
            if (Set(ref _actionMessage, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _displayActionMessage = value;
                    Raise(nameof(DisplayActionMessage));
                }
                Raise(nameof(HasActionMessage));
                SyncActionBarState();
            }
        }
    }

    public bool HasActionMessage => !string.IsNullOrEmpty(_actionMessage);

    /// <summary>固定操作槽是否处于激活态；退场动画期间保留上一次色板与文案，避免淡出前瞬间变白。</summary>
    public bool HasActionBar => HasSelection || HasMissingProfileMods || HasActionMessage;

    public string ActionBarTone => _actionBarTone;

    public int DisplaySelectedCount => _displaySelectedCount;

    public string DisplayActionMessage => _displayActionMessage;

    public string DisplayMissingSummary => _displayMissingSummary;

    public bool ShowSelectionInBar => _showSelectionInBar;

    public bool ShowMissingButtonInBar => _showMissingButtonInBar;

    public bool ShowMissingSummaryInBar => _showMissingSummaryInBar;

    public bool ShowMessageInBar => _showMessageInBar;

    private void SyncActionBarState()
    {
        if (SelectedCount > 0 && _displaySelectedCount != SelectedCount)
        {
            _displaySelectedCount = SelectedCount;
            Raise(nameof(DisplaySelectedCount));
        }

        if (HasMissingProfileMods && _displayMissingSummary != MissingModsSummaryText)
        {
            _displayMissingSummary = MissingModsSummaryText;
            Raise(nameof(DisplayMissingSummary));
        }

        if (HasActionBar)
        {
            var nextTone = HasActionMessage && ActionFailed ? "error"
                : HasActionMessage ? "accent"
                : HasSelection ? "accent"
                : "warn";
            Set(ref _actionBarTone, nextTone, nameof(ActionBarTone));
            Set(ref _showSelectionInBar, HasSelection, nameof(ShowSelectionInBar));
            Set(ref _showMissingButtonInBar, HasMissingProfileMods, nameof(ShowMissingButtonInBar));
            Set(ref _showMissingSummaryInBar, HasMissingProfileMods && !HasSelection && !HasActionMessage, nameof(ShowMissingSummaryInBar));
            Set(ref _showMessageInBar, HasActionMessage, nameof(ShowMessageInBar));
        }

        Raise(nameof(HasActionBar));
    }

    /// <summary>提示条是否按"失败"样式显示。</summary>
    public bool ActionFailed
    {
        get => _actionFailed;
        private set
        {
            if (Set(ref _actionFailed, value))
            {
                SyncActionBarState();
            }
        }
    }

    public int SelectedCount => Rows.Count(r => r.IsSelected);

    public bool HasSelection => SelectedCount > 0;

    public bool IsAllSelected
    {
        get => HasVisibleMods && VisibleMods.All(r => r.IsSelected);
        set
        {
            SetSelection(VisibleMods, value);
        }
    }

    private void RowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (!_batchSelecting && e.PropertyName == nameof(ModRowViewModel.IsSelected))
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
                _collapsedMatches.Clear();
                RefreshRows();
            }
        }
    }

    /// <summary>搜索框为空时显示占位提示。</summary>
    public bool ShowSearchHint => string.IsNullOrEmpty(_query);

    /// <summary>筛选标签带上数量，扫描后重建。</summary>
    public ObservableCollection<string> FilterLabels { get; } = [];

    /// <summary>0 全部 / 1 已启用 / 2 已禁用 / 3 异常。</summary>
    public int FilterIndex
    {
        get => _filterIndex;
        set
        {
            if (value >= 0 && Set(ref _filterIndex, value))
            {
                _collapsedMatches.Clear();
                RefreshRows();
                FilterChanged?.Invoke();
            }
        }
    }

    public string CountsText =>
        _result.Count == 0
            ? "还没有扫描到模组"
            : $"{_result.Count} 个模组 · {_result.EnabledCount} 启用 · {_result.DisabledCount} 禁用 · {_result.IssueCount} 异常";

    /// <summary>给主页读的当前扫描快照。</summary>
    public ModScanResult Snapshot() => _result;

    internal event Action? ScanCompleted;
    internal event Action? FilterChanged;
    internal event Action<ModScanResult>? SwitchesChanged;
    internal event Action<IReadOnlyCollection<string>>? ModsDeleted;
    internal event Action? InstallationCompleted;

    public string TotalLabel => _result.Count.ToString();

    public string EnabledLabel => _result.EnabledCount.ToString();

    public string DisabledLabel => _result.DisabledCount.ToString();

    public string IssueLabel => _result.IssueCount.ToString();

    public bool IsEmpty => !IsScanning && (InFolderView ? _folderRows.Count : Rows.Count) == 0;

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
                return $"Mods 目录里还没有模组。\n{_settings.ModsPath}\n把模组放进这个文件夹，然后点击「重新扫描」。";
            }

            return "没有符合条件的模组。";
        }
    }

    /// <summary>手动扫描、安装、切换目录和应用方案都从磁盘重新读取完整快照。</summary>
    public void Scan()
    {
        if (IsImportBusy) { ShowFailure("安装结束后会自动刷新模组列表。"); return; }
        Scan(null, false, null);
    }

    private void Scan(IReadOnlyCollection<ScannedMod>? toggled, bool enabled, IReadOnlyCollection<string>? deletedUniqueIds = null)
    {
        IsScanning = true;
        try
        {
            _result = toggled is { Count: > 0 }
                ? _scanner.RefreshSwitches(_result, toggled, enabled)
                : ReadScan();
        }
        finally
        {
            IsScanning = false;
        }

        PublishScan(_result, toggled, deletedUniqueIds);
    }

    internal void PublishScan(ModScanResult scan, IReadOnlyCollection<ScannedMod>? toggled = null,
        IReadOnlyCollection<string>? deletedUniqueIds = null)
    {
        _result = scan;
        // 来源只在完整扫描（含安装后）更新。搜索、筛选、开关和异步版本回填均复用本次索引。
        if (toggled is null) SourceIndex.Refresh(LoadModSources?.Invoke() ?? []);
        // 仅在扫描结果变化时统计，避免搜索或筛选时重复分析全表。
        _duplicateNames = scan.Mods.CountBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Where(pair => pair.Value > 1).Select(pair => pair.Key)
            .ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        Raise(nameof(CountsText));
        Raise(nameof(TotalLabel));
        Raise(nameof(EnabledLabel));
        Raise(nameof(DisabledLabel));
        Raise(nameof(IssueLabel));
        Raise(nameof(EmptyText));
        var hadFilterLabels = FilterLabels.Count > 0;
        RebuildFilterLabels();
        if (!hadFilterLabels) Raise(nameof(FilterIndex));
        RefreshRows();
        if (_activeModInfo is not null &&
            !_result.Mods.Any(m => string.Equals(m.FolderPath, _activeModInfo.FolderPath, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveModInfo = null;
        }

        if (toggled is { Count: > 0 }) SwitchesChanged?.Invoke(_result);
        if (deletedUniqueIds is { Count: > 0 })
        {
            var remainingIds = _result.Mods
                .Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
                .Select(m => m.UniqueId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removedIds = deletedUniqueIds
                .Where(id => !string.IsNullOrWhiteSpace(id) && !remainingIds.Contains(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (removedIds.Length > 0)
            {
                ModsDeleted?.Invoke(removedIds);
            }
        }

        ScanCompleted?.Invoke();
        if (toggled is null)
        {
            ScheduleBatchUpdateCheck();
        }
    }

    private void RebuildFilterLabels()
    {
        string[] labels = [$"全部 {_result.Count}", $"已启用 {_result.EnabledCount}",
            $"已禁用 {_result.DisabledCount}", $"异常 {_result.IssueCount}"];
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
            row.ShowDirectory = _duplicateNames.Contains(mod.DisplayName);
            ApplyCachedRemoteVersion(row);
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

        RefreshFolders();
        Raise(nameof(EmptyText));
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
        => SetRowsEnabled(Rows.Where(r => r.IsSelected).ToList(), enabled);

    private void SetRowsEnabled(IReadOnlyList<ModRowViewModel> targets, bool enabled)
    {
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

    private void ShowModInfo(ModRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        CancelModInfoUpdateCheck();
        IsMissingModsVisible = false;
        var mod = row.Mod;
        var source = SourceIndex.Find(mod.UniqueId);
        var modal = new ModInfoModalViewModel(
            mod,
            source,
            openFolder: () => OpenModFolder(mod),
            openInDiscover: OpenModInDiscover is null
                ? null
                : modId =>
                {
                    CloseModInfo();
                    OpenModInDiscover(modId);
                },
            deleteMod: () =>
            {
                var current = _result.Mods.FirstOrDefault(m =>
                    string.Equals(m.FolderPath, mod.FolderPath, StringComparison.OrdinalIgnoreCase));
                if (current is null)
                {
                    CloseModInfo();
                    ShowFailure("这条记录已经过期，请在新列表中操作。");
                    return;
                }

                DeleteMods([current]);
            },
            close: CloseModInfo);

        ActiveModInfo = modal;

        if (modal.NexusModId is long nexusId && FetchLatestModVersion is not null)
        {
            if (_modUpdateCache.TryGetValue(nexusId, out var cached)
                && DateTimeOffset.UtcNow - cached.CheckedAt < ModUpdateCacheTtl)
            {
                modal.ApplyRemoteVersion(cached.Version);
            }
            else
            {
                var cts = new CancellationTokenSource();
                _modInfoUpdateCts = cts;
                modal.BeginUpdateCheck();
                _ = CheckModInfoUpdateAsync(modal, nexusId, cts.Token);
            }
        }
    }

    private async Task CheckModInfoUpdateAsync(ModInfoModalViewModel modal, long modId, CancellationToken ct)
    {
        try
        {
            var fetcher = FetchLatestModVersion;
            if (fetcher is null) return;
            var remoteVersion = await Task.Run(() => fetcher(modId, ct), ct);
            if (ct.IsCancellationRequested || !ReferenceEquals(ActiveModInfo, modal)) return;
            _modUpdateCache[modId] = (remoteVersion, DateTimeOffset.UtcNow);
            modal.ApplyRemoteVersion(remoteVersion);
            ApplyRemoteVersionToRows(modId, remoteVersion);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            if (!ct.IsCancellationRequested && ReferenceEquals(ActiveModInfo, modal))
            {
                modal.CancelUpdateCheck();
            }
        }
    }

    private long? ResolveModNexusId(ScannedMod mod)
    {
        var fromKey = NexusUpdateKeyParser.TryParseNexusModId(mod.Manifest?.UpdateKeys);
        if (fromKey is > 0)
        {
            return fromKey;
        }

        if (!NexusUpdateKeyParser.HasAnyNexusKey(mod.Manifest?.UpdateKeys)
            && !string.IsNullOrWhiteSpace(mod.UniqueId))
        {
            var source = SourceIndex.Find(mod.UniqueId);
            if (source is { ModId: > 0 })
            {
                return source.ModId;
            }
        }

        return null;
    }

    private void ApplyCachedRemoteVersion(ModRowViewModel row)
    {
        var modId = ResolveModNexusId(row.Mod);
        if (modId is > 0
            && _modUpdateCache.TryGetValue(modId.Value, out var cached)
            && DateTimeOffset.UtcNow - cached.CheckedAt < ModUpdateCacheTtl)
        {
            row.SetRemoteVersion(cached.Version);
        }
        else if (row.LatestRemoteVersion is not null)
        {
            // 同一行的来源可能已被更换或移除，不保留旧来源的更新标记。
            row.SetRemoteVersion(null);
        }
    }

    private void ApplyRemoteVersionToRows(long modId, string? remoteVersion)
    {
        foreach (var row in Rows)
        {
            if (ResolveModNexusId(row.Mod) == modId)
            {
                row.SetRemoteVersion(remoteVersion);
            }
        }
    }

    private void ScheduleBatchUpdateCheck()
    {
        var fetcher = FetchLatestModVersionsBatch;
        if (fetcher is null || _result.Mods.Count == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var idsToCheck = new HashSet<long>();
        foreach (var mod in _result.Mods)
        {
            var modId = ResolveModNexusId(mod);
            if (modId is not > 0)
            {
                continue;
            }

            if (_modUpdateCache.TryGetValue(modId.Value, out var cached)
                && now - cached.CheckedAt < ModUpdateCacheTtl)
            {
                continue;
            }

            idsToCheck.Add(modId.Value);
        }

        if (idsToCheck.Count == 0)
        {
            return;
        }

        _batchUpdateCts?.Cancel();
        _batchUpdateCts?.Dispose();
        var cts = new CancellationTokenSource();
        _batchUpdateCts = cts;
        _ = CheckModsBatchUpdatesAsync(fetcher, idsToCheck.ToArray(), cts.Token);
    }

    private async Task CheckModsBatchUpdatesAsync(
        Func<IReadOnlyCollection<long>, CancellationToken, Task<IReadOnlyDictionary<long, string>>> fetcher,
        IReadOnlyCollection<long> modIds,
        CancellationToken ct)
    {
        try
        {
            var versions = await Task.Run(() => fetcher(modIds, ct), ct);
            if (ct.IsCancellationRequested || versions is null)
            {
                return;
            }

            var checkedAt = DateTimeOffset.UtcNow;
            foreach (var id in modIds)
            {
                versions.TryGetValue(id, out var remoteVer);
                _modUpdateCache[id] = (remoteVer, checkedAt);
            }

            foreach (var row in Rows)
            {
                var rowId = ResolveModNexusId(row.Mod);
                if (rowId is > 0 && versions.TryGetValue(rowId.Value, out var remoteVer))
                {
                    row.SetRemoteVersion(remoteVer);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // 离线或限流时静默跳过，不打断本地模组管理。
        }
    }

    private void OpenRowFolder(ModRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        OpenModFolder(row.Mod);
    }

    private void OpenModFolder(ScannedMod mod)
    {
        var folder = mod.FolderPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            ShowFailure("这个模组的文件夹不存在，请重新扫描后再试。");
            return;
        }

        if (OpenFolderPath is not null)
        {
            OpenFolderPath(folder);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowFailure($"无法打开文件夹：{ex.Message}");
        }
    }

    private void DeleteMod(ModRowViewModel? row)
    {
        if (row is null)
        {
            return;
        }

        if (!Rows.Contains(row))
        {
            ShowFailure("这条记录已经过期，请在新列表中操作。");
            return;
        }

        DeleteMods([row.Mod]);
    }

    private void DeleteSelected()
    {
        var targets = Rows.Where(r => r.IsSelected).Select(r => r.Mod).ToList();
        if (targets.Count == 0)
        {
            return;
        }

        DeleteMods(targets);
    }

    private void DeleteMods(IReadOnlyList<ScannedMod> targets)
    {
        if (targets.Count == 0 || !CheckTarget(out _, write: true))
        {
            return;
        }

        if (_deleter is null)
        {
            ShowFailure("当前无法执行删除操作。");
            return;
        }

        if (ConfirmPermanentDelete?.Invoke(targets) == false || !CheckTarget(out _))
        {
            return;
        }

        if (_activeModInfo is not null &&
            targets.Any(m => ReferenceEquals(m, _activeModInfo.Mod) ||
                string.Equals(m.FolderPath, _activeModInfo.FolderPath, StringComparison.OrdinalIgnoreCase)))
        {
            ActiveModInfo = null;
        }

        var modsPath = _settings.ModsPath!;
        var deletedCount = 0;
        var deletedIds = new List<string>();
        var failures = new List<string>();

        foreach (var mod in targets)
        {
            if (_deleter.TryDelete(mod, modsPath, out var error))
            {
                deletedCount++;
                if (!string.IsNullOrWhiteSpace(mod.UniqueId))
                {
                    deletedIds.Add(mod.UniqueId);
                }
            }
            else
            {
                failures.Add($"{mod.DisplayName}：{error ?? "删除失败。"}");
            }
        }

        if (deletedCount == 0)
        {
            ShowFailure(failures.Count == 1
                ? $"删除失败 —— {failures[0]}"
                : $"未能删除选中的 {failures.Count} 个模组 —— {failures[0]}");
            return;
        }

        if (failures.Count == 0)
        {
            ShowMessage(deletedCount == 1 && targets.Count == 1
                ? $"已永久删除「{targets[0].DisplayName}」。"
                : $"已永久删除 {deletedCount} 个模组。");
        }
        else
        {
            ShowFailure($"已删除 {deletedCount} 个模组，{failures.Count} 个失败 —— {failures[0]}");
        }

        Scan(toggled: null, enabled: false, deletedUniqueIds: deletedIds);
    }

    private void ClearSelection()
    {
        SetSelection(Rows, false);
    }

    private bool _batchSelecting;

    private void SetSelection(IEnumerable<ModRowViewModel> rows, bool selected)
    {
        _batchSelecting = true;
        try
        {
            foreach (var row in rows) row.IsSelected = selected;
        }
        finally { _batchSelecting = false; }
        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        Raise(nameof(SelectedCount));
        Raise(nameof(HasSelection));
        Raise(nameof(IsAllSelected));
        SyncActionBarState();
        EnableSelectedCommand.RaiseCanExecuteChanged();
        DisableSelectedCommand.RaiseCanExecuteChanged();
        DeleteSelectedCommand.RaiseCanExecuteChanged();
        ClearSelectionCommand.RaiseCanExecuteChanged();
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

    // 入口和续体都在 Dispatcher 上。整个操作共用一个占用标志，包含预览和失败清理。
    internal Func<bool>? AcceptInstallNotice { get; set; }

    internal async Task<InstallResult> ImportAsync(IReadOnlyList<string> archives,
        Func<InstallPlan, bool>? confirm, Func<string?>? checkAutoTarget = null, string? expectedId = null,
        Func<InstallResult, string?>? recordSources = null)
    {
        InstallResult Fail(string reason)
        {
            ShowFailure(reason);
            return new InstallResult { Status = InstallStatus.Failed, Errors = [reason] };
        }

        if (archives.Count == 0) return Fail("没有选中任何压缩包。");
        if (!CheckTarget(out var error)) return Fail(error!);
        var path = _settings.ModsPath!;
        var version = SmapiVersion?.Invoke();
        var files = archives.ToArray();
        IsImportBusy = true;
        InstallPlan? pending = null;
        try
        {
            if (AcceptInstallNotice?.Invoke() == false)
                return new InstallResult { Status = InstallStatus.Cancelled };
            ShowMessage("正在检查安装包…");
            var prepared = await Task.Run(() =>
            {
                var plan = _installer.CreatePlan(path, files, out var reason, version);
                return (plan, reason);
            });
            pending = prepared.plan;
            if (pending is null) return Fail(prepared.reason ?? "没能从压缩包里读出模组。");
            if (confirm is not null)
            {
                // 用户可确认安装改了 ID 的新版。原方案中的缺失记录仍按原 ID 匹配。
                if (!string.IsNullOrWhiteSpace(expectedId) && !pending.CanInstallMod(expectedId))
                {
                    pending = pending with
                    {
                        Warnings = [$"此安装包无法找回「{expectedId}」。继续只会安装清单中的可用模组，原缺失记录将保留。", .. pending.Warnings]
                    };
                }
                if (!confirm(pending))
                {
                    var cancelled = new InstallResult { Status = InstallStatus.Cancelled };
                    ShowMessage(cancelled.Summary);
                    return cancelled;
                }
            }
            else if (pending.AutoInstallBlockReason(expectedId) is { } reason)
                return Fail("请手动确认安装。" + reason);

            if (!CheckTarget(out error, completingImport: true) ||
                !string.Equals(pending.ModsPath, _settings.ModsPath, StringComparison.OrdinalIgnoreCase))
                return Fail(error ?? "安装目录已更改，请重新预览。");
            if (checkAutoTarget?.Invoke() is { } blocked) return Fail(blocked);

            ShowMessage("正在安装模组…");
            var result = await Task.Run(() => _installer.Execute(pending));
            pending = null; // Execute 正常返回时已清理暂存。
            string? sourceError = null;
            if (recordSources is not null && result.Written.Count > 0)
            {
                try { sourceError = await Task.Run(() => recordSources(result)); }
                catch (Exception ex) { sourceError = ex.Message; }
            }
            string? refreshError = null;
            try
            {
                PublishScan(await Task.Run(() => _scanner.Scan(path, smapiVersion: version)));
                if (result.Success && confirm is null && !string.IsNullOrWhiteSpace(expectedId) &&
                    (!result.Written.Any(i => string.Equals(i.UniqueId, expectedId, StringComparison.OrdinalIgnoreCase)) ||
                     !_result.Mods.Any(m => string.Equals(m.UniqueId, expectedId, StringComparison.OrdinalIgnoreCase))))
                    refreshError = $"安装后未找到 {expectedId}，请核对文件。";
            }
            catch (Exception ex)
            {
                refreshError = "无法刷新安装结果，请重新扫描。" + ex.Message;
            }
            if (refreshError is not null)
                result = new InstallResult
                {
                    Status = result.Written.Count > 0 ? InstallStatus.Partial : InstallStatus.Failed,
                    Written = result.Written, Installed = result.Installed, Skipped = result.Skipped,
                    BackupFolder = result.BackupFolder, Warnings = result.Warnings, Errors = [refreshError, .. result.Errors]
                };
            ActionFailed = !result.Success;
            ActionMessage = result.Summary;
            if (sourceError is not null) ShowFailure(result.Summary + " 来源记录暂未保存。" + sourceError);
            InstallationCompleted?.Invoke();
            return result;
        }
        catch (Exception ex)
        {
            return Fail("安装失败。" + ex.Message);
        }
        finally
        {
            if (pending is not null)
            {
                try { await Task.Run(() => _installer.Discard(pending)); }
                catch (Exception ex) { ShowFailure(ActionMessage + " 暂存清理失败。" + ex.Message); }
            }
            IsImportBusy = false;
        }
    }
}

public sealed partial class TasksPageViewModel : PageViewModel
{
    private readonly string _dataDirectory;
    private readonly Func<string?> _gamePath;
    private readonly AppSettings _settings;

    private readonly bool _previewOnly;

    public TasksPageViewModel(string dataDirectory, Func<string?> gamePath, AppSettings settings, bool previewOnly = false)
        : base("任务记录", "\uE896", "任务记录", string.Empty)
    {
        _previewOnly = previewOnly;
        _dataDirectory = dataDirectory;
        _gamePath = gamePath;
        _settings = settings;
        RefreshCommand = new RelayCommand(Refresh, () => !previewOnly);
        if (!previewOnly) Refresh();
    }

    public RelayCommand RefreshCommand { get; }

    public ObservableCollection<TaskRow> Installs { get; } = new();

    public ObservableCollection<TaskRow> Launches { get; } = new();

    public string InstallEmptyText => "暂无安装记录";

    public string LaunchEmptyText => "暂无启动记录";

    public bool HasInstalls => Installs.Count > 0;

    public bool HasLaunches => Launches.Count > 0;

    private int _taskRefreshVersion;

    public void Refresh()
    {
        _taskRefreshVersion++;
        try
        {
            var (installs, launches) = ReadTaskRecords(_gamePath(), _dataDirectory);
            ApplyTaskRecords(installs, launches);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            QueueMessageIsError = true;
            QueueMessage = "记录暂时无法读取，请稍后刷新。";
        }
    }

    /// <summary>切到任务页时在后台读取备份目录和启动日志，避免切页动画掉帧。</summary>
    internal async Task RefreshAsync()
    {
        var version = ++_taskRefreshVersion;
        var game = _gamePath();
        var dataDir = _dataDirectory;
        try
        {
            var (installs, launches) = await Task.Run(() => ReadTaskRecords(game, dataDir));
            if (version != _taskRefreshVersion) return;
            ApplyTaskRecords(installs, launches);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (version != _taskRefreshVersion) return;
            QueueMessageIsError = true;
            QueueMessage = "记录暂时无法读取，请稍后刷新。";
        }
    }

    private void ApplyTaskRecords(List<TaskRow> installs, List<TaskRow> launches)
    {
        Installs.Clear();
        foreach (var row in installs) Installs.Add(row);
        Raise(nameof(HasInstalls));

        Launches.Clear();
        foreach (var row in launches) Launches.Add(row);
        Raise(nameof(HasLaunches));
    }

    private static (List<TaskRow> Installs, List<TaskRow> Launches) ReadTaskRecords(string? game, string dataDirectory)
    {
        var installs = new List<TaskRow>();
        if (!string.IsNullOrEmpty(game))
        {
            var root = Path.Combine(game, "ValleyLauncherBackups");
            if (Directory.Exists(root))
            {
                foreach (var dir in Directory.GetDirectories(root)
                    .Where(d => !Path.GetFileName(d).StartsWith('.'))
                    .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase).Take(12))
                {
                    var log = Path.Combine(dir, "install.log");
                    var lines = ReadSharedLines(log);
                    var wrote = lines.Count(l => l.StartsWith("安装 ") || l.StartsWith("更新 "));
                    var failed = lines.Count(l => l.StartsWith("失败："));
                    var skipped = lines.Count(l => l.StartsWith("跳过 "));
                    var name = Path.GetFileName(dir);
                    var time = name.Length >= 15 && DateTime.TryParseExact(name[..15], "yyyyMMdd-HHmmss",
                        null, System.Globalization.DateTimeStyles.None, out var stamp) ? stamp.ToString("yyyy-MM-dd HH:mm:ss") : name;
                    var result = lines.Count == 0 ? "未找到完整日志" :
                        failed + skipped == 0 ? "安装完成" : $"失败 {failed} 个，跳过 {skipped} 个";
                    installs.Add(new TaskRow(time, $"写入 {wrote} 个", result, wrote > 0 && failed + skipped == 0));
                }
            }
        }

        var launches = new List<TaskRow>();
        var launchLog = Path.Combine(dataDirectory, "launch.log");
        foreach (var line in ReadSharedLines(launchLog).Where(IsTimestampedLogLine).TakeLast(12).Reverse())
        {
            var text = line.Trim();
            if (text.Length == 0) continue;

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
            launches.Add(new TaskRow(time, action, body, ok));
        }

        return (installs, launches);
    }

    internal static bool IsTimestampedLogLine(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.Length > 2 && trimmed[0] == '[' && trimmed.IndexOf(']') > 1;
    }

    internal static List<string> ReadSharedLines(string path)
    {
        var result = new List<string>();
        if (!File.Exists(path))
        {
            return result;
        }

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                result.Add(line);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 日志文件正被占用或不可读时，忽略而不中断页面加载。
        }

        return result;
    }
}

/// <summary>「任务记录」页里的一行：时间、动作、结果。</summary>
public sealed record TaskRow(string Time, string Action, string Result, bool Success);

public sealed record LaunchRow(string Time, string Action, string Detail, bool Success);

/// <summary>配色选项：支持将尚未开放的季节配色作为置灰占位项展示。</summary>
public sealed record PaletteOption(PaletteKind Kind, string Label, bool IsAvailable, string? ToolTip);

/// <summary>设置页：外观四个维度在这里切换，改动即时生效并写回 settings.json。</summary>
public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly AppSettings _settings;
    private readonly IThemeApplier _theme;
    private readonly Action _persist;
    private readonly Action _refresh;
    private readonly IGameLocator _locator;
    private readonly ISmapiUpdater _smapiUpdater;
    private readonly string _dataDirectory;
    private GameInstallation _game;
    private string? _logMessage;
    private string _gamePathText = string.Empty;

    public SettingsPageViewModel(AppSettings settings, IThemeApplier theme, Action persist, Action refresh, IGameLocator locator, string dataDirectory, bool allowAutoDetect = true, ISmapiUpdater? smapiUpdater = null)
        : base("设置", "\uE713", "设置", string.Empty)
    {
        _settings = settings;
        _theme = theme;
        _persist = persist;
        _refresh = refresh;
        _locator = locator;
        _dataDirectory = dataDirectory;
        _smapiUpdater = smapiUpdater ?? new SmapiUpdater(locator, Path.Combine(dataDirectory, "smapi-update"));

        PreviewIntroCommand = new RelayCommand(
            () => IntroPreviewRequested?.Invoke(_settings.StartupIntro),
            () => _settings.StartupIntro != IntroStyle.Off && Behaviors.Motion.Enabled);
        DebugKeyCommand = new RelayCommand<System.Windows.Input.Key>(
            key => { if (DebugMode) DebugKeyRequested?.Invoke(key); });
        OpenDataFolderCommand = new RelayCommand(() => { if (DebugMode) OpenFolder(_dataDirectory); });
        DebugSimulateSmapiCommand = new RelayCommand<string>(
            mode => _ = RunSmapiDebugSimulationAsync(mode),
            _ => DebugMode && !_checkingSmapi && !_updatingSmapi);
        BrowseGameCommand = new RelayCommand(BrowseGame);
        AutoDetectGameCommand = new RelayCommand(AutoDetectGame);

        // 先把游戏目录读出来，后面的命令 lambda 才能安全引用 _game。
        _game = allowAutoDetect ? InspectOrAutoDetect() : _locator.Inspect(settings.GamePath);
        _gamePathText = GamePath;

        ApplyGamePathCommand = new RelayCommand(ApplyGamePath, () => _gamePathText.Trim().Length > 0);
        CheckSmapiUpdateCommand = new RelayCommand(() => _ = CheckSmapiUpdateAsync(), () => !_checkingSmapi && !_updatingSmapi);
        UpdateSmapiCommand = new RelayCommand(() => _ = UpdateOrInstallSmapiAsync(), () => !_checkingSmapi && !_updatingSmapi && _game.IsValid);
        CancelSmapiUpdateCommand = new RelayCommand(CancelSmapiUpdate, () => _canCancelSmapiUpdate);
        OpenSmapiDownloadPageCommand = new RelayCommand(() => Open(SmapiUpdater.BuildReleasePageUrl(_availableSmapiVersion)));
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
            LogMessage = "未检测到游戏，请手动选择目录";
            return;
        }

        ApplyGame(found.GamePath!);
    }

    internal event Action? GameChanged;
    public event Action? SmapiUpdated;
    internal Func<string?>? PersistenceError { get; set; }
    internal Func<bool>? ImportInProgress { get; set; }
    public Func<bool>? IsGameRunning { get; set; }
    internal Func<bool>? BeforeGameChange { get; set; }

    private void ApplyGame(string path)
    {
        if (ImportInProgress?.Invoke() == true)
        {
            LogMessage = "正在安装模组，请在完成后切换游戏目录。";
            RaiseGame();
            return;
        }
        if (_updatingSmapi)
        {
            LogMessage = "正在更新 SMAPI，请在完成后切换游戏目录。";
            RaiseGame();
            return;
        }
        var result = _locator.Inspect(path);
        if (!result.IsValid)
        {
            LogMessage = $"这个目录不能用：{result.Error}";
            return;
        }
        var oldGame = _settings.GamePath;
        var oldMods = _settings.ModsPath;
        var changed = !_game.IsValid
            || !string.Equals(_game.GamePath, result.GamePath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(_game.ModsPath, result.ModsPath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(oldGame, result.GamePath, StringComparison.OrdinalIgnoreCase)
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
        ResetSmapiUpdateState();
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
        RaiseSmapiActionProperties();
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

    // ── SMAPI 更新检查与一键安装/升级 ───────────────────────
    public RelayCommand CheckSmapiUpdateCommand { get; }

    public RelayCommand UpdateSmapiCommand { get; }

    public RelayCommand CancelSmapiUpdateCommand { get; }

    public RelayCommand OpenSmapiDownloadPageCommand { get; }

    private bool _checkingSmapi;
    private bool _updatingSmapi;
    private bool _canCancelSmapiUpdate;
    private CancellationTokenSource? _smapiUpdateCts;
    private string? _availableSmapiVersion;
    private bool _hasSmapiUpdate;
    private string _smapiUpdateMessage = string.Empty;
    private string _smapiUpdateAnimKey = string.Empty;
    private bool _smapiUpdateFailed;
    private bool _smapiUpdateSucceeded;
    private bool _canOpenSmapiDownloadPage;
    private int _smapiUpdateProgress;
    private bool _isSmapiProgressIndeterminate;

    public string SmapiUpdateMessage
    {
        get => _smapiUpdateMessage;
        private set
        {
            if (Set(ref _smapiUpdateMessage, value))
            {
                Raise(nameof(HasSmapiUpdateMessage));
                if (!_updatingSmapi)
                {
                    Set(ref _smapiUpdateAnimKey, value, nameof(SmapiUpdateAnimKey));
                }
            }
        }
    }

    public bool HasSmapiUpdateMessage => !string.IsNullOrWhiteSpace(_smapiUpdateMessage);

    /// <summary>驱动 SMAPI 状态文字入场动画的键：下载百分比连续刷新时保持不变，避免每秒重复滑入抖动。</summary>
    public string SmapiUpdateAnimKey => _smapiUpdateAnimKey;

    public bool SmapiUpdateFailed
    {
        get => _smapiUpdateFailed;
        private set => Set(ref _smapiUpdateFailed, value);
    }

    public bool SmapiUpdateSucceeded
    {
        get => _smapiUpdateSucceeded;
        private set => Set(ref _smapiUpdateSucceeded, value);
    }

    public bool HasSmapiUpdate
    {
        get => _hasSmapiUpdate;
        private set
        {
            if (Set(ref _hasSmapiUpdate, value))
            {
                RaiseSmapiActionProperties();
            }
        }
    }

    public bool IsUpdatingSmapi
    {
        get => _updatingSmapi;
        private set
        {
            if (Set(ref _updatingSmapi, value))
            {
                Raise(nameof(IsNotUpdatingSmapi));
                RaiseSmapiActionProperties();
            }
        }
    }

    public bool IsNotUpdatingSmapi => !_updatingSmapi;

    public bool ShowSmapiPrimaryAction => !_updatingSmapi && _game.IsValid && (_hasSmapiUpdate || !_game.HasSmapi);

    public string SmapiPrimaryActionText => _game.HasSmapi ? "立即更新" : "安装 SMAPI";

    public bool CanOpenSmapiDownloadPage
    {
        get => _canOpenSmapiDownloadPage;
        private set => Set(ref _canOpenSmapiDownloadPage, value);
    }

    public int SmapiUpdateProgress
    {
        get => _smapiUpdateProgress;
        private set => Set(ref _smapiUpdateProgress, value);
    }

    public bool IsSmapiProgressIndeterminate
    {
        get => _isSmapiProgressIndeterminate;
        private set => Set(ref _isSmapiProgressIndeterminate, value);
    }

    /// <summary>从 GitHub releases/latest 的 302 Location 跳转地址中提取版本号。</summary>
    public static string? TryParseReleaseTagFromUrl(Uri? location) => SmapiUpdater.TryParseReleaseTagFromUrl(location);

    private void RaiseSmapiActionProperties()
    {
        Raise(nameof(ShowSmapiPrimaryAction));
        Raise(nameof(SmapiPrimaryActionText));
        CheckSmapiUpdateCommand.RaiseCanExecuteChanged();
        UpdateSmapiCommand.RaiseCanExecuteChanged();
        CancelSmapiUpdateCommand.RaiseCanExecuteChanged();
        DebugSimulateSmapiCommand.RaiseCanExecuteChanged();
    }

    private void ResetSmapiUpdateState()
    {
        _availableSmapiVersion = null;
        HasSmapiUpdate = false;
        SmapiUpdateFailed = false;
        SmapiUpdateSucceeded = false;
        CanOpenSmapiDownloadPage = false;
        SmapiUpdateMessage = string.Empty;
        Set(ref _smapiUpdateAnimKey, string.Empty, nameof(SmapiUpdateAnimKey));
        SmapiUpdateProgress = 0;
        IsSmapiProgressIndeterminate = false;
    }

    private void ApplySmapiCheckResult(string tag)
    {
        _availableSmapiVersion = tag;
        SmapiUpdateFailed = false;
        SmapiUpdateSucceeded = false;
        CanOpenSmapiDownloadPage = false;

        if (!_game.HasSmapi)
        {
            HasSmapiUpdate = true;
            SmapiUpdateMessage = $"最新正式版 {tag}";
            return;
        }

        var current = _game.SmapiVersion;
        if (SemanticVersion.TryParse(current, out var local) && SemanticVersion.TryParse(tag, out var latest))
        {
            HasSmapiUpdate = latest > local;
            SmapiUpdateMessage = latest > local ? $"可更新至 {tag}"
                : local > latest ? $"本地版本高于最新正式版 {tag}" : "已是最新版本";
        }
        else
        {
            HasSmapiUpdate = true;
            SmapiUpdateMessage = $"最新正式版 {tag}";
        }
    }

    private async Task CheckSmapiUpdateAsync()
    {
        if (_checkingSmapi || _updatingSmapi) return;
        _checkingSmapi = true;
        RaiseSmapiActionProperties();
        SmapiUpdateFailed = false;
        SmapiUpdateSucceeded = false;
        CanOpenSmapiDownloadPage = false;
        SmapiUpdateMessage = "正在检查…";

        try
        {
            var check = await _smapiUpdater.CheckLatestAsync();
            if (!check.Success || string.IsNullOrWhiteSpace(check.LatestVersion))
            {
                SmapiUpdateFailed = true;
                SmapiUpdateMessage = check.Error ?? "检查失败，未获取到版本号";
                return;
            }

            ApplySmapiCheckResult(check.LatestVersion);
        }
        catch (Exception ex)
        {
            SmapiUpdateFailed = true;
            SmapiUpdateMessage = $"检查失败：{ex.Message}";
        }
        finally
        {
            _checkingSmapi = false;
            RaiseSmapiActionProperties();
        }
    }

    private void CancelSmapiUpdate()
    {
        if (!_canCancelSmapiUpdate) return;
        try
        {
            _smapiUpdateCts?.Cancel();
        }
        catch
        {
            // 忽略并发释放竞争
        }
    }

    private async Task UpdateOrInstallSmapiAsync()
    {
        if (_checkingSmapi || _updatingSmapi) return;

        if (!_game.IsValid || string.IsNullOrWhiteSpace(_game.GamePath))
        {
            SmapiUpdateFailed = true;
            SmapiUpdateSucceeded = false;
            SmapiUpdateMessage = "请先选择有效的星露谷游戏目录";
            return;
        }

        if (ImportInProgress?.Invoke() == true)
        {
            SmapiUpdateFailed = true;
            SmapiUpdateSucceeded = false;
            SmapiUpdateMessage = "正在安装模组，请完成后再更新 SMAPI";
            return;
        }

        if (IsGameRunning?.Invoke() == true)
        {
            SmapiUpdateFailed = true;
            SmapiUpdateSucceeded = false;
            SmapiUpdateMessage = "游戏正在运行，请先退出游戏后再更新";
            return;
        }

        var hadSmapi = _game.HasSmapi;
        var oldModsPath = _settings.ModsPath;
        using var cts = new CancellationTokenSource();
        _smapiUpdateCts = cts;
        IsUpdatingSmapi = true;
        _canCancelSmapiUpdate = true;
        SmapiUpdateFailed = false;
        SmapiUpdateSucceeded = false;
        CanOpenSmapiDownloadPage = false;
        SmapiUpdateProgress = 0;
        IsSmapiProgressIndeterminate = true;
        RaiseSmapiActionProperties();

        try
        {
            var targetVersion = _availableSmapiVersion;
            if (string.IsNullOrWhiteSpace(targetVersion))
            {
                SmapiUpdateMessage = "正在获取最新版本…";
                var check = await _smapiUpdater.CheckLatestAsync(cts.Token);
                if (!check.Success || string.IsNullOrWhiteSpace(check.LatestVersion))
                {
                    SmapiUpdateFailed = true;
                    CanOpenSmapiDownloadPage = true;
                    SmapiUpdateMessage = check.Error ?? "无法获取 SMAPI 最新版本号";
                    return;
                }

                targetVersion = check.LatestVersion;
                _availableSmapiVersion = targetVersion;
            }

            var progress = new Progress<SmapiUpdateProgress>(p =>
            {
                SmapiUpdateMessage = p.Message;
                var phaseKey = p.Phase is SmapiUpdatePhase.Downloading or SmapiUpdatePhase.Extracting
                    ? $"phase:{p.Phase}"
                    : $"phase:{p.Phase}:{p.Message}";
                Set(ref _smapiUpdateAnimKey, phaseKey, nameof(SmapiUpdateAnimKey));
                if (p.Percent.HasValue)
                {
                    IsSmapiProgressIndeterminate = false;
                    SmapiUpdateProgress = p.Percent.Value;
                }
                else
                {
                    IsSmapiProgressIndeterminate = true;
                }

                var nextCanCancel = p.Phase is SmapiUpdatePhase.Checking or SmapiUpdatePhase.Downloading or SmapiUpdatePhase.Extracting or SmapiUpdatePhase.BackingUp;
                if (_canCancelSmapiUpdate != nextCanCancel)
                {
                    _canCancelSmapiUpdate = nextCanCancel;
                    CancelSmapiUpdateCommand.RaiseCanExecuteChanged();
                }
            });

            var result = await _smapiUpdater.InstallOrUpdateAsync(_game.GamePath!, targetVersion, progress, cts.Token);
            if (result.Cancelled)
            {
                SmapiUpdateFailed = false;
                SmapiUpdateSucceeded = false;
                SmapiUpdateMessage = result.Message;
                return;
            }

            if (!result.Success)
            {
                SmapiUpdateFailed = true;
                SmapiUpdateSucceeded = false;
                CanOpenSmapiDownloadPage = result.CanOpenDownloadPage;
                SmapiUpdateMessage = result.Message;
                return;
            }

            var refreshed = _locator.Inspect(_settings.GamePath);
            if (refreshed.IsValid)
            {
                _game = refreshed;
            }

            var modsPathChanged = !string.Equals(oldModsPath, _game.ModsPath, StringComparison.OrdinalIgnoreCase);
            if (modsPathChanged)
            {
                _settings.ModsPath = _game.ModsPath;
                _persist();
            }

            HasSmapiUpdate = false;
            CanOpenSmapiDownloadPage = false;
            SmapiUpdateFailed = false;
            SmapiUpdateSucceeded = true;
            var installedVer = _game.SmapiVersion ?? result.InstalledVersion ?? targetVersion;
            SmapiUpdateMessage = hadSmapi ? $"✓ 已更新至 {installedVer}" : $"✓ 已安装 {installedVer}";

            RaiseGame();
            _refresh();
            if (modsPathChanged)
            {
                GameChanged?.Invoke();
            }
            else
            {
                SmapiUpdated?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
            SmapiUpdateFailed = false;
            SmapiUpdateSucceeded = false;
            SmapiUpdateMessage = "已取消更新";
        }
        catch (Exception ex)
        {
            SmapiUpdateFailed = true;
            SmapiUpdateSucceeded = false;
            CanOpenSmapiDownloadPage = true;
            SmapiUpdateMessage = $"更新失败：{ex.Message}";
        }
        finally
        {
            _smapiUpdateCts = null;
            _canCancelSmapiUpdate = false;
            IsUpdatingSmapi = false;
            IsSmapiProgressIndeterminate = false;
            RaiseSmapiActionProperties();
        }
    }

    // ── 启动记录（从 launch.log 读）────────────────────────
    public System.Collections.ObjectModel.ObservableCollection<LaunchRow> LaunchRecords { get; } = new();

    public RelayCommand RefreshLaunchRecordsCommand { get; }

    private void RefreshLaunchRecords()
    {
        LaunchRecords.Clear();
        var logPath = Path.Combine(_dataDirectory, "launch.log");
        foreach (var line in TasksPageViewModel.ReadSharedLines(logPath).Where(TasksPageViewModel.IsTimestampedLogLine).Reverse().Take(8))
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

    // 深色模式只影响当前显示，不改动浅色配色偏好。
    public bool IsDarkMode => _theme.IsDark;

    public IReadOnlyList<PaletteOption> PaletteOptions { get; } =
    [
        new(PaletteKind.Spring, "春", false, "暂不可用"),
        new(PaletteKind.Summer, "夏", false, "暂不可用"),
        new(PaletteKind.Autumn, "秋", true, null),
        new(PaletteKind.Winter, "冬", false, "暂不可用"),
        new(PaletteKind.Mono, "黑白", true, null),
    ];

    public int PaletteIndex
    {
        get => (int)_settings.Palette;
        set
        {
            if (!Enum.IsDefined((PaletteKind)value))
            {
                return;
            }

            var kind = (PaletteKind)value;
            if (!ThemeRegistry.IsPaletteAvailable(kind))
            {
                Raise(nameof(PaletteIndex));
                return;
            }

            if (value == (int)_settings.Palette)
            {
                return;
            }

            _settings.Palette = kind;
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


    public RelayCommand PreviewIntroCommand { get; }
    internal event Action<IntroStyle>? IntroPreviewRequested;

    public RelayCommand<System.Windows.Input.Key> DebugKeyCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand<string> DebugSimulateSmapiCommand { get; }
    internal event Action<System.Windows.Input.Key>? DebugKeyRequested;

    private async Task RunSmapiDebugSimulationAsync(string? mode)
    {
        if (!DebugMode || _checkingSmapi || _updatingSmapi) return;

        if (string.Equals(mode, "reset", StringComparison.OrdinalIgnoreCase))
        {
            ResetSmapiUpdateState();
            RaiseSmapiActionProperties();
            return;
        }

        using var cts = new CancellationTokenSource();
        _smapiUpdateCts = cts;
        IsUpdatingSmapi = true;
        _canCancelSmapiUpdate = true;
        SmapiUpdateFailed = false;
        SmapiUpdateSucceeded = false;
        CanOpenSmapiDownloadPage = false;
        SmapiUpdateProgress = 0;
        IsSmapiProgressIndeterminate = false;
        RaiseSmapiActionProperties();

        try
        {
            Set(ref _smapiUpdateAnimKey, "sim:downloading", nameof(SmapiUpdateAnimKey));
            for (var pct = 0; pct <= 100; pct += 10)
            {
                cts.Token.ThrowIfCancellationRequested();
                SmapiUpdateProgress = pct * 70 / 100;
                SmapiUpdateMessage = $"[模拟] 正在下载 SMAPI 4.5.2 · {pct}%";
                await Task.Delay(70, cts.Token);
            }

            Set(ref _smapiUpdateAnimKey, "sim:extracting", nameof(SmapiUpdateAnimKey));
            foreach (var extractPct in new[] { 35, 70, 100 })
            {
                cts.Token.ThrowIfCancellationRequested();
                SmapiUpdateProgress = 70 + extractPct * 12 / 100;
                SmapiUpdateMessage = $"[模拟] 正在解压安装包 · {extractPct}%";
                await Task.Delay(120, cts.Token);
            }

            cts.Token.ThrowIfCancellationRequested();
            SmapiUpdateProgress = 84;
            SmapiUpdateMessage = "[模拟] 正在备份原 SMAPI 文件…";
            Set(ref _smapiUpdateAnimKey, "sim:backup", nameof(SmapiUpdateAnimKey));
            await Task.Delay(180, cts.Token);

            // 进入写入阶段：取消按钮真正禁用并自动变灰（Opacity=0.45）
            _canCancelSmapiUpdate = false;
            CancelSmapiUpdateCommand.RaiseCanExecuteChanged();
            SmapiUpdateProgress = 90;
            SmapiUpdateMessage = "[模拟] 正在写入 SMAPI 4.5.2…";
            Set(ref _smapiUpdateAnimKey, "sim:install:90", nameof(SmapiUpdateAnimKey));
            await Task.Delay(550);

            SmapiUpdateProgress = 99;
            SmapiUpdateMessage = "[模拟] 正在校验安装结果…";
            Set(ref _smapiUpdateAnimKey, "sim:install:99", nameof(SmapiUpdateAnimKey));
            await Task.Delay(250);

            if (string.Equals(mode, "rollback", StringComparison.OrdinalIgnoreCase))
            {
                var (passed, summary) = await Task.Run(() =>
                    SmapiUpdater.RunRollbackSelfTest(Path.Combine(_dataDirectory, "smapi-update")));
                SmapiUpdateFailed = true;
                SmapiUpdateSucceeded = false;
                CanOpenSmapiDownloadPage = true;
                SmapiUpdateMessage = $"[模拟失败] {summary}";
                Set(ref _smapiUpdateAnimKey, "sim:rollback:" + DateTimeOffset.UtcNow.Ticks, nameof(SmapiUpdateAnimKey));
            }
            else
            {
                SmapiUpdateProgress = 100;
                SmapiUpdateFailed = false;
                SmapiUpdateSucceeded = true;
                CanOpenSmapiDownloadPage = false;
                SmapiUpdateMessage = "✓ [模拟] 已更新至 4.5.2（未改动真实目录）";
                Set(ref _smapiUpdateAnimKey, "sim:done:" + DateTimeOffset.UtcNow.Ticks, nameof(SmapiUpdateAnimKey));
            }
        }
        catch (OperationCanceledException)
        {
            SmapiUpdateFailed = false;
            SmapiUpdateSucceeded = false;
            SmapiUpdateMessage = "[模拟] 已取消更新";
            Set(ref _smapiUpdateAnimKey, "sim:cancelled:" + DateTimeOffset.UtcNow.Ticks, nameof(SmapiUpdateAnimKey));
        }
        finally
        {
            _smapiUpdateCts = null;
            _canCancelSmapiUpdate = false;
            IsUpdatingSmapi = false;
            IsSmapiProgressIndeterminate = false;
            RaiseSmapiActionProperties();
        }
    }
    private string _performanceText = "";
    public string PerformanceText
    {
        get => _performanceText;
        internal set => Set(ref _performanceText, value);
    }
    private bool _measuringFrames;
    public bool MeasuringFrames
    {
        get => _measuringFrames;
        internal set
        {
            if (Set(ref _measuringFrames, value)) Raise(nameof(PerformanceAction));
        }
    }
    public string PerformanceAction => MeasuringFrames ? "停止监测" : "性能监测";

    internal event Action? ExperimentalFeatureChanged;

    private string? _experimentalSaveError;
    public bool ExperimentalParseRequirementNotes
    {
        get => _settings.ExperimentalParseRequirementNotes;
        set
        {
            if (value == _settings.ExperimentalParseRequirementNotes) return;
            bool previous = _settings.ExperimentalParseRequirementNotes;
            _settings.ExperimentalParseRequirementNotes = value;
            _persist();
            _experimentalSaveError = PersistenceError?.Invoke();
            if (_experimentalSaveError is not null) _settings.ExperimentalParseRequirementNotes = previous;
            Raise(nameof(ExperimentalParseRequirementNotes));
            Raise(nameof(HasExperimentalSaveError));
            Raise(nameof(ExperimentalSaveHint));
            if (_experimentalSaveError is null) ExperimentalFeatureChanged?.Invoke();
        }
    }

    public bool HasExperimentalSaveError => !string.IsNullOrWhiteSpace(_experimentalSaveError);

    public string ExperimentalSaveHint => HasExperimentalSaveError ? "设置未保存，已恢复原状态。请重试。" : string.Empty;

    private string? _debugSaveError;
    public bool DebugMode
    {
        get => _settings.DebugMode;
        set
        {
            if (value == _settings.DebugMode) return;
            if (value) _developerToolsUnlocked = true;
            bool previous = _settings.DebugMode;
            _settings.DebugMode = value;
            _persist();
            _debugSaveError = PersistenceError?.Invoke();
            if (_debugSaveError is not null) _settings.DebugMode = previous;
            Raise(nameof(DebugMode));
            Raise(nameof(DeveloperToolsVisible));
            Raise(nameof(DebugModeHint));
            Raise(nameof(PreviewIntroHint));
            Raise(nameof(CanDebugAnimation));
            Raise(nameof(CanDebugSelection));
            DebugSimulateSmapiCommand.RaiseCanExecuteChanged();
        }
    }

    public string DebugModeHint => _debugSaveError is not null ? "设置未保存，已恢复原状态。请重试。"
        : !DebugMode ? "启用动画预览快捷键、性能监测和本机诊断。"
        : "快捷键仅在启动器内生效。性能监测需单独开启，关闭调试模式会清空采样。";

    public bool CanDebugAnimation => DebugMode && Behaviors.Motion.Enabled;
    public bool CanDebugSelection => CanDebugAnimation && _settings.StartupIntro != IntroStyle.Off;
    public string DebugIntroHint => !Behaviors.Motion.Enabled ? "系统已关闭动画，暂时无法预览。"
        : (_settings.StartupIntro == IntroStyle.Off ? "启动动画已关闭，仍可单独预览。  " : "")
        + "按住 Shift 慢放，按 Esc 跳过。预览不会更改启动设置。";

    public string PreviewIntroHint => DebugMode
        ? "F5 当前动画 · F6 旧版对照 · 按住 Shift 慢放 · Esc 跳过"
        : "预览启动动画，按 Esc 跳过";

    public int StartupIntroIndex
    {
        get => (int)_settings.StartupIntro;
        set
        {
            var next = (IntroStyle)value;
            if (!Enum.IsDefined(next) || next == _settings.StartupIntro) return;
            var previous = _settings.StartupIntro;
            _settings.StartupIntro = next;
            _persist();
            _introSaveError = PersistenceError?.Invoke();
            if (_introSaveError is not null) _settings.StartupIntro = previous;
            Raise(nameof(StartupIntroIndex));
            Raise(nameof(StartupIntroHint));
            Raise(nameof(HasStartupIntroHint));
            Raise(nameof(DebugIntroHint));
            Raise(nameof(CanDebugSelection));
            PreviewIntroCommand.RaiseCanExecuteChanged();
        }
    }

    private string? _introSaveError;
    public string StartupIntroHint => _introSaveError is not null ? "保存失败，请重试"
        : _settings.StartupIntro != IntroStyle.Off && !Behaviors.Motion.Enabled ? "系统动画已关闭"
        : string.Empty;

    public bool HasStartupIntroHint => !string.IsNullOrWhiteSpace(StartupIntroHint);

    internal event Action? FolderPreferenceChanged;

    public bool FoldSingleModFolders
    {
        get => _settings.FoldSingleModFolders;
        set
        {
            if (value == _settings.FoldSingleModFolders) return;
            _settings.FoldSingleModFolders = value;
            _persist();
            Raise();
            FolderPreferenceChanged?.Invoke();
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

    private string _displayLogMessage = string.Empty;

    public string? LogMessage
    {
        get => _logMessage;
        private set
        {
            if (Set(ref _logMessage, value))
            {
                if (!string.IsNullOrEmpty(value))
                {
                    _displayLogMessage = value;
                    Raise(nameof(DisplayLogMessage));
                }
                Raise(nameof(HasLogMessage));
            }
        }
    }

    public string DisplayLogMessage => _displayLogMessage;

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
        Raise(nameof(IsDarkMode));
        _persist();
        _refresh();
        Raise(property);
    }
}
