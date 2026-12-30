namespace ValleyLauncher.Core.Downloads;

using ValleyLauncher.Core.Nexus;

public enum DownloadState
{
    Waiting = 0,
    Resolving,
    Downloading,
    Downloaded,
    Installing,
    Done,
    Failed,
    Cancelled,
    Expired
}

public sealed record DownloadTarget(Guid Context, string? ModsPath, string? ProfileId = null, bool AutoInstall = true);

public sealed record NexusDownloadRequest(
    long ModId,
    long FileId,
    string ModName,
    string FileName,
    string FileVersion,
    NexusFileCategory Category,
    long ExpectedBytes,
    string? Extension = null,
    string? NxmKey = null,
    long? NxmExpires = null)
{
    public DownloadTarget? Target { get; init; }
    public string? ExpectedUniqueId { get; init; }
    public bool RequiresFileConfirmation { get; init; }
    public bool? AllowAutoInstall { get; init; }

    public bool HasNxmTicket =>
        !string.IsNullOrWhiteSpace(NxmKey) && NxmExpires is > 0;

    public string WebUrl => NexusConstants.ModFilesPage(ModId, FileId);
}

public enum DownloadOfferKind
{
    Direct = 0,
    Website,
    NeedConnection,
    Expired,
    Forbidden,
    Failed
}

public sealed record DownloadOffer(
    DownloadOfferKind Kind,
    Uri? DirectUri,
    string? WebUrl,
    string Message)
{
    public static DownloadOffer Direct(Uri uri) => new(DownloadOfferKind.Direct, uri, null, string.Empty);

    public static DownloadOffer Website(string message, string? webUrl) =>
        new(DownloadOfferKind.Website, null, webUrl, message);

    public static DownloadOffer NeedConnection(string message) =>
        new(DownloadOfferKind.NeedConnection, null, null, message);

    public static DownloadOffer Expired(string message) =>
        new(DownloadOfferKind.Expired, null, null, message);

    public static DownloadOffer Forbidden(string message) =>
        new(DownloadOfferKind.Forbidden, null, null, message);

    public static DownloadOffer Failed(string message) =>
        new(DownloadOfferKind.Failed, null, null, message);
}

public interface IDownloadResolver
{
    Task<DownloadOffer> ResolveAsync(
        NexusDownloadRequest request,
        CancellationToken cancellationToken = default);
}

public sealed record DownloadJob(
    Guid Id,
    long ModId,
    long FileId,
    string ModName,
    string FileName,
    string FileVersion,
    NexusFileCategory Category,
    long ExpectedBytes,
    long BytesReceived,
    DownloadState State,
    string? FilePath,
    string? Error,
    string? WebUrl,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    string? Extension = null)
{
    // 目录上下文随任务保存。重新启动或切换目录后，只有用户确认才能安装。
    public Guid? InstallContext { get; init; }
    public string? TargetModsPath { get; init; }
    public string? ProfileId { get; init; }
    public string? ExpectedUniqueId { get; init; }
    public bool RequiresFileConfirmation { get; init; }
    public bool AllowAutoInstall { get; init; } = true;

    public int ProgressPercent => ExpectedBytes > 0
        ? (int)Math.Clamp(BytesReceived * 100L / ExpectedBytes, 0, 100)
        : State is DownloadState.Downloading ? 0 : 100;

    public bool IsActive => State is DownloadState.Waiting
        or DownloadState.Resolving
        or DownloadState.Downloading
        or DownloadState.Installing;

    public bool CanCancel => State is DownloadState.Waiting
        or DownloadState.Resolving
        or DownloadState.Downloading;

    public bool CanRetry => State is DownloadState.Failed
        or DownloadState.Expired
        or DownloadState.Cancelled;

    public bool CanInstall => State is DownloadState.Downloaded;

    // 自动处理已结束，但文件仍可在用户确认后手动安装。
    public bool IsFinished => State == DownloadState.Downloaded && Error is not null
        || State is DownloadState.Done
        or DownloadState.Failed
        or DownloadState.Cancelled
        or DownloadState.Expired;

    public string StateText => State switch
    {
        DownloadState.Waiting => "等待中",
        DownloadState.Resolving => "获取下载地址",
        DownloadState.Downloading => "下载中",
        DownloadState.Downloaded => "已下载 · 待安装",
        DownloadState.Installing => "安装中",
        DownloadState.Done => "完成",
        DownloadState.Failed => "失败",
        DownloadState.Cancelled => "已取消",
        DownloadState.Expired => "链接已过期",
        _ => "未知"
    };
}

public interface IDownloadQueue
{
    IReadOnlyList<DownloadJob> Jobs { get; }

    event EventHandler<DownloadJob>? JobChanged;

    event EventHandler? JobsChanged;

    string DownloadDirectory { get; set; }

    DownloadTarget? Target { get => null; set { } }

    string? PersistenceError => null;

    /// <summary>Loads and repairs the persisted queue from a previous session.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task<DownloadJob> EnqueueAsync(
        NexusDownloadRequest request,
        CancellationToken cancellationToken = default);

    Task RetryAsync(Guid jobId, CancellationToken cancellationToken = default);

    void Cancel(Guid jobId);

    void Remove(Guid jobId);

    /// <summary>Called by the install hand-off when the preview opens; the file is no longer "downloading".</summary>
    void MarkInstalling(Guid jobId);

    /// <summary>Called by the install hand-off; downloading success is not install success.</summary>
    void MarkInstalled(Guid jobId, bool success, string? error);

    /// <summary>Marks a downloaded job as failed when its archive file is missing on disk so it can be retried.</summary>
    void MarkFileMissing(Guid jobId, string? error = null) { }
}
