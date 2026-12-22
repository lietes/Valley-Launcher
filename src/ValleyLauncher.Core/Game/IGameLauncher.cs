using ValleyLauncher.Core.Game;

namespace ValleyLauncher.Core.Game;

/// <summary>启动尝试的结果。</summary>
public enum LaunchStatus
{
    /// <summary>已经把进程拉起来了。</summary>
    Started,

    /// <summary>游戏/加载器已经在跑，没有重复启动。</summary>
    AlreadyRunning,

    /// <summary>找不到可执行文件，或游戏目录还没设置。</summary>
    NotFound,

    /// <summary>进程起来了但立刻失败（权限、文件损坏等）。</summary>
    Failed,
}

/// <summary>一次启动尝试的结果，Message 是给人看的一句话。</summary>
public sealed record LaunchOutcome(LaunchStatus Status, string Message, int? ProcessId = null)
{
    public bool IsSuccess => Status is LaunchStatus.Started or LaunchStatus.AlreadyRunning;
}

/// <summary>启动游戏：正路径走 SMAPI，次级入口走原版。</summary>
public interface IGameLauncher
{
    /// <summary>游戏（或加载器）现在是不是已经在跑。</summary>
    bool IsRunning(GameInstallation game);

    /// <summary>启动一次；不会把异常抛给界面，失败都折成 LaunchOutcome。</summary>
    LaunchOutcome Launch(GameInstallation game, bool useSmapi);
}
