using System.Net;
using System.Net.Http.Headers;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Three long-lived clients: API (Nexus headers), download (no Nexus headers, redirects
/// followed by the CDN), and images (never carries the API key).
/// </summary>
public sealed class NexusHttpClients : IDisposable
{
    public NexusHttpClients(string applicationVersion = NexusConstants.ApplicationVersion)
    {
        var userAgent = $"ValleyLauncher/{applicationVersion} (+https://www.nexusmods.com)";

        var apiHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AllowAutoRedirect = false
        };

        Api = new HttpClient(apiHandler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        Api.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        Api.DefaultRequestHeaders.Add("Application-Version", applicationVersion);
        Api.DefaultRequestHeaders.Add("Protocol-Version", NexusConstants.ProtocolVersion);
        Api.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        var downloadHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 8
        };

        Download = new HttpClient(downloadHandler, disposeHandler: true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        Download.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);

        var imageHandler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            ConnectTimeout = TimeSpan.FromSeconds(10),
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        };

        Image = new HttpClient(imageHandler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(20)
        };
        Image.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
    }

    public HttpClient Api { get; }

    public HttpClient Download { get; }

    public HttpClient Image { get; }

    public void Dispose()
    {
        Api.Dispose();
        Download.Dispose();
        Image.Dispose();
    }
}

/// <summary>
/// Keeps anonymous GraphQL browsing at roughly one request per second and honours server
/// throttling. Nexus publishes 100/h..2500/h limits for free keys; anonymous browsing has
/// no published quota, so the launcher stays deliberately modest.
/// </summary>
public sealed class NexusRequestThrottle
{
    public static readonly TimeSpan MaxBlockDuration = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan MaxWaitBeforeReject = TimeSpan.FromSeconds(10);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _blockLock = new();
    private readonly TimeSpan _spacing;
    private DateTimeOffset _nextAllowed = DateTimeOffset.MinValue;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    public NexusRequestThrottle(TimeSpan? spacing = null)
    {
        _spacing = spacing ?? TimeSpan.FromSeconds(1);
    }

    public DateTimeOffset? BlockedUntil
    {
        get
        {
            DateTimeOffset until;
            lock (_blockLock)
            {
                until = _blockedUntil;
            }

            return until > DateTimeOffset.UtcNow ? until : null;
        }
    }

    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        ThrowIfBlockedLong();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfBlockedLong();

            var now = DateTimeOffset.UtcNow;
            DateTimeOffset blocked;
            lock (_blockLock)
            {
                blocked = _blockedUntil;
            }

            var waitUntil = _nextAllowed > blocked ? _nextAllowed : blocked;
            if (waitUntil > now)
            {
                var delay = waitUntil - now;
                if (delay > MaxBlockDuration)
                {
                    delay = MaxBlockDuration;
                }

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }

            _nextAllowed = DateTimeOffset.UtcNow + _spacing;
        }
        finally
        {
            _gate.Release();
        }

        return await action(cancellationToken).ConfigureAwait(false);
    }

    public void ReportRateLimited(TimeSpan retryAfter)
    {
        var clamped = ClampRetryAfter(retryAfter);
        var until = DateTimeOffset.UtcNow + clamped;
        lock (_blockLock)
        {
            if (until > _blockedUntil)
            {
                _blockedUntil = until;
            }
        }
    }

    public static TimeSpan ClampRetryAfter(TimeSpan retryAfter)
    {
        if (retryAfter <= TimeSpan.Zero)
        {
            return TimeSpan.FromSeconds(60);
        }

        return retryAfter > MaxBlockDuration ? MaxBlockDuration : retryAfter;
    }

    private void ThrowIfBlockedLong()
    {
        DateTimeOffset blocked;
        lock (_blockLock)
        {
            blocked = _blockedUntil;
        }

        var remaining = blocked - DateTimeOffset.UtcNow;
        if (remaining > MaxWaitBeforeReject)
        {
            throw new NexusException(
                NexusErrorKind.RateLimited,
                $"Nexus 请求过于频繁，请在 {Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds))} 秒后重试。",
                statusCode: 429,
                retryAfter: remaining);
        }
    }
}
