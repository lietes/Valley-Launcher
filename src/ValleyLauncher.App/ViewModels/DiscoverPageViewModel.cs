using System.Globalization;
using System.IO;
using System.Collections.ObjectModel;
using System.Net.Http;
using System.Windows.Input;
using System.Windows.Threading;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.ViewModels;

/// <summary>
/// The Discover page: browse/search Nexus, open a detail view, and hand a chosen file to the
/// download queue. All business state lives here, so the Window/Page/Journal layouts share it.
/// </summary>
public sealed class DiscoverPageViewModel : PageViewModel
{
    public const int PageSize = 24;

    private readonly INexusCatalog _catalog;
    private readonly IImageCache _images;
    private readonly INexusConnection _connection;
    private readonly IDownloadQueue _queue;
    private readonly IModSourceReader _sources;
    private readonly Func<ModScanResult?> _localScan;
    private readonly Func<Guid, Task<string?>> _installDownload;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action _goSettings;
    private readonly Action _goTasks;
    private readonly Action<string> _openUrl;
    private readonly Func<bool>? _isAutoInstallEnabled;
    private readonly Func<bool>? _isRequirementNotesParsingEnabled;
    private readonly SemaphoreSlim _imageGate = new(4);

    /// <summary>
    /// 结果区唯一的状态来源：加载 / 有结果 / 空结果 / 失败。
    /// 页面上的 IsLoading、IsEmpty、空结果面板都从这里派生，避免多个布尔值各说各话。
    /// </summary>
    private enum ResultState
    {
        Loading,
        Loaded,
        Empty,
        Failed
    }

    private CancellationTokenSource? _loadCts;
    private int _generation;
    private NexusModSort _sort = NexusModSort.Popular;
    private string? _selectedCategory;
    private bool _loaded;
    // 当前结果集的条件：要么是关键词，要么是模组尾号。刷新、排序、分类、翻页都复用它。
    private string _filterText = string.Empty;
    private long? _filterModId;
    // 首次进入页面时先显示「加载中」，避免列表请求回来之前出现一片空白。
    private ResultState _state = ResultState.Loading;
    private bool _isDetailVisible;
    private bool _isDetailLoading;
    private string _searchText = string.Empty;
    private string _countText = string.Empty;
    private string? _message;
    private bool _messageIsError;
    private double _scrollOffset;
    private ModDetailViewModel? _detail;
    // 分页：一页 24 个，按「搜索词 × 尾号 × 分类 × 排序 × 页码」复合键缓存，切回旧分类/排序秒开不串页。
    private const int MaxCachedPages = 16;
    private readonly Dictionary<PageCacheKey, PageSnapshot> _pageCache = new();
    private long _cacheClock;

    // 详情缓存：同一模组再次打开不再请求，最多保留 8 个详情（体积比列表页大，数量要更保守）。
    private const int MaxCachedDetails = 8;
    private readonly Dictionary<long, CachedDetail> _detailCache = new();
    private long _detailClock;
    private readonly Stack<long> _detailHistory = new();

    private int _currentPage = 1;
    private int _totalPages;
    private int _totalCount;
    private string _pageJumpText = string.Empty;

    public DiscoverPageViewModel(
        NexusServices services,
        Action goSettings,
        Action goTasks,
        Action<string> openUrl,
        Func<ModScanResult?> localScan,
        Func<Guid, Task<string?>> installDownload,
        Func<bool>? isAutoInstallEnabled = null,
        Func<bool>? isRequirementNotesParsingEnabled = null,
        IModSourceReader? localSources = null)
        : base("发现模组", "\uE721", "发现模组", string.Empty)
    {
        _catalog = services.Catalog;
        _images = services.Images;
        _connection = services.Connection;
        _queue = services.Downloads;
        _sources = localSources ?? services.Sources;
        _localScan = localScan;
        _installDownload = installDownload;
        _goSettings = goSettings;
        _goTasks = goTasks;
        _openUrl = openUrl;
        _isAutoInstallEnabled = isAutoInstallEnabled;
        _isRequirementNotesParsingEnabled = isRequirementNotesParsingEnabled;
        _queue.JobChanged += OnDownloadJobChanged;
        _queue.JobsChanged += (_, _) => OnUiThread(() => VisibleDetail?.RefreshDownloadState());

        SearchCommand = new RelayCommand(() => _ = SearchNowAsync());
        RefreshCommand = new RelayCommand(() => _ = RefreshAsync());
        RetryCommand = new RelayCommand(() => _ = RefreshAsync());
        GoToPageCommand = new RelayCommand<PageLinkViewModel>(link =>
        {
            if (link is { Page: > 0 })
            {
                _ = GoToPageAsync(link.Page);
            }
        });
        PrevPageCommand = new RelayCommand(() => _ = GoToPageAsync(CurrentPage - 1));
        NextPageCommand = new RelayCommand(() => _ = GoToPageAsync(CurrentPage + 1));
        JumpPageCommand = new RelayCommand(() =>
        {
            if (int.TryParse(PageJumpText.Trim(), out var page))
            {
                // 跳页后清掉输入，避免下一次打开还停在上一个页码。
                PageJumpText = string.Empty;
                _ = GoToPageAsync(page);
            }
        });
        SelectModCommand = new RelayCommand<ModCardViewModel>(card =>
        {
            if (card is not null)
            {
                _detailHistory.Clear();
                _ = ShowDetailAsync(card.ModId, null);
            }
        });
        BackCommand = new RelayCommand(CloseDetail);
        OpenSettingsCommand = new RelayCommand(_goSettings);
        GoTasksCommand = new RelayCommand(_goTasks);
        ClearSearchCommand = new RelayCommand(() =>
        {
            SetSearchTextSilently(string.Empty);
            _filterText = string.Empty;
            _filterModId = null;
            _ = ReloadAsync(BuildCurrentQuery(0), useCache: true);
        });
        SelectCategoryCommand = new RelayCommand<string?>(category => SetCategory(category, exitModId: true));
        ClearCategoryCommand = new RelayCommand(() => SetCategory(null, exitModId: false), () => HasSelectedCategory);
        SelectSortCommand = new RelayCommand<NexusModSort>(sort => SetSort(sort));
    }

