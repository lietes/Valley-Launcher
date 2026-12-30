using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.App.Views;

public partial class DiscoverView : UserControl
{
    private DiscoverPageViewModel? _viewModel;
    private Popup? _activePopup;
    private FrameworkElement? _activeSurface;
    private TranslateTransform? _activeShift;
    private FrameworkElement? _activeChevron;
    private FrameworkElement? _activeClickAnchor;
    private bool _isPopupClosing;
    private Window? _attachedWindow;

    public DiscoverView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;

        CategoryPopup.PlacementTarget = CategoryPillHost;
        CategoryPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            PlaceRightAligned(CategoryPillHost, popupSize, targetSize);
        CategoryPopup.Opened += OnPopupOpened;
        CategoryPopup.Closed += OnPopupClosed;

        SortPopup.PlacementTarget = SortPillHost;
        SortPopup.CustomPopupPlacementCallback = (popupSize, targetSize, _) =>
            PlaceRightAligned(SortPillHost, popupSize, targetSize);
        SortPopup.Opened += OnPopupOpened;
        SortPopup.Closed += OnPopupClosed;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // ListBox 的 ScrollViewer 来自模板，XAML 挂不上附加属性；和「我的模组」一样等布局完成后接上，
        // 让滚轮走同一套弹簧动效，滚动条空白处也走平滑翻页。
        if (FindScrollViewer(ModList) is { } viewer)
        {
            SmoothScroll.SetIsEnabled(viewer, true);
        }

