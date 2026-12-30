using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using ValleyLauncher.App.Behaviors;

namespace ValleyLauncher.App.Views;

public partial class ExperimentalSettings : UserControl
{
    private long _lastClosedTick;

    public ExperimentalSettings()
    {
        InitializeComponent();
    }

    private void OnReqNotesInfoClick(object sender, RoutedEventArgs e)
    {
        if (ReqNotesInfoPopup.IsOpen)
        {
            ReqNotesInfoPopup.IsOpen = false;
            return;
        }

        // StaysOpen=False 在点击按钮瞬间会先关闭弹窗，避免紧接着的 Click 立刻重新打开。
        if (Environment.TickCount64 - _lastClosedTick < 180)
        {
            return;
        }

        ReqNotesInfoPopup.IsOpen = true;
    }

    private void OnInfoPopupOpened(object? sender, EventArgs e)
    {
        ReqNotesInfoHost.BeginAnimation(OpacityProperty, null);
        ReqNotesInfoTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty, null);

        if (!Motion.Enabled)
        {
            ReqNotesInfoHost.Opacity = 1;
            ReqNotesInfoTranslate.Y = 0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ReqNotesInfoHost.Opacity = 0;
        ReqNotesInfoTranslate.Y = -5;
        ReqNotesInfoHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)) { EasingFunction = ease });
        ReqNotesInfoTranslate.BeginAnimation(System.Windows.Media.TranslateTransform.YProperty,
            new DoubleAnimation(-5, 0, TimeSpan.FromMilliseconds(165)) { EasingFunction = ease });
    }

    private void OnInfoPopupClosed(object? sender, EventArgs e)
    {
        _lastClosedTick = Environment.TickCount64;
    }

    private void OnInfoPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ReqNotesInfoPopup.IsOpen)
        {
            ReqNotesInfoPopup.IsOpen = false;
            e.Handled = true;
        }
    }
}
