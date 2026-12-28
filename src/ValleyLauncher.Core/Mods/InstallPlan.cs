namespace ValleyLauncher.Core.Mods;

/// <summary>安装一个压缩包里的某个模组时要做的事。</summary>
public enum InstallAction
{
    /// <summary>Mods 里没有这个 UniqueID，直接装进去。</summary>
    New,

    /// <summary>已经装了同一个 UniqueID，原地替换（保留启用/禁用状态）。</summary>
    Update,

    /// <summary>不装：manifest 坏了、或者目标目录被别的模组占着。</summary>
    Skip
}

/// <summary>计划里的一条：从哪个暂存目录，装到哪个目标目录。</summary>
public sealed record InstallPlanItem
{
    /// <summary>压缩包解出来的那个模组目录（在暂存区里）。</summary>
    public required string SourceFolder { get; init; }

    public required string DisplayName { get; init; }

    public required string UniqueId { get; init; }

    /// <summary>压缩包里这个模组的版本。</summary>
    public string? Version { get; init; }

    /// <summary>已经装着的版本（新装为 null）。</summary>
    public string? CurrentVersion { get; init; }

    public required InstallAction Action { get; init; }

    /// <summary>Mods 下的最终目录（更新时就是原来那个目录，可能带 <c>.</c> 前缀）。</summary>
    public required string TargetFolder { get; init; }

    /// <summary>界面上的一句话说明（为什么跳过、版本怎么变）。</summary>
    public string? Note { get; init; }

    /// <summary>缺的必需前置（装完也会被 SMAPI 跳过）。</summary>
    public IReadOnlyList<string> MissingPrerequisites { get; init; } = [];

    public IReadOnlyList<string> PreservedFiles { get; init; } = [];

    public string? PreservedFile => PreservedFiles.FirstOrDefault();

    public bool HasMissingPrerequisites => MissingPrerequisites.Count > 0;

    public bool IsSkipped => Action == InstallAction.Skip;

    public string ActionText => Action switch
    {
        InstallAction.New => "新安装",
        InstallAction.Update => "更新",
        _ => "跳过"
    };

    /// <summary>「1.2.0 → 1.3.0」这种，界面直接用。</summary>
    public string VersionText => Action switch
    {
        InstallAction.Update => $"{CurrentVersion ?? "?"} → {Version ?? "?"}",
        InstallAction.New => Version ?? "?",
        _ => "—"
    };
}

/// <summary>一次导入的完整计划。执行前把要发生的事都摆出来，用户确认后才动磁盘。</summary>
public sealed record InstallPlan
{
    public required string ModsPath { get; init; }

    public required IReadOnlyList<InstallPlanItem> Items { get; init; }

    /// <summary>本次会用到的时间戳备份目录；没有更新项时不会被创建。</summary>
    public required string BackupFolder { get; init; }

    /// <summary>解压出来的临时目录，执行完或取消后都要删掉。</summary>
    public required string StagingPath { get; init; }

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public int NewCount => Items.Count(i => i.Action == InstallAction.New);

    public int UpdateCount => Items.Count(i => i.Action == InstallAction.Update);

    public int SkipCount => Items.Count(i => i.Action == InstallAction.Skip);

    public int InstallCount => NewCount + UpdateCount;

    public bool HasAnythingToInstall => InstallCount > 0;

    public bool HasMissingPrerequisites => Items.Any(i => !i.IsSkipped && i.HasMissingPrerequisites);

    public bool CanInstallMod(string uniqueId) => Items.Any(i => !i.IsSkipped &&
        string.Equals(i.UniqueId, uniqueId, StringComparison.OrdinalIgnoreCase));

    /// <summary>跳过项、前置不满足、版本警告都需要用户看过预览再决定。</summary>
    public string? AutoInstallBlockReason(string? expectedUniqueId = null)
    {
        if (Items.FirstOrDefault(i => i.IsSkipped) is { } skipped)
            return skipped.Note ?? "安装计划中有跳过项。";
        if (!HasAnythingToInstall) return "没有可安装的模组。";
        if (!string.IsNullOrWhiteSpace(expectedUniqueId) && !CanInstallMod(expectedUniqueId))
            return $"压缩包中没有要找回的模组 {expectedUniqueId}。";
        if (HasMissingPrerequisites) return DependencyText;
        return Items.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Note))?.Note;
    }

    /// <summary>标题用：安装 3 个模组（跳过 1 个）。</summary>
    public string Title => SkipCount == 0
        ? $"安装 {InstallCount} 个模组"
        : $"安装 {InstallCount} 个模组（跳过 {SkipCount} 个）";

    /// <summary>备份那一行：只有更新才会真备份。</summary>
    public string BackupText => UpdateCount == 0
        ? "这次没有要覆盖的旧版本，不会产生备份。"
        : $"覆盖前会把 {UpdateCount} 个旧版本移到\n{BackupFolder}";

    /// <summary>依赖那一行的汇总。</summary>
    public string DependencyText
    {
        get
        {
            var missing = Items.Where(i => !i.IsSkipped && i.HasMissingPrerequisites).ToList();
            if (missing.Count == 0)
            {
                return "必需前置都已满足。";
            }

            var first = missing[0];
            return $"{first.DisplayName} 缺少 {string.Join("、", first.MissingPrerequisites)}（装完也会被 SMAPI 跳过）。";
        }
    }
}

public enum InstallStatus { Success, Partial, NothingToInstall, Cancelled, Failed }

/// <summary>只为已提交的目录登记来源。部分成功不等于整个任务已完成。</summary>
public sealed class InstallResult
{
    public required InstallStatus Status { get; init; }

    public bool Success => Status == InstallStatus.Success;

    public IReadOnlyList<InstallPlanItem> Written { get; init; } = [];

    public IReadOnlyList<string> Skipped { get; init; } = [];

    public IReadOnlyList<string> Installed { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>真正写了备份才有值。</summary>
    public string? BackupFolder { get; init; }

    public string Summary
    {
        get
        {
            var detail = Errors.FirstOrDefault() ?? Skipped.FirstOrDefault();
            if (Status == InstallStatus.Cancelled) return "已取消安装，文件仍可用。";
            if (Status == InstallStatus.NothingToInstall) return $"没有可安装的模组。{detail}";
            if (Status == InstallStatus.Failed) return detail ?? "安装失败。";
            if (Status == InstallStatus.Partial)
            {
                return $"已写入 {Written.Count} 个，跳过 {Skipped.Count} 个，失败 {Errors.Count} 个。{detail}";
            }

            var text = $"已安装 {Written.Count} 个模组，下次启动游戏生效。";
            return Warnings.Count > 0 ? $"{text} {Warnings.Count} 个提示。" : text;
        }
    }
}
