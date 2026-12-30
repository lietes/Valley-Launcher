namespace ValleyLauncher.Core.Game;

public enum SmapiUpdatePhase
{
    Checking,
    Downloading,
    Extracting,
    BackingUp,
    Installing,
    Done,
    Cancelled,
    Failed
}

public sealed record SmapiUpdateProgress(
    SmapiUpdatePhase Phase,
    int? Percent,
    string Message);

public sealed record SmapiCheckResult(
    bool Success,
    string? LatestVersion,
    string? Error,
    bool RateLimited = false);

public sealed record SmapiInstallResult(
    bool Success,
    string? InstalledVersion,
    string Message,
    bool Cancelled = false,
    bool CanOpenDownloadPage = false);

/// <summary>检查最新 SMAPI 版本并通过官方安装器静默安装或升级。</summary>
public interface ISmapiUpdater
{
    Task<SmapiCheckResult> CheckLatestAsync(CancellationToken ct = default);

    Task<SmapiInstallResult> InstallOrUpdateAsync(
        string gamePath,
        string version,
        IProgress<SmapiUpdateProgress>? progress = null,
        CancellationToken ct = default);
}
