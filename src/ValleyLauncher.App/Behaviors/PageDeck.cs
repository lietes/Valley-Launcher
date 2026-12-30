using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Behaviors;

/// <summary>每个布局只按需创建五个一级页。离开的页面折叠，保留滚动、列表容器与详情；空闲时预热其余页面避免首次切页掉帧。</summary>
public sealed class PageDeck : Grid
{
    private readonly Dictionary<PageViewModel, ContentPresenter> _pages = [];
    private readonly Queue<PageViewModel> _prewarmQueue = new();
    private ContentPresenter? _active;
    private PageViewModel? _activePage;
    private DispatcherOperation? _pending;
    private DispatcherOperation? _prewarmOp;
    private DispatcherTimer? _prewarmTimer;

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(PageViewModel), typeof(PageDeck),
        new PropertyMetadata(null, (d, _) => ((PageDeck)d).Navigate()));

    public PageViewModel? Page
    {
        get => (PageViewModel?)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    public PageDeck()
    {
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 只在真实可见窗口下做空闲预热（不影响离屏截图测试与启动首帧速度）。
        if (PresentationSource.FromVisual(this) is null || DataContext is not ShellViewModel vm)
            return;

        StopPrewarm();
        _prewarmQueue.Clear();
        // 按首次建树开销从重到轻排队：「我的模组」最重，最先预热。
        EnqueueIfCold(vm.ManagementPage);
        EnqueueIfCold(vm.DiscoverPage);
        EnqueueIfCold(vm.TasksPage);
        EnqueueIfCold(vm.SettingsPage);
        if (_prewarmQueue.Count == 0) return;

        _prewarmTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(320)
        };
        _prewarmTimer.Tick += (_, _) =>
        {
            _prewarmTimer?.Stop();
            _prewarmTimer = null;
            PrewarmNext();
        };
        _prewarmTimer.Start();
    }

    private void DeferPrewarm()
    {
        if (_prewarmQueue.Count == 0 && _prewarmOp is null && _prewarmTimer is null) return;
        _prewarmOp?.Abort();
        _prewarmOp = null;
        _prewarmTimer?.Stop();
        if (_prewarmQueue.Count == 0)
        {
            _prewarmTimer = null;
            return;
        }
        _prewarmTimer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _prewarmTimer.Tick += (_, _) =>
        {
            _prewarmTimer?.Stop();
            _prewarmTimer = null;
            PrewarmNext();
        };
        _prewarmTimer.Start();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopPrewarm();

    private void EnqueueIfCold(PageViewModel page)
    {
        if (!ReferenceEquals(page, _activePage) && !_pages.ContainsKey(page))
            _prewarmQueue.Enqueue(page);
    }

    private void StopPrewarm()
    {
        _prewarmTimer?.Stop();
        _prewarmTimer = null;
        _prewarmOp?.Abort();
        _prewarmOp = null;
        _prewarmQueue.Clear();
    }

    private void PrewarmNext()
    {
        if (!IsLoaded || PresentationSource.FromVisual(this) is null)
        {
            StopPrewarm();
            return;
        }

        // ApplicationIdle 在两帧之间也会执行，滚动时先让出 UI 线程。
        if (SmoothScroll.IsScrolling || Intro.IntroDirector.IsPlaying)
        {
            DeferPrewarm();
            return;
        }

        while (_prewarmQueue.Count > 0)
        {
            var candidate = _prewarmQueue.Dequeue();
            if (_pages.ContainsKey(candidate)) continue;

            // 用 Hidden 触发布局与虚拟化首屏容器创建（不可见、不命中、不触发 IsVisible 动效），排完立刻折叠。
            var host = new ContentPresenter
            {
                Content = candidate,
                Visibility = Visibility.Hidden,
                IsHitTestVisible = false
            };
            _pages.Add(candidate, host);
            Children.Add(host);

            _prewarmOp = Dispatcher.InvokeAsync(() =>
            {
                _prewarmOp = null;
                if (!ReferenceEquals(_active, host))
                    host.Visibility = Visibility.Collapsed;
                if (_prewarmQueue.Count > 0)
                    _prewarmOp = Dispatcher.InvokeAsync(PrewarmNext, DispatcherPriority.ApplicationIdle);
            }, DispatcherPriority.ApplicationIdle);
            return;
        }
    }

    private static int OrderOf(PageViewModel? page) => page switch
    {
        HomePageViewModel => 0,
        DiscoverPageViewModel => 1,
        ManagementPageViewModel => 2,
        TasksPageViewModel => 3,
        SettingsPageViewModel => 4,
        _ => 0
    };

    private void Navigate()
    {
        _pending?.Abort();
        _pending = null;
        if (Page is not { } page)
        {
            StopPrewarm();
            _pages.Clear();
            Children.Clear();
            _active = null;
            _activePage = null;
            return;
        }

        if (_active == null || !IsLoaded)
        {
            Display(page, direction: 0);
            return;
        }

        var direction = OrderOf(page) >= OrderOf(_activePage) ? 1 : -1;

        // 用户正在切页时暂停空闲预热，等本次切换动效结束后再继续，绝不和切页抢 UI 线程。
        DeferPrewarm();

        // 先等 Render 把侧栏胶囊滑移动画提交给独立渲染线程，再切内容页，避免建树拖卡导航动效。
        _active.IsHitTestVisible = false;
        _pending = Dispatcher.InvokeAsync(() =>
        {
            _pending = null;
            if (ReferenceEquals(page, Page)) Display(page, direction);
        }, DispatcherPriority.Loaded);
    }

    private void Display(PageViewModel page, int direction)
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
        _activePage = page;
        next.Visibility = Visibility.Visible;
        if (!first && IsVisible)
        {
            var offset = direction == 0 ? 20 : direction * 22;
            Motion.EnterPage(next, fromY: offset);
        }
    }
}
