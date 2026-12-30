using System.Windows.Threading;
using ValleyLauncher.Core.Downloads;

namespace ValleyLauncher.App.ViewModels;

/// <summary>
/// 全局右下角可折叠下载胶囊与上浮队列浮层的视图模型。
/// 四态生命周期：空闲收起圆钮 ↔ 进行中自动展开 ↔ 待安装/需处理常驻展开 ↔ 全部完成 8 秒绿态停留后回缩。
/// </summary>
public sealed class DownloadTrayViewModel : ObservableObject, IDisposable
{
    internal static readonly TimeSpan DefaultCompletionDwell = TimeSpan.FromSeconds(8);

    private readonly IDownloadQueue _queue;
    private readonly Action _openTasksPage;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action _recomputeAction;
    private readonly object _eventGate = new();

    private readonly Dictionary<Guid, DownloadState> _knownJobStates = new();
    private readonly HashSet<Guid> _sessionBatchJobIds = new();
    private readonly HashSet<Guid> _sessionCompletedJobIds = new();
    private readonly HashSet<Guid> _batchActiveIdsSinceRecompute = new();
    private readonly HashSet<Guid> _doneIdsSinceRecompute = new();

    private DispatcherTimer? _completionTimer;
    private int _recomputePending;
    private bool _disposed;
    private bool _onTasksPage;
    private bool _isVisible = true;
    private bool _isExpanded;
    private bool _isPopoverOpen;
    private bool _sawActiveSinceLastRecompute;
    private bool _sessionSawActive;
    private bool _inCompletionDwell;
    private bool _collapseWhenPopoverCloses;
    private int _completedDwellCount;
    private string? _completedModName;
    private string? _dismissedSummarySignature;
    private string? _currentAttentionSignature;

    private string _toneKind = "idle";
    private string _headlineText = string.Empty;
    private string _subText = string.Empty;
    private string _toolTipText = "下载队列（点击查看）";
    private bool _showProgress;
    private int _progressPercent;
    private bool _isIndeterminate;
    private int _badgeCount;
    private bool _showBadge;
    private bool _canDismissPill;

    public DownloadTrayViewModel(TasksPageViewModel tasksPage, IDownloadQueue queue, Action openTasksPage)
    {
        TasksPage = tasksPage ?? throw new ArgumentNullException(nameof(tasksPage));
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        _openTasksPage = openTasksPage ?? throw new ArgumentNullException(nameof(openTasksPage));
        _recomputeAction = RunCoalescedRecompute;

        TogglePopoverCommand = new RelayCommand(TogglePopover);
        ClosePopoverCommand = new RelayCommand(() => IsPopoverOpen = false);
        DismissPillCommand = new RelayCommand(DismissPill);
        OpenTasksPageCommand = new RelayCommand(() =>
        {
            IsPopoverOpen = false;
            _openTasksPage();
        });

        // 记录初始已有任务状态，避免历史 Done 记录误触发「刚完成」绿态停留。
        foreach (var job in _queue.Jobs)
        {
            _knownJobStates[job.Id] = job.State;
        }

        _queue.JobChanged += OnQueueJobChanged;
        _queue.JobsChanged += OnQueueJobsChanged;

        Recompute();
    }

    public TasksPageViewModel TasksPage { get; }

    public bool IsVisible
    {
        get => _isVisible;
        private set => Set(ref _isVisible, value);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        private set
        {
            if (Set(ref _isExpanded, value))
            {
                Raise(nameof(IsCollapsed));
            }
        }
    }

    public bool IsCollapsed => !_isExpanded;

    public bool IsPopoverOpen
    {
        get => _isPopoverOpen;
        set
        {
            var next = value && _isVisible;
            if (!Set(ref _isPopoverOpen, next))
            {
                return;
            }

            if (!next && _collapseWhenPopoverCloses)
            {
                _collapseWhenPopoverCloses = false;
                _inCompletionDwell = false;
                Recompute();
            }
        }
    }

    /// <summary>视觉语义：idle / active / pending / error / done。</summary>
    public string ToneKind
    {
        get => _toneKind;
        private set => Set(ref _toneKind, value);
    }

    public string HeadlineText
    {
        get => _headlineText;
        private set => Set(ref _headlineText, value);
    }

    public string SubText
    {
        get => _subText;
        private set
        {
            if (Set(ref _subText, value))
            {
                Raise(nameof(HasSubText));
            }
        }
    }

