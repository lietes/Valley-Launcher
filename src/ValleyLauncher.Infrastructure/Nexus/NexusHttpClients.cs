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
            ConnectTimeout = TimeSpan.FromSeconds(10)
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
            AutomaticDecompression = DecompressionMethods.All,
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
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TimeSpan _spacing;
    private DateTimeOffset _nextAllowed = DateTimeOffset.MinValue;
    private DateTimeOffset _blockedUntil = DateTimeOffset.MinValue;

    public NexusRequestThrottle(TimeSpan? spacing = null)
    {
        _spacing = spacing ?? TimeSpan.FromSeconds(1);
    }

    public DateTimeOffset? BlockedUntil => _blockedUntil > DateTimeOffset.UtcNow ? _blockedUntil : null;

    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var waitUntil = _nextAllowed > _blockedUntil ? _nextAllowed : _blockedUntil;
            if (waitUntil > now)
            {
                await Task.Delay(waitUntil - now, cancellationToken).ConfigureAwait(false);
            }

            _nextAllowed = DateTimeOffset.UtcNow + _spacing;
            return await action(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void ReportRateLimited(TimeSpan retryAfter)
    {
        var until = DateTimeOffset.UtcNow + (retryAfter > TimeSpan.Zero ? retryAfter : TimeSpan.FromSeconds(60));
        if (until > _blockedUntil)
        {
            _blockedUntil = until;
        }
    }
}