    public ObservableCollection<ModCardViewModel> Mods { get; } = new();

    public IReadOnlyList<NexusCategoryGroup> CategoryGroups => NexusCategories.Groups;

    public IReadOnlyList<NexusSortOption> SortOptions => NexusCategories.SortOptions;

    public RelayCommand SearchCommand { get; }

    public RelayCommand RefreshCommand { get; }

    public RelayCommand RetryCommand { get; }

    public RelayCommand<PageLinkViewModel> GoToPageCommand { get; }

    public RelayCommand PrevPageCommand { get; }

    public RelayCommand NextPageCommand { get; }

    public RelayCommand JumpPageCommand { get; }

    public RelayCommand<ModCardViewModel> SelectModCommand { get; }

    public RelayCommand BackCommand { get; }

    public RelayCommand OpenSettingsCommand { get; }

    public RelayCommand GoTasksCommand { get; }

    public RelayCommand ClearSearchCommand { get; }

    public RelayCommand<string?> SelectCategoryCommand { get; }

    public RelayCommand ClearCategoryCommand { get; }

    public RelayCommand<NexusModSort> SelectSortCommand { get; }

    public string SearchText
    {
        get => _searchText;
        set => Set(ref _searchText, value);
    }

    public string? SelectedCategory => _selectedCategory;

    public bool HasSelectedCategory => !string.IsNullOrWhiteSpace(_selectedCategory);

    public string SelectedCategoryLabel => HasSelectedCategory
        ? NexusCategories.Translate(_selectedCategory)
        : "全部分类";

    public string SelectedCategoryToolTip => HasSelectedCategory
        ? $"{SelectedCategoryLabel}（{_selectedCategory}）"
        : "按 Nexus 星露谷官方分类筛选";

    public NexusModSort SelectedSort => _sort;

    public string SelectedSortLabel => NexusCategories.SortLabel(_sort);

    public string SelectedSortToolTip => _sort == NexusModSort.Trending
        ? "排序方式：近 30 天内发布，按推荐数排序"
        : $"排序方式：{SelectedSortLabel}";

    public void SetCategory(string? rawCategory, bool exitModId = true)
    {
        var normalized = string.IsNullOrWhiteSpace(rawCategory) ? null : rawCategory.Trim();
        var sameCategory = string.Equals(_selectedCategory, normalized, StringComparison.OrdinalIgnoreCase);
        var shouldExitModId = exitModId && _filterModId.HasValue;
        if (sameCategory && !shouldExitModId)
        {
            return;
        }

        _selectedCategory = normalized;
        if (shouldExitModId)
        {
            // 若此前处于精确尾号搜索，在分类面板中点选任意分类或「全部分类」都会退出尾号模式并按分类浏览。
            _filterModId = null;
            SetSearchTextSilently(string.Empty);
        }

        Raise(nameof(SelectedCategory));
        Raise(nameof(HasSelectedCategory));
        Raise(nameof(SelectedCategoryLabel));
        Raise(nameof(SelectedCategoryToolTip));
        ClearCategoryCommand.RaiseCanExecuteChanged();
        if (_loaded && !_isDetailVisible && (!sameCategory || shouldExitModId) && !_filterModId.HasValue)
        {
            _ = ReloadAsync(BuildCurrentQuery(0), useCache: true);
        }
    }

