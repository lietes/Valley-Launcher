using System.ComponentModel;
using System.Diagnostics;
using RuntimeInformation = System.Runtime.InteropServices.RuntimeInformation;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.App.Views;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App.Diagnostics;

/// <summary>调试工具只跟随当前主窗。只有用户主动开启监测且主窗在前台时才订阅渲染事件。</summary>
internal sealed class LauncherDiagnostics
{
    private readonly MainWindow _window;
    private readonly ShellViewModel _shell;
    private readonly SettingsPageViewModel _settings;
    private FrameStatistics _total = new(), _recent = new(), _wheel = new();
    private string? _worstPage;
    private long _lastWheel;
    private string? _lastIntro, _previousIntro;
    private TimeSpan _readyTime;
    private TimeSpan? _lastRender;
    private long _lastUpdate;
    private bool _suspended, _listening, _closed;

    public LauncherDiagnostics(MainWindow window, ShellViewModel shell)
    {
        _window = window;
        _shell = shell;
        _settings = shell.SettingsPage;
        _settings.PropertyChanged += OnSettingChanged;
        window.Activated += UpdateSampling;
        window.Deactivated += UpdateSampling;
        window.StateChanged += UpdateSampling;
        window.Closed += (_, _) =>
        {
            _closed = true;
            _settings.PropertyChanged -= OnSettingChanged;
            window.Activated -= UpdateSampling;
            window.Deactivated -= UpdateSampling;
            window.StateChanged -= UpdateSampling;
            Clear();
        };
    }

    public void SetReadyTime(TimeSpan elapsed) => _readyTime = elapsed;

