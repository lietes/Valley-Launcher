using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class ModDetailView : UserControl
{
    private ModDetailViewModel? _viewModel;

    public ModDetailView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += (_, _) =>
        {
            ResetScroll();
            if (_viewModel?.IsRevealed == true) PlayEntrance();
        };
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
                Motion.AnimateTransform(CoverCard, 0, 14, 0.90, delayMs: 15, opacityMs: 230, moveMs: 330);
                Motion.AnimateTransform(HeroMeta, 20, 0, 1, delayMs: 50, opacityMs: 230, moveMs: 315);
                Motion.AnimateTransform(FooterBar, 0, 26, 1, delayMs: 65, opacityMs: 220, moveMs: 300);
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
        if (sender is FrameworkElement { DataContext: NexusFileRowViewModel row })
        {
            row.Select();
        }
    }
}
