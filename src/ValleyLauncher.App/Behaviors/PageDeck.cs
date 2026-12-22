using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Behaviors;

/// <summary>每个布局只按需创建五个一级页。离开的页面折叠，保留滚动、列表容器与详情。</summary>
public sealed class PageDeck : Grid
{
    private readonly Dictionary<PageViewModel, ContentPresenter> _pages = [];
    private ContentPresenter? _active;
    private DispatcherOperation? _pending;

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(PageViewModel), typeof(PageDeck),
        new PropertyMetadata(null, (d, _) => ((PageDeck)d).Navigate()));

    public PageViewModel? Page
    {
        get => (PageViewModel?)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    private void Navigate()
    {
        _pending?.Abort();
        _pending = null;
        if (Page is not { } page)
        {
            _pages.Clear();
            Children.Clear();
            _active = null;
            return;
        }

        if (_active == null || !IsLoaded)
        {
            Display(page);
            return;
        }

        // 先把侧栏的变换交给渲染线程。高频连点时只为最后一次请求创建模板。
        _active.IsHitTestVisible = false;
        _pending = Dispatcher.InvokeAsync(() =>
        {
            _pending = null;
            if (ReferenceEquals(page, Page)) Display(page);
        }, DispatcherPriority.Background);
    }

    private void Display(PageViewModel page)
    {
        if (!_pages.TryGetValue(page, out var next))
        {
            next = new ContentPresenter { Content = page };
            _pages.Add(page, next);
            Children.Add(next);
        }
        next.IsHitTestVisible = true;
        if (_active == next) return;
        var first = _active == null;
        if (_active != null) _active.Visibility = Visibility.Collapsed;
        _active = next;
        next.Visibility = Visibility.Visible;
        if (!first && IsVisible) Motion.EnterPage(next);
    }
}
