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
        if (changed || issuesChanged)
        {
            Raise(nameof(StatusText));
            Raise(nameof(StatusKind));
        }
        if (issuesChanged || old.RelativePath != next.RelativePath || old.UniqueId != next.UniqueId)
            Raise(nameof(ToolTipText));
        Raise(nameof(Mod));
    }

    public string Name => Mod.DisplayName;

    public string Version => Mod.VersionText;

    public string Author => Mod.Author;

    public string RelativePath => Mod.RelativePath;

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

    /// <summary>有问题时优先显示问题的短标签（文件损坏 / 缺少前置 / …）。</summary>
    public string StatusText
    {
        get
        {
            if (Mod.Issues.Count > 0)
            {
                return Mod.Issues[0].ShortLabel;
            }

            return _isEnabled ? "已启用" : "已禁用";
        }
    }

    /// <summary>XAML 里用 DataTrigger 匹配：error / warn / muted / ok。</summary>
    public string StatusKind
    {
        get
        {
            if (Mod.Issues.Count > 0)
            {
                return Mod.Issues.Any(i => i.Severity == ModIssueSeverity.Error) ? "error" : "warn";
            }

            return _isEnabled ? "ok" : "muted";
        }
    }

    /// <summary>悬浮提示：把所有问题拼成多行，方便不点进详情也能看清。</summary>
    public string ToolTipText
    {
        get
        {
            if (Mod.Issues.Count == 0)
            {
                return $"{Mod.UniqueId}\n{Mod.RelativePath}";
            }

            var lines = Mod.Issues.Select(i => "· " + i.Message);
            return $"{Mod.UniqueId}\n{Mod.RelativePath}\n\n" + string.Join("\n", lines);
        }
    }
}
