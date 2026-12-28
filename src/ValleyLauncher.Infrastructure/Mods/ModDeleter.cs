using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>
/// 永久删除模组文件夹（直接从磁盘删除，不进入回收站）。
/// 删除前会做路径边界校验与 manifest UniqueID 复核，避免越界或 TOCTOU 误删。
/// </summary>
public sealed class ModDeleter : IModDeleter
{
    public bool TryDelete(ScannedMod mod, string modsPath, out string? error)
    {
        error = null;

        if (mod is null)
        {
            error = "未指定要删除的模组。";
            return false;
        }

        var relative = mod.RelativePath?.Trim();
        if (string.IsNullOrEmpty(relative) ||
            relative is "." or "./" or ".\\" or ".." ||
            relative.StartsWith("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            error = "不能直接删除 Mods 根目录或越界路径，请手动检查该模组目录。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(modsPath) || !Directory.Exists(modsPath))
        {
            error = "Mods 根目录不可用，请重新选择游戏目录并扫描。";
            return false;
        }

        if (string.IsNullOrWhiteSpace(mod.FolderPath) || !Directory.Exists(mod.FolderPath))
        {
            error = "这个模组的目录已经不存在了，重新扫描一次试试。";
            return false;
        }

        string fullRoot;
        string fullFolder;
        try
        {
            fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsPath));
            fullFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.FolderPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            error = $"模组路径无效：{ex.Message}";
            return false;
        }

        if (string.Equals(fullFolder, fullRoot, StringComparison.OrdinalIgnoreCase))
        {
            error = "不能直接删除 Mods 根目录。";
            return false;
        }

        var rel = Path.GetRelativePath(fullRoot, fullFolder);
        if (string.IsNullOrEmpty(rel) ||
            string.Equals(rel, ".", StringComparison.Ordinal) ||
            rel.StartsWith("..", StringComparison.Ordinal) ||
            Path.IsPathRooted(rel))
        {
            error = "模组目录不在当前 Mods 根目录内，已中止删除以防误删。";
            return false;
        }

        try
        {
            if (!string.IsNullOrEmpty(mod.UniqueId))
            {
                var manifestPath = Path.Combine(fullFolder, "manifest.json");
                if (!File.Exists(manifestPath))
                {
                    error = "模组目录里的 manifest.json 已缺失，请重新扫描后再操作。";
                    return false;
                }

                var json = File.ReadAllText(manifestPath);
                if (!ModManifest.TryParse(json, out var current, out _) ||
                    !string.Equals(current.UniqueId, mod.UniqueId, StringComparison.OrdinalIgnoreCase))
                {
                    error = "模组目录内容已发生变化，请重新扫描后再操作。";
                    return false;
                }
            }

            ClearReadOnlyAttributes(new DirectoryInfo(fullFolder));
            Directory.Delete(fullFolder, recursive: true);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            error = "没有权限删除该模组目录，可能正被游戏或其他程序占用。";
            return false;
        }
        catch (IOException ex)
        {
            error = $"无法删除该模组目录，文件可能正被占用：{ex.Message}";
            return false;
        }
    }

    private static void ClearReadOnlyAttributes(DirectoryInfo directory)
    {
        if (!directory.Exists)
        {
            return;
        }

        var attrs = directory.Attributes;
        if ((attrs & FileAttributes.ReadOnly) != 0)
        {
            directory.Attributes = attrs & ~FileAttributes.ReadOnly;
        }

        // 不跟随符号链接 / 目录联接，避免修改目标目录之外的属性。
        if ((attrs & FileAttributes.ReparsePoint) != 0)
        {
            return;
        }

        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if (entry is DirectoryInfo subDir)
            {
                ClearReadOnlyAttributes(subDir);
            }
            else
            {
                var fileAttrs = entry.Attributes;
                if ((fileAttrs & FileAttributes.ReadOnly) != 0)
                {
                    entry.Attributes = fileAttrs & ~FileAttributes.ReadOnly;
                }
            }
        }
    }
}
