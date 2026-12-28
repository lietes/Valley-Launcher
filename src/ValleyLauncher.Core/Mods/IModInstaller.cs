namespace ValleyLauncher.Core.Mods;

/// <summary>
/// 从压缩包安装 / 更新模组。流程固定：解压到暂存区 → 生成计划 → 用户确认 → 备份 → 替换 → 撤销暂存。
/// </summary>
public interface IModInstaller
{
    /// <summary>
    /// 解压所有压缩包并列出要做的事。这一步只写暂存区，不动 Mods 目录。
    /// 出问题（比如全部压缩包都读不出来）时返回 null 并给出 error。
    /// </summary>
    InstallPlan? CreatePlan(string modsPath, IEnumerable<string> archives, out string? error, string? smapiVersion = null);

    /// <summary>按计划真的写磁盘。失败会尽量把已经动过的目录还原。</summary>
    InstallResult Execute(InstallPlan plan, IProgress<string>? progress = null);

    /// <summary>扔掉暂存区（取消安装、或者执行完之后的清理）。</summary>
    void Discard(InstallPlan plan);
}
