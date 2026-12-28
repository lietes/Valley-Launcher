namespace ValleyLauncher.Core.Mods;

/// <summary>
/// 永久删除指定的模组目录（不经回收站）。
/// </summary>
public interface IModDeleter
{
    /// <summary>
    /// 校验目录边界与 manifest 一致性后，永久递归删除模组文件夹。
    /// </summary>
    /// <param name="mod">扫描得到的模组快照。</param>
    /// <param name="modsPath">当前游戏对应的 Mods 根目录。</param>
    /// <param name="error">失败原因；成功时为 null。</param>
    bool TryDelete(ScannedMod mod, string modsPath, out string? error);
}
