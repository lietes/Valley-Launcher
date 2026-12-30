using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Core.Models;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>
/// ZIP 安装 / 更新。所有写操作集中在 <see cref="Execute"/>：
/// 先把要替换的旧目录移进按时间戳命名的备份夹，再把暂存目录移到位；任何一步失败都把这一步还原。
/// 解压前会校验压缩包内路径不得越出暂存目录（zip slip）。
/// </summary>
public sealed class ModInstaller : IModInstaller
{
    /// <summary>更新时从旧版本搬到新版本的用户配置文件。</summary>
    private static readonly string[] PreservedFiles = ["config.json", "user-config.json"];

    private readonly IModScanner _scanner;

    public ModInstaller(IModScanner scanner) => _scanner = scanner;

    public InstallPlan? CreatePlan(string modsPath, IEnumerable<string> archives, out string? error, string? smapiVersion = null)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(modsPath) || !Directory.Exists(modsPath))
        {
            error = "还没有确定 Mods 目录，先去设置里选一下游戏路径。";
            return null;
        }

        // 暂存目录尽量和 Mods 同盘：同盘 Directory.Move 是瞬时的，跨盘要整目录复制。
        // 放在备份根下面的 .staging，装完就删；万一那里不可写再退回临时目录。
        var staging = CreateStaging(GetBackupRoot(modsPath), out var stagingNote);
        try
        {
            return BuildPlan(modsPath, archives, staging, stagingNote, smapiVersion, out error);
        }
        catch
        {
            TryDelete(staging);
            throw;
        }
    }

    private InstallPlan? BuildPlan(string modsPath, IEnumerable<string> archives, string staging,
        string? stagingNote, string? smapiVersion, out string? error)
    {
        error = null;
        var warnings = new List<string>();
        var items = new List<InstallPlanItem>();
        var manifests = new Dictionary<string, ModManifest>(StringComparer.OrdinalIgnoreCase);

        if (stagingNote is not null)
        {
            warnings.Add(stagingNote);
        }

        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groups = _scanner.Scan(modsPath).Mods
            .Where(m => !string.IsNullOrEmpty(m.UniqueId))
            .GroupBy(m => m.UniqueId, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var installed = groups.ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var ambiguous = groups.Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var archive in archives)
        {
            if (!File.Exists(archive))
            {
                warnings.Add($"找不到文件：{archive}");
                continue;
            }

            if (!string.Equals(Path.GetExtension(archive), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"{Path.GetFileName(archive)} 不是 ZIP 格式，请先解压或重新压缩。");
                continue;
            }

            var extractRoot = Path.Combine(staging, Path.GetFileNameWithoutExtension(archive) + "_" + Guid.NewGuid().ToString("N")[..6]);
            try
            {
                Directory.CreateDirectory(extractRoot);
                ExtractSafely(archive, extractRoot);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                warnings.Add($"{Path.GetFileName(archive)} 解压失败：{ex.Message}");
                continue;
            }

            var folders = FindModFolders(extractRoot);
            if (folders.Count == 0)
            {
                warnings.Add($"{Path.GetFileName(archive)} 里没找到 manifest.json。");
                continue;
            }

            foreach (var folder in folders)
            {
                var item = BuildItem(folder, modsPath, installed, reserved, smapiVersion, out var manifest);
                items.Add(item);
                if (manifest is not null)
                {
                    manifests[item.SourceFolder] = manifest;
                }
            }
        }

        if (items.Count == 0)
        {
            TryDelete(staging);
            error = warnings.Count > 0 ? warnings[0] : "没有从这些压缩包里找到可安装的模组。";
            return null;
        }

        var repeated = items.Where(i => !i.IsSkipped).GroupBy(i => i.UniqueId, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var available = installed.Values.Where(m => !m.IsDisabled)
            .ToDictionary(m => m.UniqueId, m => m.VersionText, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsSkipped) continue;
            if (repeated.Contains(item.UniqueId) || ambiguous.Contains(item.UniqueId))
            {
                items[i] = item with
                {
                    Action = InstallAction.Skip,
                    Note = repeated.Contains(item.UniqueId)
                        ? "同批有多个相同 UniqueID 的包，请只选择一个版本。"
                        : "本机有多个相同 UniqueID 的目录，请先确定要更新的副本。"
                };
                continue;
            }
            if (!installed.TryGetValue(item.UniqueId, out var old) || !old.IsDisabled)
                available[item.UniqueId] = item.Version ?? "";
        }

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (item.IsSkipped || !manifests.TryGetValue(item.SourceFolder, out var manifest))
            {
                continue;
            }

            IEnumerable<ModDependency> dependencies = manifest.Dependencies;
            if (manifest.ContentPackForUniqueId is { Length: > 0 } host)
                dependencies = dependencies.Append(new ModDependency(host, true, manifest.ContentPackForMinimumVersion));
            var missing = dependencies
                .Where(d => d.IsRequired && !string.IsNullOrEmpty(d.UniqueId)
                    && (!available.TryGetValue(d.UniqueId, out var version)
                        || SemanticVersion.TryParse(d.MinimumVersion, out var minimum)
                           && (!SemanticVersion.TryParse(version, out var current) || current < minimum)))
                .Select(d => string.IsNullOrWhiteSpace(d.MinimumVersion) ? d.UniqueId : $"{d.UniqueId} ≥ {d.MinimumVersion}")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (missing.Count > 0)
            {
                items[i] = item with { MissingPrerequisites = missing };
            }
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..6];
        return new InstallPlan
        {
            ModsPath = modsPath,
            Items = items,
            BackupFolder = Path.Combine(GetBackupRoot(modsPath), stamp),
            StagingPath = staging,
            Warnings = warnings
        };
    }

    public InstallResult Execute(InstallPlan plan, IProgress<string>? progress = null)
    {
        var installed = new List<string>();
        var written = new List<InstallPlanItem>();
        var skipped = plan.Items.Where(i => i.IsSkipped).Select(i => $"{i.DisplayName}：{i.Note}").ToList();
        var current = _scanner.Scan(plan.ModsPath).Mods.ToLookup(m => m.UniqueId, StringComparer.OrdinalIgnoreCase);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>(plan.Warnings);
        var errors = new List<string>();
        var backupUsed = false;

        // 异常退出也能看出"上次没做完"。
        var journalPath = Path.Combine(plan.BackupFolder, "install.pending");
        try
        {
            Directory.CreateDirectory(plan.BackupFolder);
            File.WriteAllText(journalPath, BuildJournal(plan), Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add("没能写下安装日志：" + ex.Message);
        }

        foreach (var item in plan.Items)
        {
            if (item.IsSkipped)
            {
                continue;
            }

            progress?.Report($"正在写入「{item.DisplayName}」…");
            string? backupOfThisItem = null;

            try
            {
                if (!Directory.Exists(item.SourceFolder))
                {
                    errors.Add($"{item.DisplayName}：暂存目录不见了，跳过。");
                    continue;
                }

                var target = item.TargetFolder;
                var parent = Path.GetDirectoryName(target);
                if (parent is null)
                {
                    errors.Add($"{item.DisplayName}：目标路径不合法。");
                    continue;
                }

                var prior = current[item.UniqueId].ToArray();
                if (!targets.Add(Path.GetFullPath(target)) || !identities.Add(item.UniqueId)
                    || !Directory.Exists(parent) || !IsChild(plan.ModsPath, target)
                    || !IsChild(plan.StagingPath, item.SourceFolder))
                    throw new IOException("计划中的目录已失效或重复，请重新导入。");

                CheckManifest(item.SourceFolder, item.UniqueId, item.Version, checkEntry: true);
                if (item.Action == InstallAction.New)
                {
                    var disabledPeer = Path.Combine(parent, "." + Path.GetFileName(target));
                    if (prior.Length != 0 || Path.Exists(target) || Path.Exists(disabledPeer))
                        throw new IOException("目标已被占用或已存在相同模组，请重新预览。");
                }
                else
                {
                    if (prior.Length != 1 || !string.Equals(prior[0].FolderPath, target, StringComparison.OrdinalIgnoreCase)
                        || prior[0].VersionText != item.CurrentVersion)
                        throw new IOException("原模组目录或版本已改变，请重新预览。");

                    CheckManifest(target, item.UniqueId, prior[0].Manifest?.Version);
                    Directory.CreateDirectory(plan.BackupFolder);
                    var backup = UniquePath(plan.BackupFolder, Path.GetFileName(target));
                    // 复制失败时旧目录仍在原处。新版模板单独留存，便于手工合并新增的键。
                    foreach (var name in PreservedFiles)
                    {
                        var source = Path.Combine(target, name);
                        if (!File.Exists(source) && !item.PreservedFiles.Contains(source)) continue;
                        var destination = Path.Combine(item.SourceFolder, name);
                        if (File.Exists(destination))
                        {
                            var defaults = Path.Combine(plan.BackupFolder, ".defaults", Path.GetFileName(backup));
                            Directory.CreateDirectory(defaults);
                            File.Copy(destination, Path.Combine(defaults, name));
                        }
                        File.Copy(source, destination, overwrite: true);
                    }

                    Directory.Move(target, backup);
                    backupOfThisItem = backup;
                    backupUsed = true;
                }

                MoveDirectory(item.SourceFolder, target);
                written.Add(item);
                installed.Add(item.Action == InstallAction.Update
                    ? $"更新 {item.DisplayName}：{item.CurrentVersion ?? "?"} → {item.Version ?? "?"}"
                    : $"安装 {item.DisplayName}：{item.Version ?? "?"}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                errors.Add($"{item.DisplayName}：{ex.Message}");

                // 这一步已经把旧目录挪走了的话，尽量放回去。
                if (backupOfThisItem is not null && Directory.Exists(backupOfThisItem))
                {
                    try
                    {
                        Directory.Move(backupOfThisItem, item.TargetFolder);
                        warnings.Add($"{item.DisplayName}：已恢复安装前的版本。");
                    }
                    catch (Exception rollbackEx) when (rollbackEx is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"{item.DisplayName} 回滚失败，旧版本保留在：{backupOfThisItem}");
                    }
                }
            }
        }

        try
        {
            if (File.Exists(journalPath))
            {
                File.Delete(journalPath);
            }

            if ((backupUsed || written.Count > 0 || errors.Count > 0) && Directory.Exists(plan.BackupFolder))
            {
                File.WriteAllText(Path.Combine(plan.BackupFolder, "install.log"), BuildLog(plan, installed.Concat(skipped.Select(reason => "跳过 " + reason)).ToList(), errors), Encoding.UTF8);
            }
            else if (!backupUsed)
            {
                // 没有执行任何项目，不留空目录。
                TryDeleteIfEmpty(plan.BackupFolder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add("备份目录里没能写下记录：" + ex.Message);
        }

        Discard(plan);

        return new InstallResult
        {
            Status = written.Count == 0
                ? (errors.Count > 0 ? InstallStatus.Failed : InstallStatus.NothingToInstall)
                : (errors.Count > 0 || skipped.Count > 0 ? InstallStatus.Partial : InstallStatus.Success),
            Written = written,
            Skipped = skipped,
            Installed = installed,
            Warnings = warnings,
            Errors = errors,
            BackupFolder = backupUsed ? plan.BackupFolder : null
        };
    }

    public void Discard(InstallPlan plan)
    {
        TryDelete(plan.StagingPath);

        // 暂存区本身（.staging 或 staging）空了就一起收拾掉，别给用户留空目录。
        var parent = Path.GetDirectoryName(plan.StagingPath);
        if (parent is not null) TryDeleteIfEmpty(parent);
    }

    private static InstallPlanItem BuildItem(
        string folder,
        string modsPath,
        IReadOnlyDictionary<string, ScannedMod> installed,
        HashSet<string> reserved,
        string? smapiVersion,
        out ModManifest? manifest)
    {
        manifest = null;
        var manifestPath = Path.Combine(folder, "manifest.json");

        if (!ModManifest.TryParse(File.ReadAllText(manifestPath), out manifest, out var error) || manifest is null)
        {
            return new InstallPlanItem
            {
                SourceFolder = folder,
                DisplayName = Path.GetFileName(folder),
                UniqueId = string.Empty,
                Action = InstallAction.Skip,
                TargetFolder = string.Empty,
                Note = "manifest.json 读不出来：" + error
            };
        }

        installed.TryGetValue(manifest.UniqueId, out var existing);
        if (ModCompatibility.CheckEntry(folder, manifest) is { } problem)
            return new InstallPlanItem
            {
                SourceFolder = folder, DisplayName = manifest.Name, UniqueId = manifest.UniqueId,
                Version = manifest.Version, Action = InstallAction.Skip, TargetFolder = string.Empty,
                Note = problem.Message
            };

        var warnings = new[] { ModCompatibility.VersionWarning(manifest.Version, existing),
            ModCompatibility.CheckApi(manifest, smapiVersion)?.Message };
        var note = string.Join(" ", warnings.Where(w => w is not null));

        if (existing is not null)
        {
            return new InstallPlanItem
            {
                SourceFolder = folder,
                DisplayName = manifest.Name,
                UniqueId = manifest.UniqueId,
                Version = manifest.Version,
                Note = note.Length == 0 ? null : note,
                CurrentVersion = existing.VersionText,
                Action = InstallAction.Update,
                TargetFolder = existing.FolderPath,
                PreservedFiles = PreservedFiles.Select(name => Path.Combine(existing.FolderPath, name)).Where(File.Exists).ToList()
            };
        }

        var name = SafeFolderName(string.IsNullOrWhiteSpace(manifest.Name) ? Path.GetFileName(folder) : manifest.Name);
        var target = UniquePath(modsPath, name, reserved);

        return new InstallPlanItem
        {
            SourceFolder = folder,
            DisplayName = manifest.Name,
            UniqueId = manifest.UniqueId,
            Version = manifest.Version,
            Note = note.Length == 0 ? null : note,
            Action = InstallAction.New,
            TargetFolder = target
        };
    }

    private static bool IsChild(string root, string path) =>
        Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))
            + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static void CheckManifest(string folder, string id, string? version, bool checkEntry = false)
    {
        var json = File.ReadAllText(Path.Combine(folder, "manifest.json"));
        if (!ModManifest.TryParse(json, out var manifest, out _) || manifest is null
            || !string.Equals(manifest.UniqueId, id, StringComparison.OrdinalIgnoreCase) || version != manifest.Version)
            throw new IOException("模组清单已改变，请重新预览。");
        if (checkEntry && ModCompatibility.CheckEntry(folder, manifest) is { } problem)
            throw new IOException(problem.Message);
    }

    /// <summary>逐个 entry 解压，拒绝跳出目标目录的路径（zip slip）。</summary>
    private static void ExtractSafely(string archivePath, string destination)
    {
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(archivePath);
        foreach (var entry in archive.Entries)
        {
            var normalized = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(normalized) || normalized.EndsWith('/'))
            {
                continue; // 目录项（兼容 / 与 \），靠文件自动建
            }

            if (normalized.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(destination, entry.FullName));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"压缩包里有越界路径：{entry.FullName}");
            }

            var dir = Path.GetDirectoryName(target);
            if (dir is not null)
            {
                Directory.CreateDirectory(dir);
            }

            entry.ExtractToFile(target, overwrite: true);
        }
    }

    /// <summary>递归找含 manifest.json 的目录；找到就不再往下钻。</summary>
    private static List<string> FindModFolders(string root)
    {
        var found = new List<string>();
        var stack = new Stack<string>();
        stack.Push(root);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] children;
            try
            {
                children = Directory.GetDirectories(dir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (File.Exists(Path.Combine(dir, "manifest.json")))
            {
                found.Add(dir);
                continue;
            }

            foreach (var child in children)
            {
                if (!string.Equals(Path.GetFileName(child), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                {
                    stack.Push(child);
                }
            }
        }

        return found;
    }

    /// <summary>优先在 Mods 同盘的备份根下建暂存区，失败再落到系统临时目录。</summary>
    private static string CreateStaging(string backupRoot, out string? note)
    {
        note = null;
        var candidates = new[]
        {
            Path.Combine(backupRoot, ".staging"),
            Path.Combine(Path.GetTempPath(), "ValleyLauncher", "staging"),
        };

        foreach (var candidate in candidates)
        {
            var folder = Path.Combine(candidate, Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(folder);
                return folder;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                note ??= $"暂存目录 {candidate} 不可写（{ex.GetType().Name}），改用下一个位置。";
            }
        }

        throw new IOException("找不到可写的暂存目录，安装中止。");
    }
    private static string GetBackupRoot(string modsPath)
    {
        var gameDir = Path.GetDirectoryName(modsPath.TrimEnd(Path.DirectorySeparatorChar));
        return Path.Combine(gameDir ?? modsPath, "ValleyLauncherBackups");
    }

    private static string UniquePath(string parent, string name, HashSet<string>? reserved = null)
    {
        var n = 1;
        while (true)
        {
            var currentName = n == 1 ? name : $"{name} ({n - 1})";
            var candidate = Path.Combine(parent, currentName);
            var trimmed = currentName.TrimStart('.');
            var peer = trimmed.Length > 0
                ? Path.Combine(parent, currentName.StartsWith('.') ? trimmed : "." + currentName)
                : null;

            var conflict = Path.Exists(candidate)
                || (peer is not null && Path.Exists(peer))
                || (reserved is not null && (reserved.Contains(candidate) || (peer is not null && reserved.Contains(peer))));

            if (!conflict)
            {
                if (reserved is not null)
                {
                    reserved.Add(candidate);
                    if (peer is not null)
                    {
                        reserved.Add(peer);
                    }
                }

                return candidate;
            }

            n++;
        }
    }

    private static string SafeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        return string.IsNullOrWhiteSpace(cleaned) ? "Mod" : cleaned;
    }

    private static void MoveDirectory(string source, string target)
    {
        if (string.Equals(Path.GetPathRoot(source), Path.GetPathRoot(target), StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(source, target);
            return;
        }

        // 跨卷先复制到目标同盘的独立暂存目录，禁止合并或覆盖意外出现的目录。
        var incoming = Path.Combine(Path.GetDirectoryName(target)!, $".vl-incoming-{Guid.NewGuid():N}");
        try
        {
            CopyDirectory(source, incoming);
            Directory.Move(incoming, target);
        }
        finally
        {
            TryDelete(incoming);
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.GetDirectories(source))
        {
            CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
        }
    }

    private static string BuildJournal(InstallPlan plan)
    {
        var payload = new
        {
            startedAt = DateTime.Now,
            modsPath = plan.ModsPath,
            backupFolder = plan.BackupFolder,
            items = plan.Items.Select(i => new { i.DisplayName, i.UniqueId, i.Version, action = i.Action.ToString(), i.TargetFolder })
        };

        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string BuildLog(InstallPlan plan, IReadOnlyList<string> installed, IReadOnlyList<string> errors)
    {
        var log = new StringBuilder();
        log.AppendLine($"时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        log.AppendLine($"Mods：{plan.ModsPath}");
        log.AppendLine();
        foreach (var line in installed)
        {
            log.AppendLine(line);
        }

        foreach (var line in errors)
        {
            log.AppendLine("失败：" + line);
        }

        return log.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不影响结果。
        }
    }

    private static void TryDeleteIfEmpty(string path)
    {
        try
        {
            if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())
            {
                Directory.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 忽略。
        }
    }
}
