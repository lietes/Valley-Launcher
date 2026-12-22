using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValleyLauncher.App.Behaviors;

/// <summary>分段控件的滑动胶囊背景：随选中项平滑横移并过渡宽度，文字始终保持清晰整像素位置。</summary>
public sealed class SegmentedPanel : Grid
{
    public static readonly DependencyProperty PillBackgroundProperty = DependencyProperty.Register(
        nameof(PillBackground), typeof(Brush), typeof(SegmentedPanel),
        new PropertyMetadata(null, (d, e) => ((SegmentedPanel)d)._pill.Background = e.NewValue as Brush));

    public static readonly DependencyProperty PillCornerRadiusProperty = DependencyProperty.Register(
        nameof(PillCornerRadius), typeof(CornerRadius), typeof(SegmentedPanel),
        new PropertyMetadata(new CornerRadius(6), (d, e) => ((SegmentedPanel)d)._pill.CornerRadius = (CornerRadius)e.NewValue));

    public Brush? PillBackground
    {
        get => (Brush?)GetValue(PillBackgroundProperty);
        set => SetValue(PillBackgroundProperty, value);
    }

    public CornerRadius PillCornerRadius
    {
        get => (CornerRadius)GetValue(PillCornerRadiusProperty);
        set => SetValue(PillCornerRadiusProperty, value);
    }

    private readonly TranslateTransform _offset = new();
    private readonly Border _pill;
    private ListBox? _list;
    private ListBoxItem? _current;
    private bool _pendingAnimate;

    public SegmentedPanel()
    {
        _pill = new Border
        {
            CornerRadius = new CornerRadius(6),
            RenderTransform = _offset,
            Visibility = Visibility.Hidden
        };
        var layer = new Canvas { IsHitTestVisible = false, Children = { _pill } };
        SetZIndex(layer, -1);
        Children.Add(layer);

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_list is not null)
            _list.SelectionChanged -= OnSelectionChanged;

        _list = TemplatedParent as ListBox;
        _current = null;
        _pendingAnimate = false;

        if (_list is not null)
            _list.SelectionChanged += OnSelectionChanged;

        InvalidateArrange();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_list is not null)
        {
            _list.SelectionChanged -= OnSelectionChanged;
            _list = null;
        }
        _current = null;
        _pendingAnimate = false;
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _pill.BeginAnimation(WidthProperty, null);
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_list is null) return;
        if (_list.SelectedIndex < 0)
        {
            _current = null;
            _pendingAnimate = false;
            _offset.BeginAnimation(TranslateTransform.XProperty, null);
            _pill.BeginAnimation(WidthProperty, null);
            _pill.Visibility = Visibility.Hidden;
            return;
        }

        if (e.AddedItems.Count > 0)
        {
            _pendingAnimate = _current is not null;
            InvalidateArrange();
        }
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        var animate = _pendingAnimate;
        _pendingAnimate = false;
        Position(animate);
        return result;
    }

    private void Position(bool animate)
    {
        var list = _list ?? TemplatedParent as ListBox;
        if (list is null || list.SelectedIndex < 0)
        {
            _current = null;
            _pill.Visibility = Visibility.Hidden;
            return;
        }

        if (list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) is not ListBoxItem item ||
            item.ActualWidth <= 0 || item.ActualHeight <= 0 || !IsAncestorOf(item))
            return;

        var at = item.TranslatePoint(new Point(), this);
        var baseX = (double)_offset.GetAnimationBaseValue(TranslateTransform.XProperty);
        var baseW = (double)_pill.GetAnimationBaseValue(WidthProperty);

        if (_current == item &&
            Math.Abs(baseX - at.X) < .01 &&
            Math.Abs(_offset.Y - at.Y) < .01 &&
            !double.IsNaN(baseW) && Math.Abs(baseW - item.ActualWidth) < .01 &&
            Math.Abs(_pill.Height - item.ActualHeight) < .01)
            return;

        var fromX = _offset.X;
        var fromW = !double.IsNaN(_pill.Width) && _pill.Width > 0 ? _pill.Width : item.ActualWidth;
        var distance = Math.Abs(at.X - fromX);
        var widthDelta = Math.Abs(item.ActualWidth - fromW);

        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _pill.BeginAnimation(WidthProperty, null);

        _offset.X = at.X;
        _offset.Y = at.Y;
        _pill.Width = item.ActualWidth;
        _pill.Height = item.ActualHeight;
        _pill.Visibility = Visibility.Visible;
        _current = item;

        if (!animate || !IsLoaded || !Motion.Enabled || (distance < 1 && widthDelta < 1))
            return;

        var duration = (int)Math.Clamp(165 + distance * .22, 175, 225);
        if (distance >= 1)
        {
            _offset.BeginAnimation(TranslateTransform.XProperty,
                Motion.Settle(fromX, at.X, 1.2, duration), HandoffBehavior.SnapshotAndReplace);
        }
        if (widthDelta >= 1)
        {
            _pill.BeginAnimation(WidthProperty, new DoubleAnimation(fromW, item.ActualWidth, TimeSpan.FromMilliseconds(duration))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            }, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
