using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

/// <summary>右下角贴边半隐藏下载拉手、状态进度胶囊与紧凑上浮下载小窗。</summary>
public partial class DownloadTrayOverlay : UserControl
{
    private const double DefaultPopoverWidth = 376;
    private const double MinPopoverWidth = 300;
    private const double PopoverHorizontalMargin = 32;
    private const double EdgePeekOffset = 26;

    private DownloadTrayViewModel? _viewModel;
    private Window? _hostWindow;
    private bool _subscribed;
    private bool _hoveringEdge;
    private int _popoverAnimVersion;
    private int _pillAnimVersion;

    public DownloadTrayOverlay()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnOverlaySizeChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        _viewModel = e.NewValue as DownloadTrayViewModel;
        if (IsLoaded)
        {
            AttachViewModel();
            SyncInitialStates();
            UpdateEdgePeek(animate: false);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel();
        AttachWindowKeys();
        UpdatePopoverWidth();
        SyncInitialStates();
        UpdateEdgePeek(animate: false);
    }

    private void SyncInitialStates()
    {
        ++_popoverAnimVersion;
        ++_pillAnimVersion;
        Motion.SnapTransform(PopoverCard);
        PopoverCard.IsHitTestVisible = true;
        PopoverCard.Visibility = _viewModel?.IsPopoverOpen == true ? Visibility.Visible : Visibility.Collapsed;

        Motion.SnapTransform(ExpandedPill);
        ExpandedPill.IsHitTestVisible = true;
        ExpandedPill.Visibility = _viewModel?.IsExpanded == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hoveringEdge = false;
        ++_popoverAnimVersion;
        ++_pillAnimVersion;
        DetachViewModel();
        DetachWindowKeys();
        Motion.SnapTransform(PopoverCard);
        PopoverCard.IsHitTestVisible = true;
        PopoverCard.Visibility = Visibility.Collapsed;
        Motion.SnapTransform(ExpandedPill);
        ExpandedPill.IsHitTestVisible = true;
        ExpandedPill.Visibility = Visibility.Collapsed;
        CollapsedSlide.BeginAnimation(TranslateTransform.XProperty, null);
        CollapsedSlideHost.BeginAnimation(OpacityProperty, null);
    }

    private void AttachViewModel()
    {
        if (_viewModel is null || _subscribed)
        {
            return;
        }

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _subscribed = true;
    }

    private void DetachViewModel()
    {
        if (_viewModel is null || !_subscribed)
        {
            return;
        }

        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _subscribed = false;
    }

