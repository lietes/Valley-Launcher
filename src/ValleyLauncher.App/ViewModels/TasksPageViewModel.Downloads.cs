using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using ValleyLauncher.Core.Downloads;

namespace ValleyLauncher.App.ViewModels;

/// <summary>任务页里的「下载队列」卡片：显示队列状态，并把下载好的压缩包交给安装预览。</summary>
public sealed partial class TasksPageViewModel
{
    private IDownloadQueue? _queue;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private int _refreshPending;
    private string? _queueMessage;
    private bool _queueMessageIsError;
    private bool _isQueueLoading = true;
    private bool _queueLoaded;
    private bool _isInstallingDownload;

    public override int BadgeCount => Downloads.Count;

    public override bool HasBadge => BadgeCount > 0;

    /// <summary>由主窗口注入：跑一次安装预览并把结果写回队列。</summary>
    public Func<DownloadJob, Task<bool>>? InstallDownloadAsync { get; set; }

    /// <summary>由主窗口注入：跳过预览，直接把下载好的压缩包安装到 Mods。</summary>
    public Func<DownloadJob, Task<(bool Success, string? Error)>>? AutoInstallDownloadAsync { get; set; }

    private readonly HashSet<Guid> _autoInstallStarted = new();

    private Guid _installContext = Guid.NewGuid();

    private string? _profileId;

    internal void SetTargetProfile(string? id)
    {
        _profileId = id;
        if (_queue is not null)
            _queue.Target = new DownloadTarget(_installContext, _settings.ModsPath, id, _settings.NxmAutoInstall);
    }

    internal void SyncDownloadTarget() => SetTargetProfile(_profileId);

    internal void InvalidateInstallContext()
    {
        _installContext = Guid.NewGuid();
        SetTargetProfile(null);
    }

    internal string? AutoInstallBlockReason(DownloadJob job)
    {
        if (!_settings.NxmAutoInstall || !job.AllowAutoInstall) return "已关闭自动安装，请手动安装。";
        return DownloadTargetWarning(job) ?? (job.RequiresFileConfirmation ? "下载的文件和原记录不一致，请核对变体后手动安装。" : null);
    }

    internal string? DownloadTargetWarning(DownloadJob job)
    {
        if (job.InstallContext != _installContext ||
            !string.Equals(job.TargetModsPath, _settings.ModsPath, StringComparison.OrdinalIgnoreCase))
            return "游戏目录或会话已切换，请核对安装目录后手动安装。";
        if (string.IsNullOrEmpty(job.ProfileId) || job.ProfileId != _profileId)
            return "下载时的方案已切换或无法确认。文件已保留，请核对当前方案后手动安装。";
        return null;
    }

    public void AttachDownloads(IDownloadQueue queue)
    {
        _queue = queue;
        InvalidateInstallContext();
        _queue.JobChanged += (_, _) => ScheduleQueueRefresh();
        _queue.JobsChanged += (_, _) => ScheduleQueueRefresh();
        _ = InitializeQueueAsync();
    }

    public void OnNavigatedTo(bool asyncIo = false)
    {
        if (asyncIo) _ = RefreshAsync();
        else Refresh();
        OnQueueChanged(refreshUnchangedRows: true);
    }

    private async Task InitializeQueueAsync()
    {
        if (_queue is null)
        {
            return;
        }

        await _queue.InitializeAsync();

        foreach (var job in _queue.Jobs)
        {
            if (job.State == DownloadState.Downloaded)
            {
                // 上次会话已经下载好的文件不自动重装，交给用户自己点安装。
                _autoInstallStarted.Add(job.Id);
            }
        }

        _queueLoaded = true;
        IsQueueLoading = false;
        OnQueueChanged();
    }

    /// <summary>队列还在从磁盘恢复时显示「加载中」，避免先闪一下「队列是空的」。</summary>
    public bool IsQueueLoading
    {
        get => _isQueueLoading;
        private set
        {
            if (Set(ref _isQueueLoading, value))
            {
                Raise(nameof(IsQueueEmpty));
            }
        }
    }

