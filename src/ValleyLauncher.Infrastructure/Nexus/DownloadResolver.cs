using ValleyLauncher.Core.Downloads;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Turns a requested (mod, file) pair into a download offer, honestly reflecting what the
/// account can do: Premium gets direct mirrors; free accounts are sent to the website and
/// only get a direct URL when an nxm ticket (key + expires) arrives from the site.
/// </summary>
public sealed class DownloadResolver(
    NexusConnectionService connection,
    NexusRestClient rest) : IDownloadResolver
{
    public async Task<DownloadOffer> ResolveAsync(
        NexusDownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var user = connection.User;
        var connected = connection.State == NexusConnectionState.Connected && user is not null;
        var isPremium = user?.IsPremium == true;

        var hasTicket = request.HasNxmTicket;
        if (hasTicket && request.NxmExpires is { } expires
            && (expires < NxmLink.MinUnixSeconds
                || expires > NxmLink.MaxUnixSeconds
                || DateTimeOffset.FromUnixTimeSeconds(expires) <= DateTimeOffset.UtcNow))
        {
            if (!isPremium)
            {
                return DownloadOffer.Expired("下载链接已过期，请回到 Nexus 网页重新点击“Mod Manager 下载”。");
            }

            hasTicket = false;
        }

        if (!hasTicket && !connected)
        {
            return DownloadOffer.NeedConnection("需要先在设置中连接 Nexus 账户，才能获取下载地址。");
        }

        if (!hasTicket && !isPremium)
        {
            return DownloadOffer.Website(
                "免费账户需要在 Nexus 网页上点“Mod Manager 下载”获取带授权的链接；本程序不会伪造直链。",
                request.WebUrl);
        }

        try
        {
            var links = await rest.GetDownloadLinksAsync(
                    connection.ApiKey,
                    request.ModId,
                    request.FileId,
                    hasTicket ? request.NxmKey : null,
                    hasTicket ? request.NxmExpires : null,
                    cancellationToken)
                .ConfigureAwait(false);

            return DownloadOffer.Direct(links[0]);
        }
        catch (NexusException ex) when (ex.Kind == NexusErrorKind.Forbidden)
        {
            if (!isPremium)
            {
                return DownloadOffer.Website(
                    "该文件需要 Premium 直接下载权限，或需要网页上的授权链接。请使用“安装”。",
                    request.WebUrl);
            }

            return DownloadOffer.Forbidden("当前账户没有该文件的直接下载权限（可能需要 Premium）。");
        }
        catch (NexusException ex) when (ex.Kind == NexusErrorKind.Gone)
        {
            return DownloadOffer.Expired("下载链接已过期，请回到 Nexus 网页重新获取。");
        }
        catch (NexusException ex) when (ex.Kind == NexusErrorKind.Unauthorized)
        {
            return DownloadOffer.NeedConnection("API Key 无效或已失效，请重新连接 Nexus 账户。");
        }
        catch (NexusException ex) when (ex.Kind == NexusErrorKind.RateLimited)
        {
            return DownloadOffer.Failed(ex.Message);
        }
        catch (NexusException ex) when (ex.Kind is NexusErrorKind.Timeout or NexusErrorKind.Offline)
        {
            return DownloadOffer.Failed("网络连接失败：" + ex.Message);
        }
        catch (NexusException ex)
        {
            return DownloadOffer.Failed("获取下载地址失败：" + ex.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DownloadOffer.Failed("获取下载地址失败：" + ex.Message);
        }
    }
}
