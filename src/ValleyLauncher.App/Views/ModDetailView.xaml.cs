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

    /// <summary>详情分段入场：封面标题、前置、说明、文件与底栏依次轻滑淡入，避免整页生硬蹦出。</summary>
    private void PlayEntrance()
    {
        Motion.EnterSection(HeroSection, 0, fromY: 10, ms: 190);
        Motion.EnterSection(ReqSection, 40, fromY: 10, ms: 195);
        Motion.EnterSection(DescSection, 80, fromY: 12, ms: 205);
        Motion.EnterSection(FilesSection, 115, fromY: 12, ms: 210);
        Motion.EnterSection(FooterBar, 25, fromY: 8, ms: 185);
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
