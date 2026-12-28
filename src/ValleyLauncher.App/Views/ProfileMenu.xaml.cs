using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;

namespace ValleyLauncher.App.Views;

/// <summary>方案菜单的开关由窗口统一处理，避免 Popup 自动收起后同一次抬起又触发按钮 Click。</summary>
public partial class ProfileMenu : Popup
{
    private readonly FrameworkElement _anchor;
    private readonly FrameworkElement? _chevron;

    public bool IsClosing { get; private set; }

    public ProfileMenu(Window window, FrameworkElement anchor, ShellViewModel vm)
    {
        InitializeComponent();
        _anchor = anchor;
        _chevron = FindNamedDescendant(anchor, "PlanChevron");
        PlacementTarget = anchor;
        HorizontalOffset = -6;
        MaxHeight = Math.Min(490, SystemParameters.WorkArea.Height - 30);
        Button? selected = null;
        var canDeleteInactive = vm.Profiles.Count > 1;
        foreach (var profile in vm.Profiles)
        {
            var active = profile.Id == vm.ActiveProfile?.Id;
            var dirty = active && vm.HasProfileChanges;
            var missingCount = vm.GetMissingModIds(profile).Count;
            var rightText = (dirty, missingCount > 0) switch
            {
                (true, true) => $"未保存 · 缺 {missingCount} 个",
                (true, false) => "未保存",
                (false, true) => $"缺 {missingCount} 个",
                _ => $"{profile.Enabled.Count} 个"
            };
            var item = CreateOption(profile.Name, () => vm.ActivateProfile(profile),
                rightText, warning: dirty || missingCount > 0, immediateClose: vm.HasProfileChanges);
            item.ToolTip = missingCount > 0
                ? $"{profile.Name} · 已保存 {profile.Enabled.Count} 个启用模组（{missingCount} 个未找到）"
                : $"{profile.Name} · 已保存 {profile.Enabled.Count} 个启用模组";

            if (active)
            {
                item.Tag = "active";
                selected = item;
                AutomationProperties.SetName(item, $"当前方案 {profile.Name}");
                Options.Children.Add(item);
            }
            else if (canDeleteInactive)
            {
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(item, 0);
                row.Children.Add(item);

                var targetProfile = profile;
                var del = new Button
                {
                    Content = "\uE74D",
                    Style = (Style)Resources["RowDeleteButton"],
                    ToolTip = "删除方案"
                };
                AutomationProperties.SetName(del, $"删除方案 {targetProfile.Name}");
                del.Click += (_, _) =>
                {
                    IsOpen = false;
                    _anchor.Focus();
                    vm.DeleteProfile(targetProfile);
                };
                Grid.SetColumn(del, 1);
                row.Children.Add(del);
                Options.Children.Add(row);
            }
            else
            {
                Options.Children.Add(item);
            }
        }

        Options.Children.Add(new Separator());
        if (vm.HasMissingProfileMods)
            Add("查看未找到的模组…", vm.OpenMissingModsView, $"{vm.MissingProfileModCount} 个", warning: true);
        Add("新建方案…", () => vm.NewProfileCommand.Execute(null), immediateClose: true);
        if (vm.HasProfileChanges)
            Add("保存当前开关", () => vm.CaptureProfileCommand.Execute(null), vm.CurrentPage == vm.ModsPage ? "Ctrl+S" : null);
        Add(vm.HasProfileChanges ? "复制已保存的方案…" : "复制当前方案…", () => vm.DuplicateProfileCommand.Execute(null), immediateClose: true);
        Add("重命名…", () => vm.RenameProfileCommand.Execute(null), immediateClose: true);
        Options.Children.Add(new Separator());
        Add("删除当前方案", () => vm.DeleteProfileCommand.Execute(null), immediateClose: true).IsEnabled = vm.DeleteProfileCommand.CanExecute(null);

        if (Motion.Enabled)
        {
            MenuSurface.Opacity = 0;
            MenuShift.Y = -8;
        }

        Opened += (_, _) =>
        {
            IsClosing = false;
            MenuSurface.IsHitTestVisible = true;
            if (_chevron is not null) Motion.SetRotateTo(_chevron, 180);
            PlayEnter();
            selected?.Focus();
            selected?.BringIntoView();
        };
        Closed += (_, _) =>
        {
            IsClosing = false;
            if (_chevron is not null) Motion.SetRotateTo(_chevron, 0);
            MenuSurface.BeginAnimation(OpacityProperty, null);
            MenuShift.BeginAnimation(TranslateTransform.YProperty, null);
            window.PreviewMouseDown -= OutsidePress;
            window.Deactivated -= Dismiss;
            window.LocationChanged -= Dismiss;
            window.SizeChanged -= Dismiss;
            window.Closed -= Dismiss;
            anchor.IsVisibleChanged -= AnchorChanged;
        };
        window.PreviewMouseDown += OutsidePress;
        window.Deactivated += Dismiss;
        window.LocationChanged += Dismiss;
        window.SizeChanged += Dismiss;
        window.Closed += Dismiss;
        anchor.IsVisibleChanged += AnchorChanged;
    }

