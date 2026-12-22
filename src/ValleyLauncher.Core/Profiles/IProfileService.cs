using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Core.Profiles;

/// <summary>方案的读写与「把方案应用到磁盘」。</summary>
public interface IProfileService
{
    /// <summary>读磁盘上的方案状态；第一次运行时给一个「默认方案」。</summary>
    ProfileState Load();

    string? LastError => null;

    void Save(ProfileState state);

    /// <summary>
    /// 用当前扫描结果覆盖方案里的启用集合（用户手动开关模组后调用）。
    /// 外部改动导致的不一致也靠这个收敛。
    /// </summary>
    void Capture(ProfileState state, ModProfile profile, IEnumerable<ScannedMod> mods);

    /// <summary>
    /// 把方案应用成磁盘状态：需要启用的去掉名字前的点，需要禁用的加上。
    /// 返回实际改动条数；失败项放在 <paramref name="errors"/> 里。
    /// </summary>
    int Apply(ModProfile profile, ModScanResult scan, ICollection<string> errors);
}