    private void AttachWindowKeys()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(window, _hostWindow))
        {
            return;
        }

        DetachWindowKeys();
        _hostWindow = window;
        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown += OnWindowPreviewKeyDown;
        }
    }

    private void DetachWindowKeys()
    {
        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown -= OnWindowPreviewKeyDown;
            _hostWindow = null;
        }
    }

    private void OnCollapsedMouseEnter(object sender, MouseEventArgs e)
    {
        _hoveringEdge = true;
        UpdateEdgePeek(animate: true);
    }

    private void OnCollapsedMouseLeave(object sender, MouseEventArgs e)
    {
        _hoveringEdge = false;
        UpdateEdgePeek(animate: true);
    }

    private void UpdateEdgePeek(bool animate)
    {
        var reveal = _hoveringEdge || _viewModel is { IsPopoverOpen: true } or { ShowBadge: true };
        var targetX = reveal ? 0.0 : EdgePeekOffset;
        var targetOpacity = reveal ? 1.0 : 0.58;

        if (!animate || !Motion.Enabled || !IsVisible || PresentationSource.FromVisual(this) is null)
        {
            CollapsedSlide.BeginAnimation(TranslateTransform.XProperty, null);
            CollapsedSlideHost.BeginAnimation(OpacityProperty, null);
            CollapsedSlide.X = targetX;
            CollapsedSlideHost.Opacity = targetOpacity;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(reveal ? 190 : 220);

        var curX = CollapsedSlide.X;
        CollapsedSlide.BeginAnimation(TranslateTransform.XProperty, null);
        CollapsedSlide.X = targetX;
        CollapsedSlide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(curX, targetX, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });

        var curOpacity = CollapsedSlideHost.Opacity;
        CollapsedSlideHost.BeginAnimation(OpacityProperty, null);
        CollapsedSlideHost.Opacity = targetOpacity;
        CollapsedSlideHost.BeginAnimation(OpacityProperty, new DoubleAnimation(curOpacity, targetOpacity, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        });
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        switch (e.PropertyName)
        {
            case nameof(DownloadTrayViewModel.ToneKind):
                DoubleAnimationUsingKeyFrames? pulse = null;
                if (Motion.Enabled && IsVisible && _viewModel.ToneKind == "done")
                {
                    pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
                    pulse.KeyFrames.Add(new LinearDoubleKeyFrame(0.68, KeyTime.FromTimeSpan(TimeSpan.Zero)));
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1.14, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(155)),
                        new CubicEase { EasingMode = EasingMode.EaseOut }));
                    pulse.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(335)),
                        new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
                }
                StatusScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
                StatusScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
                break;

            case nameof(DownloadTrayViewModel.IsPopoverOpen):
                UpdateEdgePeek(animate: true);
                if (_viewModel.IsPopoverOpen)
                {
                    UpdatePopoverWidth();
                    AnimatePopoverOpen();
                }
                else
                {
                    AnimatePopoverClose();
                }
                break;

            case nameof(DownloadTrayViewModel.ShowBadge):
                UpdateEdgePeek(animate: true);
                break;

            case nameof(DownloadTrayViewModel.IsExpanded):
                if (_viewModel.IsExpanded)
                {
                    AnimatePillExpand();
                }
                else
                {
                    AnimatePillCollapse();
                }
                break;

            case nameof(DownloadTrayViewModel.IsVisible):
                if (!_viewModel.IsVisible)
                {
                    ++_popoverAnimVersion;
                    ++_pillAnimVersion;
                    Motion.SnapTransform(PopoverCard);
                    PopoverCard.Visibility = Visibility.Collapsed;
                    Motion.SnapTransform(ExpandedPill);
                    ExpandedPill.Visibility = Visibility.Collapsed;
                }
                else if (_viewModel.IsExpanded)
                {
                    AnimatePillExpand();
                }
                else
                {
                    UpdateEdgePeek(animate: false);
                }
                break;
        }
    }

    private void AnimatePopoverOpen()
    {
        var version = ++_popoverAnimVersion;
        PopoverCard.Visibility = Visibility.Visible;
        PopoverCard.IsHitTestVisible = true;
        Motion.AfterLayout(
            PopoverCard,
            prepare: () =>
            {
                if (_popoverAnimVersion != version) return;
                Motion.PrepareTransform(PopoverCard, fromX: 0, fromY: 10, fromScale: 0.96);
            },
            start: () =>
            {
                if (_popoverAnimVersion != version) return;
                Motion.AnimateTransform(
                    PopoverCard,
                    fromX: 0,
                    fromY: 10,
                    fromScale: 0.96,
                    delayMs: 0,
                    opacityMs: 170,
                    moveMs: 220);
            },
            snap: () =>
            {
                if (_popoverAnimVersion != version) return;
                Motion.SnapTransform(PopoverCard);
            });
    }

    private void AnimatePopoverClose()
    {
        var version = ++_popoverAnimVersion;
        if (PopoverCard.Visibility != Visibility.Visible)
        {
            return;
        }

        if (!Motion.Enabled || !IsVisible || PresentationSource.FromVisual(this) is null)
        {
            Motion.SnapTransform(PopoverCard);
            PopoverCard.IsHitTestVisible = true;
            PopoverCard.Visibility = Visibility.Collapsed;
            return;
        }

        PopoverCard.IsHitTestVisible = false;
        var duration = TimeSpan.FromMilliseconds(155);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var scale = new ScaleTransform(1, 1);
        var shift = new TranslateTransform(0, 0);
        PopoverCard.RenderTransform = new TransformGroup { Children = { scale, shift } };

        var opacityAnim = new DoubleAnimation(PopoverCard.Opacity, 0, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        var moveAnim = new DoubleAnimation(0, 8, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        var scaleAnim = new DoubleAnimation(1, 0.96, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        Timeline.SetDesiredFrameRate(opacityAnim, Motion.TargetFrameRate);
        Timeline.SetDesiredFrameRate(moveAnim, Motion.TargetFrameRate);
        Timeline.SetDesiredFrameRate(scaleAnim, Motion.TargetFrameRate);

        opacityAnim.Completed += (_, _) =>
        {
            if (_popoverAnimVersion != version) return;
            Motion.SnapTransform(PopoverCard);
            PopoverCard.IsHitTestVisible = true;
            PopoverCard.Visibility = Visibility.Collapsed;
        };

        PopoverCard.Opacity = 0;
        PopoverCard.BeginAnimation(OpacityProperty, opacityAnim);
        shift.BeginAnimation(TranslateTransform.YProperty, moveAnim);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void AnimatePillExpand()
    {
        var version = ++_pillAnimVersion;
        ExpandedPill.Visibility = Visibility.Visible;
        ExpandedPill.IsHitTestVisible = true;
        Motion.AfterLayout(
            ExpandedPill,
            prepare: () =>
            {
                if (_pillAnimVersion != version) return;
                Motion.PrepareTransform(ExpandedPill, fromX: 16, fromY: 0, fromScale: 1);
            },
            start: () =>
            {
                if (_pillAnimVersion != version) return;
                Motion.AnimateTransform(
                    ExpandedPill,
                    fromX: 16,
                    fromY: 0,
                    fromScale: 1,
                    delayMs: 0,
                    opacityMs: 170,
                    moveMs: 240);
            },
            snap: () =>
            {
                if (_pillAnimVersion != version) return;
                Motion.SnapTransform(ExpandedPill);
            });
    }

    private void AnimatePillCollapse()
    {
        var version = ++_pillAnimVersion;
        if (ExpandedPill.Visibility != Visibility.Visible)
        {
            UpdateEdgePeek(animate: false);
            return;
        }

        if (!Motion.Enabled || !IsVisible || PresentationSource.FromVisual(this) is null)
        {
            Motion.SnapTransform(ExpandedPill);
            ExpandedPill.IsHitTestVisible = true;
            ExpandedPill.Visibility = Visibility.Collapsed;
            UpdateEdgePeek(animate: false);
            return;
        }

        ExpandedPill.IsHitTestVisible = false;
        var duration = TimeSpan.FromMilliseconds(165);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var shift = new TranslateTransform(0, 0);
        ExpandedPill.RenderTransform = shift;

        var opacityAnim = new DoubleAnimation(ExpandedPill.Opacity, 0, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        var moveAnim = new DoubleAnimation(0, 16, duration) { FillBehavior = FillBehavior.Stop, EasingFunction = ease };
        Timeline.SetDesiredFrameRate(opacityAnim, Motion.TargetFrameRate);
        Timeline.SetDesiredFrameRate(moveAnim, Motion.TargetFrameRate);

        opacityAnim.Completed += (_, _) =>
        {
            if (_pillAnimVersion != version) return;
            Motion.SnapTransform(ExpandedPill);
            ExpandedPill.IsHitTestVisible = true;
            ExpandedPill.Visibility = Visibility.Collapsed;
            UpdateEdgePeek(animate: true);
        };

        ExpandedPill.Opacity = 0;
        ExpandedPill.BeginAnimation(OpacityProperty, opacityAnim);
        shift.BeginAnimation(TranslateTransform.XProperty, moveAnim);
    }

    private void OnOverlaySizeChanged(object sender, SizeChangedEventArgs e) => UpdatePopoverWidth();

    private void UpdatePopoverWidth()
    {
        if (ActualWidth <= 0)
        {
            return;
        }

        var available = ActualWidth - PopoverHorizontalMargin;
        PopoverCard.Width = available >= DefaultPopoverWidth
            ? DefaultPopoverWidth
            : Math.Max(MinPopoverWidth, available);
    }

    private void OnOutsideClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel is { IsPopoverOpen: true })
        {
            _viewModel.ClosePopoverCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnDismissPillClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _viewModel is { IsVisible: true, IsPopoverOpen: true })
        {
            _viewModel.ClosePopoverCommand.Execute(null);
            e.Handled = true;
        }
    }
}
