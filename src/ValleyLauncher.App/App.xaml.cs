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

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Fatal(args.Exception);
            args.Handled = true;
            Shutdown(1);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Fatal(args.ExceptionObject as Exception);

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

            var store = new SettingsStore();
            var settings = store.Load();

            var theme = new ThemeManager(this, settings);
            theme.Apply();

            var scanner = new ModScanner();
            var enabler = new ModEnabler();
            var dataDirectory = Path.GetDirectoryName(store.FilePath)!;
            var profiles = new ProfileService(dataDirectory, enabler);
            var launcher = new GameLauncher(dataDirectory);

            _nexus = NexusServices.Create(settings, dataDirectory);
            EnsureProtocolRegistered(settings, store, _nexus);

            var shell = new ShellViewModel(
                settings, theme, store, new GameLocator(), scanner, enabler, new ModInstaller(scanner), profiles, launcher, _nexus);
            var window = new MainWindow(shell);
            shell.TasksPage.InstallDownloadAsync = job =>
                Task.FromResult(InstallFlow.RunDownload(window, shell.ModsPage, _nexus.Sources, job));
            shell.TasksPage.AutoInstallDownloadAsync = job =>
                Task.FromResult(InstallFlow.RunDownloadAutomatically(shell.ModsPage, _nexus.Sources, job));
            Exit += (_, _) =>
            {
                _bridge?.Dispose();
                _nexus.Dispose();
            };

            window.Show();
            _started = true;
            shell.BringToFrontRequested += () => BringToForeground(window);

            _bridge = InstanceBridge.Start(link =>
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (shell.NxmBringToFront)
                    {
                        BringToForeground(window);
                    }

                    Deliver(link, shell);
                }));
                return Task.CompletedTask;
            });

            if (startupLink is not null)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (shell.NxmBringToFront)
                    {
                        BringToForeground(window);
                    }

                    Deliver(startupLink, shell);
                }));
            }
        }
        catch (Exception ex)
        {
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

        var caption = _started ? "Valley Launcher 发生未处理错误" : "Valley Launcher 启动失败";
        MessageBox.Show(ex.ToString(), caption, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
