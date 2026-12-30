using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using ValleyLauncher.Core.Game;

namespace ValleyLauncher.Infrastructure.Game;

/// <summary>
/// 用 SMAPI 或原版 exe 启动游戏。
/// 只用 ProcessStartInfo（UseShellExecute=false）直接起 exe：中文、空格路径都不需要自己拼引号。
/// </summary>
public sealed class GameLauncher : IGameLauncher
{
    private const string SmapiExe = "StardewModdingAPI.exe";
    private const string VanillaExe = "Stardew Valley.exe";

    private static readonly string[] RunningNames = { "StardewModdingAPI", "Stardew Valley" };

    private readonly string _logDirectory;

    public GameLauncher(string logDirectory)
    {
        _logDirectory = logDirectory;
    }

    public bool IsRunning(GameInstallation game)
    {
        foreach (var name in RunningNames)
        {
            var processes = Process.GetProcessesByName(name);
            foreach (var process in processes) process.Dispose();
            if (processes.Length > 0) return true;
        }

        return false;
    }

    public LaunchOutcome Launch(GameInstallation game, bool useSmapi)
    {
        var exeName = useSmapi ? SmapiExe : VanillaExe;

        if (!game.IsValid || string.IsNullOrWhiteSpace(game.GamePath) || !Directory.Exists(game.GamePath))
        {
            var message = "还没有设置好游戏目录，先到「设置 → 游戏目录」选一下。";
            Log($"拒绝启动：{message}");
            return new LaunchOutcome(LaunchStatus.NotFound, message);
        }

        var exePath = Path.Combine(game.GamePath, exeName);
        if (!File.Exists(exePath))
        {
            var message = $"找不到 {exeName}：{exePath}";
            Log($"拒绝启动：{message}");
            return new LaunchOutcome(LaunchStatus.NotFound, message);
        }

        if (IsRunning(game))
        {
            var message = "游戏已经在运行了，没有重复启动。";
            Log(message);
            return new LaunchOutcome(LaunchStatus.AlreadyRunning, message);
        }

        try
        {
            if (useSmapi)
            {
                ClearStaleSmapiLog();
            }

            // 用 ShellExecute 走和资源管理器双击一样的路径：
            // 直接 CreateProcess 时子进程会继承本程序的令牌/环境，
            // 实测会让 SMAPI 在清理 %APPDATA% 下的日志时报 Access denied。
            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = game.GamePath!,
                UseShellExecute = true,
            };

            var process = Process.Start(startInfo);
            if (process is null)
            {
                var failed = $"系统没有返回进程句柄，{exeName} 可能没能启动。";
                Log($"启动失败：{failed}");
                return new LaunchOutcome(LaunchStatus.Failed, failed);
            }

            Log($"已启动 {exeName}（pid {process.Id}），工作目录 {game.GamePath!}");
            return new LaunchOutcome(LaunchStatus.Started, $"已启动 {exeName}", process.Id);
        }
        catch (Win32Exception ex)
        {
            var message = $"启动 {exeName} 失败：{ex.Message}（文件可能不是有效的程序，或者被系统拦下了）";
            Log($"启动失败：{message}");
            return new LaunchOutcome(LaunchStatus.Failed, message);
        }
        catch (Exception ex)
        {
            var message = $"启动 {exeName} 时出了意外：{ex.Message}";
            Log($"启动失败：{message}{Environment.NewLine}{ex}");
            return new LaunchOutcome(LaunchStatus.Failed, message);
        }
    }

    /// <summary>
    /// SMAPI 启动时会清理 %APPDATA%\StardewValley\ErrorLogs 下的旧日志，
    /// 如果那个文件当时被占用/属性改不动，它会直接抛 UnauthorizedAccessException 退出。
    /// 我们先替它把这份 latest 日志挪走，SMAPI 就只需要新建，不会再走到清理那一步。
    /// </summary>
    private void ClearStaleSmapiLog()
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "StardewValley", "ErrorLogs");
            if (!Directory.Exists(dir))
            {
                return;
            }

            var latest = Path.Combine(dir, "SMAPI-latest.txt");
            if (File.Exists(latest))
            {
                File.Move(latest, Path.Combine(dir, $"SMAPI-before-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), true);
                Log("启动前把上一次的 SMAPI-latest.txt 改名留档，避免 SMAPI 清理旧日志失败。");
            }
        }
        catch (Exception ex)
        {
            // 挪不动就算了，交给 SMAPI 自己处理，不因为这一步挡住启动。
            Log($"启动前清理 SMAPI 旧日志失败（忽略）：{ex.Message}");
        }
    }

    /// <summary>启动/失败的记录写在数据目录的 launch.log，方便出问题时回看。</summary>
    private void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(_logDirectory);
            var sanitized = message
                .Replace("\r\n", " | ", StringComparison.Ordinal)
                .Replace('\r', ' ')
                .Replace('\n', ' ');
            var line = $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {sanitized}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(_logDirectory, "launch.log"), line, Encoding.UTF8);
        }
        catch
        {
            // 日志写不下去不该影响启动本身。
        }
    }
}
