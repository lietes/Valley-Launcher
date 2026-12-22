namespace ValleyLauncher.Core.Nexus;

public enum NxmHandleOutcome
{
    Queued = 0,
    Invalid,
    UnsupportedGame,
    UnsupportedLink,
    NeedConnection,
    Expired,
    Duplicate,
    Failed
}

public sealed record NxmHandleResult(
    NxmHandleOutcome Outcome,
    string Message,
    Guid? JobId = null)
{
    public bool Success => Outcome == NxmHandleOutcome.Queued;

    public static NxmHandleResult Queued(Guid jobId, string message) =>
        new(NxmHandleOutcome.Queued, message, jobId);

    public static NxmHandleResult Fail(NxmHandleOutcome outcome, string message) =>
        new(outcome, message);
}

public interface INxmHandler
{
    /// <summary>Handles an incoming link; may be called on a background thread.</summary>
    Task<NxmHandleResult> HandleAsync(NxmLink link, CancellationToken cancellationToken = default);
}
