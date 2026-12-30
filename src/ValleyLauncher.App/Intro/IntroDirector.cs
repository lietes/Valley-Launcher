using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.Diagnostics;
using IntroStyle = ValleyLauncher.Core.Theming.IntroStyle;

namespace ValleyLauncher.App.Intro;

// 主窗口保持原有的 WindowChrome。DWM 在显示前隐藏它，首页照常布局。
// 透明窗口使用独立 STA，配置、初扫与首页建树期间星芒仍能按 WPF 的帧节奏呼吸。
internal sealed class IntroDirector : IDisposable
{
    private const int Cloak = 13, ForceDisableTransitions = 3;
    private readonly MainWindow? _replay;
    private readonly double _speed;
    private readonly IntroStyle _style;
    private readonly ScreenArea _area;
    private readonly BitmapSource _fruit;
    private readonly TaskCompletionSource<OpeningWindow?> _loaded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private OpeningWindow? _overlay;
    private MainWindow? _main;
    private bool _cloaked, _disposed, _overlayClosed;
    internal static bool IsPlaying { get; private set; }
    // 仅调试模式下的 F6 使用旧版收尾，便于在相同位置比较。
    internal bool CompareOriginal { get; init; }
    private readonly bool _measure;
    internal string? Measurement { get; private set; }

