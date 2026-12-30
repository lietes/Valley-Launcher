using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ValleyLauncher.App.Behaviors;

/// <summary>切换筛选条件或换页时作用于整个可视区，不为滚动中的每一行创建动画。</summary>
internal sealed class ListExit(FrameworkElement surface, TranslateTransform shift)
{
    private int _sequence;

    internal void Reset()
    {
        ++_sequence;
        surface.BeginAnimation(UIElement.OpacityProperty, null);
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        surface.IsHitTestVisible = true;
    }

    internal async Task<bool> PlayAsync(CancellationToken token = default, int ms = 105)
    {
        if (!Motion.Enabled || !surface.IsVisible || !surface.IsLoaded || token.IsCancellationRequested)
        {
            Reset();
            return !token.IsCancellationRequested;
        }

        var seq = ++_sequence;
        surface.IsHitTestVisible = false;
        var duration = TimeSpan.FromMilliseconds(ms);
        var ease = new QuadraticEase { EasingMode = EasingMode.EaseIn };
        surface.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, duration) { EasingFunction = ease });
        shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-13, duration) { EasingFunction = ease });
        try
        {
            await Task.Delay(duration, token);
            return seq == _sequence && !token.IsCancellationRequested;
        }
        catch (OperationCanceledException) { return false; }
        finally { if (seq == _sequence) Reset(); }
    }
}
