using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValleyLauncher.App.Behaviors;

/// <summary>只让背景、指示器和图片移动，不对文字做缩放或分数像素位移。</summary>
public static class Motion
{
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static void FadeIn(UIElement element, double from = .82, int ms = 130)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (!Enabled) return;
        element.BeginAnimation(UIElement.OpacityProperty, Fade(from, 1, ms));
    }

    internal static void EnterPage(UIElement element)
        => SlideFadeIn(element, fromOpacity: 0, fromY: 10, opacityMs: 185, slideMs: 215);

    internal static void EnterList(UIElement element)
        => SlideFadeIn(element, fromOpacity: 0, fromY: 12, opacityMs: 195, slideMs: 225);

    internal static void EnterDetail(UIElement element)
        => SlideFadeIn(element, fromOpacity: 0, fromY: 14, opacityMs: 200, slideMs: 235);

    internal static void EnterSection(UIElement element, int delayMs, double fromY = 10, int ms = 210)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            existing.BeginAnimation(TranslateTransform.YProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;

        var shift = EnsureTranslate(element);
        shift.Y = 0;
        var delay = TimeSpan.FromMilliseconds(delayMs);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        if (delayMs > 0)
        {
            element.Opacity = 0;
            shift.Y = fromY;
            var op = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            };
            op.Completed += (_, _) => element.Opacity = 1;
            var tr = new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(ms + 25))
            {
                BeginTime = delay,
                FillBehavior = FillBehavior.Stop,
                EasingFunction = ease
            };
            tr.Completed += (_, _) => shift.Y = 0;
            element.BeginAnimation(UIElement.OpacityProperty, op);
            shift.BeginAnimation(TranslateTransform.YProperty, tr);
        }
        else
        {
            SlideFadeIn(element, 0, fromY, ms, ms + 25);
        }
    }

    private static void SlideFadeIn(UIElement element, double fromOpacity, double fromY, int opacityMs, int slideMs)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            existing.BeginAnimation(TranslateTransform.YProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;

        var shift = EnsureTranslate(element);
        shift.Y = 0;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(fromOpacity, 1, TimeSpan.FromMilliseconds(opacityMs))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(slideMs))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    private static TranslateTransform EnsureTranslate(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            return existing;
        var created = new TranslateTransform();
        element.RenderTransform = created;
        return created;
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
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(start, target, TimeSpan.FromMilliseconds(210))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });
        }
    }

    public static readonly DependencyProperty ExpandOpenProperty = DependencyProperty.RegisterAttached(
        "ExpandOpen", typeof(bool), typeof(Motion), new PropertyMetadata(false, ExpandOpenChanged));
    public static void SetExpandOpen(DependencyObject d, bool value) => d.SetValue(ExpandOpenProperty, value);
    public static bool GetExpandOpen(DependencyObject d) => (bool)d.GetValue(ExpandOpenProperty);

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
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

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
                // 延迟填充内容的 Expander（如 BbCode 剧透块）在 Expanded 事件之后才有高度，下一帧再做展开动画。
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
                }, System.Windows.Threading.DispatcherPriority.Loaded);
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
            var heightAnim = new DoubleAnimation(startH, 0, TimeSpan.FromMilliseconds(185))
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
            host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(startOp, 0, TimeSpan.FromMilliseconds(140))
            {
                EasingFunction = ease
            });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(shift.Y, -4, TimeSpan.FromMilliseconds(185))
            {
                EasingFunction = ease
            });
        }
    }

    private static void AnimateExpandOpen(FrameworkElement host, TranslateTransform shift, CubicEase ease, int gen, double startH, double targetH)
    {
        host.Height = targetH;
        host.Opacity = 1;
        shift.Y = 0;

        var heightAnim = new DoubleAnimation(startH, targetH, TimeSpan.FromMilliseconds(225))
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
        host.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(185))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-6, 0, TimeSpan.FromMilliseconds(210))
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
            x.BeginAnimation(TranslateTransform.XProperty, Settle(start, target, 1, 182));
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
            System.Windows.Threading.DispatcherPriority.Loaded);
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
            layer.BeginAnimation(UIElement.OpacityProperty, Fade(start, layer.Opacity, e.NewValue is true ? 90 : 135));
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
            // 整块方框先微压再弹起回稳（0.82 → 1.15 → 1.0），14×14 小控件上也能一眼感知到清脆回弹。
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
            // 对勾从左到右一笔画出，视觉反馈直观且利落。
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

        var shift = element.RenderTransform as TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            shift = new TranslateTransform();
            element.RenderTransform = shift;
        }
        shift.Y = 0;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, TimeSpan.FromMilliseconds(175))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    internal static void RevealElement(UIElement element, double fromY = -4, int ms = 145)
    {
        element.BeginAnimation(UIElement.OpacityProperty, null);
        if (element.RenderTransform is TranslateTransform existing && !existing.IsFrozen)
            existing.BeginAnimation(TranslateTransform.YProperty, null);
        element.Opacity = 1;
        if (!Enabled) return;

        var shift = element.RenderTransform as TranslateTransform;
        if (shift is null || shift.IsFrozen)
        {
            shift = new TranslateTransform();
            element.RenderTransform = shift;
        }
        shift.Y = 0;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(ms))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fromY, 0, TimeSpan.FromMilliseconds(ms + 20))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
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
}
