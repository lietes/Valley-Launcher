namespace ValleyLauncher.App.ViewModels;

/// <summary>管理页在本次会话中记住所选子页（概览 / 模组 / 存档），模组列表和筛选条件由同一实例维护。</summary>
public sealed class ManagementPageViewModel : PageViewModel
{
    public const int OverviewIndex = 0;
    public const int ModsIndex = 1;
    public const int SavesIndex = 2;

    private int _selectedIndex = OverviewIndex;

    public ManagementPageViewModel(ModsPageViewModel mods)
        : base("管理", "\uE8F1", "管理", string.Empty)
    {
        Mods = mods;
        OpenSectionCommand = new RelayCommand<object>(param =>
        {
            var idx = param switch
            {
                int i => i,
                string s when int.TryParse(s, out var parsed) => parsed,
                _ => -1
            };
            if (idx is OverviewIndex or ModsIndex or SavesIndex)
            {
                SelectedIndex = idx;
            }
        });
        Mods.ScanCompleted += RefreshOverviewSummaries;
    }

    public ModsPageViewModel Mods { get; }

    public RelayCommand<object> OpenSectionCommand { get; }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value is not (OverviewIndex or ModsIndex or SavesIndex) || !Set(ref _selectedIndex, value)) return;
            Raise(nameof(ShowingOverview));
            Raise(nameof(ShowingMods));
            Raise(nameof(ShowingSaves));
        }
    }

    public bool ShowingOverview => SelectedIndex == OverviewIndex;
    public bool ShowingMods => SelectedIndex == ModsIndex;
    public bool ShowingSaves => SelectedIndex == SavesIndex;

    public string ModsSummaryText
    {
        get
        {
            var snap = Mods.Snapshot();
            if (snap.Count == 0)
            {
                return "尚未扫描到模组";
            }

            var text = $"{snap.Count} 个模组 · {snap.EnabledCount} 已启用 · {snap.DisabledCount} 已禁用";
            return snap.IssueCount > 0 ? $"{text} · {snap.IssueCount} 异常" : text;
        }
    }

    public bool ModsHasIssues => Mods.Snapshot().IssueCount > 0;

    public string ModsIssueBadgeText => ModsHasIssues ? $"{Mods.Snapshot().IssueCount} 项异常" : string.Empty;

    public string SavesSummaryText => "暂未开放";

    private void RefreshOverviewSummaries()
    {
        Raise(nameof(ModsSummaryText));
        Raise(nameof(ModsHasIssues));
        Raise(nameof(ModsIssueBadgeText));
    }
}
