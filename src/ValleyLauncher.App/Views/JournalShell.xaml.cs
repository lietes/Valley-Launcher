using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ValleyLauncher.App.Views;

public partial class JournalShell : UserControl
{
    /// <summary>走路帧：原版 White Chicken.xnb 第 2 行的 4 帧右向行走。</summary>
    private static readonly BitmapImage[] WalkFrames = LoadWalkFrames();

    private const int WalkTickMilliseconds = 130;
    private const int WalkTicks = 15; // 15 × 130ms ≈ 2s，走完回静止帧

    private DispatcherTimer? _walkTimer;
    private ImageSource? _idleSource;
    private int _walkFrame;
    private int _walkTicksLeft;

    public JournalShell() => InitializeComponent();

    private static BitmapImage[] LoadWalkFrames()
    {
        var frames = new BitmapImage[4];
        for (var i = 0; i < frames.Length; i++)
        {
            var frame = new BitmapImage();
            frame.BeginInit();
            frame.UriSource = new Uri(
                $"pack://application:,,,/ValleyLauncher.App;component/Assets/chicken-walk-{i}.png",
                UriKind.Absolute);
            frame.CacheOption = BitmapCacheOption.OnLoad;
            frame.EndInit();
            frame.Freeze();
            frames[i] = frame;
        }

        return frames;
    }

    /// <summary>
    /// 点小鸡：原地播放约 2 秒走路循环，然后回到静止帧。
    /// 只换帧、不移动控件，符合"在原地不动循环走路"。
    /// </summary>
    private void OnChickenClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;

        _walkTimer ??= CreateWalkTimer();
        _idleSource ??= ChickenImage.Source;
        _walkTicksLeft = WalkTicks;
        _walkFrame = 0;
        ChickenImage.Source = WalkFrames[0];
        _walkTimer.Stop();
        _walkTimer.Start();
    }

    private DispatcherTimer CreateWalkTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(WalkTickMilliseconds),
        };

        timer.Tick += (_, _) =>
        {
            if (--_walkTicksLeft <= 0)
            {
                timer.Stop();
                _walkFrame = 0;
                ChickenImage.Source = _idleSource ?? WalkFrames[0];
                return;
            }

            _walkFrame = (_walkFrame + 1) % WalkFrames.Length;
            ChickenImage.Source = WalkFrames[_walkFrame];
        };

        return timer;
    }

    private void OnProfileClick(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow window)
            window.OpenProfileMenu((FrameworkElement)sender);
    }

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window) window.WindowState = WindowState.Minimized;
    }

    private void OnMaximize(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } window)
            window.WindowState = window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}