    public void RecordIntro(string? result)
    {
        if (result is null || !_settings.DebugMode || _closed) return;
        _previousIntro = _lastIntro;
        _lastIntro = result;
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(_settings.DebugMode) && !_settings.DebugMode) Clear();
    }

    private void Clear()
    {
        _settings.MeasuringFrames = false;
        UpdateSampling();
        _lastIntro = _previousIntro = null;
        Reset();
    }

    public void Reset()
    {
        _total = new();
        _wheel = new();
        _worstPage = null;
        RestartInterval();
        if (_settings.MeasuringFrames && !_suspended)
            _settings.PerformanceText = "WPF  ·  等待采样  ·  F3 停止";
    }

    private void RestartInterval()
    {
        _recent = new();
        _lastRender = null;
        _lastWheel = 0;
        _wheel.Pause();
        _lastUpdate = Stopwatch.GetTimestamp();
        _total.Pause();
    }

    public void ToggleMonitor()
    {
        if (!_settings.DebugMode || _closed) return;
        _settings.MeasuringFrames = !_settings.MeasuringFrames;
        // 停止后保留本次数据，方便在 F12 中复核。下次开始重新计数。
        if (_settings.MeasuringFrames) Reset();
        UpdateSampling();
    }

    public void Suspend() { _suspended = true; UpdateSampling(); }
    public void Resume() { _suspended = false; UpdateSampling(); }

    private void UpdateSampling(object? sender = null, EventArgs? args = null)
    {
        bool show = !_closed && _settings.DebugMode && _settings.MeasuringFrames && !_suspended;
        bool listen = show && _window.IsActive && _window.WindowState != WindowState.Minimized;
        if (!show) _settings.PerformanceText = "";
        else if (!listen) _settings.PerformanceText = "WPF  ·  已暂停";
        if (listen == _listening) return;
        _listening = listen;
        if (listen)
        {
            RestartInterval();
            _settings.PerformanceText = "WPF  ·  等待采样  ·  F3 停止";
            _window.PreviewMouseWheel += OnWheel;
            CompositionTarget.Rendering += OnRendering;
        }
        else
        {
            _window.PreviewMouseWheel -= OnWheel;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    // 只观察输入，不接管滚轮，也不修改 SmoothScroll 的动画时钟。
    // 对独立的滚动段断开计时，静止、切后台和预览开场期间的间隔不纳入滚动样本。
    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Delta == 0) return;
        long now = Stopwatch.GetTimestamp();
        if (!InWheelWindow(now)) _wheel.Pause();
        _lastWheel = now;
    }

    private bool InWheelWindow(long now) => _lastWheel != 0 &&
        Stopwatch.GetElapsedTime(_lastWheel, now).TotalMilliseconds <= 500;

    private string CurrentPage() => _shell.CurrentPage switch
    {
        DiscoverPageViewModel { IsDetailVisible: true } => "发现模组详情",
        ManagementPageViewModel { ShowingOverview: true } => "管理概览",
        ManagementPageViewModel { ShowingSaves: true } => "存档",
        ManagementPageViewModel { Mods.HasActiveModInfo: true } => "本地模组详情",
        ManagementPageViewModel { Mods.IsMissingModsVisible: true } => "方案缺失列表",
        ManagementPageViewModel => "我的模组",
        _ => _shell.CurrentPage.NavTitle
    };

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!_listening || e is not RenderingEventArgs frame || frame.RenderingTime == _lastRender) return;
        _lastRender = frame.RenderingTime;
        var now = Stopwatch.GetTimestamp();
        double ms = now * (1000d / Stopwatch.Frequency);
        _recent.Sample(ms);
        var rolling = InWheelWindow(now);
        if (rolling) _wheel.Sample(ms);
        if (_total.Sample(ms)) _worstPage = CurrentPage() + (rolling ? " · 滚轮后" : "");
        if (!_recent.HasSamples || Stopwatch.GetElapsedTime(_lastUpdate, now).TotalMilliseconds < 500) return;
        // 每半秒才更新一次标题栏，不在每帧格式化字符串或读取进程信息。
        _settings.PerformanceText = $"WPF   {_recent.Fps:0} FPS    ·    最长 {_total.WorstMs:0.0} ms    ·    慢帧 {_total.SlowFrames}    ·    {Environment.WorkingSet / 1048576} MB";
        _lastUpdate = now;
        _recent = new();
        _recent.Sample(ms);
    }

    public void ShowReport()
    {
        if (!_settings.DebugMode || _closed) return;
        var report = new DiagnosticWindow(Report()) { Owner = _window };
        report.ShowDialog();
    }

    // 白名单拼装，不读取账号、密钥、路径、方案名、日志正文或下载链接。
    private static string VersionText(string? input) =>
        Version.TryParse(input, out var value) ? value.ToString() : "未知";

    internal string Report()
    {
        var mods = _shell.ModsPage;
        var game = _settings.Game;
        var scale = VisualTreeHelper.GetDpi(_window);
        var intro = (IntroStyle)_settings.StartupIntroIndex;
        var mode = _settings.MeasuringFrames ? "监测中" : _total.HasSamples ? "已停止" : "未开启";
        var version = typeof(App).Assembly.GetName().Version;
        var style = intro switch { IntroStyle.Pixel => "像素", IntroStyle.Paper => "纸页", IntroStyle.Circle => "圆形", _ => "关闭" };
        var smapi = game.HasSmapi ? VersionText(game.SmapiVersion) : "未检测到";
        var theme = (AppearanceMode)_settings.ThemeIndex switch { AppearanceMode.Light => "浅色", AppearanceMode.Dark => "深色", _ => "跟随系统" };
        var palette = _settings.PaletteOptions.FirstOrDefault(p => (int)p.Kind == _settings.PaletteIndex)?.Label;
        var backdrop = (BackgroundMode)_settings.BackgroundIndex == BackgroundMode.Image ? "游戏背景" : "纯色";
        var screen = CurrentPage();
        return $"""
            ValleyKit {version}   ·   {DateTime.Now:yyyy-MM-dd HH:mm:ss}
            Windows {Environment.OSVersion.Version}   ·   {RuntimeInformation.ProcessArchitecture}   ·   {RuntimeInformation.FrameworkDescription}

            窗口与渲染
            {screen}   ·   {_window.ActualWidth * scale.DpiScaleX:0} × {_window.ActualHeight * scale.DpiScaleY:0} px   ·   缩放 {scale.DpiScaleX:P0}   ·   {(_window.WindowState == WindowState.Maximized ? "最大化" : "窗口")}
            {(_shell.IsJournalLayout ? "默认" : "纸页")}布局   ·   {palette}   ·   {theme}   ·   {backdrop}
            WPF Tier {RenderCapability.Tier >> 16}   ·   动画目标 {Motion.TargetFrameRate} FPS   ·   工作集 {Environment.WorkingSet / 1048576} MB

            主窗口   ·   {mode}
            {_total.Summary}
            最长间隔所在页面   {(_worstPage ?? "暂无采样")}
            滚轮后 0.5 秒   {_wheel.Summary}
            WPF 渲染回调间隔超过 33.3 ms 记为一次慢帧。

            启动与动画
            启动至首页就绪 {_readyTime.TotalMilliseconds:0} ms（含开场）   ·   启动动画 {style}   ·   系统动效{(Motion.Enabled ? "开启" : "关闭")}
            最近   {(_lastIntro ?? "本次会话暂无动画采样")}
            {(_previousIntro == null ? "" : "上次   " + _previousIntro + "\n")}
            游戏与模组
            星露谷 {(game.IsValid ? VersionText(game.GameVersion) : "未检测到")}   ·   SMAPI {smapi}
            模组 {mods.TotalLabel}   ·   已启用 {mods.EnabledLabel}   ·   问题 {mods.IssueLabel}   ·   方案缺失 {mods.MissingProfileModCount}
            下载队列 {_shell.TasksPage.Downloads.Count}   ·   nxm 接管设置{(_settings.NxmProtocolEnabled ? "开启" : "关闭")}
            """;
    }
}
