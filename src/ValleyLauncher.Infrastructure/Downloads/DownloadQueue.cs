using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Downloads;

/// <summary>
/// Sequential-ish download queue: at most two active transfers, streaming to a .part file and
/// renaming only after the bytes are complete. Resume uses HTTP Range and only trusts a 206 reply.
/// </summary>
public sealed class DownloadQueue : IDownloadQueue, IDisposable
{
    private const int MaxConcurrent = 2;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(90);

    private readonly object _sync = new();
    private readonly IDownloadResolver _resolver;
    private readonly QueueStore _store;
    private readonly HttpClient _http;
    private readonly List<Entry> _entries = [];
    private string _downloadDirectory;
    private bool _initialized;
    private bool _queueLoaded;
    private bool _disposed;
    private int _active;
    public DownloadTarget? Target { get; set; }
    public string? PersistenceError { get; private set; }

    public DownloadQueue(
        IDownloadResolver resolver,
        QueueStore store,
        HttpClient http,
        string downloadDirectory)
    {
        _resolver = resolver;
        _store = store;
        _http = http;
        _downloadDirectory = downloadDirectory;
    }

    public event EventHandler<DownloadJob>? JobChanged;

    public event EventHandler? JobsChanged;

    public string DownloadDirectory
    {
        get
        {
            lock (_sync)
            {
                return _downloadDirectory;
            }
        }
        set
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            lock (_sync)
            {
                _downloadDirectory = value;
            }
        }
    }

    public IReadOnlyList<DownloadJob> Jobs
    {
        get
        {
            lock (_sync)
            {
                return _entries
                    .OrderByDescending(e => e.CreatedAt)
                    .Select(e => e.Snapshot())
                    .ToList();
            }
        }
    }

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            if (_initialized)
            {
                return Task.CompletedTask;
            }

            _initialized = true;
        }

        var saved = _store.Load();
        PersistenceError = _store.LastError;
        var repaired = false;
        lock (_sync)
        {
            foreach (var job in saved)
            {
                var state = job.State;
                var error = job.Error;
                var filePath = job.FilePath;
                var bytesReceived = job.BytesReceived;
                if (state is DownloadState.Waiting
                    or DownloadState.Resolving
                    or DownloadState.Downloading
                    or DownloadState.Installing)
                {
                    var downloaded = state == DownloadState.Installing && File.Exists(job.FilePath);
                    state = downloaded ? DownloadState.Downloaded : DownloadState.Failed;
                    error = downloaded ? "上次安装中断，请检查后重新预览。" : "上次会话中断，可重试。";
                    repaired = true;
                }
                else if (state == DownloadState.Downloaded && (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)))
                {
                    state = DownloadState.Failed;
                    error = "已下载的文件已移走或删除，请重试下载。";
                    filePath = null;
                    bytesReceived = 0;
                    repaired = true;
                }

                _entries.Add(new Entry(job)
                {
                    State = state,
                    Error = error,
                    FilePath = filePath,
                    BytesReceived = bytesReceived
                });
            }

            if (repaired)
            {
                PersistLocked();
            }
            _queueLoaded = true;
        }

        return Task.CompletedTask;
    }

    public Task<DownloadJob> EnqueueAsync(
        NexusDownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var entry = new Entry(request);
        lock (_sync)
        {
            var target = request.Target ?? Target;
            entry.InstallContext = target?.Context;
            entry.TargetModsPath = target?.ModsPath;
            entry.ProfileId = target?.ProfileId;
            entry.AllowAutoInstall = request.AllowAutoInstall ?? target?.AutoInstall ?? true;
            _entries.Add(entry);
            PersistLocked();
        }

        var snapshot = entry.Snapshot();
        Raise(snapshot);
        JobsChanged?.Invoke(this, EventArgs.Empty);
        Pump();
        return Task.FromResult(snapshot);
    }

    public Task RetryAsync(Guid jobId, CancellationToken cancellationToken = default)
    {
        DownloadJob? changed = null;
        lock (_sync)
        {
            var entry = FindLocked(jobId);
            if (entry is null || !entry.Snapshot().CanRetry)
            {
                return Task.CompletedTask;
            }

            if (entry.State == DownloadState.Expired)
            {
                // Expired nxm tickets are useless; a premium account can re-resolve with its key.
                entry.Request = entry.Request with { NxmKey = null, NxmExpires = null };
            }

            entry.State = DownloadState.Waiting;
            entry.Error = null;
            entry.CompletedAt = null;
            entry.AllowAutoInstall = entry.Request.AllowAutoInstall ?? Target?.AutoInstall ?? entry.AllowAutoInstall;
            PersistLocked();
            changed = entry.Snapshot();
        }

        Raise(changed);
        Pump();
        return Task.CompletedTask;
    }

    public void Cancel(Guid jobId)
    {
        DownloadJob? changed = null;
        lock (_sync)
        {
            var entry = FindLocked(jobId);
            if (entry is null)
            {
                return;
            }

            if (entry.State == DownloadState.Waiting)
            {
                entry.State = DownloadState.Cancelled;
                entry.CompletedAt = DateTimeOffset.UtcNow;
                entry.Error = "已取消。";
                PersistLocked();
                changed = entry.Snapshot();
            }
            else if (entry.State is DownloadState.Resolving or DownloadState.Downloading)
            {
                entry.Cancellation?.Cancel();
                return;
            }
            else
            {
                return;
            }
        }

        if (changed is not null)
        {
            Raise(changed);
        }
    }

    public string? ResetIdleQueue()
    {
        lock (_sync)
        {
            if (!_queueLoaded || _disposed || _active != 0 || _entries.Any(e => e.Snapshot().IsActive))
                return "请等待下载和安装结束";
            if (PersistenceError != null) return PersistenceError;
            if (!_store.Save([])) return PersistenceError = _store.LastError ?? "队列保存失败";
            _entries.Clear();
        }
        JobsChanged?.Invoke(this, EventArgs.Empty);
        return null;
    }

    public void Remove(Guid jobId)
    {
        lock (_sync)
        {
            var entry = FindLocked(jobId);
            if (entry is null || entry.Snapshot().IsActive)
            {
                return;
            }

            _entries.Remove(entry);
            PersistLocked();
        }

        JobsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void MarkInstalling(Guid jobId)
    {
        Entry? entry;
        lock (_sync)
        {
            entry = FindLocked(jobId);
            if (entry is null || entry.State != DownloadState.Downloaded)
            {
                return;
            }

            entry.State = DownloadState.Installing;
            entry.Error = null;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    public void MarkInstalled(Guid jobId, bool success, string? error)
    {
        Entry? entry;
        lock (_sync)
        {
            entry = FindLocked(jobId);
            if (entry is null || entry.State != DownloadState.Installing)
            {
                return;
            }

            entry.State = success ? DownloadState.Done :
                File.Exists(entry.FilePath) ? DownloadState.Downloaded : DownloadState.Failed;
            entry.Error = success ? null : error;
            entry.CompletedAt = DateTimeOffset.UtcNow;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    public void MarkFileMissing(Guid jobId, string? error = null)
    {
        Entry? entry;
        lock (_sync)
        {
            entry = FindLocked(jobId);
            if (entry is null || entry.State != DownloadState.Downloaded)
            {
                return;
            }

            entry.State = DownloadState.Failed;
            entry.FilePath = null;
            entry.BytesReceived = 0;
            entry.Error = string.IsNullOrWhiteSpace(error)
                ? "已下载的文件已移走或删除，请重试下载。"
                : error;
            entry.CompletedAt = DateTimeOffset.UtcNow;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (var entry in _entries)
            {
                entry.Cancellation?.Cancel();
            }

            PersistLocked();
        }
    }

    private void Pump()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            while (_active < MaxConcurrent)
            {
                var next = _entries.FirstOrDefault(e => e.State == DownloadState.Waiting && !e.Started);
                if (next is null)
                {
                    break;
                }

                next.Started = true;
                _active++;
                _ = Task.Run(() => RunAsync(next));
            }
        }
    }

    private async Task RunAsync(Entry entry)
    {
        using var cts = new CancellationTokenSource();
        try
        {
            lock (_sync)
            {
                if (_disposed || entry.State != DownloadState.Waiting)
                {
                    return;
                }

                entry.Cancellation = cts;
                entry.State = DownloadState.Resolving;
                entry.Error = null;
                PersistLocked();
            }

            Raise(entry.Snapshot());
            var offer = await _resolver.ResolveAsync(entry.Request, cts.Token).ConfigureAwait(false);
            cts.Token.ThrowIfCancellationRequested();
            switch (offer.Kind)
            {
                case DownloadOfferKind.Direct:
                    await StreamAsync(entry, offer.DirectUri!, cts.Token).ConfigureAwait(false);
                    break;
                case DownloadOfferKind.Expired:
                    Finish(entry, DownloadState.Expired, offer.Message);
                    break;
                case DownloadOfferKind.Website:
                    Finish(entry, DownloadState.Failed, offer.Message, offer.WebUrl);
                    break;
                default:
                    Finish(entry, DownloadState.Failed, offer.Message);
                    break;
            }
        }
        catch (OperationCanceledException) when (_disposed)
        {
            lock (_sync)
            {
                PersistLocked();
            }
        }
        catch (OperationCanceledException) when (!cts.IsCancellationRequested)
        {
            Finish(entry, DownloadState.Failed, "下载超时，可以重试。");
        }
        catch (OperationCanceledException)
        {
            CancelActive(entry);
        }
        catch (NexusException ex)
        {
            if (ex.Kind == NexusErrorKind.Gone)
            {
                Finish(entry, DownloadState.Expired, "下载链接已过期，请回到 Nexus 网页重新获取。");
            }
            else
            {
                Finish(entry, DownloadState.Failed, ex.Message);
            }
        }
        catch (Exception) when (_disposed)
        {
            lock (_sync)
            {
                PersistLocked();
            }
        }
        catch (Exception ex)
        {
            Finish(entry, DownloadState.Failed, "下载失败：" + ex.Message);
        }
        finally
        {
            lock (_sync)
            {
                _active--;
                entry.Started = false;
                entry.Cancellation = null;
            }

            Pump();
        }
    }

    private async Task StreamAsync(Entry entry, Uri uri, CancellationToken cancellationToken)
    {
        var directory = Path.GetFullPath(DownloadDirectory);
        Directory.CreateDirectory(directory);
        var fileName = DownloadFileName.BuildFileName(entry.Request.FileName, entry.Request.Extension, uri);
        // 暂存路径只由任务身份决定。旧版以显示名保存的 .part 不可安全复用。
        var tempBase = Path.Combine(directory, $".vl-{entry.Id:N}-{entry.Request.ModId}-{entry.Request.FileId}");
        var part = tempBase + ".part";
        var existing = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (entry.ExpectedBytes > 0 && existing >= entry.ExpectedBytes)
        {
            TryDelete(part);
            existing = 0;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (existing > 0)
        {
            request.Headers.Range = new RangeHeaderValue(existing, null);
        }

        lock (_sync)
        {
            entry.FilePath = tempBase;
            entry.BytesReceived = existing;
            entry.State = DownloadState.Downloading;
            PersistLocked();
        }

        Raise(entry.Snapshot());

        using var response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(part);
            Finish(entry, DownloadState.Failed, "已下载的临时文件不完整，请重试。");
            return;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw NexusException.FromStatus((int)response.StatusCode, null);
        }

        var append = response.StatusCode == HttpStatusCode.PartialContent;
        var length = response.Content.Headers.ContentLength;
        long? total;
        if (append)
        {
            var range = response.Content.Headers.ContentRange;
            if (range is not { HasRange: true, HasLength: true } ||
                !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                range.From != existing || range.To != range.Length - 1 ||
                (length.HasValue && length != range.Length - existing))
            {
                throw new InvalidDataException("续传范围与本地进度不符，未提交文件。");
            }

            total = range.Length;
        }
        else if (response.StatusCode == HttpStatusCode.OK)
        {
            existing = 0;
            total = length;
        }
        else
        {
            throw new InvalidDataException("服务器没有返回完整的下载内容。");
        }

        // 旧版 Nexus 的 KB 估算不作为预期长度传入。精确大小和响应头必须一致。
        if (total.HasValue && entry.ExpectedBytes > 0 && (total > entry.ExpectedBytes || append && entry.ExpectedBytes != total))
        {
            throw new InvalidDataException("文件大小与下载信息不符，请重新获取文件信息。");
        }

        var expected = entry.ExpectedBytes > 0 ? entry.ExpectedBytes : total.GetValueOrDefault();
        if (expected <= 0)
        {
            throw new InvalidDataException("无法确认下载文件的完整大小。");
        }

        entry.ExpectedBytes = expected;
        entry.BytesReceived = existing;

        await using (var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
        await using (var file = new FileStream(
                         part,
                         append ? FileMode.Append : FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         81920,
                         useAsync: true))
        {
            if (file.Length != existing)
            {
                throw new InvalidDataException("临时文件已改变，请重试。");
            }

            var buffer = new byte[81920];
            var lastRaise = DateTimeOffset.MinValue;
            while (true)
            {
                int read;
                try
                {
                    read = await stream
                        .ReadAsync(buffer.AsMemory(), cancellationToken)
                        .AsTask()
                        .WaitAsync(ReadTimeout, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    throw new NexusException(NexusErrorKind.Timeout, "下载超时，可以重试。");
                }

                if (read <= 0)
                {
                    break;
                }

                if (read > expected - entry.BytesReceived)
                {
                    throw new InvalidDataException("收到的内容多于文件的声明大小。");
                }

                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                entry.BytesReceived += read;

                var now = DateTimeOffset.UtcNow;
                if (now - lastRaise >= TimeSpan.FromMilliseconds(200))
                {
                    lastRaise = now;
                    Raise(entry.Snapshot());
                }

                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        // 网页选定的文件可能没有扩展名，下载 URL 也可能没有文件名。确认实际格式后再交给安装流程。
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(entry.Request.Extension))
            fileName = Path.ChangeExtension(fileName, IsZipArchive(part) ? ".zip" : ".download");

        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.BytesReceived != expected || new FileInfo(part).Length != expected ||
                (length.HasValue && entry.BytesReceived - existing != length))
            {
                throw new InvalidDataException($"下载不完整，收到 {entry.BytesReceived} / {expected} 字节，可重试续传。");
            }

            // 选名与提交在同一把锁内完成。即使外部程序抢占了名称也不会覆盖。
            var target = DownloadFileName.UniquePath(directory, fileName);
            File.Move(part, target, overwrite: false);
            entry.FilePath = target;
            entry.State = DownloadState.Downloaded;
            entry.CompletedAt = DateTimeOffset.UtcNow;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    private static bool IsZipArchive(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            return archive.Entries.Count > 0;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    private void Finish(Entry entry, DownloadState state, string? message, string? webUrl = null)
    {
        lock (_sync)
        {
            entry.State = state;
            entry.Error = message;
            if (webUrl is not null)
            {
                entry.WebUrl = webUrl;
            }

            entry.CompletedAt = DateTimeOffset.UtcNow;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    private void CancelActive(Entry entry)
    {
        if (entry.State == DownloadState.Downloading && entry.FilePath is { } tempBase)
        {
            TryDelete(tempBase + ".part");
        }
        lock (_sync)
        {
            entry.State = DownloadState.Cancelled;
            entry.Error = "已取消。";
            entry.BytesReceived = 0;
            entry.CompletedAt = DateTimeOffset.UtcNow;
            PersistLocked();
        }

        Raise(entry.Snapshot());
    }

    private Entry? FindLocked(Guid jobId)
    {
        return _entries.FirstOrDefault(e => e.Id == jobId);
    }

    private void PersistLocked()
    {
        PersistenceError = _store.Save(_entries.Select(e => e.Snapshot())) ? null : _store.LastError;
    }

    private void Raise(DownloadJob job)
    {
        JobChanged?.Invoke(this, job);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover .part file is harmless; retry will range-resume it.
        }
    }

    private sealed class Entry
    {
        public Entry(NexusDownloadRequest request)
        {
            Request = request;
            ExpectedBytes = request.ExpectedBytes;
            WebUrl = request.WebUrl;
            CreatedAt = DateTimeOffset.UtcNow;
        }

        public Entry(DownloadJob job)
        {
            Id = job.Id;
            InstallContext = job.InstallContext;
            TargetModsPath = job.TargetModsPath;
            ProfileId = job.ProfileId;
            AllowAutoInstall = job.AllowAutoInstall;
            Request = new NexusDownloadRequest(
                job.ModId,
                job.FileId,
                job.ModName,
                job.FileName,
                job.FileVersion,
                job.Category,
                job.ExpectedBytes,
                job.Extension) { ExpectedUniqueId = job.ExpectedUniqueId, RequiresFileConfirmation = job.RequiresFileConfirmation };
            ExpectedBytes = job.ExpectedBytes;
            BytesReceived = job.BytesReceived;
            State = job.State;
            FilePath = job.FilePath;
            Error = job.Error;
            WebUrl = job.WebUrl;
            CreatedAt = job.CreatedAt;
            CompletedAt = job.CompletedAt;
        }

        public Guid Id { get; init; } = Guid.NewGuid();

        public Guid? InstallContext { get; set; }
        public string? TargetModsPath { get; set; }
        public string? ProfileId { get; set; }
        public bool AllowAutoInstall { get; set; } = true;

        public NexusDownloadRequest Request { get; set; }

        public long ExpectedBytes { get; set; }

        public long BytesReceived { get; set; }

        public DownloadState State { get; set; } = DownloadState.Waiting;

        public string? FilePath { get; set; }

        public string? Error { get; set; }

        public string? WebUrl { get; set; }

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset? CompletedAt { get; set; }

        public bool Started { get; set; }

        public CancellationTokenSource? Cancellation { get; set; }

        public DownloadJob Snapshot() => new(
            Id,
            Request.ModId,
            Request.FileId,
            Request.ModName,
            Request.FileName,
            Request.FileVersion,
            Request.Category,
            ExpectedBytes,
            BytesReceived,
            State,
            FilePath,
            Error,
            WebUrl,
            CreatedAt,
            CompletedAt,
            Request.Extension)
        {
            InstallContext = InstallContext,
            TargetModsPath = TargetModsPath,
            ProfileId = ProfileId,
            ExpectedUniqueId = Request.ExpectedUniqueId,
            RequiresFileConfirmation = Request.RequiresFileConfirmation,
            AllowAutoInstall = AllowAutoInstall
        };
    }
}