    public void SetSort(NexusModSort sort)
    {
        if (_sort == sort)
        {
            return;
        }

        _sort = sort;
        Raise(nameof(SelectedSort));
        Raise(nameof(SelectedSortLabel));
        Raise(nameof(SelectedSortToolTip));
        if (_loaded && !_isDetailVisible && !_filterModId.HasValue)
        {
            _ = ReloadAsync(BuildCurrentQuery(0), useCache: true);
        }
    }

    public bool IsLoading => _state == ResultState.Loading;

    /// <summary>当前页（从 1 开始）。</summary>
    public int CurrentPage
    {
        get => _currentPage;
        private set
        {
            if (Set(ref _currentPage, value))
            {
                Raise(nameof(CanGoPrev));
                Raise(nameof(CanGoNext));
            }
        }
    }

    public int TotalPages
    {
        get => _totalPages;
        private set
        {
            if (Set(ref _totalPages, value))
            {
                Raise(nameof(CanGoPrev));
                Raise(nameof(CanGoNext));
            }
        }
    }

    public int TotalCount
    {
        get => _totalCount;
        private set => Set(ref _totalCount, value);
    }

    /// <summary>页码按钮：1 … 当前-1 当前 当前+1 … 末页。</summary>
    public ObservableCollection<PageLinkViewModel> PageLinks { get; } = new();

    public bool CanGoPrev => CurrentPage > 1;

    public bool CanGoNext => TotalPages > 0 && CurrentPage < TotalPages;

    /// <summary>「跳至第 N 页」输入框的内容。</summary>
    public string PageJumpText
    {
        get => _pageJumpText;
        set => Set(ref _pageJumpText, value);
    }

    public bool IsEmpty => _state == ResultState.Empty;

    /// <summary>每次换页/搜索后自增，视图据此播一次列表入场动画（滚动不触发）。</summary>
    public int ResultVersion { get; private set; }

    public bool IsFailed => _state == ResultState.Failed;

    /// <summary>只在「空结果」时显示空面板；错误条归错误条，不用空面板顶替。</summary>
    public bool IsEmptyStateVisible => _state == ResultState.Empty;

    private void SetState(ResultState state)
    {
        if (_state == state)
        {
            return;
        }

        _state = state;
        Raise(nameof(IsLoading));
        Raise(nameof(IsEmpty));
        Raise(nameof(IsFailed));
        Raise(nameof(IsEmptyStateVisible));
    }

    public string CountText
    {
        get => _countText;
        private set => Set(ref _countText, value);
    }

    private string _displayMessage = string.Empty;

    public string? Message
    {
        get => _message;
        private set
        {
            if (Set(ref _message, value))
            {
                if (!string.IsNullOrWhiteSpace(value))
                {
                    _displayMessage = value;
                    Raise(nameof(DisplayMessage));
                }
                Raise(nameof(HasMessage));
                Raise(nameof(IsEmptyStateVisible));
            }
        }
    }

    public string DisplayMessage => _displayMessage;

    public bool HasMessage => !string.IsNullOrWhiteSpace(_message);

    public bool MessageIsError
    {
        get => _messageIsError;
        private set => Set(ref _messageIsError, value);
    }

    public bool IsDetailVisible
    {
        get => _isDetailVisible;
        private set
        {
            if (Set(ref _isDetailVisible, value))
            {
                Raise(nameof(IsListVisible));
                Raise(nameof(IsDetailContentVisible));
            }
        }
    }

    public bool IsListVisible => !_isDetailVisible;

    /// <summary>详情数据还在路上：先显示一个只有「加载中」的空详情页，点卡片立刻有反馈。</summary>
    public bool IsDetailLoading
    {
        get => _isDetailLoading;
        private set => Set(ref _isDetailLoading, value);
    }

    /// <summary>详情内容真正就绪后才显示正文，加载壳不显示旧内容。</summary>
    public bool IsDetailContentVisible => _isDetailVisible && _detail is not null;

    public ModDetailViewModel? Detail
    {
        get => _detail;
        private set
        {
            if (Set(ref _detail, value))
            {
                Raise(nameof(IsDetailContentVisible));
            }
        }
    }

    public double ScrollOffset
    {
        get => _scrollOffset;
        set => _scrollOffset = value;
    }

    internal Action? OnDownloadEnqueued { get; set; }
    internal Func<bool>? AcceptInstallNotice { get; set; }

    /// <summary>Called by the shell whenever the page becomes current.</summary>
    public void OnNavigatedTo()
    {
        if (!_loaded)
        {
            _loaded = true;
            if (!IsDetailVisible && Mods.Count == 0) _ = ReloadAsync(BuildCurrentQuery(0));
        }
        if (VisibleDetail is { } detail)
        {
            RefreshDetail(detail);
        }
    }

    private ModDetailViewModel? VisibleDetail => IsDetailVisible ? Detail : null;