    public bool HasSubText => !string.IsNullOrWhiteSpace(_subText);

    public string ToolTipText
    {
        get => _toolTipText;
        private set => Set(ref _toolTipText, value);
    }

    public bool ShowProgress
    {
        get => _showProgress;
        private set => Set(ref _showProgress, value);
    }

    public int ProgressPercent
    {
        get => _progressPercent;
        private set => Set(ref _progressPercent, value);
    }

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        private set => Set(ref _isIndeterminate, value);
    }

    public int BadgeCount
    {
        get => _badgeCount;
        private set
        {
            if (Set(ref _badgeCount, value))
            {
                Raise(nameof(BadgeText));
            }
        }
    }

    public string BadgeText => _badgeCount > 99 ? "99+" : _badgeCount.ToString();

    public bool ShowBadge
    {
        get => _showBadge;
        private set => Set(ref _showBadge, value);
    }

    public bool CanDismissPill
    {
        get => _canDismissPill;
        private set => Set(ref _canDismissPill, value);
    }

    public RelayCommand TogglePopoverCommand { get; }

    public RelayCommand ClosePopoverCommand { get; }

    public RelayCommand DismissPillCommand { get; }

    public RelayCommand OpenTasksPageCommand { get; }

    internal TimeSpan CompletionDwellDuration { get; set; } = DefaultCompletionDwell;

    public void SetOnTasksPage(bool onTasksPage)
    {
        if (_onTasksPage == onTasksPage)
        {
            return;
        }

        _onTasksPage = onTasksPage;
        if (onTasksPage)
        {
            IsPopoverOpen = false;
        }

        IsVisible = !onTasksPage;
    }

    public void Refresh()
    {
        if (_disposed)
        {
            return;
        }

        if (_dispatcher.CheckAccess())
        {
            Recompute();
        }
        else
        {
            ScheduleRecompute();
        }
    }

    internal void ForceRecomputeForTest() => Recompute();

    internal void ExpireCompletionDwellForTest() => OnCompletionTimerTick(this, EventArgs.Empty);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.JobChanged -= OnQueueJobChanged;
        _queue.JobsChanged -= OnQueueJobsChanged;
        StopCompletionTimer();
    }

    private void TogglePopover()
    {
        if (!IsVisible)
        {
            return;
        }

        IsPopoverOpen = !IsPopoverOpen;
    }

    private void DismissPill()
    {
        if (_inCompletionDwell)
        {
            StopCompletionTimer();
            _inCompletionDwell = false;
            _collapseWhenPopoverCloses = false;
            Recompute();
            return;
        }

        if (_currentAttentionSignature is not null)
        {
            _dismissedSummarySignature = _currentAttentionSignature;
            Recompute();
        }
    }

    private void OnQueueJobChanged(object? sender, DownloadJob job)
    {
        if (_disposed)
        {
            return;
        }

        lock (_eventGate)
        {
            if (job.IsActive)
            {
                _sawActiveSinceLastRecompute = true;
                _batchActiveIdsSinceRecompute.Add(job.Id);
            }
            else if (job.State == DownloadState.Done)
            {
                _doneIdsSinceRecompute.Add(job.Id);
            }
        }

        ScheduleRecompute();
    }

    private void OnQueueJobsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ScheduleRecompute();
    }

    private void ScheduleRecompute()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (Interlocked.Exchange(ref _recomputePending, 1) != 0)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.DataBind, _recomputeAction);
    }

    private void RunCoalescedRecompute()
    {
        Interlocked.Exchange(ref _recomputePending, 0);
        if (_disposed)
        {
            return;
        }

        Recompute();
    }

    private void Recompute()
    {
        bool sawActiveEvent;
        List<Guid>? activeEventIds = null;
        List<Guid>? doneEventIds = null;

        lock (_eventGate)
        {
            sawActiveEvent = _sawActiveSinceLastRecompute;
            _sawActiveSinceLastRecompute = false;

            if (_batchActiveIdsSinceRecompute.Count > 0)
            {
                activeEventIds = new List<Guid>(_batchActiveIdsSinceRecompute);
                _batchActiveIdsSinceRecompute.Clear();
            }

            if (_doneIdsSinceRecompute.Count > 0)
            {
                doneEventIds = new List<Guid>(_doneIdsSinceRecompute);
                _doneIdsSinceRecompute.Clear();
            }
        }

        var jobs = _queue.Jobs;
        var seenIds = new HashSet<Guid>();
        var allUniqueJobs = new List<DownloadJob>(jobs.Count);
        var activeJobs = new List<DownloadJob>();
        var downloadedJobs = new List<DownloadJob>();
        var failedJobs = new List<DownloadJob>();
        var historyCount = 0;

        foreach (var job in jobs)
        {
            if (!seenIds.Add(job.Id))
            {
                continue;
            }

            allUniqueJobs.Add(job);

            if (job.IsActive)
            {
                activeJobs.Add(job);
            }
            else if (job.State == DownloadState.Downloaded)
            {
                downloadedJobs.Add(job);
            }
            else if (job.State is DownloadState.Failed or DownloadState.Expired)
            {
                failedJobs.Add(job);
            }
            else if (job.State is DownloadState.Done or DownloadState.Cancelled)
            {
                historyCount++;
            }
        }

        // 从非活跃态进入新一轮活跃突发时，重置本轮批次统计。
        var enteringNewBurst = !_sessionSawActive && (activeJobs.Count > 0 || sawActiveEvent);
        if (enteringNewBurst)
        {
            _sessionBatchJobIds.Clear();
            _sessionCompletedJobIds.Clear();
        }

        if (activeEventIds is not null)
        {
            foreach (var id in activeEventIds)
            {
                _sessionBatchJobIds.Add(id);
            }
        }

        foreach (var active in activeJobs)
        {
            _sessionBatchJobIds.Add(active.Id);
        }

        if (activeJobs.Count > 0 || sawActiveEvent)
        {
            _sessionSawActive = true;
        }

        if (doneEventIds is not null)
        {
            foreach (var id in doneEventIds)
            {
                if (_sessionSawActive || _sessionBatchJobIds.Contains(id))
                {
                    _sessionCompletedJobIds.Add(id);
                }
            }
        }

        foreach (var job in allUniqueJobs)
        {
            if (job.State == DownloadState.Done &&
                (!_knownJobStates.TryGetValue(job.Id, out var previousState) || previousState != DownloadState.Done) &&
                (_sessionSawActive || _sessionBatchJobIds.Contains(job.Id)))
            {
                _sessionCompletedJobIds.Add(job.Id);
            }
        }

        _knownJobStates.Clear();
        foreach (var job in allUniqueJobs)
        {
            _knownJobStates[job.Id] = job.State;
        }

        // ── 状态 1：进行中（Waiting | Resolving | Downloading | Installing）──────────
        if (activeJobs.Count > 0)
        {
            StopCompletionTimer();
            _inCompletionDwell = false;
            _collapseWhenPopoverCloses = false;
            _dismissedSummarySignature = null;
            _currentAttentionSignature = null;

            ApplyActiveState(activeJobs, allUniqueJobs);
            return;
        }

        // ── 状态 2：待处理 / 需关注（Downloaded | Failed | Expired）─────────────────
        if (downloadedJobs.Count > 0 || failedJobs.Count > 0)
        {
            StopCompletionTimer();
            _inCompletionDwell = false;
            _collapseWhenPopoverCloses = false;
            _sessionSawActive = false;
            _sessionBatchJobIds.Clear();
            _sessionCompletedJobIds.Clear();

            ApplyAttentionState(downloadedJobs, failedJobs);
            return;
        }

        // ── 状态 3：本轮全部完成后的 8 秒绿态停留 ────────────────────────────────
        _dismissedSummarySignature = null;
        _currentAttentionSignature = null;

        if (_sessionSawActive)
        {
            _sessionSawActive = false;
            var completedCount = _sessionCompletedJobIds.Count;
            _completedModName = completedCount == 1 && allUniqueJobs.FirstOrDefault(job => _sessionCompletedJobIds.Contains(job.Id)) is { } completed
                ? DisplayModName(completed) : null;
            _sessionBatchJobIds.Clear();
            _sessionCompletedJobIds.Clear();

            if (completedCount > 0)
            {
                _inCompletionDwell = true;
                _collapseWhenPopoverCloses = false;
                _completedDwellCount = completedCount;
                ApplyDoneDwellState(completedCount);
                StartCompletionTimer();
                return;
            }
        }

        if (_inCompletionDwell)
        {
            ApplyDoneDwellState(_completedDwellCount);
            return;
        }

        // ── 状态 4：空闲收起圆钮 ─────────────────────────────────────────────────
        ApplyIdleState(historyCount);
    }

    private void ApplyActiveState(List<DownloadJob> activeJobs, List<DownloadJob> allUniqueJobs)
    {
        ToneKind = "active";
        IsExpanded = true;
        ShowProgress = true;
        CanDismissPill = false;
        BadgeCount = activeJobs.Count;
        ShowBadge = false;

        if (activeJobs.Count == 1)
        {
            var job = activeJobs[0];
            HeadlineText = DisplayModName(job);

            var indeterminate = job.State is DownloadState.Waiting
                or DownloadState.Resolving
                or DownloadState.Installing
                || (job.State == DownloadState.Downloading && job.ExpectedBytes <= 0);

            IsIndeterminate = indeterminate;
            ProgressPercent = job.ProgressPercent;
            SubText = job.State switch
            {
                DownloadState.Waiting => "排队中…",
                DownloadState.Resolving => "获取链接…",
                DownloadState.Installing => "安装中…",
                DownloadState.Downloading when job.ExpectedBytes > 0 => $"下载中 · {job.ProgressPercent}%",
                DownloadState.Downloading when job.BytesReceived > 0 => $"下载中 · {DownloadRowViewModel.FormatBytes(job.BytesReceived)}",
                _ => "下载中…",
            };
        }
        else
        {
            var batchJobs = new List<DownloadJob>(activeJobs.Count + _sessionCompletedJobIds.Count);
            foreach (var job in allUniqueJobs)
            {
                if (job.IsActive ||
                    (_sessionBatchJobIds.Contains(job.Id) &&
                     job.State is DownloadState.Done or DownloadState.Downloaded))
                {
                    batchJobs.Add(job);
                }
            }

            if (batchJobs.Count == 0)
            {
                batchJobs.AddRange(activeJobs);
            }

            var totalBatch = Math.Max(activeJobs.Count, batchJobs.Count);
            var runningCount = activeJobs.Count(j => j.State is DownloadState.Downloading or DownloadState.Installing);

            HeadlineText = $"下载任务 · 共 {totalBatch} 项";

            var (percent, indeterminate) = ComputeAggregateProgress(batchJobs, runningCount);
            ProgressPercent = percent;
            IsIndeterminate = indeterminate;
            var installing = activeJobs.Count(j => j.State == DownloadState.Installing);
            var state = runningCount == 0 ? "准备中…" : installing == runningCount ? "安装中…"
                : installing > 0 ? "下载并安装中" : "下载中";
            SubText = indeterminate || installing == runningCount ? state : $"{state} · {percent}%";
        }

        ToolTipText = $"{HeadlineText} · {SubText}";
    }

    private static (int Percent, bool IsIndeterminate) ComputeAggregateProgress(
        List<DownloadJob> batchJobs,
        int runningCount)
    {
        if (batchJobs.Count == 0)
        {
            return (0, true);
        }

        var allHaveExpected = true;
        long totalExpected = 0;
        long totalReceived = 0;

        foreach (var job in batchJobs)
        {
            if (job.ExpectedBytes <= 0)
            {
                allHaveExpected = false;
                break;
            }

            totalExpected += job.ExpectedBytes;
            var received = job.State is DownloadState.Done or DownloadState.Downloaded or DownloadState.Installing
                ? job.ExpectedBytes
                : Math.Clamp(job.BytesReceived, 0, job.ExpectedBytes);
            totalReceived += received;
        }

        if (allHaveExpected && totalExpected > 0)
        {
            var weighted = (int)Math.Clamp(totalReceived * 100L / totalExpected, 0, 100);
            var indeterminate = runningCount == 0 && totalReceived == 0;
            return (weighted, indeterminate);
        }

        var hasMeasurableProgress = false;
        double sumPercent = 0;

        foreach (var job in batchJobs)
        {
            if (job.State is DownloadState.Done or DownloadState.Downloaded or DownloadState.Installing)
            {
                sumPercent += 100;
                hasMeasurableProgress = true;
            }
            else if (job.ExpectedBytes > 0)
            {
                sumPercent += job.ProgressPercent;
                hasMeasurableProgress = true;
            }
        }

        if (!hasMeasurableProgress)
        {
            return (0, true);
        }

        var average = (int)Math.Clamp(Math.Round(sumPercent / batchJobs.Count), 0, 100);
        return (average, false);
    }

    private void ApplyAttentionState(List<DownloadJob> downloadedJobs, List<DownloadJob> failedJobs)
    {
        var signature = BuildAttentionSignature(downloadedJobs, failedJobs);
        _currentAttentionSignature = signature;

        var isPending = downloadedJobs.Count > 0;
        var tone = isPending ? "pending" : "error";
        var badgeCount = downloadedJobs.Count + failedJobs.Count;
        var headline = badgeCount == 1
            ? DisplayModName(isPending ? downloadedJobs[0] : failedJobs[0])
            : "下载任务";
        var subText = badgeCount == 1
            ? (isPending ? "待安装" : failedJobs[0].State == DownloadState.Expired ? "链接已过期" : "任务失败")
            : !isPending ? $"{failedJobs.Count} 项需处理"
            : failedJobs.Count == 0 ? $"{downloadedJobs.Count} 项待安装"
            : $"{downloadedJobs.Count} 项待安装 · {failedJobs.Count} 项需处理";
        var manuallyCollapsed = string.Equals(_dismissedSummarySignature, signature, StringComparison.Ordinal);

        ToneKind = tone;
        HeadlineText = headline;
        SubText = subText;
        ShowProgress = false;
        ProgressPercent = 0;
        IsIndeterminate = false;
        BadgeCount = badgeCount;
        ShowBadge = true;
        IsExpanded = !manuallyCollapsed;
        CanDismissPill = !manuallyCollapsed;
        ToolTipText = $"{headline} · {subText}";
    }

    private void ApplyDoneDwellState(int completedCount)
    {
        ToneKind = "done";
        IsExpanded = true;
        ShowProgress = false;
        ProgressPercent = 100;
        IsIndeterminate = false;
        BadgeCount = 0;
        ShowBadge = false;
        CanDismissPill = true;
        HeadlineText = _completedModName ?? "下载任务";
        SubText = completedCount > 1 ? $"已完成 {completedCount} 项" : "安装完成";
        ToolTipText = $"{HeadlineText} · {SubText}";
    }

    private void ApplyIdleState(int historyCount)
    {
        ToneKind = "idle";
        IsExpanded = false;
        ShowProgress = false;
        ProgressPercent = 0;
        IsIndeterminate = false;
        BadgeCount = 0;
        ShowBadge = false;
        CanDismissPill = false;
        HeadlineText = string.Empty;
        SubText = string.Empty;
        ToolTipText = historyCount > 0
            ? $"下载队列 · {historyCount} 条历史"
            : "下载队列（点击查看）";
    }

    private void StartCompletionTimer()
    {
        if (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (_completionTimer is null)
        {
            _completionTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = CompletionDwellDuration,
            };
            _completionTimer.Tick += OnCompletionTimerTick;
        }
        else
        {
            _completionTimer.Stop();
            _completionTimer.Interval = CompletionDwellDuration;
        }

        _completionTimer.Start();
    }

    private void StopCompletionTimer()
    {
        _completionTimer?.Stop();
    }

    private void OnCompletionTimerTick(object? sender, EventArgs e)
    {
        StopCompletionTimer();
        if (_disposed || !_inCompletionDwell)
        {
            return;
        }

        if (_isPopoverOpen)
        {
            _collapseWhenPopoverCloses = true;
            return;
        }

        _inCompletionDwell = false;
        _collapseWhenPopoverCloses = false;
        Recompute();
    }

    private static string BuildAttentionSignature(List<DownloadJob> downloadedJobs, List<DownloadJob> failedJobs)
    {
        var items = new List<(Guid Id, DownloadState State)>(downloadedJobs.Count + failedJobs.Count);
        foreach (var job in downloadedJobs)
        {
            items.Add((job.Id, job.State));
        }

        foreach (var job in failedJobs)
        {
            items.Add((job.Id, job.State));
        }

        items.Sort(static (a, b) => a.Id.CompareTo(b.Id));
        return string.Join("|", items.Select(static item => $"{item.Id:N}:{(int)item.State}"));
    }

    private static string DisplayModName(DownloadJob job)
    {
        if (!string.IsNullOrWhiteSpace(job.ModName))
        {
            return job.ModName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(job.FileName))
        {
            return job.FileName.Trim();
        }

        return $"模组 #{job.ModId}";
    }
}
