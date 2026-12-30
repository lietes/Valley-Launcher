namespace ValleyLauncher.Core.Nexus;

public enum NexusErrorKind
{
    Unknown = 0,
    Unauthorized,
    Forbidden,
    NotFound,
    Gone,
    RateLimited,
    Timeout,
    Offline,
    InvalidResponse,
    ServerError,
    Cancelled
}

public sealed class NexusException : Exception
{
    public NexusException(
        NexusErrorKind kind,
        string message,
        Exception? innerException = null,
        int? statusCode = null,
        TimeSpan? retryAfter = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public NexusErrorKind Kind { get; }

    public int? StatusCode { get; }

    public TimeSpan? RetryAfter { get; }

    public bool IsRetryable => Kind is NexusErrorKind.Timeout
        or NexusErrorKind.Offline
        or NexusErrorKind.ServerError
        or NexusErrorKind.RateLimited;

    public static NexusException FromStatus(int statusCode, string? body, TimeSpan? retryAfter = null)
    {
        var kind = statusCode switch
        {
            401 => NexusErrorKind.Unauthorized,
            403 => NexusErrorKind.Forbidden,
            404 => NexusErrorKind.NotFound,
            410 => NexusErrorKind.Gone,
            429 => NexusErrorKind.RateLimited,
            >= 500 => NexusErrorKind.ServerError,
            _ => NexusErrorKind.Unknown
        };

        var message = kind switch
        {
            NexusErrorKind.Unauthorized => "Nexus 返回 401：API Key 无效或已失效。",
            NexusErrorKind.Forbidden => "Nexus 返回 403：当前账户没有此项权限。",
            NexusErrorKind.NotFound => "Nexus 返回 404：请求的内容不存在。",
            NexusErrorKind.Gone => "Nexus 返回 410：链接已过期。",
            NexusErrorKind.RateLimited => "Nexus 返回 429：请求过于频繁，请稍后再试。",
            NexusErrorKind.ServerError => "Nexus 服务暂时不可用。",
            _ => $"Nexus 返回 HTTP {statusCode}。"
        };

        if (!string.IsNullOrWhiteSpace(body))
        {
            var trimmed = body.Trim();
            if (trimmed.Length > 160)
            {
                trimmed = trimmed[..160];
            }

            message = $"{message}（{trimmed}）";
        }

        return new NexusException(kind, message, statusCode: statusCode, retryAfter: retryAfter);
    }
}

public enum NexusConnectionState
{
    NotConnected = 0,
    Connected,
    Invalid
}

public sealed record NexusConnectResult(
    bool Success,
    NexusUser? User,
    string? Error,
    NexusErrorKind Kind = NexusErrorKind.Unknown)
{
    public static NexusConnectResult Ok(NexusUser user) => new(true, user, null);

    public static NexusConnectResult Fail(NexusErrorKind kind, string error) =>
        new(false, null, error, kind);
}

public sealed record NexusCredentials(
    string ApiKey,
    long UserId,
    string UserName,
    bool IsPremium,
    DateTimeOffset SavedAt)
{
    public NexusUser ToUser() => new(UserId, UserName, IsPremium);
}

public interface INexusConnection
{
    NexusConnectionState State { get; }

    NexusUser? User { get; }

    NexusRateLimitInfo RateLimit { get; }

    event EventHandler? Changed;

    /// <summary>Loads the saved credential from disk. Does not hit the network.</summary>
    Task InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>Validates a key against /v1/users/validate.json and saves it on success.</summary>
    Task<NexusConnectResult> ConnectAsync(string apiKey, CancellationToken cancellationToken = default);

    /// <summary>Re-validates the stored key, refreshing membership and rate-limit state.</summary>
    Task<NexusConnectResult> RefreshAsync(CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}

public interface INexusCatalog
{
    Task<NexusPage<NexusModSummary>> GetModsAsync(
        NexusModQuery query,
        CancellationToken cancellationToken = default);

    Task<NexusModDetail> GetModAsync(long modId, CancellationToken cancellationToken = default);

    /// <summary>Batch-fetches latest remote versions for multiple Nexus mod IDs in minimal requests.</summary>
    Task<IReadOnlyDictionary<long, string>> GetLatestVersionsAsync(
        IReadOnlyCollection<long> modIds,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<long, string>>(new Dictionary<long, string>());
}
