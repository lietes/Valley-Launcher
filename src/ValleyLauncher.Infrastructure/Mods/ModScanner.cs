using System.Text;
using ValleyLauncher.Core.Models;
using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>
/// 按 SMAPI 的约定扫描 Mods 目录：
/// 有 manifest.json 的目录就是一个模组，不再往下钻；没有 manifest 但有子目录的目录当「搜索目录」继续递归；
/// 目录名以 '.' 开头表示禁用（SMAPI 的 dot convention），被禁用的目录里的东西同样算禁用。
/// </summary>
public sealed class ModScanner : IModScanner
{
    private const string ManifestFileName = "manifest.json";

    public ModScanResult Scan(string? modsPath, IProgress<int>? progress = null, string? smapiVersion = null)
    {
        if (string.IsNullOrWhiteSpace(modsPath) || !Directory.Exists(modsPath))
        {
            return ModScanResult.Empty(modsPath ?? string.Empty);
        }

        var root = Path.GetFullPath(modsPath);
        var found = new List<ScannedMod>();
        var folders = new List<ScannedFolder>();
        var visited = 0;

        Walk(root, root, disabledByParent: false, found, folders, ref visited, progress);

        return Diagnose(root, found, folders, smapiVersion);
    }

    public ModScanResult RefreshSwitches(ModScanResult previous, IReadOnlyCollection<ScannedMod> renamed, bool enabled)
    {
        var changed = renamed.ToHashSet();
        var root = previous.ModsPath;
        if (changed.Count == 0 || !changed.IsSubsetOf(previous.Mods)) return Scan(root, smapiVersion: previous.SmapiVersion);
        var found = new List<ScannedMod>(previous.Count);
        foreach (var old in previous.Mods)
        {
            if (!changed.Contains(old))
            {
                // 诊断会填充 Issues，不能改写其他页面正在读取的旧快照。
                found.Add(new ScannedMod
                {
                    FolderPath = old.FolderPath, RelativePath = old.RelativePath,
                    IsDisabled = old.IsDisabled, Manifest = old.Manifest, LoadError = old.LoadError,
                    EntryIssue = old.EntryIssue
                });
                continue;
            }

            var name = Path.GetFileName(old.FolderPath);
            var parent = Path.GetDirectoryName(old.FolderPath);
            if (parent is null || name.StartsWith('.') != enabled) return Scan(root, smapiVersion: previous.SmapiVersion);
            var path = Path.Combine(parent, enabled ? name.TrimStart('.') : "." + name);
            if (!TryReadMod(path, root, false, out var updated) || updated is null ||
                !string.Equals(updated.UniqueId, old.UniqueId, StringComparison.OrdinalIgnoreCase))
                return Scan(root, smapiVersion: previous.SmapiVersion);
            found.Add(updated);
        }
        return Diagnose(root, found, previous.Folders, previous.SmapiVersion);
    }

    private static ModScanResult Diagnose(string root, List<ScannedMod> found,
        IReadOnlyList<ScannedFolder> folders, string? smapiVersion)
    {
        // ── 交叉检查：重复 UniqueID、缺前置、前置版本过低 ─────────────────
        var byId = new Dictionary<string, List<ScannedMod>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in found)
        {
            if (string.IsNullOrWhiteSpace(mod.UniqueId))
            {
                continue;
            }

            if (!byId.TryGetValue(mod.UniqueId, out var list))
            {
                list = [];
                byId[mod.UniqueId] = list;
            }

            list.Add(mod);
        }

        foreach (var mod in found)
        {
            var issues = new List<ModIssue>();

            if (mod.LoadError is not null)
            {
                issues.Add(new ModIssue(ModIssueKind.BrokenManifest, mod.LoadError));
            }
            else if (mod.Manifest is not null)
            {
                if (mod.EntryIssue is { } entry) issues.Add(entry);
                if (ModCompatibility.CheckApi(mod.Manifest, smapiVersion) is { } api) issues.Add(api);
                if (!mod.IsDisabled)
                {
                    CollectDependencyIssues(mod, byId, issues);
                }

                if (!mod.IsDisabled && byId.TryGetValue(mod.UniqueId, out var sameId) && sameId.Count(m => !m.IsDisabled) > 1)
                {
                    var others = string.Join("、", sameId
                        .Where(m => !m.IsDisabled && !ReferenceEquals(m, mod))
                        .Select(m => m.RelativePath));
                    issues.Add(new ModIssue(
                        ModIssueKind.DuplicateUniqueId,
                        $"UniqueID {mod.UniqueId} 同时出现在 {sameId.Count(m => !m.IsDisabled)} 个已启用目录里（还有：{others}）。",
                        "SMAPI 只会加载其中一个，建议删掉多余的。"));
                }
            }

            mod.Issues = issues;
        }

