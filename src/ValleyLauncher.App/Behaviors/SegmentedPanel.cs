using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValleyLauncher.App.Behaviors;

/// <summary>分段控件的滑动胶囊背景：使用纯 GPU Transform 同步滑移与缩放，零布局重排，144Hz 满帧跟手。</summary>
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

    private readonly ScaleTransform _scale = new(1, 1);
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
            RenderTransformOrigin = new Point(0, 0.5),
            RenderTransform = new TransformGroup { Children = { _scale, _offset } },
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
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _scale.ScaleX = 1;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_list is null) return;
        if (_list.SelectedIndex < 0)
        {
            _current = null;
            _pendingAnimate = false;
            _offset.BeginAnimation(TranslateTransform.XProperty, null);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _scale.ScaleX = 1;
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

        if (_current == item &&
            Math.Abs(baseX - at.X) < .01 &&
            Math.Abs(_offset.Y - at.Y) < .01 &&
            Math.Abs(_pill.Width - item.ActualWidth) < .01 &&
            Math.Abs(_pill.Height - item.ActualHeight) < .01)
            return;

        var fromX = _offset.X;
        var liveW = !double.IsNaN(_pill.Width) && _pill.Width > 0 ? _pill.Width * _scale.ScaleX : item.ActualWidth;
        var distance = Math.Abs(at.X - fromX);
        var widthDelta = Math.Abs(item.ActualWidth - liveW);

        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);

        _offset.X = at.X;
        _offset.Y = at.Y;
        _scale.ScaleX = 1;
        _pill.Width = item.ActualWidth;
        _pill.Height = item.ActualHeight;
        _pill.Visibility = Visibility.Visible;
        _current = item;

        if (!animate || !IsLoaded || !Motion.Enabled || (distance < 1 && widthDelta < 1))
            return;

        var duration = (int)Math.Clamp(175 + distance * .24, 185, 240);
        if (distance >= 1)
        {
            _offset.BeginAnimation(TranslateTransform.XProperty,
                Motion.Settle(fromX, at.X, 1.4, duration), HandoffBehavior.SnapshotAndReplace);
        }
        if (widthDelta >= 1 && item.ActualWidth > 0)
        {
            var fromScale = Math.Clamp(liveW / item.ActualWidth, 0.35, 3.0);
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(fromScale, 1.0, TimeSpan.FromMilliseconds(duration))
            {
                FillBehavior = FillBehavior.Stop,
                EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut }
            }, HandoffBehavior.SnapshotAndReplace);
        }
    }
}
