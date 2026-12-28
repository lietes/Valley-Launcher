using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Accepts a parsed nxm:// link, looks the file up and puts it in the download queue.
/// The key/expires ticket stays in memory only.
/// </summary>
public sealed class NxmHandler(
    INexusCatalog catalog,
    IDownloadQueue queue,
    INexusConnection connection) : INxmHandler
{
    public async Task<NxmHandleResult> HandleAsync(
        NxmLink link,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        var target = queue.Target;

        var premium = connection.User?.IsPremium == true;
        if (link.IsExpired(DateTimeOffset.UtcNow) && !premium)
        {
            return NxmHandleResult.Fail(
                NxmHandleOutcome.Expired,
                "链接已过期，请回到 Nexus 网页重新点击“Mod Manager 下载”。");
        }

        if (!link.HasCredentials && connection.State != NexusConnectionState.Connected)
        {
            return NxmHandleResult.Fail(
                NxmHandleOutcome.NeedConnection,
                "这个链接没有下载授权，且尚未连接 Nexus 账户。");
        }

        NexusModDetail detail;
        try
        {
            detail = await catalog.GetModAsync(link.ModId, cancellationToken).ConfigureAwait(false);
        }
        catch (NexusException ex)
        {
            return NxmHandleResult.Fail(NxmHandleOutcome.Failed, "读取模组信息失败：" + ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return NxmHandleResult.Fail(NxmHandleOutcome.Failed, "读取模组信息失败：" + ex.Message);
        }

        var file = detail.Files.FirstOrDefault(f => f.FileId == link.FileId);
        if (file is null || !file.CanDownloadFromLink)
        {
            return NxmHandleResult.Fail(
                NxmHandleOutcome.Failed,
                $"模组 {link.ModId} 的文件 {link.FileId} 不可用或格式不受支持，请重新选择 ZIP 文件。");
        }

        var duplicate = queue.Jobs.FirstOrDefault(job =>
            job.ModId == link.ModId
            && job.FileId == link.FileId
            && job.State is DownloadState.Waiting or DownloadState.Resolving
                or DownloadState.Downloading or DownloadState.Downloaded or DownloadState.Installing);
        if (duplicate is not null)
        {
            return NxmHandleResult.Fail(NxmHandleOutcome.Duplicate, "这个文件已经在下载队列里了。");
        }

        var request = new NexusDownloadRequest(
            detail.ModId,
            file.FileId,
            detail.Name,
            file.Name,
            file.Version,
            file.Category,
            file.SizeIsEstimate ? 0 : file.SizeBytes,
            file.Extension,
            link.Key,
            link.Expires) { Target = target };

        var job = await queue.EnqueueAsync(request, cancellationToken).ConfigureAwait(false);
        return new NxmHandleResult(
            NxmHandleOutcome.Queued,
            $"已加入下载队列：{detail.Name} · {file.Name}",
            job.Id);
    }
}