    internal void RefreshLocalInstallation()
    {
        var scan = _localScan();
        VisibleDetail?.RefreshInstallation(scan, _sources);
        RefreshCardsInstallation(Mods, scan);
    }

    private void RefreshCardsInstallation(IReadOnlyList<ModCardViewModel> cards, ModScanResult? scan)
    {
        if (cards.Count == 0)
        {
            return;
        }

        if (scan is null)
        {
            foreach (var card in cards)
            {
                card.SetInstallation(CardInstallState.NotInstalled, null);
            }
            return;
        }

        var index = BuildLocalInstallIndex(scan, _sources);
        foreach (var card in cards)
        {
            if (!index.TryGetValue(card.ModId, out var info))
            {
                card.SetInstallation(CardInstallState.NotInstalled, null);
                continue;
            }

            if (info.AllDisabled)
            {
                card.SetInstallation(CardInstallState.Disabled, info.VersionLabel);
                continue;
            }

            var hasUpdate = info.IsHealthy
                && info.Version is { } localVer
                && ModDetailViewModel.TryParseVersion(card.Model.Version) is { } remoteVer
                && remoteVer > localVer;
            card.SetInstallation(
                hasUpdate ? CardInstallState.UpdateAvailable : CardInstallState.Installed,
                info.VersionLabel);
        }
    }

    private readonly record struct LocalInstallInfo(
        SemanticVersion? Version,
        string? VersionLabel,
        bool AllDisabled,
        bool IsHealthy);

