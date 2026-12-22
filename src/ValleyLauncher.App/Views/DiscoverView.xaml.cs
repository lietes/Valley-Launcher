using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

public partial class DiscoverView : UserControl
{
    private DiscoverPageViewModel? _viewModel;

    public DiscoverView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // ListBox 的 ScrollViewer 来自模板，XAML 挂不上附加属性；和「我的模组」一样等布局完成后接上，
        // 让滚轮走同一套弹簧动效，滚动条空白处也走平滑翻页。
        if (FindScrollViewer(ModList) is { } viewer)
        {
            SmoothScroll.SetIsEnabled(viewer, true);
        }

        RestoreScroll();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            PropertyChangedEventManager.RemoveHandler(_viewModel, OnViewModelChanged, string.Empty);
        }

        _viewModel = e.NewValue as DiscoverPageViewModel;

        if (_viewModel is not null)
        {
            PropertyChangedEventManager.AddHandler(_viewModel, OnViewModelChanged, string.Empty);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiscoverPageViewModel.IsDetailContentVisible)
            && _viewModel?.IsDetailContentVisible == true && IsVisible)
        {
            Motion.FadeIn(DetailContentRoot, 0, 150);
        }

        if (e.PropertyName == nameof(DiscoverPageViewModel.IsListVisible)
            && _viewModel?.IsListVisible == true)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, RestoreScroll);
            PlayListEnter();
        }

        if (e.PropertyName == nameof(DiscoverPageViewModel.CurrentPage))
        {
            // 换页后从新一页的顶部开始看；等布局把新卡片排好再滚，否则会沿用上一页的偏移。
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, ScrollListToTop);
        }

        if (e.PropertyName == nameof(DiscoverPageViewModel.ResultVersion))
        {
            // 搜索或换页只做一次淡入，滚动不会触发。
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, PlayListEnter);
        }
    }

    private void PlayListEnter()
    {
        if (IsVisible && _viewModel?.IsListVisible == true) Motion.EnterList(ModList);
    }

    private void ScrollListToTop()
    {
        if (FindScrollViewer(ModList) is not { } scroll)
        {
            return;
        }

        scroll.ScrollToTop();
        if (ModList.Items.Count > 0)
        {
            ModList.ScrollIntoView(ModList.Items[0]);
            scroll.ScrollToTop();
        }
    }

    private void OnSearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return))
        {
            return;
        }

        if (_viewModel?.SearchCommand.CanExecute(null) == true)
        {
            _viewModel.SearchCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void OnCardClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ModCardViewModel card }
            && _viewModel?.SelectModCommand.CanExecute(card) == true)
        {
            _viewModel.SelectModCommand.Execute(card);
        }
    }

    private void OnListScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // 0 也要记：换页/返回列表时用这个值恢复位置，留着上一页的偏移会跳错地方。
        if (e.OriginalSource is ScrollViewer scroll && _viewModel?.IsListVisible == true && ModList.IsVisible)
        {
            _viewModel.ScrollOffset = scroll.VerticalOffset;
        }
    }

    private void OnPageJumpKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return))
        {
            return;
        }

        if (_viewModel?.JumpPageCommand.CanExecute(null) == true)
        {
            _viewModel.JumpPageCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void RestoreScroll()
    {
        if (_viewModel is null || !_viewModel.IsListVisible || _viewModel.ScrollOffset <= 0)
        {
            return;
        }

        var scroll = FindScrollViewer(ModList);
        if (scroll is not null && scroll.ScrollableHeight > 0)
        {
            scroll.ScrollToVerticalOffset(Math.Min(_viewModel.ScrollOffset, scroll.ScrollableHeight));
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
