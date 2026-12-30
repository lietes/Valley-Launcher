using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class ModDetailView : UserControl
{
    private ModDetailViewModel? _viewModel;
    private Window? _hostWindow;
    private int _descModalAnimVersion;

    public ModDetailView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += (_, _) => ClearCopyNote();
        Loaded += (_, _) =>
        {
            AttachWindowKeyHandler();
            ResetScroll();
            if (_viewModel?.IsRevealed == true) PlayEntrance();
        };
        Unloaded += (_, _) => DetachWindowKeyHandler();
    }

    private int _copySequence;

    private void ClearCopyNote()
    {
        ++_copySequence;
        CopyNote.Visibility = Visibility.Collapsed;
    }

    private async void OnCopy(object sender, RoutedEventArgs e)
    {
        if (_viewModel is not { } detail) return;
        bool number = sender == CopyNumber;
        try
        {
            Clipboard.SetText(number ? detail.ModNumber : detail.WebUrl);
            CopyResult.Text = number ? "已复制尾号" : "已复制链接";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            CopyResult.Text = "剪贴板忙，请重试";
        }

        var sequence = ++_copySequence;
        CopyNote.Visibility = Visibility.Visible;
        if (Motion.Enabled) Motion.AnimateTransform(CopyNote, 0, -5, 1, 0, 115, 165);
        await Task.Delay(1250);
        if (_copySequence == sequence) CopyNote.Visibility = Visibility.Collapsed;
    }

    private void AttachWindowKeyHandler()
    {
        var window = Window.GetWindow(this);
        if (ReferenceEquals(_hostWindow, window)) return;
        DetachWindowKeyHandler();
        _hostWindow = window;
        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown += OnHostPreviewKeyDown;
        }
    }

    private void DetachWindowKeyHandler()
    {
        if (_hostWindow is not null)
        {
            _hostWindow.PreviewKeyDown -= OnHostPreviewKeyDown;
            _hostWindow = null;
        }
    }

    private void OnHostPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsVisible && _viewModel?.IsDescriptionExpanded == true)
        {
            _viewModel.CloseDescription();
            e.Handled = true;
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            PropertyChangedEventManager.RemoveHandler(_viewModel, OnViewModelChanged, string.Empty);
        }

        _viewModel = e.NewValue as ModDetailViewModel;
        if (_viewModel is not null)
        {
            PropertyChangedEventManager.AddHandler(_viewModel, OnViewModelChanged, string.Empty);
        }

        ClearCopyNote();
        SnapDescModalClosed();
        ResetScroll();
        if (IsLoaded && _viewModel?.IsRevealed == true)
        {
            PlayEntrance();
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ModDetailViewModel.IsRevealed) && _viewModel?.IsRevealed == true && IsLoaded)
        {
            ResetScroll();
            PlayEntrance();
        }
        else if (e.PropertyName == nameof(ModDetailViewModel.IsDescriptionExpanded) && IsLoaded)
        {
            if (_viewModel?.IsDescriptionExpanded == true)
            {
                OpenDescModalAnimated();
            }
            else
            {
                CloseDescModalAnimated();
            }
        }
    }

    private void OpenDescModalAnimated()
    {
        var version = ++_descModalAnimVersion;
        DescModalRoot.Visibility = Visibility.Visible;
        DescModalRoot.IsHitTestVisible = true;
        ExpandedDescView.ScrollToTop();
        DescModalDialog.Focus();

        Motion.AfterLayout(
            DescModalDialog,
            prepare: () =>
            {
                if (_descModalAnimVersion != version) return;
                DescModalBackdrop.BeginAnimation(OpacityProperty, null);
                DescModalBackdrop.Opacity = 0;
                Motion.PrepareTransform(DescModalDialog, fromX: 0, fromY: 16, fromScale: 0.96);
            },
            start: () =>
            {
                if (_descModalAnimVersion != version) return;
                DescModalBackdrop.Opacity = 1;
                var backdropAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(175))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                };
                Timeline.SetDesiredFrameRate(backdropAnim, Motion.TargetFrameRate);
                DescModalBackdrop.BeginAnimation(OpacityProperty, backdropAnim);
                Motion.AnimateTransform(DescModalDialog, fromX: 0, fromY: 16, fromScale: 0.96, delayMs: 0, opacityMs: 185, moveMs: 245);
            },
            snap: () =>
            {
                if (_descModalAnimVersion != version) return;
                DescModalBackdrop.BeginAnimation(OpacityProperty, null);
                DescModalBackdrop.Opacity = 1;
                Motion.SnapTransform(DescModalDialog);
            });
    }

    private void CloseDescModalAnimated()
    {
        var version = ++_descModalAnimVersion;
        if (DescModalRoot.Visibility != Visibility.Visible)
        {
            _viewModel?.ReleaseExpandedDescriptionContent();
            return;
        }

        if (!Motion.Enabled)
        {
            SnapDescModalClosed();
            _viewModel?.ReleaseExpandedDescriptionContent();
            return;
        }

        DescModalRoot.IsHitTestVisible = false;

        var duration = TimeSpan.FromMilliseconds(185);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var backdropAnim = new DoubleAnimation(DescModalBackdrop.Opacity, 0, TimeSpan.FromMilliseconds(165))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(backdropAnim, Motion.TargetFrameRate);
        DescModalBackdrop.Opacity = 0;
        DescModalBackdrop.BeginAnimation(OpacityProperty, backdropAnim);

        var scale = new ScaleTransform(1, 1);
        var translate = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(translate);
        DescModalDialog.RenderTransform = group;

        var opacityAnim = new DoubleAnimation(DescModalDialog.Opacity, 0, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        var moveAnim = new DoubleAnimation(0, 14, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        var scaleAnim = new DoubleAnimation(1, 0.96, duration)
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = ease
        };
        Timeline.SetDesiredFrameRate(opacityAnim, Motion.TargetFrameRate);
        Timeline.SetDesiredFrameRate(moveAnim, Motion.TargetFrameRate);
        Timeline.SetDesiredFrameRate(scaleAnim, Motion.TargetFrameRate);

        opacityAnim.Completed += (_, _) =>
        {
            if (_descModalAnimVersion != version) return;
            SnapDescModalClosed();
            _viewModel?.ReleaseExpandedDescriptionContent();
        };

        DescModalDialog.Opacity = 0;
        DescModalDialog.BeginAnimation(OpacityProperty, opacityAnim);
        translate.BeginAnimation(TranslateTransform.YProperty, moveAnim);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void SnapDescModalClosed()
    {
        ++_descModalAnimVersion;
        DescModalBackdrop.BeginAnimation(OpacityProperty, null);
        DescModalBackdrop.Opacity = 1;
        Motion.SnapTransform(DescModalDialog);
        DescModalRoot.IsHitTestVisible = true;
        DescModalRoot.Visibility = Visibility.Collapsed;
    }

    private void OnDescModalBackdropClick(object sender, MouseButtonEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, DescModalBackdrop))
        {
            _viewModel?.CloseDescription();
            e.Handled = true;
        }
    }

    /// <summary>详情分镜入场：先同步预置各区位置避免闪现，等首次排版完成后再统一从 0ms 起播，确保完整丝滑。</summary>
    private void PlayEntrance()
    {
        Motion.AfterLayout(
            this,
            prepare: () =>
            {
                Motion.PrepareTransform(TopActionBar, fromY: -10);
                Motion.PrepareTransform(CoverCard, fromY: 14, fromScale: 0.90);
                Motion.PrepareTransform(HeroMeta, fromX: 20);
                Motion.PrepareTransform(FooterBar, fromY: 26);
                Motion.PrepareTransform(ReqSection, fromY: 24);
                Motion.PrepareTransform(DescSection, fromY: 28);
                Motion.PrepareTransform(FilesSection, fromY: 30);
            },
            start: () =>
            {
                Motion.AnimateTransform(TopActionBar, 0, -10, 1, delayMs: 0, opacityMs: 190, moveMs: 250);
                Motion.AnimateTransform(CoverCard, 0, 14, 0.90, delayMs: 15, opacityMs: 230, moveMs: 350, spring: true);
                Motion.AnimateTransform(HeroMeta, 20, 0, 1, delayMs: 50, opacityMs: 230, moveMs: 315);
                Motion.AnimateTransform(FooterBar, 0, 26, 1, delayMs: 65, opacityMs: 210, moveMs: 325, spring: true);
                Motion.AnimateTransform(ReqSection, 0, 24, 1, delayMs: 95, opacityMs: 230, moveMs: 320);
                Motion.AnimateTransform(DescSection, 0, 28, 1, delayMs: 145, opacityMs: 240, moveMs: 340);
                Motion.AnimateTransform(FilesSection, 0, 30, 1, delayMs: 195, opacityMs: 240, moveMs: 350);
            },
            snap: () =>
            {
                Motion.SnapTransform(TopActionBar);
                Motion.SnapTransform(CoverCard);
                Motion.SnapTransform(HeroMeta);
                Motion.SnapTransform(FooterBar);
                Motion.SnapTransform(ReqSection);
                Motion.SnapTransform(DescSection);
                Motion.SnapTransform(FilesSection);
            });
    }

    /// <summary>每次打开新的模组都从顶部开始，避免沿用上一个详情的滚动位置。</summary>
    private void ResetScroll()
    {
        if (IsLoaded)
        {
            DetailScroll.ScrollToTop();
        }
    }

    private void OnFileRowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NexusFileRowViewModel { IsSelectable: true } row })
        {
            row.Select();
        }
    }
}