    private static Dictionary<long, LocalInstallInfo> BuildLocalInstallIndex(ModScanResult scan, IModSourceReader sources)
    {
        var result = new Dictionary<long, LocalInstallInfo>();

        if (!string.IsNullOrWhiteSpace(scan.SmapiVersion))
        {
            var trimmed = scan.SmapiVersion.Trim();
            result[2400] = new LocalInstallInfo(
                ModDetailViewModel.TryParseVersion(trimmed),
                ModDetailViewModel.VersionLabel(trimmed),
                AllDisabled: false,
                IsHealthy: true);
        }

        var sourceByUniqueId = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in sources.Load())
        {
            if (record is null || record.ModId <= 0 || string.IsNullOrWhiteSpace(record.UniqueId))
            {
                continue;
            }

            if (!string.Equals(record.GameDomain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            sourceByUniqueId[record.UniqueId] = record.ModId;
        }

        var grouped = new Dictionary<long, List<ScannedMod>>();
        foreach (var mod in scan.Mods)
        {
            if (mod.Manifest is not { } manifest)
            {
                continue;
            }

            var modId = NexusUpdateKeyParser.TryParseNexusModId(manifest.UpdateKeys);
            if (modId is null
                && !NexusUpdateKeyParser.HasAnyNexusKey(manifest.UpdateKeys)
                && !string.IsNullOrWhiteSpace(manifest.UniqueId)
                && sourceByUniqueId.TryGetValue(manifest.UniqueId, out var fallbackId))
            {
                modId = fallbackId;
            }

            if (modId is not > 0)
            {
                continue;
            }

            if (!grouped.TryGetValue(modId.Value, out var list))
            {
                grouped[modId.Value] = list = new List<ScannedMod>(1);
            }

            list.Add(mod);
        }

        foreach (var (modId, mods) in grouped)
        {
            if (modId == 2400 && result.ContainsKey(2400))
            {
                continue;
            }

            var allDisabled = mods.All(m => m.IsDisabled);
            var isHealthy = mods.All(m => !m.Issues.Any(i => i.Kind is ModIssueKind.BrokenManifest or ModIssueKind.DuplicateUniqueId));
            var parsedVersions = mods
                .Select(m => ModDetailViewModel.TryParseVersion(m.Manifest?.Version))
                .Distinct()
                .ToArray();
            var rawVersions = mods
                .Select(m => m.Manifest?.Version?.Trim())
                .Where(v => !string.IsNullOrWhiteSpace(v))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var agreedVersion = parsedVersions.Length == 1 ? parsedVersions[0] : null;
            var label = rawVersions.Length == 1 ? ModDetailViewModel.VersionLabel(rawVersions[0]) : null;
            result[modId] = new LocalInstallInfo(agreedVersion, label, allDisabled, isHealthy);
        }

        return result;
    }

    private void RefreshDetail(ModDetailViewModel detail)
    {
        detail.RefreshInstallation(_localScan(), _sources);
        detail.RefreshDownloadState();
    }

    private void OnDownloadJobChanged(object? sender, DownloadJob job)
    {
        OnUiThread(() =>
        {
            var completed = job.State == DownloadState.Done;
            if (completed)
            {
                RefreshCardsInstallation(Mods, _localScan());
            }

            if (VisibleDetail is not { } detail)
            {
                return;
            }

            var isSelf = detail.Model.ModId == job.ModId;
            var isRequirement = detail.HasRequirementMod(job.ModId);
            if (!isSelf && !isRequirement)
            {
                return;
            }

            if (completed)
            {
                detail.RefreshInstallation(_localScan(), _sources);
            }

            if (isSelf && detail.SelectedFile?.FileId == job.FileId)
            {
                detail.RefreshDownloadState(completed ? job.Id : null);
            }
            else if (isRequirement)
            {
                detail.RefreshRequirementJobs();
            }
        });
    }

    private void OnUiThread(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.DataBind);
        }
    }

    /// <summary>Handles an nxm:// link (forwarded by the single-instance pipe or pasted as text).</summary>
    public Task OpenNxmAsync(NxmLink link, bool automatic = false)
    {
        SearchText = link.ModId.ToString();
        // 在收到授权时捕获目标。查询详情期间可能已收到下一条链接或切换了游戏。
        return ShowDetailAsync(link.ModId, link, automatic ? _queue.Target : null);
    }

    public async Task OpenModAsync(long modId, MissingModRowViewModel? recovery = null)
    {
        _loaded = true;
        _detailHistory.Clear();
        SearchText = modId.ToString();
        await ShowDetailAsync(modId, null, recovery: recovery);
    }

    private async Task OpenRequirementModAsync(long modId)
    {
        if (Detail is { } current && current.Model.ModId != modId)
        {
            current.CloseDescription();
            if (_detailHistory.Count < 16)
            {
                _detailHistory.Push(current.Model.ModId);
            }
        }

        await ShowDetailAsync(modId, null);
    }

    public async Task SearchForTextAsync(string query)
    {
        if (_isDetailLoading)
        {
            ++_generation;
            CancelLoad();
            IsDetailLoading = false;
        }

        _detailHistory.Clear();
        IsDetailVisible = false;
        if (Detail is not null)
        {
            Detail.IsRevealed = false;
        }

        _loaded = true;
        SearchText = query ?? string.Empty;
        await SearchNowAsync();
    }

    private async Task SearchNowAsync()
    {
        var input = NexusInputParser.Parse(_searchText);
        switch (input.Kind)
        {
            case NexusInputKind.Empty:
                _filterText = string.Empty;
                _filterModId = null;
                await ReloadAsync(BuildCurrentQuery(0), useCache: true);
                return;
            case NexusInputKind.Keyword:
                _filterText = input.Keyword ?? _searchText.Trim();
                _filterModId = null;
                await ReloadAsync(BuildCurrentQuery(0), useCache: true);
                return;
            case NexusInputKind.ModId:
            case NexusInputKind.NexusUrl:
                // 尾号/链接也只查列表，由用户点卡片进详情，且服务端查询自动忽略分类限制。
                _filterText = string.Empty;
                _filterModId = input.ModId;
                await ReloadAsync(BuildCurrentQuery(0), useCache: true);
                return;
            case NexusInputKind.NxmLink when NxmLinkParser.TryParse(_searchText, out var link, out _):
                await OpenNxmAsync(link!);
                return;
            case NexusInputKind.Invalid:
                Message = input.Error ?? "无法识别的搜索内容。";
                MessageIsError = true;
                return;
            default:
                _filterText = _searchText.Trim();
                _filterModId = null;
                await ReloadAsync(BuildCurrentQuery(0), useCache: true);
                return;
        }
    }

    private async Task RefreshAsync()
    {
        if (_isDetailVisible && Detail is not null)
        {
            await ShowDetailAsync(Detail.Model.ModId, null);
            return;
        }

        _pageCache.Clear();
        await ReloadAsync(BuildCurrentQuery(0), useCache: false);
    }

    private NexusModQuery BuildCurrentQuery(int offset) =>
        _filterModId is long modId
            ? NexusModQuery.ById(modId, _sort, offset, PageSize)
            : BuildListQuery(_filterText, offset);

    private NexusModQuery BuildListQuery(string text, int offset)
    {
        var trimmed = text.Trim();
        return trimmed.Length == 0
            ? NexusModQuery.Browse(_sort, offset, PageSize, _selectedCategory)
            : new NexusModQuery(trimmed, _sort, offset, PageSize, null, _selectedCategory);
    }

    private PageCacheKey BuildCacheKey(int page) => new(
        _filterModId.HasValue ? string.Empty : _filterText.Trim(),
        _filterModId,
        _filterModId.HasValue ? string.Empty : (_selectedCategory ?? string.Empty),
        _filterModId.HasValue ? NexusModSort.Popular : _sort,
        page);

    private async Task ReloadAsync(NexusModQuery query, bool useCache = false)
    {
        // 换条件（分类/排序/搜索）回到第 1 页；依赖多维缓存键隔离，切回旧分类可直接命中缓存秒开。
        _ = query;
        TotalCount = 0;
        TotalPages = 0;
        CurrentPage = 0;
        PageJumpText = string.Empty;
        await LoadPageAsync(1, useCache: useCache);
    }

    private async Task GoToPageAsync(int page)
    {
        if (TotalPages > 0)
        {
            page = Math.Clamp(page, 1, TotalPages);
        }

        if (page < 1 || (page == CurrentPage && _state == ResultState.Loaded))
        {
            return;
        }

        await LoadPageAsync(page, useCache: true);
    }

    internal Func<CancellationToken, Task>? ExitResultsAsync { get; set; }

    private async Task LoadPageAsync(int page, bool useCache)
    {
        var generation = ++_generation;
        CancelLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var token = cts.Token;
        var cacheKey = BuildCacheKey(page);
        // 请求与旧卡片的退场同时进行，快速切换只显示最后一次结果。
        var exit = Mods.Count > 0 && IsListVisible && ExitResultsAsync is { } animate
            ? animate(token) : Task.CompletedTask;
        if (useCache && _pageCache.TryGetValue(cacheKey, out var cached))
        {
            await exit;
            if (generation != _generation || token.IsCancellationRequested) return;
            cached.LastUsed = ++_cacheClock;
            ShowPage(cached, page);
            ScrollOffset = 0;
            _ = LoadImagesAsync(cached.Cards, token);
            return;
        }

        try
        {
            var query = BuildCurrentQuery((page - 1) * PageSize);
            var pending = Task.Run(() => _catalog.GetModsAsync(query, token), token);
            await exit;
            if (generation == _generation && !token.IsCancellationRequested && !pending.IsCompletedSuccessfully)
            {
                SetState(ResultState.Loading);
                ResetForLoading();
            }

            var result = await pending;
            if (generation != _generation || token.IsCancellationRequested) return;

            var snapshot = new PageSnapshot(
                result.Items.Select(item => new ModCardViewModel(item)).ToList(),
                result.TotalCount,
                Math.Max(1, (result.TotalCount + PageSize - 1) / PageSize))
            {
                LastUsed = ++_cacheClock,
            };
            _pageCache[cacheKey] = snapshot;
            TrimPageCache(cacheKey);
            ShowPage(snapshot, page);
            ScrollOffset = 0;
            _ = LoadImagesAsync(snapshot.Cards, token);
        }
        catch (OperationCanceledException)
        {
            // A newer request replaced this one.
        }
        catch (Exception ex)
        {
            if (generation == _generation)
            {
                ApplyError(ex);
            }
        }
    }

    /// <summary>缓存超过上限时淘汰最久没打开的一页（不淘汰当前页）。</summary>
    private void TrimPageCache(PageCacheKey keep)
    {
        while (_pageCache.Count > MaxCachedPages)
        {
            var oldest = _pageCache
                .Where(pair => !pair.Key.Equals(keep))
                .OrderBy(pair => pair.Value.LastUsed)
                .Select(pair => pair.Key)
                .FirstOrDefault();
            if (oldest is null)
            {
                return;
            }

            _pageCache.Remove(oldest);
        }
    }

    private void ShowPage(PageSnapshot snapshot, int page)
    {
        Message = null;
        MessageIsError = false;
        CurrentPage = page;
        TotalCount = snapshot.TotalCount;
        TotalPages = snapshot.TotalPages;
        if (snapshot.TotalCount == 0)
        {
            CountText = string.Empty;
        }
        else
        {
            var prefix = new List<string>(2);
            if (!_filterModId.HasValue && _sort == NexusModSort.Trending)
            {
                prefix.Add("近 30 天热门");
            }
            if (!_filterModId.HasValue && HasSelectedCategory)
            {
                prefix.Add(SelectedCategoryLabel);
            }

            var baseText = $"第 {CurrentPage} / {TotalPages} 页 · 共 {snapshot.TotalCount:N0} 个模组";
            CountText = prefix.Count > 0 ? $"{string.Join(" · ", prefix)} · {baseText}" : baseText;
        }

        Mods.Clear();
        RefreshCardsInstallation(snapshot.Cards, _localScan());
        foreach (var card in snapshot.Cards)
        {
            Mods.Add(card);
        }

        RebuildPageLinks();
        SetState(snapshot.Cards.Count == 0 ? ResultState.Empty : ResultState.Loaded);
        ResultVersion++;
        Raise(nameof(ResultVersion));
    }

    /// <summary>页码按钮：页数少时全列；页数多时列首页、末页和当前页附近，中间用 … 省略。</summary>
    private void RebuildPageLinks()
    {
        PageLinks.Clear();
        if (TotalPages <= 1)
        {
            return;
        }

        var pages = new SortedSet<int>();
        if (TotalPages <= 7)
        {
            for (var i = 1; i <= TotalPages; i++)
            {
                pages.Add(i);
            }
        }
        else
        {
            pages.Add(1);
            pages.Add(TotalPages);
            for (var i = CurrentPage - 1; i <= CurrentPage + 1; i++)
            {
                if (i >= 1 && i <= TotalPages)
                {
                    pages.Add(i);
                }
            }
        }

        int? previous = null;
        foreach (var number in pages)
        {
            if (previous is int last && number - last > 1)
            {
                PageLinks.Add(PageLinkViewModel.Ellipsis());
            }

            PageLinks.Add(new PageLinkViewModel(number, number == CurrentPage));
            previous = number;
        }
    }

    private sealed record PageCacheKey(
        string SearchText,
        long? ModId,
        string Category,
        NexusModSort Sort,
        int Page);

    /// <summary>一页的完整快照；LastUsed 用于缓存淘汰。</summary>
    private sealed class PageSnapshot(List<ModCardViewModel> cards, int totalCount, int totalPages)
    {
        public List<ModCardViewModel> Cards { get; } = cards;

        public int TotalCount { get; } = totalCount;

        public int TotalPages { get; } = totalPages;

        public long LastUsed { get; set; }
    }

    /// <summary>缓存的详情；LastUsed 用于按最近使用淘汰。</summary>
    private sealed class CachedDetail(ModDetailViewModel detail)
    {
        public ModDetailViewModel Detail { get; } = detail;

        public long LastUsed { get; set; }
    }

    private bool TryGetCachedDetail(long modId, out ModDetailViewModel? detail)
    {
        if (_detailCache.TryGetValue(modId, out var entry))
        {
            entry.LastUsed = ++_detailClock;
            detail = entry.Detail;
            return true;
        }

        detail = null;
        return false;
    }

    private void RememberDetail(long modId, ModDetailViewModel detail)
    {
        _detailCache[modId] = new CachedDetail(detail) { LastUsed = ++_detailClock };
        while (_detailCache.Count > MaxCachedDetails)
        {
            var oldest = _detailCache.MinBy(pair => pair.Value.LastUsed);
            _detailCache.Remove(oldest.Key);
        }
    }

    private async Task ShowDetailAsync(long modId, NxmLink? ticket, DownloadTarget? automatic = null,
        MissingModRowViewModel? recovery = null)
    {
        var generation = ++_generation;
        CancelLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;

        // 详情缓存：同一模组再次打开直接复用上次的详情，不再请求 Nexus。
        // 带 ticket 的 nxm 请求必须重新取（下载票据随链接变化），不走缓存。
        if (ticket is null && recovery is null && TryGetCachedDetail(modId, out var cached) && cached is not null)
        {
            IsDetailLoading = false;
            cached.ClearTransientStatus();
            RefreshDetail(cached);
            cached.IsRevealed = true;
            Detail = cached;
            IsDetailVisible = true;
            if (!cached.HasCover) _ = LoadCoverAsync(cached, cts.Token);
            return;
        }

        // 先把界面切到「空详情页 + 加载中」，点卡片立刻有反馈；
        // 背后的列表和滚动位置保留，返回结果时直接回到原来的结果。
        Detail = null;
        IsDetailLoading = true;
        IsDetailVisible = true;

        try
        {
            // 页面切换取消显示请求，不取消已经收到的独立下载意图；请求与解析全在后台线程启动。
            var token = automatic is null ? cts.Token : CancellationToken.None;
            var model = await Task.Run(() => _catalog.GetModAsync(modId, token), token);
            if (model.ModId != modId) throw new InvalidDataException("返回的模组与请求不一致。");
            if (automatic is null && generation != _generation)
            {
                return;
            }

            // 长说明的标记解析不占用界面线程。已授权的下载不因用户离开此页而取消。
            var blocks = model.Description is { Length: > 1024 }
                ? await Task.Run(() => BbCodeParser.Parse(model.Description),
                    automatic is null ? cts.Token : CancellationToken.None)
                : BbCodeParser.Parse(model.Description);
            if (automatic is null && generation != _generation) return;
            var detail = new ModDetailViewModel(
                model,
                _connection,
                _queue,
                _openUrl,
                _goSettings,
                _goTasks,
                CloseDetail,
                _installDownload,
                ticket,
                _isAutoInstallEnabled, blocks, _images,
                () => OnDownloadEnqueued?.Invoke(), recovery,
                OpenRequirementModAsync,
                id => _catalog.GetModAsync(id),
                _isRequirementNotesParsingEnabled)
            {
                AcceptInstallNotice = () => AcceptInstallNotice?.Invoke() != false
            };
            if (automatic is not null && _isAutoInstallEnabled?.Invoke() == true)
                await detail.TryAutoDownloadAsync(automatic);
            if (generation != _generation) return;
            RefreshDetail(detail);
            Detail = detail;
            if (ticket is null && recovery is null)
            {
                RememberDetail(modId, detail);
            }
            IsDetailLoading = false;
            detail.IsRevealed = true;
            _ = LoadCoverAsync(detail, cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (NexusException ex) when (ex.Kind is NexusErrorKind.NotFound or NexusErrorKind.Gone)
        {
            // 「尾号」敲错、粘贴了文件 ID，或者模组已下架：这属于「没搜到」，不是网络故障。
            // 留在搜索结果页，显示空结果状态，不给红色错误条。
            if (generation == _generation)
            {
                IsDetailLoading = false;
                ShowNoResults();
            }
        }
        catch (Exception ex)
        {
            if (generation == _generation)
            {
                IsDetailLoading = false;
                IsDetailVisible = false;
                Detail = null;
                ApplyError(ex);
            }
        }
    }

    /// <summary>清空结果区。搜索结果内容只在这里重置一次。</summary>
    private void ResetForLoading()
    {
        Mods.Clear();
        CountText = string.Empty;
        Message = null;
        MessageIsError = false;
        ScrollOffset = 0;
    }

    /// <summary>没有搜到：复用同一套重置，再切到空结果状态。</summary>
    private void ShowNoResults()
    {
        ResetForLoading();
        SetState(ResultState.Empty);
        IsDetailVisible = false;
        Detail = null;
    }

    private async Task LoadCoverAsync(ModDetailViewModel detail, CancellationToken cancellationToken)
    {
        try
        {
            await detail.LoadCoverAsync(_images, cancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Task LoadImagesAsync(IReadOnlyList<ModCardViewModel> cards, CancellationToken token) =>
        Task.WhenAll(cards.Where(card => !card.HasCover && !string.IsNullOrWhiteSpace(card.ThumbnailUrl))
            .Select(card => LoadCardImageAsync(card, token)));

    private async Task LoadCardImageAsync(ModCardViewModel card, CancellationToken token)
    {
        try
        {
            await _imageGate.WaitAsync(token);
            try
            {
                var bytes = await _images.GetAsync(card.ThumbnailUrl, token);
                var image = await ImageHelper.DecodeAsync(bytes, 320, token);
                if (!token.IsCancellationRequested && image is not null)
                    card.SetCover(image);
            }
            finally
            {
                _imageGate.Release();
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // 单张封面失败时保留占位，不影响后面的卡片。
        }
    }

    private void CloseDetail()
    {
        if (Detail is { IsDescriptionExpanded: true } expanded)
        {
            expanded.CloseDescription();
            return;
        }

        if (_isDetailLoading)
        {
            // 加载中点返回：作废这次详情请求，避免它回来后又把页面打开。
            ++_generation;
            CancelLoad();
            IsDetailLoading = false;
        }

        if (_detailHistory.Count > 0)
        {
            var previousModId = _detailHistory.Pop();
            _ = ShowDetailAsync(previousModId, null);
            return;
        }

        IsDetailVisible = false;

        // 详情视图保留在树上（只是隐藏），下次打开同一个模组可以直接复用，避免重建整页卡顿。
        if (Detail is not null)
        {
            Detail.ClearTransientStatus();
            Detail.IsRevealed = false;
        }

        // 从 nxm 直达详情时背后没有列表，返回后重新查一次当前条件，避免停在空白页。
        if (Mods.Count == 0)
        {
            _ = ReloadAsync(BuildCurrentQuery(0), useCache: true);
        }
        else
        {
            CancelLoad();
            _loadCts = new CancellationTokenSource();
            _ = LoadImagesAsync(Mods.ToList(), _loadCts.Token);
        }
    }

    private void SetSearchTextSilently(string text)
    {
        var previous = _searchText;
        _searchText = text;
        Raise(nameof(SearchText));
        _ = previous;
    }

    private void CancelLoad()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private void ApplyError(Exception ex)
    {
        SetState(ResultState.Failed);
        Message = "加载失败：" + Describe(ex);
        MessageIsError = true;
    }

    private static string Describe(Exception ex)
    {
        if (ex is NexusException nexus)
        {
            return nexus.Kind switch
            {
                NexusErrorKind.RateLimited => "请求过于频繁，请稍等片刻再试。",
                NexusErrorKind.Unauthorized => "Nexus 拒绝了请求（API Key 无效或未授权）。",
                NexusErrorKind.Forbidden => "当前账户没有权限查看该内容。",
                NexusErrorKind.NotFound => "没有找到这个模组或文件。",
                NexusErrorKind.Gone => "链接已过期。",
                NexusErrorKind.Timeout => "连接超时，请检查网络后重试。",
                NexusErrorKind.Offline => "网络不可用，请检查连接。",
                NexusErrorKind.InvalidResponse => "Nexus 返回了无法解析的数据。",
                NexusErrorKind.ServerError => "Nexus 服务暂时不可用。",
                _ => nexus.Message
            };
        }

        return ex is HttpRequestException
            ? "网络不可用，请检查连接。"
            : ex.Message;
    }
}