    private void ScheduleQueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) != 0)
        {
            return;
        }

        _dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() =>
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            OnQueueChanged();
        }));
    }

    private string? _lastQueueWarning;

    private void OnQueueChanged(bool refreshUnchangedRows = false)
    {
        var previousCount = BadgeCount;
        var existing = Downloads.Concat(DownloadHistory).ToDictionary(row => row.Id);
        var pending = new List<DownloadRowViewModel>();
        var history = new List<DownloadRowViewModel>();
        var jobs = _queue?.Jobs ?? Array.Empty<DownloadJob>();
        foreach (var job in jobs.DistinctBy(job => job.Id))
        {
            if (!existing.TryGetValue(job.Id, out var row))
            {
                row = new DownloadRowViewModel(this, job);
            }
            else if (refreshUnchangedRows || row.Job != job)
            {
                row.Update(job);
            }

            var target = job.State is DownloadState.Done or DownloadState.Cancelled ? history : pending;
            target.Add(row);
        }

        UpdateRows(Downloads, pending);
        UpdateRows(DownloadHistory, history);
        if (BadgeCount != previousCount)
        {
            Raise(nameof(BadgeCount));
            Raise(nameof(HasBadge));
        }

        Raise(nameof(HasDownloads));
        Raise(nameof(HasDownloadHistory));
        Raise(nameof(IsQueueEmpty));
        Raise(nameof(QueueSummaryText));
        _clearHistory?.RaiseCanExecuteChanged();
        _cancel?.RaiseCanExecuteChanged();
        _retry?.RaiseCanExecuteChanged();
        _remove?.RaiseCanExecuteChanged();
        _install?.RaiseCanExecuteChanged();
        _openFile?.RaiseCanExecuteChanged();
        _openLocation?.RaiseCanExecuteChanged();
        _openWebsite?.RaiseCanExecuteChanged();

        foreach (var row in pending)
        {
            TryAutoInstall(row);
        }
        if (_queue?.PersistenceError is { } reason)
        {
            _lastQueueWarning = reason + " 队列变更暂时只保留在本次会话中。";
            QueueMessage = _lastQueueWarning;
            QueueMessageIsError = true;
        }
        else if (_lastQueueWarning is not null && QueueMessage == _lastQueueWarning)
        {
            _lastQueueWarning = null;
            ClearQueueMessage();
        }
    }

    private static void UpdateRows(ObservableCollection<DownloadRowViewModel> rows, List<DownloadRowViewModel> target)
    {
        for (var index = 0; index < target.Count; index++)
        {
            var row = target[index];
            if (index < rows.Count && ReferenceEquals(row, rows[index]))
            {
                continue;
            }

            var previousIndex = rows.IndexOf(row);
            if (previousIndex >= 0)
            {
                rows.Move(previousIndex, index);
            }
            else
            {
                rows.Insert(index, row);
            }
        }

        while (rows.Count > target.Count)
        {
            rows.RemoveAt(rows.Count - 1);
        }
    }

    public ObservableCollection<DownloadRowViewModel> Downloads { get; } = new();

    public ObservableCollection<DownloadRowViewModel> DownloadHistory { get; } = new();

    public bool HasDownloads => Downloads.Count > 0;

    public bool HasDownloadHistory => DownloadHistory.Count > 0;

    public bool IsQueueEmpty => !_isQueueLoading && Downloads.Count == 0;

    public string QueueEmptyText => "暂无任务";

    public string QueueSummaryText
    {
        get
        {
            if (Downloads.Count == 0)
            {
                return string.Empty;
            }

            var active = Downloads.Count(row => row.IsActive);
            var downloaded = Downloads.Count(row => row.Job.State == DownloadState.Downloaded);
            var failed = Downloads.Count(row => row.Job.State is DownloadState.Failed or DownloadState.Expired);
            var parts = new List<string> { $"共 {Downloads.Count} 项" };
            if (active > 0)
            {
                parts.Add($"{active} 个进行中");
            }

            if (downloaded > 0)
            {
                parts.Add($"{downloaded} 个待安装");
            }

            if (failed > 0)
            {
                parts.Add($"{failed} 个需处理");
            }

            return string.Join(" · ", parts);
        }
    }

    public string? QueueMessage
    {
        get => _queueMessage;
        private set
        {
            if (Set(ref _queueMessage, value))
            {
                Raise(nameof(HasQueueMessage));
                if (string.IsNullOrWhiteSpace(value))
                {
                    _messageTimer?.Stop();
                }
                else
                {
                    StartMessageTimer();
                }
            }
        }
    }

    private System.Windows.Threading.DispatcherTimer? _messageTimer;

    /// <summary>提示条自动收起，避免「安装没有完成…」一直挂在页面上。</summary>
    private void StartMessageTimer()
    {
        _messageTimer ??= new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(8),
        };

        _messageTimer.Stop();
        _messageTimer.Tick -= OnMessageTimeout;
        _messageTimer.Tick += OnMessageTimeout;
        _messageTimer.Start();
    }

    private void OnMessageTimeout(object? sender, EventArgs e)
    {
        _messageTimer?.Stop();
        if (_queue?.PersistenceError is not null && QueueMessage == _lastQueueWarning) return;
        QueueMessage = null;
        QueueMessageIsError = false;
    }

    public bool HasQueueMessage => !string.IsNullOrWhiteSpace(_queueMessage);

    public bool QueueMessageIsError
    {
        get => _queueMessageIsError;
        private set => Set(ref _queueMessageIsError, value);
    }

    public RelayCommand OpenDownloadFolderCommand => _openDownloadFolder ??= new RelayCommand(OpenDownloadFolder, () => !_previewOnly);

    public RelayCommand RefreshQueueCommand => _refreshQueue ??= new RelayCommand(
        () => OnQueueChanged(refreshUnchangedRows: true));

    public RelayCommand ClearHistoryCommand => _clearHistory ??= new RelayCommand(
        ClearHistory,
        () => HasDownloadHistory);

    public RelayCommand<DownloadRowViewModel> CancelDownloadCommand => _cancel ??= new RelayCommand<DownloadRowViewModel>(row =>
    {
        if (row is not null && _queue is not null)
        {
            _queue.Cancel(row.Id);
        }
    });

    public RelayCommand<DownloadRowViewModel> RetryDownloadCommand => _retry ??= new RelayCommand<DownloadRowViewModel>(row =>
    {
        if (row is not null && _queue is not null)
        {
            _ = _queue.RetryAsync(row.Id);
        }
    });

    public RelayCommand<DownloadRowViewModel> RemoveDownloadCommand => _remove ??= new RelayCommand<DownloadRowViewModel>(row =>
    {
        if (row is not null && _queue is not null)
        {
            _queue.Remove(row.Id);
        }
    });

    public RelayCommand<DownloadRowViewModel> InstallDownloadCommand => _install ??= new RelayCommand<DownloadRowViewModel>(
        row => _ = InstallQueuedDownloadAsync(row?.Id ?? Guid.Empty),
        row => !_previewOnly && row is not null && row.CanInstall);

    public RelayCommand<DownloadRowViewModel> OpenDownloadedFileCommand => _openFile ??= new RelayCommand<DownloadRowViewModel>(
        row => OpenPath(row?.Job.FilePath),
        row => !_previewOnly && row is not null && row.HasFile);

    public RelayCommand<DownloadRowViewModel> OpenDownloadLocationCommand => _openLocation ??= new RelayCommand<DownloadRowViewModel>(
        row => OpenLocation(row?.Job.FilePath),
        row => !_previewOnly && row is not null && row.HasFile);

    public RelayCommand<DownloadRowViewModel> OpenDownloadWebsiteCommand => _openWebsite ??= new RelayCommand<DownloadRowViewModel>(
        row => OpenPath(row?.Job.WebUrl),
        row => !_previewOnly && row is not null && !string.IsNullOrWhiteSpace(row.Job.WebUrl));

    private RelayCommand? _openDownloadFolder;
    private RelayCommand? _refreshQueue;
    private RelayCommand? _clearHistory;
    private RelayCommand<DownloadRowViewModel>? _cancel;
    private RelayCommand<DownloadRowViewModel>? _retry;
    private RelayCommand<DownloadRowViewModel>? _remove;
    private RelayCommand<DownloadRowViewModel>? _install;
    private RelayCommand<DownloadRowViewModel>? _openFile;
    private RelayCommand<DownloadRowViewModel>? _openLocation;
    private RelayCommand<DownloadRowViewModel>? _openWebsite;

    /// <summary>下载完成后按设置自动安装；每个任务只尝试一次。</summary>
    private void TryAutoInstall(DownloadRowViewModel row)
    {
        if (!_queueLoaded || !_settings.NxmAutoInstall || _isInstallingDownload
            || AutoInstallDownloadAsync is null || _queue is null)
        {
            return;
        }

        var job = row.Job;
        if (job.State != DownloadState.Downloaded || !job.AllowAutoInstall || !_autoInstallStarted.Add(job.Id))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(job.FilePath) || !File.Exists(job.FilePath))
        {
            _queue.MarkFileMissing(job.Id, "下载文件已丢失，请重新下载");
            QueueMessage = "下载文件已丢失，请重新下载";
            QueueMessageIsError = true;
            return;
        }

        if (!string.Equals(Path.GetExtension(job.FilePath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            QueueMessage = "已下载，但自动安装只支持 .zip；文件已保留，可以手动导入。";
            QueueMessageIsError = true;
            return;
        }

        _ = AutoInstallAsync(job);
    }

    private async Task AutoInstallAsync(DownloadJob job)
    {
        if (_queue is null || AutoInstallDownloadAsync is null)
        {
            return;
        }

        QueueMessage = null;
        QueueMessageIsError = false;
        _isInstallingDownload = true;

        try
        {
            _queue.MarkInstalling(job.Id);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (AutoInstallBlockReason(job) is { } note)
            {
                _queue.MarkInstalled(job.Id, false, note);
                QueueMessage = note;
                return;
            }

            var (success, error) = await AutoInstallDownloadAsync(job);
            if (success)
            {
                _queue.MarkInstalled(job.Id, true, null);
                QueueMessage = $"已自动安装：{job.ModName} · {job.FileName}";
            }
            else
            {
                _queue.MarkInstalled(job.Id, false, error ?? "自动安装没有完成。");
                QueueMessage = error ?? "自动安装未完成，请查看安装预览。";
                QueueMessageIsError = true;
            }
        }
        catch (Exception ex)
        {
            _queue.MarkInstalled(job.Id, false, ex.Message);
            QueueMessage = "自动安装失败：" + ex.Message;
            QueueMessageIsError = true;
        }
        finally
        {
            _isInstallingDownload = false;
            ScheduleQueueRefresh();
        }
    }

    internal async Task<string?> InstallQueuedDownloadAsync(Guid jobId)
    {
        if (_isInstallingDownload)
        {
            return ShowInstallError("另一个下载正在安装，请稍候。");
        }

        var job = _queue?.Jobs.FirstOrDefault(candidate => candidate.Id == jobId);
        if (_queue is null || job is not { State: DownloadState.Downloaded })
        {
            return ShowInstallError("下载任务当前不可安装，请查看任务记录。");
        }

        if (string.IsNullOrWhiteSpace(job.FilePath) || !File.Exists(job.FilePath))
        {
            _queue.MarkFileMissing(job.Id, "下载文件已移走或删除，请重试下载。");
            return ShowInstallError("下载文件已移走或删除，请点击「重试」重新下载。");
        }

        if (!string.Equals(Path.GetExtension(job.FilePath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            return ShowInstallError("请解压此文件后，在「我的模组」手动导入。");
        }

        if (InstallDownloadAsync is null)
        {
            return ShowInstallError("安装预览不可用，请在「我的模组」手动导入。");
        }

        QueueMessage = null;
        QueueMessageIsError = false;
        _isInstallingDownload = true;

        try
        {
            _queue.MarkInstalling(job.Id);
            await Dispatcher.Yield(DispatcherPriority.Background);
            _autoInstallStarted.Add(job.Id);
            var success = await InstallDownloadAsync(job);
            if (success)
            {
                _queue.MarkInstalled(job.Id, true, null);
                QueueMessage = $"已安装：{job.ModName} · {job.FileName}";
            }
            else
            {
                _queue.MarkInstalled(job.Id, false, job.Error);
                QueueMessage = "已保留下载文件，可以再次打开安装预览。";
            }
        }
        catch (Exception ex)
        {
            _queue.MarkInstalled(job.Id, false, ex.Message);
            ShowInstallError("安装失败 · " + ex.Message);
        }
        finally
        {
            _isInstallingDownload = false;
            ScheduleQueueRefresh();
        }

        return null;
    }

    private string ShowInstallError(string error)
    {
        QueueMessage = error;
        QueueMessageIsError = true;
        return error;
    }

    private void ClearHistory()
    {
        if (_queue is null)
        {
            return;
        }

        foreach (var row in DownloadHistory.ToList())
        {
            _queue.Remove(row.Id);
        }
    }

    private void OpenDownloadFolder()
    {
        if (_queue is null)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_queue.DownloadDirectory);
            OpenPath(_queue.DownloadDirectory);
        }
        catch (Exception ex)
        {
            QueueMessage = "打不开下载目录：" + ex.Message;
            QueueMessageIsError = true;
        }
    }

    private void OpenLocation(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            if (File.Exists(filePath))
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{filePath}\"");
            }
            else
            {
                var folder = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(folder))
                {
                    OpenPath(folder);
                }
            }
        }
        catch (Exception ex)
        {
            QueueMessage = "打不开位置：" + ex.Message;
            QueueMessageIsError = true;
        }
    }

    private static void OpenPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // Ignored: opening a path is best-effort.
        }
    }

    internal void ClearQueueMessage()
    {
        QueueMessage = null;
        QueueMessageIsError = false;
    }
}
