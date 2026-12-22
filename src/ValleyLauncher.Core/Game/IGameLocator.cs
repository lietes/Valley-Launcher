namespace ValleyLauncher.Core.Game;

public interface IGameLocator
{
    /// <summary>检查一个用户给的目录（也用于启动时恢复上次的路径）。</summary>
    GameInstallation Inspect(string? path);

    /// <summary>在常见 Steam / GOG 位置里找一个能用的安装目录。找不到返回 null。</summary>
    GameInstallation? AutoDetect(IEnumerable<string>? extraRoots = null);
}
