using ValleyLauncher.Core.Models;

namespace ValleyLauncher.Core.Mods;

/// <summary>
/// 扫描到的一个模组（一个含 manifest.json 的目录）。只读快照，扫描完就不再变。
/// </summary>
public sealed class ScannedMod
{
    /// <summary>目录的绝对路径。</summary>
    public required string FolderPath { get; init; }

    /// <summary>相对 Mods 目录的路径，界面上作为「路径」显示。</summary>
    public required string RelativePath { get; init; }

    /// <summary>manifest 解析成功时的内容；失败时为 null。</summary>
    public ModManifest? Manifest { get; init; }

    /// <summary>目录名是否以 '.' 开头（SMAPI 的禁用约定）。</summary>
    public required bool IsDisabled { get; init; }

    /// <summary>manifest 读不出来时这里放原文错误。</summary>
    public string? LoadError { get; init; }

    /// <summary>仅与本目录文件有关，刷新其他模组的开关时复用。</summary>
    internal ModIssue? EntryIssue { get; init; }

    public IReadOnlyList<ModIssue> Issues { get; internal set; } = [];

    public string UniqueId => Manifest?.UniqueId ?? string.Empty;

    /// <summary>界面显示名：manifest 的 Name，坏掉的用目录名兜底。</summary>
    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Manifest?.Name) ? Manifest!.Name : Path.GetFileName(FolderPath);

    public string Author => string.IsNullOrWhiteSpace(Manifest?.Author) ? "—" : Manifest!.Author!;

    public string VersionText => string.IsNullOrWhiteSpace(Manifest?.Version) ? "—" : Manifest!.Version!;

    public SemanticVersion? ParsedVersion =>
        SemanticVersion.TryParse(Manifest?.Version, out var version) ? version : null;

    public bool IsContentPack => Manifest?.IsContentPack ?? false;

    public bool HasIssue => Issues.Count > 0;
}

/// <summary>普通目录。只有确实没有文件和子目录时才算空。</summary>
public sealed record ScannedFolder(string RelativePath, bool IsEmpty);

/// <summary>一次扫描的完整结果。</summary>
public sealed class ModScanResult
{
    public string? SmapiVersion { get; init; }

    public required string ModsPath { get; init; }

    public required IReadOnlyList<ScannedMod> Mods { get; init; }

    public IReadOnlyList<ScannedFolder> Folders { get; init; } = [];

    public int Count => Mods.Count;

    public int EnabledCount => Mods.Count(m => !m.IsDisabled);

    public int DisabledCount => Mods.Count(m => m.IsDisabled);

    public int IssueCount => Mods.Count(m => m.HasIssue);

    public int ContentPackCount => Mods.Count(m => m.IsContentPack);

    public static ModScanResult Empty(string modsPath) => new()
    {
        ModsPath = modsPath,
        Mods = []
    };
}
