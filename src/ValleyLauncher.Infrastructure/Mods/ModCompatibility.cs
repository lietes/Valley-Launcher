using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>扫描和暂存区预览使用同一套判断。只检查声明的入口，绝不加载程序集。</summary>
internal static class ModCompatibility
{
    internal static ModIssue? CheckEntry(string folder, ModManifest manifest)
    {
        if (manifest.EntryDll is not { } entry) return null;
        if (string.IsNullOrWhiteSpace(entry)) return new(ModIssueKind.InvalidEntryDll, "清单声明了空的 EntryDll。");
        ModIssue Invalid(string reason) => new(ModIssueKind.InvalidEntryDll, $"入口文件 {entry} {reason}。");
        try
        {
            if (Path.IsPathRooted(entry)) return Invalid("必须位于模组目录内");
            var path = Path.GetFullPath(folder);
            foreach (var part in entry.Replace('\\', '/').Split('/'))
            {
                if (part == ".") continue;
                if (part == ".." || string.IsNullOrWhiteSpace(part) || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':'))
                    return Invalid("路径无效或越出了模组目录");
                path = Path.Combine(path, part);
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                    return Invalid("路径包含链接，无法确认位置");
            }
            return File.Exists(path) ? null : Invalid("不存在或不是文件");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return Invalid("缺失");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return Invalid("无法访问或路径无效");
        }
    }

    internal static ModIssue? CheckApi(ModManifest manifest, string? installed)
        => TryVersion(installed, out var current) && TryVersion(manifest.MinimumApiVersion, out var minimum)
            && current < minimum
            ? new(ModIssueKind.SmapiTooOld, $"需要 SMAPI {minimum} 或更高版本，当前是 {current}。")
            : null;

    internal static string? VersionWarning(string? incoming, ScannedMod? previous)
    {
        if (!TryVersion(incoming, out var next)) return "无法识别新包的版本，请手动确认。";
        if (previous is null) return null;
        if (!TryVersion(previous.Manifest?.Version, out var current)) return "无法识别已安装的版本，请手动确认。";
        if (next < current) return "将降级到旧版本，请确认是否覆盖。";
        return next.Equals(current) ? "将重新安装相同版本，请确认是否覆盖。" : null;
    }

    private static bool TryVersion(string? text, out SemanticVersion version)
    {
        var value = text?.Trim();
        if (value is ['v' or 'V', ..]) value = value[1..];
        return SemanticVersion.TryParse(value, out version);
    }
}
