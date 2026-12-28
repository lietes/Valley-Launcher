using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>
/// 用目录重命名实现启停：禁用 = 给目录名加 <c>.</c> 前缀，启用 = 去掉这个前缀。
/// 不做复制、不删文件，失败时磁盘仍保持原样。
/// </summary>
public sealed class ModEnabler : IModEnabler
{
    public bool TrySetEnabled(ScannedMod mod, bool enabled, out string? error)
    {
        error = null;

        var relative = mod.RelativePath?.Trim();
        if (string.IsNullOrEmpty(relative) || relative is "." or "./" or ".\\" ||
            relative.StartsWith("..", StringComparison.Ordinal))
        {
            error = "不能直接启停 Mods 根目录，请将模组放入独立的子文件夹。";
            return false;
        }

        var folder = mod.FolderPath;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            error = "这个模组的目录已经不存在了，重新扫描一次试试。";
            return false;
        }

        var parent = Path.GetDirectoryName(folder);
        var name = Path.GetFileName(folder);
        if (parent is null || string.IsNullOrEmpty(name))
        {
            error = "读不出模组的目录名。";
            return false;
        }

        var ownDisabled = name.StartsWith('.');
        if (ownDisabled != enabled)
        {
            // 已经和目标状态一致。
            if (enabled)
            {
                // 目录名本身没点，但可能有祖先目录被禁用着 —— 那样"启用"是假的。
                if (FindDisabledAncestor(mod.RelativePath) is { } ancestor)
                {
                    error = $"它位于被禁用的文件夹「{ancestor}」里，先把那个文件夹启用。";
                    return false;
                }

                return true;
            }

            return true;
        }

        // 需要改名。
        string target;
        if (enabled)
        {
            var trimmed = name.TrimStart('.');
            if (string.IsNullOrEmpty(trimmed))
            {
                error = "目录名去掉点之后是空的，没法启用。";
                return false;
            }

            if (FindDisabledAncestor(mod.RelativePath) is { } ancestor)
            {
                error = $"它位于被禁用的文件夹「{ancestor}」里，先把那个文件夹启用。";
                return false;
            }

            target = Path.Combine(parent, trimmed);
        }
        else
        {
            target = Path.Combine(parent, "." + name);
        }

        try
        {
            if (!string.IsNullOrEmpty(mod.UniqueId))
            {
                var json = File.ReadAllText(Path.Combine(folder, "manifest.json"));
                if (!ModManifest.TryParse(json, out var current, out _) ||
                    !string.Equals(current?.UniqueId, mod.UniqueId, StringComparison.OrdinalIgnoreCase))
                {
                    error = "模组已经改变，请重新扫描后再操作。";
                    return false;
                }
            }
            if (Directory.Exists(target))
            {
                error = $"目标目录已经存在：{Path.GetFileName(target)}";
                return false;
            }

            Directory.Move(folder, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 相对路径里除最后一段（模组自己的目录）之外，有没有以 <c>.</c> 开头的祖先目录。
    /// </summary>
    private static string? FindDisabledAncestor(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var parts = relativePath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (parts[i].StartsWith('.'))
            {
                return parts[i];
            }
        }

        return null;
    }
}
