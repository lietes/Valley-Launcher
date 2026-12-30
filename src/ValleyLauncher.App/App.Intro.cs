using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ValleyLauncher.App.Behaviors;
using ValleyLauncher.App.Diagnostics;
using ValleyLauncher.App.Intro;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Theming;

namespace ValleyLauncher.App;

public partial class App
{
    private IntroDirector? _intro;
    private bool _replaying;
    private LauncherDiagnostics? _diagnostics;

    private void StartStartupIntro(string[] args, IntroStyle selected, bool debug)
    {
        // 关闭时不创建开场窗口。命令行覆盖只影响本次启动，不写回设置。
        if (selected == IntroStyle.Off || !Motion.Enabled || args.Contains("--skip")) return;
        var style = args.Contains("--paper") ? IntroStyle.Paper :
            args.Contains("--pixel") ? IntroStyle.Pixel :
            args.Contains("--circle") ? IntroStyle.Circle : selected;
        StartIntro(args.Contains("--slow"), style, measure: debug);
    }

    private void AttachIntroControls(MainWindow window, ShellViewModel shell)
    {
        var diagnostics = _diagnostics = new LauncherDiagnostics(window, shell);
        shell.SettingsPage.DiagnosticReport = diagnostics.Report;
        shell.SettingsPage.IntroPreviewRequested += async style =>
            await ReplayAsync(window, shell, style, returnToSettings: true);
        shell.SettingsPage.DebugKeyRequested += key => TryDebugKey(key, fromSettings: true);
        window.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Key.Escape && _intro != null)
            {
                key.Handled = true;
                _intro.Skip();
                return;
            }
            if (!key.IsRepeat && TryDebugKey(key.Key, fromSettings: false)) key.Handled = true;
        };

        bool TryDebugKey(Key key, bool fromSettings)
        {
            if (!shell.SettingsPage.DebugMode || !_started || _replaying || _intro != null) return false;
            if (key is Key.F3 or Key.F4 or Key.F12)
            {
                if (!fromSettings && Keyboard.Modifiers != ModifierKeys.None) return false;
                if (key == Key.F3) diagnostics.ToggleMonitor();
                if (key == Key.F4) diagnostics.Reset();
                if (key == Key.F12) diagnostics.ShowReport();
                return true;
            }
            if (key is not (Key.F5 or Key.F6 or Key.F7 or Key.F8 or Key.F9) ||
                Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift) || !Motion.Enabled)
                return false;
            var style = key switch
            {
                Key.F5 or Key.F6 => (IntroStyle)shell.SettingsPage.StartupIntroIndex,
                Key.F7 => IntroStyle.Circle,
                Key.F8 => IntroStyle.Paper,
                _ => IntroStyle.Pixel
            };
            if (style == IntroStyle.Off) return false;
            _ = ReplayAsync(window, shell, style, returnToSettings: fromSettings, compare: key == Key.F6);
            return true;
        }
    }

    private async Task ReplayAsync(MainWindow window, ShellViewModel shell, IntroStyle style, bool returnToSettings, bool compare = false)
    {
        if (!_started || _replaying || style == IntroStyle.Off || !Motion.Enabled || !window.IsVisible)
            return;
        _replaying = true;
        bool slow = shell.SettingsPage.DebugMode && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        try
        {
            if (shell.CurrentPage != shell.HomePage)
            {
                shell.CurrentPage = shell.HomePage;
                await Task.Delay(360);
            }
            if (!window.IsVisible || window.WindowState == WindowState.Minimized || shell.CurrentPage != shell.HomePage)
                return;
            window.FindHomeScroll()?.ScrollToTop();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            if (!window.IsVisible || shell.CurrentPage != shell.HomePage) return;
            _diagnostics?.Suspend();
            StartIntro(slow, style, window, compare, shell.SettingsPage.DebugMode);
            await PresentAsync(window);
        }
        finally
        {
            _replaying = false;
            _diagnostics?.Resume();
            // 收到下载链接等操作已切走时，不抢回设置页。
            if (returnToSettings && window.IsVisible && shell.CurrentPage == shell.HomePage)
                shell.CurrentPage = shell.SettingsPage;
        }
    }

    private void StartIntro(bool slow, IntroStyle style, MainWindow? replay = null, bool compare = false, bool measure = false)
    {
        try { _intro = new IntroDirector(slow, style, replay, measure) { CompareOriginal = compare }; }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }

    private async Task PresentAsync(MainWindow window)
    {
        if (_intro is null)
        {
            if (!window.IsVisible) window.Show();
            return;
        }
        try { await _intro.PlayAsync(window); }
        finally
        {
            _diagnostics?.RecordIntro(_intro.Measurement);
            _intro.Dispose();
            _intro = null;
        }
    }
}
