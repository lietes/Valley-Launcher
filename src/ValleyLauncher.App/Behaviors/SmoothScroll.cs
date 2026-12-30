using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace ValleyLauncher.App.Behaviors;

/// <summary>
/// 144Hz 原生平滑滚动 + GPU 亚像素尾段 + 顶底轻柔弹性回弹 + 内层滚动闸门。
///
/// 原理：非虚拟化滚动区把布局偏移按 4 DIP（在 100%/125%/150%/175%/200% DPI 下均为精确整像素）步进，
/// 其余小数偏移与顶底弹性回弹交给 GPU TranslateTransform.Y 配合临时离屏纹理平滑插值，
/// 彻底消除 WPF 整像素对齐导致的收尾 2px 跳停抖动；停滚瞬间归零并撤销缓存，静止文字绝对清晰。
/// </summary>
public static class SmoothScroll
{
    /// <summary>大视口一格滚轮（Delta=120）的步长；矮滚动框按视口高度自适应收小。</summary>
    private const double PixelsPerNotch = 120;

    /// <summary>弹簧收敛时间（秒）。柔和利落，兼顾跟手与阅读平滑度。</summary>
    private const double SmoothTime = 0.072;

    /// <summary>单帧位移上限，一次滚很远时也不会瞬移。</summary>
    private const double MaxSpeed = 5200;

    /// <summary>位置与回弹落位阈值（DIP）。</summary>
    private const double SnapDistance = 0.12;

    /// <summary>4 DIP 在 100/125/150/175/200% DPI 下都是精确整数物理像素（4/5/6/7/8 px）。</summary>
    private const double LayoutQuantumDip = 4.0;

    /// <summary>顶底弹性回弹最大偏移（DIP）与临界阻尼角频率。</summary>
    private const double MaxOverscroll = 8.5;
    private const double BounceOmega = 19.0;

    /// <summary>内层滚动区（如模组说明）刚滚到顶/底后的短暂闸门，防止余量直接拽动外层页面。</summary>
    private const double NestedBoundaryGateSeconds = 0.45;

    /// <summary>外层起滚会话锁定时长：首次滚轮落在内层滚动框外时，即使内层滑到鼠标下方也不会中途抢滚。</summary>
    private const double OuterWheelLockSeconds = 0.75;
    private const double OuterWheelUnlockMoveDip = 10.0;

    /// <summary>点击滚动条空白处翻一屏的比例，留一点重叠方便接着读。</summary>
    private const double PageFraction = 0.9;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    // =========================================================================
    // [CRITICAL / 严禁随意删除或替换] SubPixelCache + LayoutQuantumDip(4 DIP) + PaceClock
    // 2026-12-25 / 12-26 在 144Hz + 125% 缩放真机上多次对照实测踩坑结论：
    // 1. SubPixelCache (EnableClearType=false, SnapsToDevicePixels=false) 绝对不能删：
    //    WPF 默认 ClearType 会在滚动时把字形每帧硬吸附到整像素网格（0/2px 交替跳动），
    //    删掉后详情页/设置页/说明框肉眼会像严重掉帧；静止时 ResetVisualShift 会立刻撤销缓存恢复锐利字体。
    // 2. 不要把 CompositionTarget.Rendering + PaceClock 换成外部 SetWaitableTimer(7ms) 或后台 DwmFlush 线程：
    //    - 整数 7ms 周期实测为 ~7.32ms (136.5Hz)，与 144Hz VSync (6.944ms) 每秒失步 7~8 帧；
    //    - 外部 DwmFlush 线程与 WPF MediaContext 双时钟打架，会造成每 ~7.5 帧一次的规律性冻结。
    // 3. 如需改动滚动底层，务必先用空白 WPF 对照窗 + 真实应用 144fps 录屏双验证，严禁凭猜测删缓存！
    // =========================================================================
    private static readonly BitmapCache SubPixelCache = CreateSubPixelCache();

    // 高刷屏滚动期间用单个离屏空动画激活 WPF 原生刷新率时钟，停止滚动立即释放，静止时 0 开销。
    private static readonly TranslateTransform PaceClock = new();
    private static int _activeScrollers;
    internal static bool IsScrolling => _activeScrollers > 0;

