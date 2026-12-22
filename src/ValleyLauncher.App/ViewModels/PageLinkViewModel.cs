namespace ValleyLauncher.App.ViewModels;

/// <summary>分页条上的一个页码按钮；Page 为 0 时表示省略号，不可点击。</summary>
public sealed class PageLinkViewModel
{
    public PageLinkViewModel(int page, bool isCurrent, string? text = null)
    {
        Page = page;
        IsCurrent = isCurrent;
        Text = text ?? page.ToString();
    }

    public int Page { get; }

    public string Text { get; }

    public bool IsCurrent { get; }

    public bool IsEllipsis => Page <= 0;

    public static PageLinkViewModel Ellipsis() => new(0, false, "…");
}
