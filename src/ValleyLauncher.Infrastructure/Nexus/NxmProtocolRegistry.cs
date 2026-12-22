using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ValleyLauncher.Infrastructure.Nexus;

public sealed record NxmRegistryStatus(
    bool KeyExists,
    bool RegisteredToSelf,
    string? CurrentCommand);

public sealed record NxmRegistryChange(
    bool Success,
    string Message,
    string? PreviousCommand = null)
{
    public static NxmRegistryChange Fail(string message) => new(false, message);
}

/// <summary>
/// Per-user HKCU nxm:// handler management. The default install never writes the registry;
/// enabling backs up the previous command so disabling can restore it. The class only ever
/// removes or overwrites a command that points at this executable.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NxmProtocolRegistry
{
    private const string DefaultRoot = @"Software\Classes\nxm";
    private const string ProtocolDescription = "URL:NXM Protocol";
    private const int ShcneAssocChanged = 0x08000000;
    private const int ShcnfIdList = 0x0;

    private readonly string _rootKey;

    public NxmProtocolRegistry(string? rootKey = null)
    {
        _rootKey = string.IsNullOrWhiteSpace(rootKey) ? DefaultRoot : rootKey;
    }

    public string RootKey => _rootKey;

    public NxmRegistryStatus GetStatus(string executablePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new NxmRegistryStatus(false, false, null);
        }

        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(_rootKey);
            if (root is null)
            {
                return new NxmRegistryStatus(false, false, null);
            }

            var command = ReadCommand(root);
            return new NxmRegistryStatus(true, IsSelf(command, executablePath), command);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return new NxmRegistryStatus(false, false, null);
        }
    }

    public NxmRegistryChange Enable(string executablePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NxmRegistryChange.Fail("当前系统不支持 nxm:// 关联。");
        }

        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return NxmRegistryChange.Fail("找不到本程序的可执行文件，无法注册链接。");
        }

        try
        {
            string? previous;
            using (var existing = Registry.CurrentUser.OpenSubKey(_rootKey))
            {
                previous = existing is null ? null : ReadCommand(existing);
            }

            using var root = Registry.CurrentUser.CreateSubKey(_rootKey);
            if (root is null)
            {
                return NxmRegistryChange.Fail("无法创建 nxm:// 注册表项。");
            }

            root.SetValue(null, ProtocolDescription);
            root.SetValue("URL Protocol", string.Empty);
            using var shell = root.CreateSubKey("shell");
            using var open = shell?.CreateSubKey("open");
            using var command = open?.CreateSubKey("command");
            if (command is null)
            {
                return NxmRegistryChange.Fail("无法写入 nxm:// 启动命令。");
            }

            command.SetValue(null, BuildCommand(executablePath));

            if (previous is not null && IsSelf(previous, executablePath))
            {
                previous = null;
            }

            NotifyShell();
            return new NxmRegistryChange(
                true,
                previous is null
                    ? "已把 nxm:// 链接关联到 Valley Launcher。"
                    : "已把 nxm:// 链接关联到 Valley Launcher（原处理程序已记录，可在关闭时恢复）。",
                previous);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return NxmRegistryChange.Fail("写入 nxm:// 关联失败：" + ex.Message);
        }
    }

    public NxmRegistryChange Disable(string? previousCommand, string executablePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return NxmRegistryChange.Fail("当前系统不支持 nxm:// 关联。");
        }

        try
        {
            using (var existing = Registry.CurrentUser.OpenSubKey(_rootKey))
            {
                if (existing is null)
                {
                    return new NxmRegistryChange(true, "nxm:// 链接当前未关联本程序。");
                }

                var current = ReadCommand(existing);
                if (!IsSelf(current, executablePath))
                {
                    return NxmRegistryChange.Fail(
                        "当前 nxm:// 关联由其它程序持有（" + (string.IsNullOrWhiteSpace(current) ? "未知" : current) +
                        "），Valley Launcher 不会改动它。");
                }
            }

            if (!string.IsNullOrWhiteSpace(previousCommand) && !IsSelf(previousCommand, executablePath))
            {
                using var root = Registry.CurrentUser.CreateSubKey(_rootKey);
                using var command = root?.CreateSubKey(@"shell\open\command");
                if (command is null)
                {
                    return NxmRegistryChange.Fail("无法恢复原有 nxm:// 处理程序。");
                }

                command.SetValue(null, previousCommand);
                NotifyShell();
                return new NxmRegistryChange(true, "已恢复原有的 nxm:// 处理程序。");
            }

            Registry.CurrentUser.DeleteSubKeyTree(_rootKey, throwOnMissingSubKey: false);
            NotifyShell();
            return new NxmRegistryChange(true, "已移除 Valley Launcher 的 nxm:// 关联。");
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return NxmRegistryChange.Fail("移除 nxm:// 关联失败：" + ex.Message);
        }
    }

    public static string BuildCommand(string executablePath) => $"\"{executablePath}\" \"%1\"";

    private static string? ReadCommand(RegistryKey root)
    {
        using var command = root.OpenSubKey(@"shell\open\command");
        return command?.GetValue(null) as string;
    }

    private static bool IsSelf(string? command, string executablePath)
    {
        if (string.IsNullOrWhiteSpace(command) || string.IsNullOrWhiteSpace(executablePath))
        {
            return false;
        }

        return command.Contains(executablePath.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static void NotifyShell()
    {
        try
        {
            SHChangeNotify(ShcneAssocChanged, ShcnfIdList, IntPtr.Zero, IntPtr.Zero);
        }
        catch
        {
            // Association changes still apply on next sign-in if the notification fails.
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);
}