    private static BitmapCache CreateSubPixelCache()
    {
        var cache = new BitmapCache
        {
            RenderAtScale = 1.0,
            EnableClearType = false,
            SnapsToDevicePixels = false
        };
        cache.Freeze();
        return cache;
    }

    private static void AcquireHighRefreshPace()
    {
        if (++_activeScrollers != 1 || Motion.TargetFrameRate <= 60)
        {
            return;
        }

        var pace = new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        Timeline.SetDesiredFrameRate(pace, Motion.TargetFrameRate);
        PaceClock.BeginAnimation(TranslateTransform.XProperty, pace);
    }

    private static void ReleaseHighRefreshPace()
    {
        if (_activeScrollers <= 0)
        {
            return;
        }

        if (--_activeScrollers == 0)
        {
            PaceClock.BeginAnimation(TranslateTransform.XProperty, null);
        }
    }

    /// <summary>每个 ScrollViewer 一份状态；视图销毁时随键一起回收。</summary>
    private static readonly ConditionalWeakTable<ScrollViewer, Scroller> Scrollers = new();

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    /// <summary>挂在 ScrollBar 上：把模板里的透明翻页按钮接到所属 ScrollViewer。</summary>
    public static readonly DependencyProperty EnableBarClickProperty =
        DependencyProperty.RegisterAttached(
            "EnableBarClick", typeof(bool), typeof(SmoothScroll),
            new PropertyMetadata(false, OnEnableBarClickChanged));

    public static bool GetEnableBarClick(DependencyObject d) => (bool)d.GetValue(EnableBarClickProperty);

    public static void SetEnableBarClick(DependencyObject d, bool value) => d.SetValue(EnableBarClickProperty, value);

    private static readonly RoutedEventHandler BarClickHandler = OnBarClick;
    private static readonly MouseButtonEventHandler BarMouseDownHandler = OnBarPreviewMouseDown;

    /// <summary>滚动条翻页：平滑滚动开启时走弹簧，否则退回原生翻页。</summary>
    public static void PageBy(ScrollViewer viewer, int direction)
    {
        if (Motion.Enabled && Scrollers.TryGetValue(viewer, out var scroller))
        {
            scroller.Page(direction);
            return;
        }

        if (direction < 0)
        {
            viewer.PageUp();
        }
        else
        {
            viewer.PageDown();
        }
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer)
        {
            return;
        }

