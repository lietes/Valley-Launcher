using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.App.ViewModels;

/// <summary>
/// 「我的模组」列表里的一行：只读展示 + 选中状态 + 启停开关。
/// 启停不是在这里直接改磁盘，而是回调给页面，由页面统一执行并重扫。
/// </summary>
public sealed class ModRowViewModel : ObservableObject
{
    private readonly Func<ModRowViewModel, bool, bool> _toggle;
    private bool _isSelected;
    private bool _isEnabled;
    private bool _showDirectory;
    private System.Windows.Thickness _indent = new(0, 0, 12, 0);
    private string? _latestRemoteVersion;
    private bool _hasUpdate;

    public ModRowViewModel(ScannedMod mod, Func<ModRowViewModel, bool, bool> toggle)
    {
        Mod = mod;
        _toggle = toggle;
        _isEnabled = !mod.IsDisabled;
    }

    public ScannedMod Mod { get; private set; }

    // 保留行的身份和勾选状态。重扫也会改变其他模组的前置诊断。
    internal void Update(ScannedMod next)
    {
        var old = Mod;
        if (ReferenceEquals(old, next)) return;
        Mod = next;
        if (old.DisplayName != next.DisplayName) Raise(nameof(Name));
        if (old.VersionText != next.VersionText) Raise(nameof(Version));
        if (old.Author != next.Author) Raise(nameof(Author));
        if (old.RelativePath != next.RelativePath) Raise(nameof(RelativePath));
        if (old.IsContentPack != next.IsContentPack)
        {
            Raise(nameof(KindText));
            Raise(nameof(IsContentPack));
        }
        var changed = _isEnabled != !next.IsDisabled;
        if (changed)
        {
            _isEnabled = !next.IsDisabled;
            Raise(nameof(IsDisabled));
            Raise(nameof(IsEnabled));
        }
        var issuesChanged = !old.Issues.SequenceEqual(next.Issues);
        var updateChanged = RecomputeHasUpdate();
        if (issuesChanged || updateChanged)
        {
            Raise(nameof(HasUpdate));
            Raise(nameof(StatusText));
            Raise(nameof(StatusKind));
        }
        if (issuesChanged || updateChanged || old.RelativePath != next.RelativePath || old.UniqueId != next.UniqueId)
            Raise(nameof(ToolTipText));
        Raise(nameof(Mod));
    }

    public bool HasUpdate => _hasUpdate;

    public string? LatestRemoteVersion => _latestRemoteVersion;

    internal void SetRemoteVersion(string? remoteVersion)
    {
        var trimmed = string.IsNullOrWhiteSpace(remoteVersion) ? null : remoteVersion.Trim();
        var versionChanged = !string.Equals(_latestRemoteVersion, trimmed, StringComparison.Ordinal);
        _latestRemoteVersion = trimmed;
        var updateChanged = RecomputeHasUpdate();
        if (versionChanged)
        {
            Raise(nameof(LatestRemoteVersion));
        }

        if (updateChanged)
        {
            Raise(nameof(HasUpdate));
            Raise(nameof(StatusText));
            Raise(nameof(StatusKind));
            Raise(nameof(ToolTipText));
        }
        else if (versionChanged && _hasUpdate)
        {
            Raise(nameof(ToolTipText));
        }
    }

    private bool RecomputeHasUpdate()
    {
        var nextHasUpdate = Mod.Manifest is not null
            && !Mod.Issues.Any(i => i.Kind is ModIssueKind.BrokenManifest or ModIssueKind.DuplicateUniqueId)
            && Mod.ParsedVersion is { } localVer
            && ModDetailViewModel.TryParseVersion(_latestRemoteVersion) is { } remoteVer
            && remoteVer > localVer;
        if (_hasUpdate == nextHasUpdate)
        {
            return false;
        }

        _hasUpdate = nextHasUpdate;
        return true;
    }

    public string Name => Mod.DisplayName;

    public string Version => Mod.VersionText;

    public string Author => Mod.Author;

    public string RelativePath => Mod.RelativePath;

    public System.Windows.Thickness Indent
    {
        get => _indent;
        internal set
        {
            if (Set(ref _indent, value))
            {
                Raise(nameof(HasGuideLine));
                Raise(nameof(GuideMargin));
            }
        }
    }

    public bool HasGuideLine => _indent.Left > 0;

    public System.Windows.Thickness GuideMargin => new(Math.Max(0, _indent.Left - 11), 0, 0, 0);

    public bool ShowDirectory
    {
        get => _showDirectory;
        internal set => Set(ref _showDirectory, value);
    }

    public bool IsDisabled => Mod.IsDisabled;

    public bool IsContentPack => Mod.IsContentPack;

    public string KindText => Mod.IsContentPack ? "内容包" : "代码模组";

    /// <summary>多选用的勾选状态（只在界面上，不落盘）。</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }

    /// <summary>
    /// 启停开关。写入时先请求页面执行；成功才改本地值，失败保持原样。
    /// </summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set
        {
            if (_isEnabled == value)
            {
                return;
            }

            // 成功时以重扫后的磁盘状态为准，失败时主动恢复绑定。
            if (!_toggle(this, value) || _isEnabled != value) Raise();
        }
    }

    public string StatusText => Mod.Issues.Count > 0 ? Mod.Issues[0].ShortLabel
        : _hasUpdate ? "可更新"
        : "—";

    public string StatusKind => Mod.Issues.Count > 0
        ? (Mod.Issues.Any(i => i.Severity == ModIssueSeverity.Error) ? "error" : "warn")
        : _hasUpdate ? "update" : "muted";

    /// <summary>悬浮提示：把所有问题与更新状态拼成多行，方便不点进详情也能看清。</summary>
    public string ToolTipText
    {
        get
        {
            var details = new List<string>(Mod.Issues.Count + 1);
            foreach (var issue in Mod.Issues)
            {
                details.Add("· " + issue.Message);
            }

            if (_hasUpdate && !string.IsNullOrWhiteSpace(_latestRemoteVersion))
            {
                var target = ModDetailViewModel.VersionLabel(_latestRemoteVersion);
                details.Add($"· 可更新至 {target}（当前 {Version}，点右侧信息图标可前往更新）");
            }

            if (details.Count == 0)
            {
                return $"{Mod.UniqueId}\n{Mod.RelativePath}";
            }

            return $"{Mod.UniqueId}\n{Mod.RelativePath}\n\n" + string.Join("\n", details);
        }
    }
}
