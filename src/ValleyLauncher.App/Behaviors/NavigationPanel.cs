using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValleyLauncher.App.Behaviors;

/// <summary>两组导航共享同一片选中背景。图标和文字始终按原像素位置绘制。</summary>
public sealed class NavigationPanel : Grid
{
    private readonly TranslateTransform _offset = new();
    private readonly Border _selection;
    private readonly Border _rail;
    private ListBoxItem? _current;
    private ListBox[]? _lists;

    public NavigationPanel()
    {
        _rail = new Border { Width = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
        _rail.SetResourceReference(BackgroundProperty, "AccentBrush");
        _selection = new Border { Child = _rail, RenderTransform = _offset, Visibility = Visibility.Hidden };
        _selection.SetResourceReference(BackgroundProperty, "NavPillBrush");
        _selection.SetResourceReference(Border.CornerRadiusProperty, "ItemRadius");
        var layer = new Canvas { IsHitTestVisible = false, Children = { _selection } };
        SetZIndex(layer, -1);
        SetRowSpan(layer, 5);
        Children.Add(layer);
        AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(SelectionChanged), true);
    }

    private static IEnumerable<ListBox> Lists(Panel panel)
    {
        foreach (UIElement child in panel.Children)
        {
            if (child is ListBox list) yield return list;
            else if (child is Panel nested)
                foreach (var item in Lists(nested)) yield return item;
        }
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        _lists ??= Lists(this).ToArray();
        foreach (var list in _lists)
        {
            if (list.SelectedIndex < 0) continue;
            Position(list, animate: false);
            break;
        }
        return result;
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is ListBox list && e.AddedItems.Count > 0)
            Position(list, animate: _current is not null);
    }

    private void Position(ListBox list, bool animate)
    {
        if (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is not ListBoxItem item ||
            item.ActualWidth <= 0 || item.ActualHeight <= 0 || !IsAncestorOf(item)) return;

        var at = item.TranslatePoint(new Point(), this);
        var top = (double)_offset.GetAnimationBaseValue(TranslateTransform.YProperty);
        if (_current == item && Math.Abs(top - at.Y) < .01 && Math.Abs(_offset.X - at.X) < .01
            && _selection.Width == item.ActualWidth && _selection.Height == item.ActualHeight) return;

        var from = _offset.Y; // 快速连点时从屏幕上这一帧接续，不重播上一段。
        var distance = Math.Abs(at.Y - from);
        var journal = item.ActualHeight > 41;
        _selection.Width = item.ActualWidth;
        _selection.Height = item.ActualHeight;
        _rail.Margin = new Thickness(0, journal ? 11 : 9, 0, journal ? 11 : 9);
        _selection.Visibility = Visibility.Visible;
        _offset.X = at.X;
        _offset.Y = at.Y;
        _offset.BeginAnimation(TranslateTransform.YProperty, null);
        _selection.BeginAnimation(OpacityProperty, null);
        _current = item;
        if (!animate || !Motion.Enabled || distance < 1) return;

        // 设置与主导航相距较远，避免整块底色横穿侧栏空白区域。
        var far = distance > item.ActualHeight * 3.5;
        if (far)
        {
            from = at.Y + Math.Sign(from - at.Y) * 14;
            _selection.BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(120))
            {
                FillBehavior = FillBehavior.Stop
            });
        }

        var duration = far ? 175 : (int)Math.Clamp(166 + distance * .32, 182, 222);
        _offset.BeginAnimation(TranslateTransform.YProperty,
            Motion.Settle(from, at.Y, far ? .85 : 1.7, duration), HandoffBehavior.SnapshotAndReplace);
    }
}
