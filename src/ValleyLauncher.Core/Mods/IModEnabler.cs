namespace ValleyLauncher.Core.Mods;

/// <summary>
/// 启用 / 禁用模组。SMAPI 的约定是「目录名以 <c>.</c> 开头即视为禁用」，
/// 所以切换状态就是给目录名加、去一个前缀，不移动文件内容。
/// </summary>
public interface IModEnabler
{
    /// <summary>
    /// 把模组切到指定状态。已经是目标状态时直接返回成功。
    /// </summary>
    /// <param name="mod">扫描得到的模组（用它的目录位置与相对路径）。</param>
    /// <param name="enabled">true 启用、false 禁用。</param>
    /// <param name="error">失败原因，成功时为 null。</param>
    bool TrySetEnabled(ScannedMod mod, bool enabled, out string? error);
}