        var ordered = found
            .OrderBy(m => m.IsDisabled)
            .ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return new ModScanResult
        {
            SmapiVersion = smapiVersion,
            ModsPath = root,
            Folders = folders,
            Mods = ordered
        };
    }

    private static void Walk(
        string dir,
        string root,
        bool disabledByParent,
        List<ScannedMod> found,
        List<ScannedFolder> folders,
        ref int visited,
        IProgress<int>? progress)
    {
        visited++;
        if (visited % 25 == 0)
        {
            progress?.Report(visited);
        }

        var isRoot = dir == root;
        if (!isRoot && TryReadMod(dir, root, disabledByParent, out var mod))
        {
            found.Add(mod!);
            return; // 模组目录里的子目录是它自己的资源，不再当模组扫描
        }

        string[] children;
        try
        {
            children = Directory.GetDirectories(dir);
            if (!isRoot)
            {
                // 仅在没有子目录时探测第一个条目，区分空目录和只放了文件的目录。
                var empty = children.Length == 0 && !Directory.EnumerateFileSystemEntries(dir).Any();
                folders.Add(new ScannedFolder(Path.GetRelativePath(root, dir), empty));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return;
        }

        foreach (var child in children)
        {
            var name = Path.GetFileName(child);
            if (name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
            var childDisabled = disabledByParent || name.StartsWith('.');
            Walk(child, root, childDisabled, found, folders, ref visited, progress);
        }
    }

    /// <summary>这个目录像不像一个模组。像就产出 <see cref="ScannedMod"/>（可能带 LoadError）。</summary>
    private static bool TryReadMod(string dir, string root, bool disabledByParent, out ScannedMod? mod)
    {
        mod = null;
        var relative = Path.GetRelativePath(root, dir);
        if (string.IsNullOrWhiteSpace(relative) || relative is "." or "./" or ".\\")
        {
            return false;
        }

        var manifestPath = Path.Combine(dir, ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        var name = Path.GetFileName(dir);
        var isDisabled = disabledByParent || name.StartsWith('.');

        string json;
        try
        {
            json = File.ReadAllText(manifestPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            mod = new ScannedMod
            {
                FolderPath = dir,
                RelativePath = relative,
                IsDisabled = isDisabled,
                LoadError = $"读不到 manifest.json：{ex.Message}"
            };
            return true;
        }

        if (ModManifest.TryParse(json, out var manifest, out var error))
        {
            mod = new ScannedMod
            {
                FolderPath = dir,
                RelativePath = relative,
                Manifest = manifest,
                EntryIssue = ModCompatibility.CheckEntry(dir, manifest),
                IsDisabled = isDisabled
            };
        }
        else
        {
            mod = new ScannedMod
            {
                FolderPath = dir,
                RelativePath = relative,
                IsDisabled = isDisabled,
                LoadError = error
            };
        }

        return true;
    }

    private static void CollectDependencyIssues(
        ScannedMod mod,
        Dictionary<string, List<ScannedMod>> byId,
        List<ModIssue> issues)
    {
        var manifest = mod.Manifest!;

        // ContentPackFor 本质也是「依赖某个模组」，缺了内容包不会生效。
        if (manifest.ContentPackForUniqueId is { Length: > 0 } target)
        {
            CheckOne(
                mod, target, manifest.ContentPackForMinimumVersion, "ContentPackFor", byId, issues);
        }

        foreach (var dependency in manifest.Dependencies)
        {
            if (!dependency.IsRequired)
            {
                continue;
            }

            CheckOne(mod, dependency.UniqueId, dependency.MinimumVersion, "前置", byId, issues);
        }
    }

    private static void CheckOne(
        ScannedMod mod,
        string dependencyId,
        string? minimumVersion,
        string role,
        Dictionary<string, List<ScannedMod>> byId,
        List<ModIssue> issues)
    {
        if (!byId.TryGetValue(dependencyId, out var matches) || matches.Count == 0)
        {
            issues.Add(new ModIssue(
                ModIssueKind.MissingDependency,
                $"需要 {dependencyId}" +
                (string.IsNullOrWhiteSpace(minimumVersion) ? "" : $" {minimumVersion} 或更高") +
                "，当前没装。"));
            return;
        }

        var candidates = matches.Where(m => !m.IsDisabled).ToList();
        if (candidates.Count == 0)
        {
            issues.Add(new ModIssue(
                ModIssueKind.MissingDependency,
                $"需要的 {role} {dependencyId} 装了，但处于禁用状态。",
                "启用它，或者这个模组会跟着不加载。"));
            return;
        }

        if (string.IsNullOrWhiteSpace(minimumVersion))
        {
            return;
        }

        if (!SemanticVersion.TryParse(minimumVersion, out var required))
        {
            return; // 对方的 MinimumVersion 写错了，不拿它怪这个模组
        }

        var best = candidates
            .Select(m => m.ParsedVersion)
            .Where(v => v is not null)
            .OrderByDescending(v => v!)
            .FirstOrDefault();

        if (best is null)
        {
            return; // 前置自己没写版本号，无法判断，不报
        }

        if (best < required)
        {
            issues.Add(new ModIssue(
                ModIssueKind.DependencyTooOld,
                $"需要 {dependencyId} {minimumVersion} 或更高，当前是 {best}。"));
        }
    }
}
