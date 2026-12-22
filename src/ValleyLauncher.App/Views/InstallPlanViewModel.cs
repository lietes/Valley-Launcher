using System.Windows;
using System.Windows.Media;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.Views;

/// <summary>安装预览窗口的数据：把 <see cref="InstallPlan"/> 摊平成界面要的几行文字。</summary>
public sealed class InstallPlanViewModel
{
    public InstallPlanViewModel(InstallPlan plan)
    {
        Plan = plan;
        Items = plan.Items.Select(i => new InstallPlanRowViewModel(i)).ToList();

        ConfigText = plan.Items.Any(i => !i.IsSkipped && i.PreservedFile is not null)
            ? "保留已有的 config.json 和 user-config.json。新包中的同名模板另存到备份下的 .defaults。"
            : "这批模组里没有已有的配置文件，不需要保留。";

        WarningText = string.Join("\n", plan.Warnings);
        ConfirmText = plan.InstallCount == 1 ? "安装 1 个" : $"安装 {plan.InstallCount} 个";
    }

    public InstallPlan Plan { get; }

    public IReadOnlyList<InstallPlanRowViewModel> Items { get; }

    public string Title => Plan.Title;

    public string DependencyText => Plan.DependencyText;

    public string ConfigText { get; }

    public string BackupText => Plan.BackupText;

    public string WarningText { get; }

    public bool HasWarning => !string.IsNullOrWhiteSpace(WarningText);

    public bool HasAnythingToInstall => Plan.HasAnythingToInstall;

    public string ConfirmText { get; }
}

/// <summary>清单里的一行。</summary>
public sealed class InstallPlanRowViewModel
{
    public InstallPlanRowViewModel(InstallPlanItem item)
    {
        Item = item;
        ActionBrush = item.Action switch
        {
            InstallAction.New => Application.Current?.TryFindResource("OkBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0x4C)),
            InstallAction.Update => Application.Current?.TryFindResource("WarnBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0xA8, 0x6A, 0x1F)),
            _ => Application.Current?.TryFindResource("TextTertiaryBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0x9A))
        };
    }

    public InstallPlanItem Item { get; }

    public string DisplayName => Item.DisplayName;

    public string UniqueId => string.IsNullOrEmpty(Item.UniqueId) ? "—" : Item.UniqueId;

    public string VersionText => Item.VersionText;

    public string ActionText => Item.ActionText;

    public Brush ActionBrush { get; }

    public bool HasMissingPrerequisites => Item.HasMissingPrerequisites;

    public string MissingHint => Item.HasMissingPrerequisites
        ? $"缺少前置：{string.Join("、", Item.MissingPrerequisites)}"
        : string.Empty;

    public string? Note => Item.Note;

    public bool HasNote => !string.IsNullOrWhiteSpace(Item.Note);

    public string NoteText => Item.Note ?? string.Empty;
}
