using System.Diagnostics;
using System.Text.RegularExpressions;
using ValleyLauncher.Core.Game;

namespace ValleyLauncher.Infrastructure.Game;

/// <summary>
/// 检查 / 猜测星露谷安装目录。
/// 只做文件系统判断，不写注册表、不改任何文件。
/// </summary>
public sealed partial class GameLocator : IGameLocator
{
    private const string GameExeName = "Stardew Valley.exe";
    private const string SmapiExeName = "StardewModdingAPI.exe";
    private const string SmapiDllName = "StardewModdingAPI.dll";

    public GameInstallation Inspect(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return GameInstallation.Invalid("还没有选择游戏目录。");
        }

        string full;
        try
        {
            full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim().Trim('"')));
        }
        catch (Exception ex)
        {
            return GameInstallation.Invalid($"路径不合法：{ex.Message}");
        }

        if (!Directory.Exists(full))
        {
            return GameInstallation.Invalid("这个目录不存在。");
        }

        var exe = Path.Combine(full, GameExeName);
        if (!File.Exists(exe))
        {
            // 允许用户直接选中 Mods 目录：往上一级再试一次。
            var parent = Directory.GetParent(full)?.FullName;
            if (parent is not null && File.Exists(Path.Combine(parent, GameExeName)))
            {
                full = parent;
                exe = Path.Combine(full, GameExeName);
            }
            else
            {
                return GameInstallation.Invalid($"这个目录里找不到 {GameExeName}。");
            }
        }

        var mods = Path.Combine(full, "Mods");
        var smapiExe = Path.Combine(full, SmapiExeName);

        string? smapiPath = null;
        string? smapiVersion = null;
        if (File.Exists(smapiExe))
        {
            smapiPath = smapiExe;
            smapiVersion = ReadVersion(smapiExe) ?? ReadVersion(Path.Combine(full, SmapiDllName));
        }

        return new GameInstallation(
            IsValid: true,
            GamePath: full,
            ModsPath: Directory.Exists(mods) ? mods : null,
            GameVersion: ReadVersion(exe),
            SmapiPath: smapiPath,
            SmapiVersion: smapiVersion,
            Error: null);
    }

    public GameInstallation? AutoDetect(IEnumerable<string>? extraRoots = null)
    {
        foreach (var candidate in EnumerateCandidates(extraRoots))
        {
            var result = Inspect(candidate);
            if (result.IsValid)
            {
                return result;
            }
        }

        return null;
    }

    private static IEnumerable<string> EnumerateCandidates(IEnumerable<string>? extraRoots)
    {
        // 1) 用户额外给的根（例如上次记住的路径）
        if (extraRoots is not null)
        {
            foreach (var root in extraRoots)
            {
                if (!string.IsNullOrWhiteSpace(root))
                {
                    yield return root;
                }
            }
        }

        // 2) Steam 库：从几个常见安装位置解析 libraryfolders.vdf
        foreach (var steamRoot in EnumerateSteamRoots())
        {
            foreach (var library in ReadSteamLibraries(steamRoot))
            {
                yield return Path.Combine(library, "steamapps", "common", "Stardew Valley");
            }
        }

        // 3) 常见默认位置兜底
        foreach (var drive in EnumerateDrives())
        {
            yield return Path.Combine(drive, "Steam", "steamapps", "common", "Stardew Valley");
            yield return Path.Combine(drive, "SteamLibrary", "steamapps", "common", "Stardew Valley");
            yield return Path.Combine(drive, "Games", "Stardew Valley");
            yield return Path.Combine(drive, "GOG Games", "Stardew Valley");
        }

        yield return @"C:\Program Files (x86)\Steam\steamapps\common\Stardew Valley";
        yield return @"C:\Program Files\Steam\steamapps\common\Stardew Valley";
    }

    private static IEnumerable<string> EnumerateSteamRoots()
    {
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (!string.IsNullOrEmpty(programFilesX86))
        {
            yield return Path.Combine(programFilesX86, "Steam");
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrEmpty(programFiles))
        {
            yield return Path.Combine(programFiles, "Steam");
        }

        foreach (var drive in EnumerateDrives())
        {
            yield return Path.Combine(drive, "Steam");
            yield return Path.Combine(drive, "SteamLibrary");
        }
    }

    private static IEnumerable<string> EnumerateDrives()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive is { IsReady: true, DriveType: DriveType.Fixed })
            {
                yield return drive.RootDirectory.FullName.TrimEnd('\\');
            }
        }
    }

    /// <summary>读出 libraryfolders.vdf 里的所有库路径；读不到就只当作没有额外库。</summary>
    private static IEnumerable<string> ReadSteamLibraries(string steamRoot)
    {
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        var list = new List<string> { steamRoot };

        try
        {
            if (File.Exists(vdf))
            {
                foreach (Match match in LibraryPathRegex().Matches(File.ReadAllText(vdf)))
                {
                    var value = match.Groups["path"].Value
                        .Replace(@"\\", @"\")
                        .Replace("\"", string.Empty)
                        .Trim();

                    if (value.Length > 2 && Directory.Exists(value))
                    {
                        list.Add(value);
                    }
                }
            }
        }
        catch (Exception)
        {
            // 读不动这个 VDF 就当没有它，别让自动探测整体失败。
        }

        return list.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private static string? ReadVersion(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(path);
            var text = info.ProductVersion ?? info.FileVersion;
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            // "4.3.2+7756abe9…" / "1.6.15 (build …)" / "1.6.15.0" → 只留每段前导数字，最多三段
            var head = text.Split(' ')[0];
            var plus = head.IndexOf('+');
            if (plus > 0)
            {
                head = head[..plus];
            }

            var parts = head.Split('.', StringSplitOptions.RemoveEmptyEntries)
                .Select(TakeLeadingDigits)
                .Where(p => p.Length > 0)
                .Take(3)
                .ToArray();

            return parts.Length == 0 ? null : string.Join('.', parts);
        }
        catch (Exception)
        {
            return null;
        }
    }

    [GeneratedRegex("\"path\"\\s*\"(?<path>[^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryPathRegex();

    /// <summary>取一段字符串的前导数字，"15-beta" → "15"，"6" → "6"，"beta" → ""。</summary>
    private static string TakeLeadingDigits(string segment)
    {
        var end = 0;
        while (end < segment.Length && char.IsAsciiDigit(segment[end]))
        {
            end++;
        }

        return segment[..end];
    }
}