        if (_viewModel is not null) _viewModel.ExitResultsAsync = ExitResultsAsync;
        RestoreScroll();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CloseActivePopupImmediate();
        DetachExit();
    }

    private void DetachExit()
    {
        if (_viewModel is not null && _viewModel.ExitResultsAsync == ExitResultsAsync)
            _viewModel.ExitResultsAsync = null;
        _listExit?.Reset();
    }

    private ListExit? _listExit;

    private Task ExitResultsAsync(CancellationToken token) =>
        (_listExit ??= new ListExit(ResultsSurface, ExitShift)).PlayAsync(token);

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            _listExit?.Reset();
            CloseActivePopupImmediate();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CloseActivePopupImmediate();

        if (_viewModel is not null)
        {
            DetachExit();
            PropertyChangedEventManager.RemoveHandler(_viewModel, OnViewModelChanged, string.Empty);
        }

        _viewModel = e.NewValue as DiscoverPageViewModel;

        if (_viewModel is not null)
        {
            if (IsLoaded) _viewModel.ExitResultsAsync = ExitResultsAsync;
            PropertyChangedEventManager.AddHandler(_viewModel, OnViewModelChanged, string.Empty);
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DiscoverPageViewModel.IsListVisible))
        {
            if (_viewModel?.IsListVisible != true)
            {
                CloseActivePopupImmediate();
            }
            else
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    RestoreScroll();
                    if (IsVisible && _viewModel?.IsListVisible == true)
                        Motion.StaggerItems(ModList, maxItems: 7, stepMs: 24, fromY: 16, durationMs: 255);
                });
            }
        }

        if (e.PropertyName == nameof(DiscoverPageViewModel.CurrentPage) && _viewModel?.CurrentPage > 0)
        {
            // 换页后从新一页的顶部开始看；等布局把新卡片排好再滚，否则会沿用上一页的偏移。
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, ScrollListToTop);
        }

        if (e.PropertyName == nameof(DiscoverPageViewModel.ResultVersion))
        {
            // 搜索、切分类/排序或翻页时，等新卡片排版就绪后逐张错峰浮现；滚动不会触发。
            PlayListEnter();
        }
    }

    private void PlayListEnter()
    {
        if (IsVisible && _viewModel?.IsListVisible == true)
            Motion.StaggerItems(ModList, maxItems: 8, stepMs: 26, fromY: 32, durationMs: 330);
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

    private void OnCategoryPillClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (ReferenceEquals(_activePopup, CategoryPopup) && CategoryPopup.IsOpen && !_isPopupClosing)
        {
            CloseActivePopupAnimated();
            return;
        }

        CloseActivePopupImmediate();
        var focusTarget = PopulateCategoryMenu();
        OpenPopup(CategoryPopup, CategorySurface, CategoryShift, CategoryChevron, CategoryButton, focusTarget);
    }

    private void OnCategoryClearClick(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(_activePopup, CategoryPopup))
        {
            CloseActivePopupAnimated();
        }
    }

    private void OnAllCategoriesClick(object sender, RoutedEventArgs e)
    {
        CloseActivePopupAnimated();
        CategoryButton.Focus();
        _viewModel?.SelectCategoryCommand.Execute(null);
    }

    private void OnSortPillClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
        {
            return;
        }

        if (ReferenceEquals(_activePopup, SortPopup) && SortPopup.IsOpen && !_isPopupClosing)
        {
            CloseActivePopupAnimated();
            return;
        }

        CloseActivePopupImmediate();
        var focusTarget = PopulateSortMenu();
        OpenPopup(SortPopup, SortSurface, SortShift, SortChevron, SortButton, focusTarget);
    }

    private Button? PopulateCategoryMenu()
    {
        if (_viewModel is null)
        {
            return null;
        }

        CategoryLeftColumn.Children.Clear();
        CategoryRightColumn.Children.Clear();

        var selectedRaw = _viewModel.SelectedCategory;
        AllCategoriesButton.Tag = _viewModel.HasSelectedCategory ? null : "active";
        Button? selectedButton = _viewModel.HasSelectedCategory ? null : AllCategoriesButton;

        var groups = _viewModel.CategoryGroups;
        var leftGroups = new List<NexusCategoryGroup>();
        var rightGroups = new List<NexusCategoryGroup>();

        if (groups.Count >= 6)
        {
            // 左栏：玩法与扩展(3排) + 地图与建筑(3排) + 动物与宠物(1排) = 3 组 7 排；
            // 右栏：角色与剧情(3排) + 视听与外观(2排) + 界面与工具(2排) = 3 组 7 排，左右完全等高。
            leftGroups.Add(groups[0]);
            leftGroups.Add(groups[2]);
            leftGroups.Add(groups[3]);
            rightGroups.Add(groups[1]);
            rightGroups.Add(groups[4]);
            rightGroups.Add(groups[5]);
            for (var i = 6; i < groups.Count; i++)
            {
                (leftGroups.Count <= rightGroups.Count ? leftGroups : rightGroups).Add(groups[i]);
            }
        }
        else
        {
            for (var i = 0; i < groups.Count; i++)
            {
                (i % 2 == 0 ? leftGroups : rightGroups).Add(groups[i]);
            }
        }

        AddCategoryColumn(CategoryLeftColumn, leftGroups, selectedRaw, ref selectedButton);
        AddCategoryColumn(CategoryRightColumn, rightGroups, selectedRaw, ref selectedButton);
        return selectedButton;
    }

    private void AddCategoryColumn(
        StackPanel column,
        IReadOnlyList<NexusCategoryGroup> groups,
        string? selectedRaw,
        ref Button? selectedButton)
    {
        var chipStyle = (Style)Resources["CategoryChipButton"];

        for (var i = 0; i < groups.Count; i++)
        {
            var group = groups[i];
            var header = new TextBlock
            {
                Text = group.Title,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(7, i == 0 ? 0 : 14, 0, 3)
            };
            header.SetResourceReference(TextBlock.FontFamilyProperty, "AppFontFamily");
            header.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            column.Children.Add(header);

            var grid = new UniformGrid
            {
                Columns = 2,
                Margin = new Thickness(0, 0, -2, 0)
            };

            foreach (var item in group.Items)
            {
                var isSelected = !string.IsNullOrWhiteSpace(selectedRaw)
                    && string.Equals(selectedRaw, item.RawName, StringComparison.OrdinalIgnoreCase);

                var btn = new Button
                {
                    Style = chipStyle,
                    Content = new TextBlock
                    {
                        Text = item.DisplayName,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    },
                    ToolTip = item.RawName,
                    Tag = isSelected ? "active" : null
                };
                AutomationProperties.SetName(btn, item.DisplayName);

                var rawName = item.RawName;
                btn.Click += (_, _) =>
                {
                    CloseActivePopupAnimated();
                    CategoryButton.Focus();
                    _viewModel?.SelectCategoryCommand.Execute(rawName);
                };

                if (isSelected)
                {
                    selectedButton = btn;
                }

                grid.Children.Add(btn);
            }

            column.Children.Add(grid);
        }
    }

    private Button? PopulateSortMenu()
    {
        if (_viewModel is null)
        {
            return null;
        }

        SortOptionsPanel.Children.Clear();
        var optionStyle = (Style)Resources["PopupOptionButton"];
        Button? selectedButton = null;

        foreach (var option in _viewModel.SortOptions)
        {
            var panel = new DockPanel();
            if (!string.IsNullOrWhiteSpace(option.Hint))
            {
                var hint = new TextBlock
                {
                    Text = option.Hint,
                    FontSize = 12,
                    FontWeight = FontWeights.Normal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(14, 0, 0, 0)
                };
                hint.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
                DockPanel.SetDock(hint, Dock.Right);
                panel.Children.Add(hint);
            }

            panel.Children.Add(new TextBlock
            {
                Text = option.Label,
                VerticalAlignment = VerticalAlignment.Center
            });

            var isSelected = option.Sort == _viewModel.SelectedSort;
            var btn = new Button
            {
                Style = optionStyle,
                Content = panel,
                Tag = isSelected ? "active" : null
            };
            AutomationProperties.SetName(btn, option.Label);

            var chosen = option.Sort;
            btn.Click += (_, _) =>
            {
                CloseActivePopupAnimated();
                SortButton.Focus();
                _viewModel?.SelectSortCommand.Execute(chosen);
            };

            if (isSelected)
            {
                selectedButton = btn;
            }

            SortOptionsPanel.Children.Add(btn);
        }

        return selectedButton;
    }

    private void OpenPopup(
        Popup popup,
        FrameworkElement surface,
        TranslateTransform shift,
        FrameworkElement chevron,
        FrameworkElement clickAnchor,
        Button? focusTarget)
    {
        _activePopup = popup;
        _activeSurface = surface;
        _activeShift = shift;
        _activeChevron = chevron;
        _activeClickAnchor = clickAnchor;
        _isPopupClosing = false;

        surface.IsHitTestVisible = true;
        if (Motion.Enabled)
        {
            surface.Opacity = 0;
            shift.Y = -8;
        }
        else
        {
            surface.Opacity = 1;
            shift.Y = 0;
        }

        AttachWindowHooks();
        popup.IsOpen = true;

        if (focusTarget is not null)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (ReferenceEquals(_activePopup, popup) && popup.IsOpen && !_isPopupClosing)
                {
                    focusTarget.Focus();
                }
            });
        }
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _activePopup) || _activeSurface is null || _activeShift is null)
        {
            return;
        }

        _isPopupClosing = false;
        _activeSurface.IsHitTestVisible = true;
        if (_activeChevron is not null)
        {
            Motion.SetRotateTo(_activeChevron, 180);
        }

        PlayPopupEnter(_activeSurface, _activeShift);
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _activePopup))
        {
            return;
        }

        _isPopupClosing = false;
        if (_activeChevron is not null)
        {
            Motion.SetRotateTo(_activeChevron, 0);
        }

        if (_activeSurface is not null)
        {
            _activeSurface.BeginAnimation(OpacityProperty, null);
            _activeSurface.Opacity = 1;
            _activeSurface.IsHitTestVisible = true;
        }

        if (_activeShift is not null)
        {
            _activeShift.BeginAnimation(TranslateTransform.YProperty, null);
            _activeShift.Y = 0;
        }

        DetachWindowHooks();
        _activePopup = null;
        _activeSurface = null;
        _activeShift = null;
        _activeChevron = null;
        _activeClickAnchor = null;
    }

    private static void PlayPopupEnter(FrameworkElement surface, TranslateTransform shift)
    {
        surface.BeginAnimation(OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        surface.Opacity = 1;
        shift.Y = 0;
        if (!Motion.Enabled)
        {
            return;
        }

        surface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        shift.BeginAnimation(TranslateTransform.YProperty, Motion.Settle(-8, 0, 1.0, 180));
    }

    private void CloseActivePopupAnimated()
    {
        var popup = _activePopup;
        var surface = _activeSurface;
        var shift = _activeShift;
        if (popup is null || !popup.IsOpen)
        {
            return;
        }

        if (!Motion.Enabled || surface is null || shift is null)
        {
            popup.IsOpen = false;
            return;
        }

        if (_isPopupClosing)
        {
            return;
        }

        _isPopupClosing = true;
        if (_activeChevron is not null)
        {
            Motion.SetRotateTo(_activeChevron, 0);
        }

        surface.IsHitTestVisible = false;
        var currentOpacity = surface.Opacity;
        var currentY = shift.Y;
        surface.BeginAnimation(OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        surface.Opacity = currentOpacity;
        shift.Y = currentY;

        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fadeOut = new DoubleAnimation(currentOpacity, 0, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = ease
        };
        fadeOut.Completed += (_, _) =>
        {
            if (ReferenceEquals(_activePopup, popup) && _isPopupClosing)
            {
                popup.IsOpen = false;
            }
        };
        surface.BeginAnimation(OpacityProperty, fadeOut);
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(currentY, -5, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = ease
        });
    }

    private void CloseActivePopupImmediate()
    {
        if (_activePopup is { IsOpen: true } popup)
        {
            popup.IsOpen = false;
        }
        else
        {
            DetachWindowHooks();
        }
    }

    private void AttachWindowHooks()
    {
        DetachWindowHooks();
        var window = Window.GetWindow(this);
        if (window is null)
        {
            return;
        }

        _attachedWindow = window;
        window.PreviewMouseDown += OnWindowPreviewMouseDown;
        window.Deactivated += OnWindowDismiss;
        window.LocationChanged += OnWindowDismiss;
        window.SizeChanged += OnWindowDismiss;
        window.Closed += OnWindowDismiss;
    }

    private void DetachWindowHooks()
    {
        if (_attachedWindow is null)
        {
            return;
        }

        _attachedWindow.PreviewMouseDown -= OnWindowPreviewMouseDown;
        _attachedWindow.Deactivated -= OnWindowDismiss;
        _attachedWindow.LocationChanged -= OnWindowDismiss;
        _attachedWindow.SizeChanged -= OnWindowDismiss;
        _attachedWindow.Closed -= OnWindowDismiss;
        _attachedWindow = null;
    }

    private void OnWindowDismiss(object? sender, EventArgs e) => CloseActivePopupImmediate();

    private void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_activePopup is null || !_activePopup.IsOpen)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject inside
            && _activePopup.Child is not null
            && IsVisualOrLogicalDescendant(_activePopup.Child, inside))
        {
            return;
        }

        var onAnchor = e.ChangedButton == MouseButton.Left
            && _activeClickAnchor is not null
            && (_activeClickAnchor.IsMouseOver
                || ReferenceEquals(e.Source, _activeClickAnchor)
                || (e.OriginalSource is DependencyObject target && IsVisualOrLogicalDescendant(_activeClickAnchor, target)));

        if (_isPopupClosing)
        {
            // 正在收起时再次点击，直接收尾旧弹层并放行这次点击重新打开或切到另一个胶囊。
            CloseActivePopupImmediate();
            return;
        }

        if (onAnchor)
        {
            // 吞掉锚点上的再次按下，避免先收起又被 Click 立刻重新打开。
            e.Handled = true;
        }

        CloseActivePopupAnimated();
    }

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
        {
            return;
        }

        e.Handled = true;
        var returnFocus = _activeClickAnchor;
        CloseActivePopupAnimated();
        returnFocus?.Focus();
    }

    private static CustomPopupPlacement[] PlaceRightAligned(
        FrameworkElement placementTarget,
        Size popupSize,
        Size targetSize)
    {
        var dpi = VisualTreeHelper.GetDpi(placementTarget);
        var rightShadowPad = 7 * dpi.DpiScaleX;
        var leftShadowPad = 6 * dpi.DpiScaleX;
        var verticalOverlap = 4 * dpi.DpiScaleY;

        var rightAlignedX = targetSize.Width - popupSize.Width + rightShadowPad;
        var belowY = targetSize.Height - verticalOverlap;
        var aboveY = -popupSize.Height + verticalOverlap;

        return
        [
            new CustomPopupPlacement(new Point(rightAlignedX, belowY), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(rightAlignedX, aboveY), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(-leftShadowPad, belowY), PopupPrimaryAxis.Horizontal),
            new CustomPopupPlacement(new Point(-leftShadowPad, aboveY), PopupPrimaryAxis.Horizontal)
        ];
    }

    private static bool IsVisualOrLogicalDescendant(DependencyObject root, DependencyObject node)
    {
        var current = node;
        while (current is not null)
        {
            if (ReferenceEquals(current, root))
            {
                return true;
            }

            var parent = current is Visual ? VisualTreeHelper.GetParent(current) : null;
            current = parent ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
        {
            return;
        }

        if (_viewModel?.SearchCommand.CanExecute(null) == true)
        {
            _viewModel.SearchCommand.Execute(null);
        }

        e.Handled = true;
    }

    private void OnCardClick(object sender, MouseButtonEventArgs e)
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

    private void OnPageJumpKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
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
