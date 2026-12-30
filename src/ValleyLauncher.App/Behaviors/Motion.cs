using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ValleyLauncher.App.Behaviors;

/// <summary>只让背景、指示器和图片移动，不对文字做长期缩放或分数像素停留；静止时一律释放时钟落回整像素。</summary>
public static class Motion
{
    private static int _frameRateInitialized;

    public static int TargetFrameRate { get; private set; } = 120;

    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    /// <summary>解除 WPF 默认 60 FPS 硬上限，按本机显示器刷新率（如 144Hz/165Hz/240Hz）驱动全部动画。</summary>
    public static void InitializeFrameRate()
    {
        if (Interlocked.Exchange(ref _frameRateInitialized, 1) != 0) return;
        TargetFrameRate = QueryRefreshRate();
        try
        {
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(AnimationTimeline), new PropertyMetadata(TargetFrameRate));
            Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(TimelineGroup), new PropertyMetadata(TargetFrameRate));
        }
        catch
        {
            // 若宿主环境已注册过元数据则静默沿用。
        }
    }

    private static int QueryRefreshRate()
    {
        var hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return 120;
        try
        {
            var hz = GetDeviceCaps(hdc, 116); // VREFRESH
            return hz > 1 ? Math.Clamp(hz, 60, 240) : 120;
        }
        catch
        {
            return 120;
        }
        finally
        {
            _ = ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

    private static QuinticEase EaseOut() => new() { EasingMode = EasingMode.EaseOut };

    private static bool CanAnimateLive(FrameworkElement element)
        => Enabled && PresentationSource.FromVisual(element) is not null;

    private static readonly DependencyProperty AnimGenProperty = DependencyProperty.RegisterAttached(
        "AnimGen", typeof(int), typeof(Motion), new PropertyMetadata(0));

    private static int NextGen(DependencyObject d)
    {
        var next = (int)d.GetValue(AnimGenProperty) + 1;
        d.SetValue(AnimGenProperty, next);
        return next;
    }

    private static bool IsGenCurrent(DependencyObject d, int gen)
        => (int)d.GetValue(AnimGenProperty) == gen;

    /// <summary>在首次排版与渲染提交完成后（DispatcherPriority.Loaded）再起播动画，避免布局耗时吃掉前段帧。</summary>
    internal static void AfterLayout(FrameworkElement host, Action prepare, Action start, Action snap)
    {
        var gen = NextGen(host);
        if (!CanAnimateLive(host))
        {
            snap();
            return;
        }

        prepare();
        host.Dispatcher.InvokeAsync(() =>
        {
            if (!IsGenCurrent(host, gen)) return;
            if (!host.IsVisible || !CanAnimateLive(host))
            {
                snap();
                return;
            }
            start();
        }, DispatcherPriority.Loaded);
    }

    internal static void FadeIn(UIElement element, double from = .82, int ms = 140)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;
        element.BeginAnimation(UIElement.OpacityProperty, Fade(from, 1, ms));
    }

    internal static void EnterPage(FrameworkElement element, double fromY = 20)
    {
        AfterLayout(
            element,
            prepare: () => PrepareTransform(element, fromX: 0, fromY: fromY, fromScale: 1),
            start: () => AnimateTransform(element, fromX: 0, fromY: fromY, fromScale: 1, delayMs: 0, opacityMs: 220, moveMs: 300),
            snap: () => SnapTransform(element));
    }

    internal static void EnterList(FrameworkElement element, double fromY = 20)
    {
        AfterLayout(
            element,
            prepare: () => PrepareTransform(element, fromX: 0, fromY: fromY, fromScale: 1),
            start: () => AnimateTransform(element, fromX: 0, fromY: fromY, fromScale: 1, delayMs: 0, opacityMs: 210, moveMs: 290),
            snap: () => SnapTransform(element));
    }

    /// <summary>对列表当前可见项做错峰瀑布流入场；先隐藏宿主避免排版首帧闪现，排版就绪后逐张滑入。</summary>
    internal static void StaggerItems(ItemsControl list, int maxItems = 8, int stepMs = 36, double fromY = 24, int durationMs = 310)
    {
        var gen = NextGen(list);
        list.BeginAnimation(UIElement.OpacityProperty, null);

        if (!CanAnimateLive(list))
        {
            list.Opacity = 1;
            return;
        }

        list.Opacity = 0;
        list.Dispatcher.InvokeAsync(() =>
        {
            if (!IsGenCurrent(list, gen)) return;
            list.Opacity = 1;
            if (!list.IsVisible || !CanAnimateLive(list)) return;

            var containers = CollectVisibleContainers(list, maxItems);
            if (containers.Count == 0)
            {
                AnimateTransform(list, 0, fromY * 0.7, 1, 0, 200, durationMs);
                return;
            }

            for (var i = 0; i < containers.Count; i++)
            {
                var item = containers[i];
                var delay = i * stepMs;
                PrepareTransform(item, 0, fromY, 1);
                AnimateTransform(item, 0, fromY, 1, delay, Math.Min(230, durationMs - 40), durationMs, spring: true);
            }
        }, DispatcherPriority.Loaded);
    }

    private static List<FrameworkElement> CollectVisibleContainers(ItemsControl list, int maxItems)
    {
        var result = new List<FrameworkElement>(maxItems);
        var count = list.Items.Count;
        var listHeight = list.ActualHeight > 0 ? list.ActualHeight + 120 : 1200;

        for (var i = 0; i < count && result.Count < maxItems; i++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(i) is not FrameworkElement container ||
                container.Visibility != Visibility.Visible ||
                container.ActualHeight <= 0 ||
                !list.IsAncestorOf(container))
                continue;

            var top = container.TranslatePoint(new Point(), list).Y;
            if (top + container.ActualHeight < -40) continue;
            if (top > listHeight) break;
            result.Add(container);
        }

        return result;
    }

    /// <summary>配合 AfterLayout 使用：先同步把各区块摆到入场起点，避免排版期间闪现。</summary>
    internal static void PrepareTransform(FrameworkElement element, double fromX = 0, double fromY = 0, double fromScale = 1)
    {
        StopSectionAnimations(element);
        element.Opacity = 0;
        if (Math.Abs(fromScale - 1) > 0.001)
        {
            var (scale, shift) = EnsureScaleTranslate(element);
            scale.ScaleX = fromScale;
            scale.ScaleY = fromScale;
            shift.X = fromX;
            shift.Y = fromY;
        }
        else
        {
            var shift = EnsureTranslate(element);
            shift.X = fromX;
            shift.Y = fromY;
        }
    }

    /// <summary>同步复位到静止清晰态。</summary>
    internal static void SnapTransform(FrameworkElement element)
    {
        StopSectionAnimations(element);
        element.Opacity = 1;
        ResetTransforms(element);
    }

    /// <summary>正式起播单个区块的错峰入场动画；结束时 FillBehavior.Stop 自动释放时钟并落回整像素。</summary>
    internal static void AnimateTransform(FrameworkElement element, double fromX, double fromY, double fromScale, int delayMs, int opacityMs, int moveMs, bool spring = false)
    {
        StopSectionAnimations(element);
        if (!Enabled)
        {
            element.Opacity = 1;
            ResetTransforms(element);
            return;
        }

        var ease = EaseOut();
        var delay = delayMs > 0 ? TimeSpan.FromMilliseconds(delayMs) : (TimeSpan?)null;
        var gen = NextGen(element);

        if (delayMs > 0)
        {
            element.Opacity = 0;
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(opacityMs))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            };
            op.Completed += (_, _) => { if (IsGenCurrent(element, gen)) element.Opacity = 1; };
            element.BeginAnimation(UIElement.OpacityProperty, op);
        }
        else
        {
            element.Opacity = 1;
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(opacityMs))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            });
        }

        IEasingFunction travel = spring ? new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.58 } : ease;
        if (Math.Abs(fromScale - 1) > 0.001)
        {
            var (scale, shift) = EnsureScaleTranslate(element);
            AnimateAxis(scale, ScaleTransform.ScaleXProperty, fromScale, 1, delay, moveMs, travel, element, gen);
            AnimateAxis(scale, ScaleTransform.ScaleYProperty, fromScale, 1, delay, moveMs, travel, element, gen);
            if (Math.Abs(fromX) > 0.01) AnimateAxis(shift, TranslateTransform.XProperty, fromX, 0, delay, moveMs, travel, element, gen);
            else shift.X = 0;
            if (Math.Abs(fromY) > 0.01) AnimateAxis(shift, TranslateTransform.YProperty, fromY, 0, delay, moveMs, travel, element, gen);
            else shift.Y = 0;
        }
        else
        {
            var shift = EnsureTranslate(element);
            if (Math.Abs(fromX) > 0.01) AnimateAxis(shift, TranslateTransform.XProperty, fromX, 0, delay, moveMs, travel, element, gen);
            else shift.X = 0;
            if (Math.Abs(fromY) > 0.01) AnimateAxis(shift, TranslateTransform.YProperty, fromY, 0, delay, moveMs, travel, element, gen);
            else shift.Y = 0;
        }
    }

    private static void AnimateAxis(Animatable target, DependencyProperty prop, double from, double to,
        TimeSpan? delay, int ms, IEasingFunction ease, DependencyObject owner, int gen)
    {
        if (delay is not null)
        {
            target.SetValue(prop, from);
            var anim = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            };
            anim.Completed += (_, _) => { if (IsGenCurrent(owner, gen)) target.SetValue(prop, to); };
            target.BeginAnimation(prop, anim);
        }
        else
        {
            target.SetValue(prop, to);
            target.BeginAnimation(prop, new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(ms))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            });
        }
    }

    private static void StopSectionAnimations(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform t && !t.IsFrozen)
        {
            t.BeginAnimation(TranslateTransform.XProperty, null);
            t.BeginAnimation(TranslateTransform.YProperty, null);
        }
        else if (element.RenderTransform is TransformGroup g && !g.IsFrozen)
        {
            foreach (var child in g.Children)
            {
                if (child is ScaleTransform s && !s.IsFrozen)
                {
                    s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
                else if (child is TranslateTransform tr && !tr.IsFrozen)
                {
                    tr.BeginAnimation(TranslateTransform.XProperty, null);
                    tr.BeginAnimation(TranslateTransform.YProperty, null);
                }
            }
        }
    }

    private static void ResetTransforms(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform t && !t.IsFrozen)
        {
            t.X = 0;
            t.Y = 0;
        }
        else if (element.RenderTransform is TransformGroup g && !g.IsFrozen)
        {
            foreach (var child in g.Children)
            {
                if (child is ScaleTransform s && !s.IsFrozen) { s.ScaleX = 1; s.ScaleY = 1; }
                else if (child is TranslateTransform tr && !tr.IsFrozen) { tr.X = 0; tr.Y = 0; }
            }
        }
    }

    private static TranslateTransform EnsureTranslate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            return existing;
        var created = new TranslateTransform();
        element.RenderTransform = created;
        return created;
    }

    private static (ScaleTransform Scale, TranslateTransform Shift) EnsureScaleTranslate(FrameworkElement element)
    {
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        if (element.RenderTransform is TransformGroup group && !group.IsFrozen &&
            group.Children.Count == 2 &&
            group.Children[0] is ScaleTransform s && !s.IsFrozen &&
            group.Children[1] is TranslateTransform t && !t.IsFrozen)
            return (s, t);

        var scale = new ScaleTransform(1, 1);
        var shift = new TranslateTransform();
        element.RenderTransform = new TransformGroup { Children = { scale, shift } };
        return (scale, shift);
    }

    /// <summary>悬停微放大（仅用于圆角裁剪容器内的封面图片，绝不缩放文字）。</summary>
    public static readonly DependencyProperty HoverZoomProperty = DependencyProperty.RegisterAttached(
        "HoverZoom", typeof(bool), typeof(Motion), new PropertyMetadata(false, HoverZoomChanged));
    public static bool GetHoverZoom(DependencyObject d) => (bool)d.GetValue(HoverZoomProperty);
    public static void SetHoverZoom(DependencyObject d, bool value) => d.SetValue(HoverZoomProperty, value);

    private static void HoverZoomChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        var active = e.NewValue is true;
        if (el.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            scale = new ScaleTransform(1, 1);
            el.RenderTransform = scale;
        }
        var target = active ? 1.055 : 1.0;
        var start = scale.ScaleX;
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = target;
        scale.ScaleY = target;
        if (el.IsVisible && el.IsLoaded && Enabled && Math.Abs(start - target) > 0.001)
        {
            var anim = new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(active ? 250 : 280))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        }
    }

    public static readonly DependencyProperty RotateToProperty = DependencyProperty.RegisterAttached(
        "RotateTo", typeof(double), typeof(Motion), new PropertyMetadata(0d, RotateChanged));
    public static void SetRotateTo(DependencyObject d, double value) => d.SetValue(RotateToProperty, value);
    public static double GetRotateTo(DependencyObject d) => (double)d.GetValue(RotateToProperty);

    private static void RotateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        var target = (double)e.NewValue;
        if (el.RenderTransform is not RotateTransform rot || rot.IsFrozen)
        {
            rot = new RotateTransform();
            el.RenderTransform = rot;
        }
        var start = rot.Angle;
        rot.BeginAnimation(RotateTransform.AngleProperty, null);
        rot.Angle = target;
        if (el.IsVisible && el.IsLoaded && Enabled && Math.Abs(start - target) > 0.1)
        {
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(245))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = EaseOut()
            });
        }
    }

    public static readonly DependencyProperty ExpandOpenProperty = DependencyProperty.RegisterAttached(
        "ExpandOpen", typeof(bool), typeof(Motion), new PropertyMetadata(false, ExpandOpenChanged));
    public static void SetExpandOpen(DependencyObject d, bool value) => d.SetValue(ExpandOpenProperty, value);
    public static bool GetExpandOpen(DependencyObject d) => (bool)d.GetValue(ExpandOpenProperty);

    /// <summary>同步设置折叠区显隐并清除残留动画（用于初次挂载或切换 DataContext 时免闪动对齐）。</summary>
    internal static void SnapExpandOpen(FrameworkElement host, bool open)
    {
        var gen = (int)host.GetValue(ExpandGenProperty) + 1;
        host.SetValue(ExpandGenProperty, gen);
        host.SetValue(ExpandOpenProperty, open);
        gen = (int)host.GetValue(ExpandGenProperty) + 1;
        host.SetValue(ExpandGenProperty, gen);

        host.BeginAnimation(FrameworkElement.HeightProperty, null);
        host.BeginAnimation(UIElement.OpacityProperty, null);
        if (host.RenderTransform is TranslateTransform prev && !prev.IsFrozen)
        {
            prev.BeginAnimation(TranslateTransform.YProperty, null);
            prev.Y = 0;
        }

        host.Height = double.NaN;
        host.Opacity = 1;
        host.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    private static readonly DependencyProperty ExpandGenProperty = DependencyProperty.RegisterAttached(
        "ExpandGen", typeof(int), typeof(Motion), new PropertyMetadata(0));

    private static void ExpandOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement host) return;
        var open = e.NewValue is true;
        var gen = (int)host.GetValue(ExpandGenProperty) + 1;
        host.SetValue(ExpandGenProperty, gen);

        host.BeginAnimation(FrameworkElement.HeightProperty, null);
        host.BeginAnimation(UIElement.OpacityProperty, null);
        if (host.RenderTransform is TranslateTransform prev && !prev.IsFrozen)
            prev.BeginAnimation(TranslateTransform.YProperty, null);

        if (!host.IsLoaded || !Enabled)
        {
            host.Height = double.NaN;
            host.Opacity = 1;
            if (host.RenderTransform is TranslateTransform t && !t.IsFrozen) t.Y = 0;
            host.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        var shift = EnsureTranslate(host);
        var ease = EaseOut();

        if (open)
        {
            var startH = host.Visibility == Visibility.Visible ? host.ActualHeight : 0;
            host.Visibility = Visibility.Visible;
            host.Height = double.NaN;
            var width = host.ActualWidth > 0 ? host.ActualWidth
                : (host.Parent is FrameworkElement p && p.ActualWidth > 0 ? p.ActualWidth : double.PositiveInfinity);
            host.Measure(new Size(width, double.PositiveInfinity));
            var targetH = host.DesiredSize.Height;
            if (targetH <= 0.5)
            {
                host.Opacity = 0;
                host.Dispatcher.InvokeAsync(() =>
                {
                    if ((int)host.GetValue(ExpandGenProperty) != gen || !GetExpandOpen(host)) return;
                    var w = host.ActualWidth > 0 ? host.ActualWidth
                        : (host.Parent is FrameworkElement p2 && p2.ActualWidth > 0 ? p2.ActualWidth : double.PositiveInfinity);
                    host.Measure(new Size(w, double.PositiveInfinity));
                    var h = host.DesiredSize.Height;
                    if (h <= 0.5) { host.Opacity = 1; shift.Y = 0; return; }
                    AnimateExpandOpen(host, shift, ease, gen, 0, h);
                }, DispatcherPriority.Loaded);
                return;
            }

            AnimateExpandOpen(host, shift, ease, gen, startH, targetH);
        }
        else
        {
            if (host.Visibility != Visibility.Visible || host.ActualHeight <= 0.5)
            {
                host.Height = double.NaN;
                host.Opacity = 1;
                shift.Y = 0;
                host.Visibility = Visibility.Collapsed;
                return;
            }

            var startH = host.ActualHeight;
            var startOp = host.Opacity;
            var heightAnim = new DoubleAnimation(startH, 0, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = ease
            };
            heightAnim.Completed += (_, _) =>
            {
                if ((int)host.GetValue(ExpandGenProperty) == gen)
                {
                    host.BeginAnimation(FrameworkElement.HeightProperty, null);
                    host.BeginAnimation(UIElement.OpacityProperty, null);
                    shift.BeginAnimation(TranslateTransform.YProperty, null);
                    host.Height = double.NaN;
                    host.Opacity = 1;
                    shift.Y = 0;
                    host.Visibility = Visibility.Collapsed;
                }
            };
            host.BeginAnimation(FrameworkElement.HeightProperty, heightAnim);
            host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(startOp, 0, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = ease
            });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(shift.Y, -6, TimeSpan.FromMilliseconds(210))
            {
                EasingFunction = ease
            });
        }
    }

    private static void AnimateExpandOpen(FrameworkElement host, TranslateTransform shift, IEasingFunction ease, int gen, double startH, double targetH)
    {
        host.Height = targetH;
        host.Opacity = 1;
        shift.Y = 0;

        var heightAnim = new DoubleAnimation(startH, targetH, TimeSpan.FromMilliseconds(260))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        heightAnim.Completed += (_, _) =>
        {
            if ((int)host.GetValue(ExpandGenProperty) == gen)
            {
                host.BeginAnimation(FrameworkElement.HeightProperty, null);
                host.Height = double.NaN;
            }
        };
        host.BeginAnimation(FrameworkElement.HeightProperty, heightAnim);
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(245))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    private static DoubleAnimation Fade(double from, double to, int ms) => new(from, to, TimeSpan.FromMilliseconds(ms))
    {
        FillBehavior = FillBehavior.Stop,
        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
    };

    internal static DoubleAnimationUsingKeyFrames Settle(double from, double to, double bounce, int ms)
    {
        var past = to + Math.Sign(to - from) * Math.Min(bounce, Math.Abs(to - from) * .08);
        return new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop,
            KeyFrames =
            {
                new LinearDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)),
                new SplineDoubleKeyFrame(past, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms * .7)),
                    new KeySpline(.19, .68, .32, 1)),
                new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)),
                    new KeySpline(.28, .16, .36, 1))
            }
        };
    }

    // 轨道与圆点由同一个模板触发器驱动。回收后绑定到新行时，只对齐终点。
    public static readonly DependencyProperty SlideToProperty = DependencyProperty.RegisterAttached(
        "SlideTo", typeof(double), typeof(Motion), new PropertyMetadata(0d, Slide));
    public static void SetSlideTo(DependencyObject d, double value) => d.SetValue(SlideToProperty, value);
    public static double GetSlideTo(DependencyObject d) => (double)d.GetValue(SlideToProperty);

    private static void Slide(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement knob) return;
        var target = (double)e.NewValue;
        if (knob.RenderTransform is not TranslateTransform x || x.IsFrozen)
        {
            x = new TranslateTransform();
            knob.RenderTransform = x;
        }
        var start = x.X;
        x.BeginAnimation(TranslateTransform.XProperty, null);
        x.X = target;
        if (CanTransition(knob) && Math.Abs(start - target) > .01)
            x.BeginAnimation(TranslateTransform.XProperty, Settle(start, target, 1.1, 190));
    }

    public static readonly DependencyProperty TrackOwnerProperty =
        DependencyProperty.RegisterAttached("TrackOwner", typeof(bool), typeof(Motion),
            new PropertyMetadata(false, TrackOwnerChanged));
    public static void SetTrackOwner(DependencyObject d, bool value) => d.SetValue(TrackOwnerProperty, value);
    public static bool GetTrackOwner(DependencyObject d) => (bool)d.GetValue(TrackOwnerProperty);

    private static readonly DependencyProperty RowProperty =
        DependencyProperty.RegisterAttached("Row", typeof(object), typeof(Motion));
    private static void TrackOwnerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var toggle = (FrameworkElement)d;
        toggle.DataContextChanged -= Recycle;
        if (e.NewValue is true) toggle.DataContextChanged += Recycle;
        toggle.SetValue(RowProperty, toggle.DataContext);
    }

    private static void Recycle(object sender, DependencyPropertyChangedEventArgs e)
    {
        var toggle = (FrameworkElement)sender;
        toggle.ClearValue(RowProperty);
        toggle.Dispatcher.InvokeAsync(() => toggle.SetValue(RowProperty, toggle.DataContext),
            DispatcherPriority.Loaded);
    }

    private static bool CanTransition(FrameworkElement layer) => layer.IsVisible && layer.IsLoaded && Enabled &&
        (layer.TemplatedParent is not ToggleButton button || !GetTrackOwner(button) ||
            ReferenceEquals(button.GetValue(RowProperty), button.DataContext));

    public static readonly DependencyProperty LitProperty = DependencyProperty.RegisterAttached(
        "Lit", typeof(bool), typeof(Motion), new PropertyMetadata(false, ChangeHighlight));
    public static bool GetLit(DependencyObject d) => (bool)d.GetValue(LitProperty);
    public static void SetLit(DependencyObject d, bool value) => d.SetValue(LitProperty, value);

    public static readonly DependencyProperty PressProperty = DependencyProperty.RegisterAttached(
        "Press", typeof(bool), typeof(Motion), new PropertyMetadata(false, ChangeHighlight));
    public static bool GetPress(DependencyObject d) => (bool)d.GetValue(PressProperty);
    public static void SetPress(DependencyObject d, bool value) => d.SetValue(PressProperty, value);

    private static void ChangeHighlight(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement layer) return;
        var start = layer.Opacity;
        layer.BeginAnimation(UIElement.OpacityProperty, null);
        var press = e.Property == PressProperty;
        layer.Opacity = e.NewValue is true ? (press ? .11 : 1) : 0;
        if (CanTransition(layer) && (!press || e.NewValue is false))
            layer.BeginAnimation(UIElement.OpacityProperty, Fade(start, layer.Opacity, e.NewValue is true ? 105 : 155));
    }

    public static readonly DependencyProperty PopProperty = DependencyProperty.RegisterAttached(
        "Pop", typeof(bool), typeof(Motion), new PropertyMetadata(false, PopChanged));
    public static bool GetPop(DependencyObject d) => (bool)d.GetValue(PopProperty);
    public static void SetPop(DependencyObject d, bool value) => d.SetValue(PopProperty, value);

    private static void PopChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        var shown = e.NewValue is true;
        if (el.RenderTransform is not ScaleTransform scale || scale.IsFrozen)
        {
            scale = new ScaleTransform(1, 1);
            el.RenderTransform = scale;
        }

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        scale.ScaleX = 1;
        scale.ScaleY = 1;

        if (!CanTransition(el)) return;
        if (shown)
        {
            var pop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            pop.KeyFrames.Add(new LinearDoubleKeyFrame(0.82, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            pop.KeyFrames.Add(new SplineDoubleKeyFrame(1.15, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(125)),
                new KeySpline(.16, .84, .34, 1)));
            pop.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(230)),
                new KeySpline(.28, .12, .36, 1)));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
        }
        else
        {
            var settle = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            settle.KeyFrames.Add(new LinearDoubleKeyFrame(0.9, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            settle.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(140)),
                new KeySpline(.2, .8, .3, 1)));
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, settle);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, settle);
        }
    }

    public static readonly DependencyProperty DrawCheckProperty = DependencyProperty.RegisterAttached(
        "DrawCheck", typeof(bool), typeof(Motion), new PropertyMetadata(false, DrawCheckChanged));
    public static bool GetDrawCheck(DependencyObject d) => (bool)d.GetValue(DrawCheckProperty);
    public static void SetDrawCheck(DependencyObject d, bool value) => d.SetValue(DrawCheckProperty, value);

    private static void DrawCheckChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Shapes.Shape shape) return;
        const double dashLen = 10;
        var shown = e.NewValue is true;
        var startOp = shape.Opacity;

        shape.BeginAnimation(UIElement.OpacityProperty, null);
        shape.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
        shape.Opacity = shown ? 1 : 0;
        shape.StrokeDashOffset = shown ? 0 : dashLen;

        if (!CanTransition(shape)) return;
        if (shown)
        {
            shape.Opacity = 0;
            shape.StrokeDashOffset = dashLen;
            var delay = TimeSpan.FromMilliseconds(35);
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(75))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop
            };
            op.Completed += (_, _) => { if (GetDrawCheck(shape)) shape.Opacity = 1; };
            var draw = new DoubleAnimation(dashLen, 0, TimeSpan.FromMilliseconds(210))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            draw.Completed += (_, _) => { if (GetDrawCheck(shape)) shape.StrokeDashOffset = 0; };
            shape.BeginAnimation(UIElement.OpacityProperty, op);
            shape.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, draw);
        }
        else if (startOp > 0.01)
        {
            shape.BeginAnimation(UIElement.OpacityProperty, Fade(startOp, 0, 115));
            shape.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty,
                new DoubleAnimation(0, dashLen, TimeSpan.FromMilliseconds(115))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                });
        }
    }

    public static readonly DependencyProperty PressDipProperty = DependencyProperty.RegisterAttached(
        "PressDip", typeof(bool), typeof(Motion), new PropertyMetadata(false, PressDipChanged));
    public static bool GetPressDip(DependencyObject d) => (bool)d.GetValue(PressDipProperty);
    public static void SetPressDip(DependencyObject d, bool value) => d.SetValue(PressDipProperty, value);

    private static void PressDipChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement el) return;
        var pressed = e.NewValue is true;
        var shift = EnsureTranslate(el);
        var start = shift.Y;
        var target = pressed ? 2d : 0d;
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        shift.Y = target;
        if (el.IsVisible && el.IsLoaded && Enabled && Math.Abs(start - target) > 0.01)
        {
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(start, target,
                TimeSpan.FromMilliseconds(pressed ? 65 : 130))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    public static readonly DependencyProperty SmoothValueProperty = DependencyProperty.RegisterAttached(
        "SmoothValue", typeof(double), typeof(Motion), new PropertyMetadata(0d, SmoothValueChanged));
    public static double GetSmoothValue(DependencyObject d) => (double)d.GetValue(SmoothValueProperty);
    public static void SetSmoothValue(DependencyObject d, double value) => d.SetValue(SmoothValueProperty, value);

    private static void SmoothValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RangeBase range) return;
        var target = Math.Clamp((double)e.NewValue, range.Minimum, range.Maximum);
        var start = range.Value;
        range.BeginAnimation(RangeBase.ValueProperty, null);
        range.Value = target;
        if (range.IsVisible && range.IsLoaded && Enabled &&
            (range is not ProgressBar pb || !pb.IsIndeterminate) &&
            target > start && Math.Abs(target - start) >= 0.2)
        {
            range.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(190))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    internal static void EnterDialog(UIElement element)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            existing.BeginAnimation(TranslateTransform.YProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;

        var shift = EnsureTranslate(element);
        shift.Y = 0;
        var ease = EaseOut();
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(185))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(240))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    internal static void RevealElement(UIElement element, double fromY = -6, int ms = 185)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            existing.BeginAnimation(TranslateTransform.YProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;

        var shift = EnsureTranslate(element);
        shift.Y = 0;
        var ease = EaseOut();
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(ms + 45))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    public static readonly DependencyProperty RevealProperty = DependencyProperty.RegisterAttached(
        "Reveal", typeof(bool), typeof(Motion), new PropertyMetadata(false, RevealChanged));
    public static void SetReveal(DependencyObject d, bool value) => d.SetValue(RevealProperty, value);
    public static bool GetReveal(DependencyObject d) => (bool)d.GetValue(RevealProperty);

    private static void RevealChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.IsVisibleChanged -= OnRevealVisible;
        if (e.NewValue is true) element.IsVisibleChanged += OnRevealVisible;
    }

    private static void OnRevealVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement element && element.IsVisible && element.IsLoaded)
            RevealElement(element);
    }

    /// <summary>双向优雅进出（替代直接绑 Visibility 的硬切）：首次绑定静默对齐，后续变更播入场/退场动效，绝不锁时钟。</summary>
    public static readonly DependencyProperty PresentProperty = DependencyProperty.RegisterAttached(
        "Present", typeof(bool?), typeof(Motion), new PropertyMetadata(null, PresentChanged));
    public static void SetPresent(DependencyObject d, bool? value) => d.SetValue(PresentProperty, value);
    public static bool? GetPresent(DependencyObject d) => (bool?)d.GetValue(PresentProperty);

    public static readonly DependencyProperty PresentShiftXProperty = DependencyProperty.RegisterAttached(
        "PresentShiftX", typeof(double), typeof(Motion), new PropertyMetadata(0d));
    public static void SetPresentShiftX(DependencyObject d, double value) => d.SetValue(PresentShiftXProperty, value);
    public static double GetPresentShiftX(DependencyObject d) => (double)d.GetValue(PresentShiftXProperty);

    public static readonly DependencyProperty PresentShiftYProperty = DependencyProperty.RegisterAttached(
        "PresentShiftY", typeof(double), typeof(Motion), new PropertyMetadata(-5d));
    public static void SetPresentShiftY(DependencyObject d, double value) => d.SetValue(PresentShiftYProperty, value);
    public static double GetPresentShiftY(DependencyObject d) => (double)d.GetValue(PresentShiftYProperty);

    public static readonly DependencyProperty PresentScaleProperty = DependencyProperty.RegisterAttached(
        "PresentScale", typeof(double), typeof(Motion), new PropertyMetadata(1d));
    public static void SetPresentScale(DependencyObject d, double value) => d.SetValue(PresentScaleProperty, value);
    public static double GetPresentScale(DependencyObject d) => (double)d.GetValue(PresentScaleProperty);

    private static readonly DependencyProperty PresentGenProperty = DependencyProperty.RegisterAttached(
        "PresentGen", typeof(int), typeof(Motion), new PropertyMetadata(0));

    private static void PresentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        var gen = (int)element.GetValue(PresentGenProperty) + 1;
        element.SetValue(PresentGenProperty, gen);

        if (e.OldValue is null)
        {
            element.Unloaded -= OnPresentUnloaded;
            element.Unloaded += OnPresentUnloaded;
        }

        var shown = e.NewValue is true;
        var initialBind = e.OldValue is null;

        if (initialBind || !CanAnimateLive(element))
        {
            SnapPresent(element, shown);
            return;
        }

        var shiftX = GetPresentShiftX(element);
        var shiftY = GetPresentShiftY(element);
        var scaleFrom = GetPresentScale(element);
        var useScale = Math.Abs(scaleFrom - 1d) > 0.001;

        if (shown)
        {
            var wasVisible = element.Visibility == Visibility.Visible;
            var startOp = wasVisible ? element.Opacity : 0d;
            StopSectionAnimations(element);
            element.Visibility = Visibility.Visible;
            element.IsHitTestVisible = true;
            // 用 ClearValue 还原默认不透明度，避免本地值 1 盖住 Button 等控件的 IsEnabled=False 模板触发器（Opacity=0.45）。
            element.ClearValue(UIElement.OpacityProperty);
            var targetOp = element.Opacity;

            var ease = EaseOut();
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(startOp, targetOp, TimeSpan.FromMilliseconds(175))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            });

            if (useScale)
            {
                var (scale, shift) = EnsureScaleTranslate(element);
                var fromScale = wasVisible ? scale.ScaleX : scaleFrom;
                var fromX = wasVisible ? shift.X : shiftX;
                var fromY = wasVisible ? shift.Y : shiftY;
                scale.ScaleX = 1;
                scale.ScaleY = 1;
                shift.X = 0;
                shift.Y = 0;
                var moveMs = TimeSpan.FromMilliseconds(215);
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(fromScale, 1, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(fromX) > 0.01)
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(fromY) > 0.01)
                    shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
            }
            else if (Math.Abs(shiftX) > 0.01 || Math.Abs(shiftY) > 0.01)
            {
                var shift = EnsureTranslate(element);
                var fromX = wasVisible ? shift.X : shiftX;
                var fromY = wasVisible ? shift.Y : shiftY;
                shift.X = 0;
                shift.Y = 0;
                var moveMs = TimeSpan.FromMilliseconds(215);
                if (Math.Abs(fromX) > 0.01)
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(fromX, 0, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(fromY) > 0.01)
                    shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, moveMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
            }
        }
        else
        {
            if (element.Visibility != Visibility.Visible)
            {
                SnapPresent(element, false);
                return;
            }

            var startOp = element.Opacity;
            StopSectionAnimations(element);
            element.IsHitTestVisible = false;
            element.Opacity = 0;

            var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
            var exitMs = TimeSpan.FromMilliseconds(140);
            var fadeOut = new DoubleAnimation(startOp, 0, exitMs)
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            };
            fadeOut.Completed += (_, _) =>
            {
                if ((int)element.GetValue(PresentGenProperty) == gen)
                {
                    SnapPresent(element, false);
                }
            };
            element.BeginAnimation(UIElement.OpacityProperty, fadeOut);

            if (useScale)
            {
                var (scale, shift) = EnsureScaleTranslate(element);
                var toX = shiftX * 0.65;
                var toY = shiftY * 0.65;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale.ScaleX, scaleFrom, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, scaleFrom, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(toX) > 0.01)
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shift.X, toX, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(toY) > 0.01)
                    shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(shift.Y, toY, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
            }
            else if (Math.Abs(shiftX) > 0.01 || Math.Abs(shiftY) > 0.01)
            {
                var shift = EnsureTranslate(element);
                var toX = shiftX * 0.65;
                var toY = shiftY * 0.65;
                if (Math.Abs(toX) > 0.01)
                    shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(shift.X, toX, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
                if (Math.Abs(toY) > 0.01)
                    shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(shift.Y, toY, exitMs) { FillBehavior = FillBehavior.Stop, EasingFunction = ease });
            }
        }
    }

    private static void OnPresentUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element)
        {
            var gen = (int)element.GetValue(PresentGenProperty) + 1;
            element.SetValue(PresentGenProperty, gen);
            SnapPresent(element, GetPresent(element) is true);
        }
    }

    private static void SnapPresent(FrameworkElement element, bool shown)
    {
        StopSectionAnimations(element);
        element.ClearValue(UIElement.OpacityProperty);
        ResetTransforms(element);
        element.IsHitTestVisible = true;
        element.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>行内提示文字变更时轻柔淡入微滑（如 SMAPI 检查更新结果、复制提示）。</summary>
    public static readonly DependencyProperty FadeOnChangeProperty = DependencyProperty.RegisterAttached(
        "FadeOnChange", typeof(object), typeof(Motion), new PropertyMetadata(null, FadeOnChangeChanged));
    public static void SetFadeOnChange(DependencyObject d, object? value) => d.SetValue(FadeOnChangeProperty, value);
    public static object? GetFadeOnChange(DependencyObject d) => d.GetValue(FadeOnChangeProperty);

    private static void FadeOnChangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.OldValue is null || Equals(e.OldValue, e.NewValue)) return;
        if (e.NewValue is not string text || string.IsNullOrWhiteSpace(text)) return;
        if (!element.IsVisible || !CanAnimateLive(element)) return;

        StopSectionAnimations(element);
        element.Opacity = 1;
        var shift = EnsureTranslate(element);
        shift.X = 0;
        var ease = EaseOut();
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(165))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(195))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    /// <summary>统一页内遮罩弹窗的对称打开动画（与 ModDetailView 说明阅读器一致）。</summary>
    internal static void OpenModal(FrameworkElement root, UIElement backdrop, FrameworkElement dialog, Action? onBeforeOpen = null)
    {
        var gen = NextGen(root);
        root.Visibility = Visibility.Visible;
        root.IsHitTestVisible = true;
        onBeforeOpen?.Invoke();

        AfterLayout(
            dialog,
            prepare: () =>
            {
                if (!IsGenCurrent(root, gen)) return;
                backdrop.BeginAnimation(UIElement.OpacityProperty, null);
                backdrop.Opacity = 0;
                PrepareTransform(dialog, fromX: 0, fromY: 14, fromScale: 0.96);
            },
            start: () =>
            {
                if (!IsGenCurrent(root, gen)) return;
                backdrop.Opacity = 1;
                var backdropAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(170))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                Timeline.SetDesiredFrameRate(backdropAnim, TargetFrameRate);
                backdrop.BeginAnimation(UIElement.OpacityProperty, backdropAnim);
                AnimateTransform(dialog, fromX: 0, fromY: 14, fromScale: 0.96, delayMs: 0, opacityMs: 185, moveMs: 245);
            },
            snap: () =>
            {
                if (!IsGenCurrent(root, gen)) return;
                backdrop.BeginAnimation(UIElement.OpacityProperty, null);
                backdrop.Opacity = 1;
                SnapTransform(dialog);
            });
    }

    /// <summary>统一页内遮罩弹窗的对称关闭动画：遮罩淡出 + 卡片下沉微缩后隐藏并释放资源。</summary>
    internal static void CloseModal(FrameworkElement root, UIElement backdrop, FrameworkElement dialog, Action? onClosed = null)
    {
        var gen = NextGen(root);
        if (root.Visibility != Visibility.Visible)
        {
            onClosed?.Invoke();
            return;
        }

        if (!CanAnimateLive(root))
        {
            SnapModalClosed(root, backdrop, dialog);
            onClosed?.Invoke();
            return;
        }

        root.IsHitTestVisible = false;
        var duration = TimeSpan.FromMilliseconds(180);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var backdropAnim = new DoubleAnimation(backdrop.Opacity, 0, TimeSpan.FromMilliseconds(160))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(backdropAnim, TargetFrameRate);
        backdrop.Opacity = 0;
        backdrop.BeginAnimation(UIElement.OpacityProperty, backdropAnim);

        var (scale, translate) = EnsureScaleTranslate(dialog);
        var startOp = dialog.Opacity;
        var startScale = scale.ScaleX;
        var startY = translate.Y;
        StopSectionAnimations(dialog);

        var opacityAnim = new DoubleAnimation(startOp, 0, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        var moveAnim = new DoubleAnimation(startY, 14, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        var scaleAnim = new DoubleAnimation(startScale, 0.96, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        Timeline.SetDesiredFrameRate(opacityAnim, TargetFrameRate);
        Timeline.SetDesiredFrameRate(moveAnim, TargetFrameRate);
        Timeline.SetDesiredFrameRate(scaleAnim, TargetFrameRate);

        opacityAnim.Completed += (_, _) =>
        {
            if (!IsGenCurrent(root, gen)) return;
            SnapModalClosed(root, backdrop, dialog);
            onClosed?.Invoke();
        };

        dialog.Opacity = 0;
        dialog.BeginAnimation(UIElement.OpacityProperty, opacityAnim);
        translate.BeginAnimation(TranslateTransform.YProperty, moveAnim);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    internal static void SnapModalClosed(FrameworkElement root, UIElement backdrop, FrameworkElement dialog)
    {
        NextGen(root);
        backdrop.BeginAnimation(UIElement.OpacityProperty, null);
        backdrop.Opacity = 1;
        SnapTransform(dialog);
        root.IsHitTestVisible = true;
        root.Visibility = Visibility.Collapsed;
    }

    public static readonly DependencyProperty SpinProperty = DependencyProperty.RegisterAttached(
        "Spin", typeof(bool), typeof(Motion), new PropertyMetadata(false, SpinChanged));
    public static void SetSpin(DependencyObject d, bool value) => d.SetValue(SpinProperty, value);
    public static bool GetSpin(DependencyObject d) => (bool)d.GetValue(SpinProperty);

    private static void SpinChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement spinner) return;
        spinner.IsVisibleChanged -= SpinVisibility;
        spinner.Unloaded -= SpinUnloaded;
        if (e.NewValue is true)
        {
            spinner.IsVisibleChanged += SpinVisibility;
            spinner.Unloaded += SpinUnloaded;
        }
        UpdateSpin(spinner);
    }

    private static void SpinVisibility(object sender, DependencyPropertyChangedEventArgs e)
        => UpdateSpin((FrameworkElement)sender);

    private static void SpinUnloaded(object sender, RoutedEventArgs e)
        => StopSpin((FrameworkElement)sender);

    private static void StopSpin(FrameworkElement spinner)
    {
        if (spinner.RenderTransform is RotateTransform existing && !existing.IsFrozen)
        {
            existing.BeginAnimation(RotateTransform.AngleProperty, null);
            existing.Angle = 0;
        }
    }

    private static void UpdateSpin(FrameworkElement spinner)
    {
        var rotation = spinner.RenderTransform as RotateTransform;
        if (rotation is null || rotation.IsFrozen)
        {
            rotation = new RotateTransform();
            spinner.RenderTransform = rotation;
        }

        rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        rotation.Angle = 0;

        if (spinner.IsVisible && GetSpin(spinner) && Enabled)
        {
            rotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(850)) { RepeatBehavior = RepeatBehavior.Forever });
        }
    }

    public static readonly DependencyProperty SpinOnClickProperty = DependencyProperty.RegisterAttached(
        "SpinOnClick", typeof(bool), typeof(Motion), new PropertyMetadata(false, SpinOnClickChanged));
    public static void SetSpinOnClick(DependencyObject d, bool value) => d.SetValue(SpinOnClickProperty, value);
    public static bool GetSpinOnClick(DependencyObject d) => (bool)d.GetValue(SpinOnClickProperty);

    private static void SpinOnClickChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.ButtonBase btn) return;
        btn.Click -= OnSpinClick;
        if (e.NewValue is true) btn.Click += OnSpinClick;
    }

    private static void OnSpinClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ButtonBase btn || !CanAnimateLive(btn)) return;
        var target = FindFirstDescendant<ContentPresenter>(btn) ?? (FrameworkElement)btn;
        target.RenderTransformOrigin = new Point(0.5, 0.5);
        var rotation = target.RenderTransform as RotateTransform;
        if (rotation is null || rotation.IsFrozen)
        {
            rotation = new RotateTransform();
            target.RenderTransform = rotation;
        }
        rotation.BeginAnimation(RotateTransform.AngleProperty, null);
        rotation.Angle = 0;
        rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(420))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static T? FindFirstDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            if (FindFirstDescendant<T>(child) is { } nested) return nested;
        }
        return null;
    }
}