        if (e.NewValue is true)
        {
            if (Scrollers.TryGetValue(viewer, out _))
            {
                return;
            }

            var scroller = new Scroller(viewer);
            Scrollers.Add(viewer, scroller);
            scroller.Attach();
        }
        else if (Scrollers.TryGetValue(viewer, out var scroller))
        {
            Scrollers.Remove(viewer);
            scroller.Detach();
        }
    }

    private static void OnEnableBarClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollBar bar)
        {
            return;
        }

        bar.RemoveHandler(ButtonBase.ClickEvent, BarClickHandler);
        bar.PreviewMouseDown -= BarMouseDownHandler;

        if (e.NewValue is true)
        {
            bar.AddHandler(ButtonBase.ClickEvent, BarClickHandler);
            bar.PreviewMouseDown += BarMouseDownHandler;
        }
    }

    private static void OnBarClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ScrollBar bar ||
            e.OriginalSource is not RepeatButton button ||
            button.Tag is not string tag ||
            !ReferenceEquals(FindAncestorBar(button), bar) ||
            FindOwnerViewer(bar) is not { } viewer)
        {
            return;
        }

        switch (tag)
        {
            case "PageUp":
                PageBy(viewer, -1);
                break;
            case "PageDown":
                PageBy(viewer, 1);
                break;
            case "PageLeft":
                viewer.PageLeft();
                break;
            case "PageRight":
                viewer.PageRight();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private static void OnBarPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 按住滚动条（拖滑块或点空白）时，先把滚轮的余量收掉，避免两股力打架。
        if (sender is ScrollBar bar &&
            FindOwnerViewer(bar) is { } viewer &&
            Scrollers.TryGetValue(viewer, out var scroller))
        {
            scroller.Settle();
        }
    }

    private static ScrollViewer? FindOwnerViewer(ScrollBar bar)
    {
        if (bar.TemplatedParent is ScrollViewer owner)
        {
            return owner;
        }

        for (var d = VisualTreeHelper.GetParent(bar); d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollViewer viewer)
            {
                return viewer;
            }
        }

        return null;
    }

    private static ScrollBar? FindAncestorBar(DependencyObject? d)
    {
        for (; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is ScrollBar bar)
            {
                return bar;
            }
        }

        return null;
    }

    private static bool UsesPixelOffsets(ScrollViewer viewer)
    {
        if (!viewer.CanContentScroll)
        {
            return true;
        }

        if (VirtualizingPanel.GetScrollUnit(viewer) == ScrollUnit.Pixel)
        {
            return true;
        }

        return viewer.TemplatedParent is DependencyObject host &&
               VirtualizingPanel.GetScrollUnit(host) == ScrollUnit.Pixel;
    }

    private sealed class Scroller
    {
        private const double MaxFrameSeconds = 1.0 / 30.0;
        private const double SubstepSeconds = 1.0 / 240.0;
        private const double Omega = 2.0 / SmoothTime;

        private readonly ScrollViewer _viewer;
        private readonly TranslateTransform _visualShift = new();
        private UIElement? _shiftedElement;
        private UIElement? _cachedElement;
        private double _current;
        private double _target;
        private double _velocity;
        private double _applied;
        private double _overscroll;
        private double _overscrollVel;
        private TimeSpan _lastRenderTime;
        private TimeSpan _lastTick;
        private TimeSpan _lastActiveAt;
        private TimeSpan _outerWheelLockUntil;
        private Point _outerWheelLockPos;
        private bool _outerWheelLocked;
        private bool _ticking;

        internal bool IsRecentlyActive => _ticking ||
            (_lastActiveAt > TimeSpan.Zero && (Clock.Elapsed - _lastActiveAt).TotalSeconds < NestedBoundaryGateSeconds);

        public Scroller(ScrollViewer viewer)
        {
            _viewer = viewer;
        }

        public void Attach()
        {
            _viewer.PreviewMouseWheel += OnWheel;
            _viewer.PreviewMouseDown += OnMouseDown;
            _viewer.ScrollChanged += OnScrollChanged;
            _viewer.Unloaded += OnUnloaded;
            Sync();
        }

        public void Detach()
        {
            _viewer.PreviewMouseWheel -= OnWheel;
            _viewer.PreviewMouseDown -= OnMouseDown;
            _viewer.ScrollChanged -= OnScrollChanged;
            _viewer.Unloaded -= OnUnloaded;
            _outerWheelLocked = false;
            Sync();
        }

        /// <summary>外力（拖滑块、键盘、代码）改了偏移时，把弹簧和回弹状态全部归零对齐。</summary>
        private void Sync()
        {
            _current = _viewer.VerticalOffset;
            _target = _current;
            _applied = _current;
            _velocity = 0;
            _overscroll = 0;
            _overscrollVel = 0;
            ResetVisualShift();
            StopTicking();
        }

        /// <summary>停掉动画并停在当前真实位置。</summary>
        public void Settle() => Sync();

        public void Page(int direction)
        {
            var scrollable = _viewer.ScrollableHeight;
            if (!double.IsFinite(scrollable) || scrollable <= 0)
            {
                return;
            }

            if (!_ticking)
            {
                Sync();
            }

            var page = Math.Max(1, _viewer.ViewportHeight * PageFraction);
            var before = _target;
            _target = Math.Clamp(_target + Math.Sign(direction) * page, 0, scrollable);

            if (Math.Abs(_target - before) < 0.001 && !_ticking)
            {
                return;
            }

            _lastActiveAt = Clock.Elapsed;
            if (!_ticking)
            {
                StartTicking();
            }
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Delta == 0)
            {
                return;
            }

            var nested = FindScrollableNested(e.OriginalSource as DependencyObject);
            var now = Clock.Elapsed;
            if (nested is null)
            {
                // 滚轮发起位置不在内层可滚动框内：锁定由外层持续接管，内层滑入鼠标下方时不切入内层。
                _outerWheelLocked = true;
                _outerWheelLockUntil = now + TimeSpan.FromSeconds(OuterWheelLockSeconds);
                _outerWheelLockPos = e.GetPosition(_viewer);
            }
            else if (_outerWheelLocked)
            {
                var pos = e.GetPosition(_viewer);
                var movedSignificantly =
                    Math.Abs(pos.X - _outerWheelLockPos.X) >= OuterWheelUnlockMoveDip ||
                    Math.Abs(pos.Y - _outerWheelLockPos.Y) >= OuterWheelUnlockMoveDip;

                if (_ticking || (!movedSignificantly && now <= _outerWheelLockUntil))
                {
                    _outerWheelLockUntil = now + TimeSpan.FromSeconds(OuterWheelLockSeconds);
                }
                else
                {
                    _outerWheelLocked = false;
                }
            }

            if (!Motion.Enabled)
            {
                if (nested is not null && _outerWheelLocked && _viewer.ScrollableHeight > 0)
                {
                    var step = -(e.Delta / 120.0) * PixelsPerNotch;
                    _viewer.ScrollToVerticalOffset(Math.Clamp(_viewer.VerticalOffset + step, 0, _viewer.ScrollableHeight));
                    e.Handled = true;
                }
                return;
            }

            // 指针位于内层可滚动区域（例如详情页的说明框），且不是由外层起滚滑入时，才让内层先滚；
            // 内层到顶/到底并在 0.45s 闸门过期后再交给外层。
            if (!_outerWheelLocked && HasScrollableNested(e.OriginalSource as DependencyObject, e.Delta))
            {
                return;
            }

            var scrollable = _viewer.ScrollableHeight;
            if (!double.IsFinite(scrollable) || scrollable <= 0 || !UsesPixelOffsets(_viewer))
            {
                return;
            }

            if (!_ticking)
            {
                Sync();
            }

            // 矮视口（如 280px 模组说明框）按视口高度自适应步长，避免一格滚轮冲穿半屏。
            var notchStep = _viewer.ViewportHeight > 0
                ? Math.Clamp(_viewer.ViewportHeight * 0.36, 76, PixelsPerNotch)
                : PixelsPerNotch;
            var amount = -(e.Delta / 120.0) * notchStep;

            // 反向滚：丢掉还没走完的余量，立刻朝新方向走。
            if (_ticking &&
                Math.Sign(amount) != Math.Sign(_target - _current) &&
                Math.Abs(_target - _current) > 0.5)
            {
                _target = _current;
                _velocity = 0;
            }

            var before = _target;
            _target = Math.Clamp(_target + amount, 0, scrollable);

            // 已经在顶/底边界且继续往外滚：
            if (Math.Abs(_target - before) < 0.001 && Math.Abs(_target - _current) < 0.5)
            {
                var hasParent = HasScrollableAncestor(_viewer);
                if (!hasParent || IsRecentlyActive)
                {
                    // 在顶/底边界给一点轻柔触感回弹（不改变逻辑偏移，纯 GPU 4~6px 轻弹回正）。
                    var dir = e.Delta > 0 ? 1.0 : -1.0;
                    if (Math.Abs(_overscroll) < MaxOverscroll * 0.75)
                    {
                        _overscrollVel += dir * 95.0;
                        if (!_ticking)
                        {
                            StartTicking();
                        }
                    }

                    e.Handled = true;
                }

                return;
            }

            _lastActiveAt = Clock.Elapsed;
            if (!_ticking)
            {
                StartTicking();
            }

            e.Handled = true;
        }

        private ScrollViewer? FindScrollableNested(DependencyObject? source)
        {
            for (var d = source; d is not null && !ReferenceEquals(d, _viewer); d = GetTreeParent(d))
            {
                if (d is ScrollViewer nested && nested.ScrollableHeight > 0.5)
                {
                    return nested;
                }
            }

            return null;
        }

        private bool HasScrollableNested(DependencyObject? source, int delta)
        {
            for (var d = source; d is not null && !ReferenceEquals(d, _viewer); d = GetTreeParent(d))
            {
                if (d is not ScrollViewer nested || nested.ScrollableHeight <= 0)
                {
                    continue;
                }

                if (delta > 0 && nested.VerticalOffset > 0.5)
                {
                    return true;
                }

                if (delta < 0 && nested.VerticalOffset < nested.ScrollableHeight - 0.5)
                {
                    return true;
                }

                if (Scrollers.TryGetValue(nested, out var inner) && inner.IsRecentlyActive)
                {
                    return true;
                }
            }

            return false;
        }

        private static DependencyObject? GetTreeParent(DependencyObject d)
        {
            if (d is Visual or Visual3D)
            {
                return VisualTreeHelper.GetParent(d);
            }

            if (d is ContentElement content)
            {
                return ContentOperations.GetParent(content) ??
                       (content as FrameworkContentElement)?.Parent;
            }

            return null;
        }

        private static bool HasScrollableAncestor(DependencyObject start)
        {
            for (var d = GetTreeParent(start); d is not null; d = GetTreeParent(d))
            {
                if (d is ScrollViewer ancestor && ancestor.ScrollableHeight > 0.5)
                {
                    return true;
                }
            }

            return false;
        }

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            _outerWheelLocked = false;
            Sync();
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, _viewer))
            {
                return;
            }

            if (Math.Abs(_viewer.VerticalOffset - _applied) <= 1.0)
            {
                return;
            }

            Sync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _outerWheelLocked = false;
            Sync();
        }

        private void StartTicking()
        {
            if (_ticking)
            {
                return;
            }

            _ticking = true;
            _lastRenderTime = TimeSpan.Zero;
            _lastTick = Clock.Elapsed;
            AttachVisualLayer();
            AcquireHighRefreshPace();
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopTicking()
        {
            if (!_ticking)
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            ReleaseHighRefreshPace();
            ResetVisualShift();
            _lastRenderTime = TimeSpan.Zero;
            _ticking = false;
        }

        private UIElement? FindContentVisual()
        {
            if (_viewer.Template?.FindName("PART_ScrollContentPresenter", _viewer) is ScrollContentPresenter scp &&
                VisualTreeHelper.GetChildrenCount(scp) > 0 &&
                VisualTreeHelper.GetChild(scp, 0) is UIElement child)
            {
                return child;
            }

            return null;
        }

        private void AttachVisualLayer()
        {
            var content = FindContentVisual();
            if (content is null)
            {
                return;
            }

            if (content.RenderTransform is null || content.RenderTransform == Transform.Identity || ReferenceEquals(content.RenderTransform, _visualShift))
            {
                content.RenderTransform = _visualShift;
                _shiftedElement = content;
            }

            // [CRITICAL / 勿删] 非虚拟化滚动内容（模组说明、详情页、设置页等）滚动期间必须挂 SubPixelCache：
            // 否则 WPF ClearType 整像素网格吸附会导致文字每帧 1~2px 抖动，观感极像严重掉帧；
            // 停滚瞬间由 ResetVisualShift 立刻置空还原原生 ClearType 锐利字形，超大内容或虚拟列表跳过避免占显存。
            if (!_viewer.CanContentScroll &&
                content is FrameworkElement fe &&
                fe.CacheMode is null &&
                fe.ActualWidth > 0 && fe.ActualWidth <= 2400 &&
                fe.ActualHeight > 0 && fe.ActualHeight <= 3600)
            {
                fe.CacheMode = SubPixelCache;
                _cachedElement = fe;
            }
        }

        private void ResetVisualShift()
        {
            _visualShift.Y = 0;
            if (_shiftedElement is not null && ReferenceEquals(_shiftedElement.RenderTransform, _visualShift))
            {
                _shiftedElement.RenderTransform = null;
            }
            _shiftedElement = null;

            if (_cachedElement is not null && ReferenceEquals(_cachedElement.CacheMode, SubPixelCache))
            {
                _cachedElement.CacheMode = null;
            }
            _cachedElement = null;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_viewer.IsVisible || !Motion.Enabled)
            {
                Sync();
                return;
            }

            double dt;
            if (e is RenderingEventArgs args)
            {
                if (args.RenderingTime == _lastRenderTime)
                {
                    return;
                }

                dt = _lastRenderTime == TimeSpan.Zero
                    ? 1.0 / Math.Max(60, Motion.TargetFrameRate)
                    : (args.RenderingTime - _lastRenderTime).TotalSeconds;
                _lastRenderTime = args.RenderingTime;
            }
            else
            {
                var now = Clock.Elapsed;
                dt = (now - _lastTick).TotalSeconds;
                _lastTick = now;
            }

            if (dt <= 0)
            {
                return;
            }

            dt = Math.Min(dt, MaxFrameSeconds);

            var scrollable = _viewer.ScrollableHeight;
            if (!double.IsFinite(scrollable) || scrollable <= 0)
            {
                StopTicking();
                return;
            }

            _target = Math.Clamp(_target, 0, scrollable);

            var steps = Math.Max(1, (int)Math.Ceiling(dt / SubstepSeconds));
            var h = dt / steps;

            for (var i = 0; i < steps; i++)
            {
                // 1) 主滚动临界阻尼弹簧（无匀速硬拉，自然减速）
                var before = _target - _current;
                if (Math.Abs(before) > 0.0005 || Math.Abs(_velocity) > 0.5)
                {
                    var acceleration = Omega * Omega * before - 2.0 * Omega * _velocity;
                    _velocity = Math.Clamp(_velocity + acceleration * h, -MaxSpeed, MaxSpeed);
                    _current += _velocity * h;

                    // 撞到顶(0)或底(scrollable)时，把余速转化为轻柔弹性回弹，不再硬撞急停。
                    if (_current < 0)
                    {
                        var impact = -_velocity;
                        _current = 0;
                        _velocity = 0;
                        if (impact > 160)
                        {
                            _overscrollVel = Math.Min(260, _overscrollVel + impact * 0.12);
                        }
                    }
                    else if (_current > scrollable)
                    {
                        var impact = _velocity;
                        _current = scrollable;
                        _velocity = 0;
                        if (impact > 160)
                        {
                            _overscrollVel = Math.Max(-260, _overscrollVel - impact * 0.12);
                        }
                    }
                    else
                    {
                        var after = _target - _current;
                        if (before != 0 && Math.Sign(after) != Math.Sign(before))
                        {
                            // 若目标正压在顶/底边界，把残余到达速度柔化成微弱缓冲。
                            if (_target <= 0.01 && _velocity < -180)
                            {
                                _overscrollVel = Math.Min(240, _overscrollVel + (-_velocity) * 0.10);
                            }
                            else if (_target >= scrollable - 0.01 && _velocity > 180)
                            {
                                _overscrollVel = Math.Max(-240, _overscrollVel - _velocity * 0.10);
                            }

                            _current = _target;
                            _velocity = 0;
                        }
                    }
                }

                // 2) 顶/底轻柔弹性回弹（临界阻尼回正到 0）
                if (Math.Abs(_overscroll) > 0.0005 || Math.Abs(_overscrollVel) > 0.5)
                {
                    var bAcc = -BounceOmega * BounceOmega * _overscroll - 2.0 * BounceOmega * _overscrollVel;
                    _overscrollVel += bAcc * h;
                    _overscroll = Math.Clamp(_overscroll + _overscrollVel * h, -MaxOverscroll, MaxOverscroll);
                }
            }

            if (Math.Abs(_target - _current) > 0.01 || Math.Abs(_overscroll) > 0.01)
            {
                _lastActiveAt = Clock.Elapsed;
            }

            // 应用偏移：非虚拟化滚动区采用 4-DIP 整像素步进 + GPU 亚像素残差平移，彻底消灭 2px 跳停；
            // 虚拟化列表保持原生像素偏移 + GPU 顶底回弹。
            if (!_viewer.CanContentScroll && _shiftedElement is not null)
            {
                var layoutOffset = Math.Clamp(Math.Floor(_current / LayoutQuantumDip) * LayoutQuantumDip, 0, scrollable);
                if (Math.Abs(layoutOffset - _applied) >= 0.5)
                {
                    _applied = layoutOffset;
                    _viewer.ScrollToVerticalOffset(layoutOffset);
                }

                _visualShift.Y = (layoutOffset - _current) + _overscroll;
            }
            else
            {
                _applied = _current;
                _viewer.ScrollToVerticalOffset(_current);
                if (_shiftedElement is not null)
                {
                    _visualShift.Y = _overscroll;
                }
            }

            var scrollDone = Math.Abs(_target - _current) <= SnapDistance && Math.Abs(_velocity) < 14;
            var bounceDone = Math.Abs(_overscroll) <= SnapDistance && Math.Abs(_overscrollVel) < 14;
            if (scrollDone && bounceDone)
            {
                _current = _target;
                _velocity = 0;
                _overscroll = 0;
                _overscrollVel = 0;
                _applied = _target;
                _viewer.ScrollToVerticalOffset(_target);
                StopTicking();
            }
        }
    }
}
