using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using ValleyLauncher.App.Nexus;
using ValleyLauncher.App.Theme;
using ValleyLauncher.App.ViewModels;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Nexus;
using ValleyLauncher.Infrastructure.Game;
using ValleyLauncher.Infrastructure.Mods;
using ValleyLauncher.Infrastructure.Profiles;
using ValleyLauncher.Infrastructure.Storage;

namespace ValleyLauncher.App;

public partial class App : Application
{
    private NexusServices? _nexus;
    private InstanceBridge? _bridge;
    private bool _started;
    private static int _fatalHandled;

    protected override async void OnStartup(StartupEventArgs e)
    {
        long startedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        Behaviors.Motion.InitializeFrameRate();
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            _intro?.Dispose();
            Fatal(args.Exception);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Fatal(args.ExceptionObject as Exception);
        Exit += (_, _) =>
        {
            _intro?.Dispose();
            _bridge?.Dispose();
            _nexus?.Dispose();
        };

        try
        {
            var startupLink = FindNxmArgument(e.Args);
            if (startupLink is not null &&
                InstanceBridge.TrySend(startupLink, TimeSpan.FromMilliseconds(700)))
            {
                // Another window already owns the link; nothing of ours was created yet.
                Shutdown();
                Environment.Exit(0);
                return;
            }

            // 开场期间也接收来自浏览器的链接，主窗口就绪后按顺序处理。
            var pendingLinks = new Queue<string>();
            if (startupLink is not null) pendingLinks.Enqueue(startupLink);
            Action<string> receiveLink = pendingLinks.Enqueue;
            _bridge = InstanceBridge.Start(link => Dispatcher.InvokeAsync(() => receiveLink(link)).Task);

            var store = new SettingsStore();
            var settings = await Task.Run(store.Load);
            StartStartupIntro(e.Args, settings.StartupIntro, settings.DebugMode);

            // 对已知有效的目录提前只读扫描，和主题及下载服务的初始化并行。
            // 首次发现游戏、旧方案目录绑定、设置读取失败的处理仍由原有流程负责。
            var locator = new GameLocator();
            var scanner = new ModScanner();
            var knownPath = settings.GamePath;
            var scan = store.ReadError is null && !string.IsNullOrWhiteSpace(knownPath)
                ? Task.Run(() =>
                {
                    var game = locator.Inspect(knownPath);
                    return game.IsValid && game.ModsPath is not null
                        ? scanner.Scan(game.ModsPath, smapiVersion: game.SmapiVersion)
                        : null;
                })
                : null;

            var theme = new ThemeManager(this, settings);
            theme.Apply();

            var enabler = new ModEnabler();
            var dataDirectory = Path.GetDirectoryName(store.FilePath)!;
            var profiles = new ProfileService(dataDirectory, enabler);
            var launcher = new GameLauncher(dataDirectory);

            _nexus = NexusServices.Create(settings, dataDirectory);
            if (store.ReadError is null) EnsureProtocolRegistered(settings, store, _nexus);

            var initialScan = scan is null ? null : await scan;
            var shell = new ShellViewModel(
                settings, theme, store, locator, scanner, enabler, new ModInstaller(scanner), profiles, launcher,
                _nexus, new ModDeleter(), initialScan);
            if (e.Args.Contains("--dev", StringComparer.OrdinalIgnoreCase))
                shell.SettingsPage.UnlockDeveloperTools();
            var window = new MainWindow(shell);
            MainWindow = window;
            shell.TasksPage.InstallDownloadAsync = job =>
                InstallFlow.RunDownloadAsync(window, shell.ModsPage, _nexus.Sources, job);
            shell.TasksPage.AutoInstallDownloadAsync = job =>
                InstallFlow.RunDownloadAutomaticallyAsync(shell.ModsPage, _nexus.Sources, job);
            AttachIntroControls(window, shell);
            await PresentAsync(window);
            if (!window.IsVisible)
            {
                Shutdown();
                return;
            }
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            _started = true;
            _diagnostics?.SetReadyTime(System.Diagnostics.Stopwatch.GetElapsedTime(startedAt));
            if (store.ReadError is { } readError)
                MessageBox.Show(window, readError + "\n正在使用临时设置。请检查设置文件或 .bak 备份，恢复后重新启动。",
                    "设置未加载", MessageBoxButton.OK, MessageBoxImage.Warning);
            if (store.NeedsWelcome && startupLink is null && window.IsVisible)
                window.ShowWelcome();
            shell.BringToFrontRequested += () => BringToForeground(window);

            receiveLink = link =>
            {
                _intro?.Skip();
                if (shell.NxmBringToFront)
                {
                    BringToForeground(window);
                }
                Deliver(link, shell);
            };
            while (pendingLinks.TryDequeue(out var link))
            {
                receiveLink(link);
            }
        }
        catch (Exception ex)
        {
            _intro?.Dispose();
            Fatal(ex);
            Shutdown(1);
        }
    }

    private static string? FindNxmArgument(string[] args)
    {
        foreach (var arg in args)
        {
            var trimmed = arg.Trim().Trim('"');
            if (trimmed.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        return null;
    }

    /// <summary>Windows 的前台锁会拦 Activate，补一次 Win32 调用把窗口真正拉到前面；仅最小化时才还原，不取消最大化。</summary>
    private static void BringToForeground(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero && (window.WindowState == WindowState.Minimized || IsIconic(handle)))
        {
            ShowWindow(handle, SwRestore);
        }

        window.Activate();
        if (handle != IntPtr.Zero)
        {
            SetForegroundWindow(handle);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int command);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private const int SwRestore = 9;

    private static void Deliver(string link, ShellViewModel shell)
    {
        if (NxmLinkParser.TryParse(link, out var nxm, out var error) && nxm is not null)
        {
            shell.HandleNxmLink(nxm);
            return;
        }

        // Malformed or foreign links are ignored: the protocol handler must never crash the app.
        _ = error;
    }

    private static void EnsureProtocolRegistered(AppSettings settings, SettingsStore store, NexusServices nexus)
    {
        if (!settings.NxmProtocolEnabled)
        {
            return;
        }

        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            return;
        }

        try
        {
            var status = nexus.Registry.GetStatus(executable);
            if (status.RegisteredToSelf)
            {
                return;
            }

            var change = nexus.Registry.Enable(executable);
            if (!change.Success)
            {
                return;
            }

            if (!string.IsNullOrWhiteSpace(change.PreviousCommand))
            {
                settings.NxmPreviousHandlerCommand = change.PreviousCommand;
            }

            store.Save(settings);
        }
        catch (Exception)
        {
            // The toggle in Settings reports registry problems; startup stays silent.
        }
    }

    private void Fatal(Exception? ex)
    {
        if (ex is null || Interlocked.Exchange(ref _fatalHandled, 1) != 0)
        {
            return;
        }

        try
        {
            var dir = SettingsStore.ResolveDataDirectory(out _);
            Directory.CreateDirectory(dir);

            var sb = new StringBuilder();
            sb.AppendLine(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine(ex.ToString());

            File.AppendAllText(Path.Combine(dir, "startup-error.log"), sb.ToString(), Encoding.UTF8);
        }
        catch
        {
            // 写日志失败也没有别的办法了。
        }

        var caption = _started ? "ValleyKit 发生未处理错误" : "ValleyKit 启动失败";
        MessageBox.Show(ex.ToString(), caption, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
