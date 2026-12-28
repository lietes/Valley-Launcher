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
            UpdateEdgePeek(animate: false);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel();
        AttachWindowKeys();
        UpdatePopoverWidth();
        UpdateEdgePeek(animate: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _hoveringEdge = false;
        DetachViewModel();
        DetachWindowKeys();
        Motion.SnapTransform(PopoverCard);
        Motion.SnapTransform(ExpandedPill);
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
            case nameof(DownloadTrayViewModel.IsPopoverOpen):
                UpdateEdgePeek(animate: true);
                if (_viewModel.IsPopoverOpen)
                {
                    UpdatePopoverWidth();
                    AnimatePopoverOpen();
                }
                else
                {
                    Motion.SnapTransform(PopoverCard);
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
                    Motion.SnapTransform(ExpandedPill);
                    UpdateEdgePeek(animate: false);
                }
                break;

            case nameof(DownloadTrayViewModel.IsVisible):
                if (!_viewModel.IsVisible)
                {
                    Motion.SnapTransform(PopoverCard);
                    Motion.SnapTransform(ExpandedPill);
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
        Motion.AfterLayout(
            PopoverCard,
            prepare: () => Motion.PrepareTransform(PopoverCard, fromX: 0, fromY: 10, fromScale: 0.96),
            start: () => Motion.AnimateTransform(
                PopoverCard,
                fromX: 0,
                fromY: 10,
                fromScale: 0.96,
                delayMs: 0,
                opacityMs: 170,
                moveMs: 220),
            snap: () => Motion.SnapTransform(PopoverCard));
    }

    private void AnimatePillExpand()
    {
        Motion.AfterLayout(
            ExpandedPill,
            prepare: () => Motion.PrepareTransform(ExpandedPill, fromX: 16, fromY: 0, fromScale: 1),
            start: () => Motion.AnimateTransform(
                ExpandedPill,
                fromX: 16,
                fromY: 0,
                fromScale: 1,
                delayMs: 0,
                opacityMs: 170,
                moveMs: 240),
            snap: () => Motion.SnapTransform(ExpandedPill));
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
