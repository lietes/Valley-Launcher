namespace ValleyLauncher.Core.Game;

/// <summary>一次目录检查的结果。无效时 <see cref="Error"/> 说明原因，UI 直接显示。</summary>
public sealed record GameInstallation(
    bool IsValid,
    string? GamePath,
    string? ModsPath,
    string? GameVersion,
    string? SmapiPath,
    string? SmapiVersion,
    string? Error)
{
    public static GameInstallation Invalid(string error) => new(false, null, null, null, null, null, error);

    public bool HasSmapi => !string.IsNullOrEmpty(SmapiPath);
}