    internal IntroDirector(bool slow, IntroStyle style, MainWindow? replay=null, bool measure=false)
    {
        _measure=measure;
        _speed=slow ? .34 : 1;
        _style=style;
        _replay=replay;
        _area=ScreenArea.For(replay);
        _fruit=BitmapFrame.Create(new Uri("pack://application:,,,/ValleyLauncher.App;component/Assets/stardrop.png"),
            BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        _fruit.Freeze();
        var worker=new Thread(ShowOverlay) { IsBackground=true, Name="Valley • opening" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        IsPlaying=true;
    }

    private void ShowOverlay()
    {
        try
        {
            var splash=new OpeningWindow(_fruit,_area,_speed,_style,_done,_measure);
            splash.Closed+=(_,_)=>{
                // 只在开场线程读取开场窗。主线程等待 Close 完成后只取生成好的文本。
                if (_measure)
                {
                    var name=_style switch { IntroStyle.Circle=>"圆形",IntroStyle.Paper=>"纸页",_=>"像素" };
                    Measurement=$"{name} · {(_speed<1 ? "慢放" : "常速")} · {splash.Result}";
                }
                _done.TrySetResult();
                // 跳过时可能仍有高刷渲染消息。窗口已关，立即调度退出，不等后台队列空闲。
                if (!splash.Dispatcher.HasShutdownStarted)
                    splash.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
            };
            splash.ContentRendered+=(_,_)=>_loaded.TrySetResult(splash);
            splash.Dispatcher.UnhandledException+=(_,args)=>{
                args.Handled=true;
                Debug.WriteLine(args.Exception);
                _done.TrySetResult();
                _loaded.TrySetResult(null);
                splash.Close();
            };
            splash.Show();
            Dispatcher.Run();
        }
        catch(Exception ex) { Debug.WriteLine(ex); }
        finally { _loaded.TrySetResult(null); _done.TrySetResult(); }
    }

    internal async Task PlayAsync(MainWindow host)
    {
        _main=host;
        try
        {
            _overlay=await _loaded.Task.WaitAsync(TimeSpan.FromSeconds(3));
            if (_overlay is null || _disposed) return;
            host.Closed+=OnClosed;
            if(_replay is null)
            {
                host.ShowActivated=false;
                host.WindowStartupLocation=WindowStartupLocation.Manual;
                host.SourceInitialized+=InitializeHidden;
                host.Show();
                host.SourceInitialized-=InitializeHidden;
                if (!_cloaked) return;
            }
            else
            {
                HideHost();
                if (!_cloaked) return;
            }
            // 首次显示时让主窗先提交初始布局，再临时隐藏控件抓取开场分层。
            await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
            if (_disposed || _done.Task.IsCompleted || !host.IsLoaded) return;
            var scene=IntroScene.Capture(host);
            var overlay=_overlay;
            await overlay.Dispatcher.InvokeAsync(() =>
            {
                if (!CompareOriginal)
                    overlay.PrepareHandoff(() => host.Dispatcher.InvokeAsync(
                        () => RevealBehind(host,overlay,scene), DispatcherPriority.Render));
                overlay.Land(scene);
            });
            await _done.Task.WaitAsync(TimeSpan.FromMilliseconds((IntroCanvas.Rest+IntroCanvas.End)/_speed+2000));
        }
        catch(Exception ex) { Debug.WriteLine(ex); }
        finally
        {
            if(!_disposed)
            {
                if (_replay is null && !host.IsVisible)
                {
                    host.ShowActivated=_overlay==null;
                    host.Show();
                }
                Reveal();
                if (_overlay is { } overlay && !overlay.Dispatcher.HasShutdownStarted)
                {
                    try
                    {
                        // 开场窗还在前台时把焦点直接交给主窗。如果先关开场窗，Windows
                        // 会先激活原来的资源管理器。用户已经切离时绝不能再夺回焦点。
                        if(host.IsVisible && host.WindowState!=WindowState.Minimized &&
                           overlay.Handle!=IntPtr.Zero && GetForegroundWindow()==overlay.Handle)
                            host.Activate();
                        await host.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Loaded);
                        await overlay.Dispatcher.InvokeAsync(()=>{ if (overlay.IsVisible) overlay.Close(); });
                        _overlayClosed = true;
                    }
                    catch(TaskCanceledException) { }
                }
            }
            Dispose();
        }
    }

    private void InitializeHidden(object? sender,EventArgs e)
    {
        if (_main is null) return;
        HideHost();
        _area.Center(_main);
    }

    private void HideHost()
    {
        if (_main is null) return;
        var handle=new WindowInteropHelper(_main).Handle;
        if(handle==IntPtr.Zero)return;
        _cloaked=Attribute(handle,Cloak,true);
        if (_cloaked) Attribute(handle,ForceDisableTransitions,true);
    }

    // 此方法只在主线程执行。不要阻塞动画线程等 DWM，也不要跨线程读 WPF 控件。
    private void RevealBehind(MainWindow host, OpeningWindow overlay, IntroScene scene)
    {
        if (_disposed || !_cloaked || _done.Task.IsCompleted || !host.IsVisible ||
            host.WindowState == WindowState.Minimized || overlay.Dispatcher.HasShutdownStarted) return;
        var handle = new WindowInteropHelper(host).Handle;
        var above = overlay.Handle;
        if (handle == IntPtr.Zero || above == IntPtr.Zero) return;
        // 期间切过屏或改变窗口大小时不能拿过期快照混合。
        if (IntroScene.ScreenPixels((FrameworkElement)host.Content) !=
            new Rect(scene.Origin, new Size(scene.Width, scene.Height))) return;

        // 先让真实窗取得活动态边框，再放回透明层正下方。若用户已经切走，绝不抢焦点。
        if (GetForegroundWindow() == above) host.Activate();
        const uint behind = 0x0001 | 0x0002 | 0x0010 | 0x0200; // NOSIZE | NOMOVE | NOACTIVATE | NOOWNERZORDER
        if (!SetWindowPos(handle,above,0,0,0,0,behind) || !Reveal()) return;
        // 解除 DWM 隐藏不等于 WPF 已重画。等上面触发的整窗渲染提交，再允许动画层淡出。
        host.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && !_done.Task.IsCompleted && !overlay.Dispatcher.HasShutdownStarted)
                overlay.Dispatcher.InvokeAsync(overlay.HostRevealed, DispatcherPriority.Render);
        }, DispatcherPriority.Loaded);
    }

    private bool Reveal()
    {
        if (_main is null || !_cloaked) return false;
        var handle=new WindowInteropHelper(_main).Handle;
        if(handle!=IntPtr.Zero)
        {
            if(!Attribute(handle,Cloak,false)) return false;
            Attribute(handle,ForceDisableTransitions,false);
        }
        _cloaked=false;
        if (handle != IntPtr.Zero && _main.IsVisible && _main.WindowState != WindowState.Minimized)
        {
            // 开场截图前后只改了几个区域的透明度。冷启动时若只补绘这些区域，
            // 标题栏和导航外边距可能留空。正常交接与跳过都在此请求一次完整客户区重绘。
            _main.InvalidateVisual();
            if (_main.Content is UIElement root) root.InvalidateVisual();
            const uint invalidate = 0x0001, updateNow = 0x0100;
            RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, invalidate | updateNow);
        }
        return handle!=IntPtr.Zero;
    }

    internal void Skip() => _done.TrySetResult();
    private void OnClosed(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (_disposed)return;
        _disposed=true;
        _done.TrySetResult();
        if (_main!=null)
        {
            _main.Closed-=OnClosed;
            _main.SourceInitialized-=InitializeHidden;
        }
        Reveal();
        if (!_overlayClosed)
        {
            if (_loaded.Task.IsCompletedSuccessfully) CloseOverlay(_loaded.Task.Result);
            else _ = _loaded.Task.ContinueWith(t => CloseOverlay(t.Result), TaskScheduler.Default);
        }
        _overlay=null;
        IsPlaying=false;
    }

    private static void CloseOverlay(OpeningWindow? window)
    {
        if (window!=null && !window.Dispatcher.HasShutdownStarted)
            window.Dispatcher.InvokeAsync(()=>{if(window.IsVisible)window.Close();});
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle,int id,ref int value,int bytes);
    private static bool Attribute(IntPtr handle,int id,bool active)
    {
        int n=active?1:0;
        return DwmSetWindowAttribute(handle,id,ref n,4)>=0;
    }

    // WPF 的布局单位为 DIP，Win32 返回的是物理像素。以鼠标所在显示器为初始屏。
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left,Top,Right,Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Screen,Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Cursor { public int X,Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Cursor cursor);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Cursor point,uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    private readonly record struct ScreenArea(NativeRect Screen,NativeRect Work)
    {
        public static ScreenArea For(Window? host)
        {
            GetCursorPos(out var cursor);
            var monitor=host==null?MonitorFromPoint(cursor,2):MonitorFromWindow(new WindowInteropHelper(host).Handle,2);
            var info=new MonitorInfo { Size=Marshal.SizeOf<MonitorInfo>() };
            if(!GetMonitorInfoW(monitor,ref info))throw new InvalidOperationException("未能获取显示器范围");
            return new ScreenArea(info.Screen,info.Work);
        }

        public void Center(MainWindow host)
        {
            var hwnd=new WindowInteropHelper(host).Handle;
            var work=Work;
            int width=work.Right-work.Left,height=work.Bottom-work.Top;
            SetWindowPos(hwnd,IntPtr.Zero,work.Left,work.Top,width,height,0x14);
            double scale=GetDpiForWindow(hwnd)/96d;
            if(scale<=0)scale=1;
            int w=Math.Min((int)Math.Round(1360*scale),width-24);
            int h=Math.Min((int)Math.Round(860*scale),height-24);
            host.MinWidth=Math.Min(host.MinWidth,w/scale);
            host.MinHeight=Math.Min(host.MinHeight,h/scale);
            host.Width=w/scale;
            host.Height=h/scale;
            SetWindowPos(hwnd,IntPtr.Zero,work.Left+(width-w)/2,work.Top+(height-h)/2,w,h,0x14);
        }
    }

    private sealed class OpeningWindow : Window
    {
        private readonly IntroCanvas _canvas;
        private readonly TaskCompletionSource _finished;
        private readonly Stopwatch _watch=new();
        private readonly TranslateTransform _pace=new();
        private readonly double _speed;
        private readonly ScreenArea _area;
        private double _release=double.PositiveInfinity;
        private TimeSpan _last;
        private bool _running;
        private Action? _request;
        private double _nativeAt = double.PositiveInfinity;
        private double _lastPaint = double.NegativeInfinity;
        private readonly FrameStatistics? _stats;
        public string? Result { get; private set; }

        public IntPtr Handle { get; private set; }

        public OpeningWindow(BitmapSource fruit,ScreenArea area,double speed,IntroStyle style,TaskCompletionSource finished,bool measure)
        {
            if (measure) _stats = new();
            _speed=speed;
            _area=area;
            _finished=finished;
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            AllowsTransparency=true;
            ShowInTaskbar=false;
            Background=Brushes.Transparent;
            WindowStartupLocation=WindowStartupLocation.Manual;
            var screen=area.Screen;
            var start=new Point((screen.Right-screen.Left)*.5,(screen.Bottom-screen.Top)*.5);
            var dpi=VisualTreeHelper.GetDpi(this);
            _canvas=new IntroCanvas(fruit,start,dpi.DpiScaleX,style);
            Content=_canvas;
            SourceInitialized+=(_,_)=>{
                var hwnd=Handle=new WindowInteropHelper(this).Handle;
                Attribute(hwnd,ForceDisableTransitions,true);
                SetWindowPos(hwnd,IntPtr.Zero,screen.Left,screen.Top,screen.Right-screen.Left,screen.Bottom-screen.Top,0x14);
            };
            Loaded+=(_,_)=>{
                var pulse=new DoubleAnimation(0,1,TimeSpan.FromSeconds(1))
                {
                    RepeatBehavior=RepeatBehavior.Forever,FillBehavior=FillBehavior.Stop
                };
                Timeline.SetDesiredFrameRate(pulse,Motion.TargetFrameRate);
                _pace.BeginAnimation(TranslateTransform.XProperty,pulse);
                _watch.Start();
                _running=true;
                CompositionTarget.Rendering+=Tick;
            };
            // 包括早按 Esc 在内，所有退出路径都由主窗接棒后再销毁开场窗。
            PreviewKeyDown+=(_,e)=>{ if(e.Key==Key.Escape){ e.Handled=true; _finished.TrySetResult(); } };
            MouseLeftButtonDown+=(_,_)=>_finished.TrySetResult();
            Closed+=(_,_)=>{Stop(false);Content=null;};
        }

        public void Land(IntroScene scene)
        {
            if(!_running)return;
            var location=scene.Origin;
            // 主窗和动画窗可能处在高 DPI 或非主显示器上，取两个客户区的真实屏幕原点。
            var zero = _canvas.PointToScreen(new Point());
            location.Offset(-zero.X,-zero.Y);
            _canvas.SmoothHandoff = _request != null;
            _canvas.Compose(scene,location);
            _release=Math.Max(IntroCanvas.Rest,_watch.Elapsed.TotalMilliseconds*_speed);
        }

        public void PrepareHandoff(Action request) => _request = request;

        public void HostRevealed()
        {
            if (!_running || _finished.Task.IsCompleted) return;
            _nativeAt = _watch.Elapsed.TotalMilliseconds * _speed - _release;
        }

        private void Tick(object? sender,EventArgs e)
        {
            if(e is RenderingEventArgs frame)
            {
                if(frame.RenderingTime==_last)return;
                _last=frame.RenderingTime;
            }
            var elapsed=_watch.Elapsed.TotalMilliseconds;
            _stats?.Sample(elapsed);
            var ms=elapsed*_speed;
            var time = ms - _release;
            if (time >= IntroCanvas.RequestReveal && _request is { } request)
            {
                _request = null;
                // 去掉临时阴影的绘制命令先提交，随后才让 DWM 绘制真实阴影。
                _canvas.NativeFrameVisible = true;
                Dispatcher.InvokeAsync(request, DispatcherPriority.Loaded);
            }
            // 真实窗口确认显示后，给系统至少 40 毫秒合成时间再逐渐移走位图。
            // 慢放与常速都按动画进度，回执延迟时保持不透明，不闪出桌面。
            double paint = _canvas.SmoothHandoff ? Math.Min(ms,_release+IntroCanvas.Settle) : ms;
            if (paint != _lastPaint)
            {
                _canvas.SetTime(paint,_release);
                _lastPaint = paint;
            }
            double start = Math.Max(IntroCanvas.Settle,_nativeAt + 40 * _speed);
            if (time >= start)
            {
                double t = Math.Clamp((time-start)/(IntroCanvas.FadeEnd-IntroCanvas.Settle),0,1);
                _canvas.Opacity = 1 - t*t*(3 - 2*t);
            }
            double end = double.IsFinite(start)
                ? Math.Max(IntroCanvas.End,start+IntroCanvas.End-IntroCanvas.Settle)
                : IntroCanvas.End;
            if(time>=end)
            {
                Stop(true);
                _finished.TrySetResult();
            }
        }
        private void Stop(bool completed)
        {
            if(!_running)return;
            _running=false;
            _request=null;
            CompositionTarget.Rendering-=Tick;
            _pace.BeginAnimation(TranslateTransform.XProperty,null);
            _watch.Stop();
            if (_stats != null)
            {
                var status = !completed ? "提前结束" : !_canvas.SmoothHandoff ? "旧版收尾"
                    : double.IsFinite(_nativeAt) ? "平滑交接" : "直接交接";
                Result = $"{status} · {_watch.ElapsedMilliseconds} ms\n{_stats.Summary}";
            }
        }
    }
}
