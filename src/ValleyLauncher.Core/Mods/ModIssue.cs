namespace ValleyLauncher.Core.Mods;

/// <summary>模组身上发现的问题。<see cref="Severity"/> 决定界面用哪种颜色。</summary>
public enum ModIssueKind
{
    /// <summary>manifest.json 读不出来（损坏）。</summary>
    BrokenManifest,

    /// <summary>缺必装前置。</summary>
    MissingDependency,

    /// <summary>前置装了，但版本低于要求。</summary>
    DependencyTooOld,

    /// <summary>同一个 UniqueID 出现了不止一次。</summary>
    DuplicateUniqueId,
    InvalidEntryDll,
    SmapiTooOld
}

public enum ModIssueSeverity
{
    Error,
    Warning
}

/// <summary>一条问题。文案在扫描阶段就拼好，界面直接显示，不二次解释。</summary>
public sealed record ModIssue(ModIssueKind Kind, string Message, string? Detail = null)
{
    public ModIssueSeverity Severity => Kind switch
    {
        ModIssueKind.BrokenManifest => ModIssueSeverity.Error,
        ModIssueKind.MissingDependency => ModIssueSeverity.Error,
        ModIssueKind.DependencyTooOld => ModIssueSeverity.Error,
        ModIssueKind.InvalidEntryDll or ModIssueKind.SmapiTooOld => ModIssueSeverity.Error,
        _ => ModIssueSeverity.Warning
    };

    /// <summary>界面上那三个字的状态词。</summary>
    public string ShortLabel => Kind switch
    {
        ModIssueKind.BrokenManifest => "文件损坏",
        ModIssueKind.MissingDependency => "缺少前置",
        ModIssueKind.DependencyTooOld => "版本不符",
        ModIssueKind.DuplicateUniqueId => "UniqueID 重复",
        ModIssueKind.InvalidEntryDll => "入口异常",
        ModIssueKind.SmapiTooOld => "SMAPI 过低",
        _ => "有问题"
    };
}
