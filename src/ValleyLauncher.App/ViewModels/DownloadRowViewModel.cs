using System.IO;
using ValleyLauncher.Core.Downloads;

namespace ValleyLauncher.App.ViewModels;

/// <summary>下载队列里的一行；进度来自队列的 JobChanged 事件。</summary>
public sealed class DownloadRowViewModel : ObservableObject
{
    private DateTime _lastSampleUtc = DateTime.UtcNow;
    private long _lastBytes;
    private double _speedBytesPerSecond;

    public DownloadRowViewModel(TasksPageViewModel owner, DownloadJob job)
    {
        Actions = owner;
        Job = job;
        _lastBytes = job.BytesReceived;
    }

    public TasksPageViewModel Actions { get; }

    public DownloadJob Job { get; private set; }

    public Guid Id => Job.Id;

    public string ModName => Job.ModName;

    public string FileName => Job.FileName;

    public string ModFileText
    {
        get
        {
            if (string.IsNullOrWhiteSpace(ModName)) return FileName;
            if (string.IsNullOrWhiteSpace(FileName) ||
                string.Equals(ModName, FileName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(ModName, Path.GetFileNameWithoutExtension(FileName), StringComparison.OrdinalIgnoreCase))
                return ModName;
            return $"{ModName} · {FileName}";
        }
    }

    public string VersionText => string.IsNullOrWhiteSpace(Job.FileVersion) ? string.Empty
        : Job.FileVersion.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? Job.FileVersion : "v" + Job.FileVersion;

    public bool HasVersion => VersionText.Length > 0;

    public string StateText => Job.State switch
    {
        DownloadState.Waiting => "排队中",
        DownloadState.Resolving => "获取下载地址…",
        DownloadState.Downloading => "下载中",
        DownloadState.Downloaded => "待安装",
        DownloadState.Installing => "安装中…",
        DownloadState.Done => "✓ 安装完成",
        DownloadState.Failed => "任务失败",
        DownloadState.Cancelled => "已取消",
        DownloadState.Expired => "链接已过期",
        _ => Job.State.ToString()
    };

    public bool IsActive => Job.IsActive;

    public bool IsDownloading => Job.State == DownloadState.Downloading;

    public bool IsFailed => Job.State == DownloadState.Failed;

    public bool IsDownloaded => Job.State == DownloadState.Downloaded;

    /// <summary>只有安装成功的任务使用成功色。</summary>
    public bool IsDownloadComplete => Job.State == DownloadState.Done;

    public bool IsDone => Job.State == DownloadState.Done;

    public bool IsExpired => Job.State == DownloadState.Expired;

    public double ProgressPercent => Job.ProgressPercent;

    public string ProgressText
    {
        get
        {
            if (Job.State is DownloadState.Downloaded or DownloadState.Done)
            {
                return FormatBytes(Job.BytesReceived);
            }

            if (Job.ExpectedBytes > 0)
            {
                return $"{Job.ProgressPercent:0}% · {FormatBytes(Job.BytesReceived)} / {FormatBytes(Job.ExpectedBytes)}";
            }

            return Job.BytesReceived > 0 ? FormatBytes(Job.BytesReceived) : string.Empty;
        }
    }

    public string SpeedText => Job.State == DownloadState.Downloading && _speedBytesPerSecond >= 1024
        ? FormatBytes((long)_speedBytesPerSecond) + "/s"
        : string.Empty;

    public bool HasSpeed => SpeedText.Length > 0;

    public string ErrorText => Job.Error ?? string.Empty;

    public bool HasError => Job.State != DownloadState.Cancelled && !string.IsNullOrWhiteSpace(Job.Error);

    public bool CanCancel => Job.CanCancel && _ownerHasQueue;

    public bool CanRetry => Job.CanRetry && _ownerHasQueue;

    public bool CanInstall => Job.CanInstall && _ownerHasQueue;

    public bool CanRemove => !Job.IsActive && _ownerHasQueue;

    public bool HasFile => !string.IsNullOrWhiteSpace(Job.FilePath) && File.Exists(Job.FilePath);

    public bool CanOpenWebsite => !string.IsNullOrWhiteSpace(Job.WebUrl);

    public string FilePathText => Job.FilePath ?? string.Empty;

    private bool _ownerHasQueue => Actions is not null;

    public void Update(DownloadJob job)
    {
        var previousState = Job.State;
        Job = job;

        if (job.State == DownloadState.Downloading)
        {
            var now = DateTime.UtcNow;
            var seconds = (now - _lastSampleUtc).TotalSeconds;
            if (seconds >= 0.3 && job.BytesReceived >= _lastBytes)
            {
                var instant = (job.BytesReceived - _lastBytes) / seconds;
                _speedBytesPerSecond = _speedBytesPerSecond <= 0
                    ? instant
                    : (_speedBytesPerSecond * 0.6) + (instant * 0.4);
                _lastSampleUtc = now;
                _lastBytes = job.BytesReceived;
            }
        }
        else
        {
            _speedBytesPerSecond = 0;
            _lastSampleUtc = DateTime.UtcNow;
            _lastBytes = job.BytesReceived;
        }

        RaiseAll(previousState);
    }

    private void RaiseAll(DownloadState previousState)
    {
        Raise(nameof(Job));
        Raise(nameof(ModName));
        Raise(nameof(FileName));
        Raise(nameof(ModFileText));
        Raise(nameof(VersionText));
        Raise(nameof(HasVersion));
        Raise(nameof(StateText));
        Raise(nameof(IsActive));
        Raise(nameof(IsDownloading));
        Raise(nameof(IsFailed));
        Raise(nameof(IsDownloaded));
        Raise(nameof(IsDownloadComplete));
        Raise(nameof(IsDone));
        Raise(nameof(IsExpired));
        Raise(nameof(ProgressPercent));
        Raise(nameof(ProgressText));
        Raise(nameof(SpeedText));
        Raise(nameof(HasSpeed));
        Raise(nameof(ErrorText));
        Raise(nameof(HasError));
        Raise(nameof(CanCancel));
        Raise(nameof(CanRetry));
        Raise(nameof(CanInstall));
        Raise(nameof(CanRemove));
        Raise(nameof(HasFile));
        Raise(nameof(CanOpenWebsite));
        Raise(nameof(FilePathText));
        _ = previousState;
    }

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 0)
        {
            return "0 B";
        }

        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        double value = bytes / 1024d;
        if (value < 1024)
        {
            return $"{value:0.#} KB";
        }

        value /= 1024d;
        if (value < 1024)
        {
            return $"{value:0.#} MB";
        }

        value /= 1024d;
        return $"{value:0.##} GB";
    }
}