    private void PlayEnter()
    {
        MenuSurface.BeginAnimation(OpacityProperty, null);
        MenuShift.BeginAnimation(TranslateTransform.YProperty, null);
        MenuSurface.Opacity = 1;
        MenuShift.Y = 0;
        if (!Motion.Enabled) return;

        MenuSurface.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(145))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        MenuShift.BeginAnimation(TranslateTransform.YProperty, Motion.Settle(-8, 0, 1.0, 180));
    }

    public void CloseAnimated()
    {
        if (!IsOpen) return;
        if (!Motion.Enabled)
        {
            IsOpen = false;
            return;
        }
        if (IsClosing) return;

        IsClosing = true;
        if (_chevron is not null) Motion.SetRotateTo(_chevron, 0);
        MenuSurface.IsHitTestVisible = false;
        var currentOpacity = MenuSurface.Opacity;
        var currentY = MenuShift.Y;
        MenuSurface.BeginAnimation(OpacityProperty, null);
        MenuShift.BeginAnimation(TranslateTransform.YProperty, null);
        MenuSurface.Opacity = currentOpacity;
        MenuShift.Y = currentY;

        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        var fadeOut = new DoubleAnimation(currentOpacity, 0, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = ease
        };
        fadeOut.Completed += (_, _) =>
        {
            if (IsClosing) IsOpen = false;
        };
        MenuSurface.BeginAnimation(OpacityProperty, fadeOut);
        MenuShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(currentY, -5, TimeSpan.FromMilliseconds(110))
        {
            EasingFunction = ease
        });
    }

    private Button Add(string title, Action action, string? right = null, bool warning = false, bool immediateClose = false)
    {
        var item = CreateOption(title, action, right, warning, immediateClose);
        Options.Children.Add(item);
        return item;
    }

    private Button CreateOption(string title, Action action, string? right = null, bool warning = false, bool immediateClose = false)
    {
        var label = new DockPanel();
        if (right is not null)
        {
            var hint = new TextBlock { Text = right, FontSize = 12, FontWeight = FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, warning ? "WarnBrush" : "TextSecondaryBrush");
            DockPanel.SetDock(hint, Dock.Right);
            label.Children.Add(hint);
        }
        label.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        var item = new Button { Content = label, Style = (Style)Resources["Option"] };
        AutomationProperties.SetName(item, title);
        item.Click += (_, _) =>
        {
            if (immediateClose) IsOpen = false;
            else CloseAnimated();
            _anchor.Focus();
            action();
        };
        return item;
    }

    private void Dismiss(object? sender, EventArgs e) => IsOpen = false;
    private void AnchorChanged(object sender, DependencyPropertyChangedEventArgs e) => IsOpen = false;

    private void OutsidePress(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is Visual inside && Child.IsAncestorOf(inside)) return;
        var onAnchor = e.ChangedButton == MouseButton.Left && (_anchor.IsMouseOver || ReferenceEquals(e.Source, _anchor)
            || e.OriginalSource is Visual target && _anchor.IsAncestorOf(target));
        if (IsClosing)
        {
            // 正在收起时再次点锚点，直接结束旧菜单并放行这次点击重新打开。
            IsOpen = false;
            return;
        }
        // 吞掉锚点上的这次按下，不影响点其他控件（例如导航栏）的原有操作。
        if (onAnchor) e.Handled = true;
        CloseAnimated();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseAnimated();
            _anchor.Focus();
        }
        else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control &&
            Window.GetWindow(_anchor)?.DataContext is ShellViewModel { CurrentPage: ModsPageViewModel } vm)
        {
            CloseAnimated();
            e.Handled = true;
            if (!e.IsRepeat && vm.HasProfileChanges)
                vm.CaptureProfileCommand.Execute(null);
        }
    }

    private static FrameworkElement? FindNamedDescendant(DependencyObject root, string name)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && fe.Name == name)
                return fe;
            if (FindNamedDescendant(child, name) is { } nested)
                return nested;
        }
        return null;
    }
}
