namespace ValleyLauncher.Core.Mods;

/// <summary>扫描 Mods 目录。实现要不抛异常：目录不存在就返回空结果 + 一句错误。</summary>
public interface IModScanner
{
    /// <summary>
    /// 扫描一个 Mods 目录。<paramref name="progress"/> 收到的是「已读目录数」，用于大目录时给个反馈。
    /// </summary>
    ModScanResult Scan(string? modsPath, IProgress<int>? progress = null, string? smapiVersion = null);

    /// <summary>仅在已确认的启停改名后使用，默认实现仍做完整扫描。</summary>
    ModScanResult RefreshSwitches(ModScanResult previous, IReadOnlyCollection<ScannedMod> renamed, bool enabled)
        => Scan(previous.ModsPath, smapiVersion: previous.SmapiVersion);
}
