using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace ValleyLauncher.App.Behaviors;

/// <summary>
/// 滚轮平滑滚动 + 滚动条空白处翻页。
///
/// 手感参考 CeleMod / PCL2：一格滚轮固定走一段距离，用临界阻尼弹簧收尾，
/// 既不会像原生那样一格一顿，也不会像旧版那样松手后还欠着一段路慢慢爬。
/// 连滚时只把目标往前推，不重启动画；反向滚动立刻掉头。
/// </summary>
public static class SmoothScroll
{
    /// <summary>一格滚轮（Delta=120）走的距离。46px 行高约 2.6 行。</summary>
    private const double PixelsPerNotch = 120;

    /// <summary>弹簧收敛时间（秒）。越小越跟手，越大越“滑”。</summary>
    private const double SmoothTime = 0.06;

    /// <summary>单帧位移上限，一次滚很远时也不会瞬移。</summary>
    private const double MaxSpeed = 6000;

    /// <summary>离目标小于这个距离就落位，省掉最后几帧的微小抖动。</summary>
    private const double SnapDistance = 0.5;

    /// <summary>点击滚动条空白处翻一屏的比例，留一点重叠方便接着读。</summary>
    private const double PageFraction = 0.9;

    private static readonly Stopwatch Clock = Stopwatch.StartNew();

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
        // 行/项为单位的滚动（没设 Pixel 的 ListBox）交给原生，避免小数偏移被取整后发抖。
        if (!viewer.CanContentScroll)
        {
            return true;
        }

        if (VirtualizingPanel.GetScrollUnit(viewer) == ScrollUnit.Pixel)
        {
            return true;
        }

        // ListBox 把 ScrollUnit 设在自身（即 ScrollViewer 的模板父级）上，
        // 不在模板内部的 ScrollViewer 上，所以要往上读一层。
        return viewer.TemplatedParent is DependencyObject host &&
               VirtualizingPanel.GetScrollUnit(host) == ScrollUnit.Pixel;
    }

    private sealed class Scroller
    {
        private const double MaxFrameSeconds = 1.0 / 30.0;
        private const double SubstepSeconds = 1.0 / 240.0;
        private const double Omega = 2.0 / SmoothTime;

        private readonly ScrollViewer _viewer;
        private double _current;
        private double _target;
        private double _velocity;
        private double _applied;
        private TimeSpan _lastTick;
        private bool _ticking;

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
            StopTicking();
        }

        /// <summary>外力（拖滑块、键盘、代码）改了偏移时，把弹簧状态对齐过去。</summary>
        private void Sync()
        {
            _current = _viewer.VerticalOffset;
            _target = _current;
            _applied = _current;
            _velocity = 0;
            StopTicking();
        }

        /// <summary>停掉动画并停在当前真实位置。</summary>
        public void Settle()
        {
            Sync();
        }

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

            if (!_ticking)
            {
                StartTicking();
            }
        }

        private void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (!Motion.Enabled || e.Delta == 0)
            {
                return;
            }

            // 指针位于内层可滚动区域（例如详情页的说明框）时，让内层先滚；
            // 内层到顶/到底后再交给外层，避免外层把滚轮全部吃掉。
            if (HasScrollableNested(e.OriginalSource as DependencyObject, e.Delta))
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

            var amount = -(e.Delta / 120.0) * PixelsPerNotch;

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

            // 已经在头/尾，放给外层滚动区域。
            if (Math.Abs(_target - before) < 0.001 && !_ticking)
            {
                return;
            }

            if (!_ticking)
            {
                StartTicking();
            }

            e.Handled = true;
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
            }

            return false;
        }

        /// <summary>滚轮事件的 OriginalSource 可能是 Run 等内容元素，不能直接走 VisualTreeHelper。</summary>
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

        private void OnMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 按下任何内容都立刻吸附到当前位置：点选、拖滑块时不再有残留的惯性。
            Sync();
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            // 自己每帧写入的偏移会和 _applied 基本一致（最多因像素取整差不到 1px）；
            // 差得更多说明有外力插手，直接对齐，别把它拽回来。
            if (Math.Abs(_viewer.VerticalOffset - _applied) <= 1.0)
            {
                return;
            }

            Sync();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            Sync();
        }

        private void StartTicking()
        {
            _ticking = true;
            _lastTick = Clock.Elapsed;
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopTicking()
        {
            if (!_ticking)
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            _ticking = false;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            if (!_viewer.IsVisible || !Motion.Enabled)
            {
                Sync();
                return;
            }
            var now = Clock.Elapsed;
            var dt = (now - _lastTick).TotalSeconds;
            _lastTick = now;

            if (dt <= 0)
            {
                return;
            }

            // 窗口被拖动/切换时渲染会停几拍，别让恢复后的第一帧直接跳一大段。
            dt = Math.Min(dt, MaxFrameSeconds);

            var scrollable = _viewer.ScrollableHeight;
            if (!double.IsFinite(scrollable) || scrollable <= 0)
            {
                StopTicking();
                return;
            }

            _target = Math.Clamp(_target, 0, scrollable);

            // 临界阻尼弹簧，按 240Hz 子步积分，掉帧也不会过冲。
            var steps = Math.Max(1, (int)Math.Ceiling(dt / SubstepSeconds));
            var h = dt / steps;

            for (var i = 0; i < steps; i++)
            {
                var before = _target - _current;
                var acceleration = Omega * Omega * before - 2 * Omega * _velocity;
                _velocity += acceleration * h;

                if (_velocity > MaxSpeed)
                {
                    _velocity = MaxSpeed;
                }
                else if (_velocity < -MaxSpeed)
                {
                    _velocity = -MaxSpeed;
                }

                _current += _velocity * h;

                var after = _target - _current;
                if (before != 0 && Math.Sign(after) != Math.Sign(before))
                {
                    _current = _target;
                    _velocity = 0;
                    break;
                }
            }

            _applied = _current;
            _viewer.ScrollToVerticalOffset(_current);

            if (Math.Abs(_target - _current) <= SnapDistance && Math.Abs(_velocity) < 40)
            {
                _applied = _target;
                _viewer.ScrollToVerticalOffset(_target);
                StopTicking();
            }
        }
    }
}
