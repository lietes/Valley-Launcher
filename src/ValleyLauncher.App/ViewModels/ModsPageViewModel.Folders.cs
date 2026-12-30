using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using ValleyLauncher.Core.Mods;
using ValleyLauncher.Infrastructure.Mods;

namespace ValleyLauncher.App.ViewModels;

/// <summary>文件夹是列表中的导航行，永远不作为模组传给安装、删除、方案等操作。</summary>
public sealed class ModFolderRow : ObservableObject
{
    private bool _expanded;
    private bool? _enabledState;
    private string _switchHint = "";
    private string _summary = "";
    private int _issueCount;
    private bool _hasErrorIssue;
    private bool _isEmpty;

    public required string RelativePath { get; init; }
    public required Thickness Indent { get; init; }
    public int Depth { get; init; }
    public int DepthBucket => Math.Min(Depth, 3);
    public bool HasGuideLine => Depth > 0;
    public Thickness GuideMargin => new(Math.Max(0, (Depth - 1) * 20 + 7), 0, 0, 0);
    public string Summary => _summary;
    public string SwitchHint => _switchHint;
    public bool HasMods { get; private set; }
    public bool IsEmpty => _isEmpty;
    public int IssueCount => _issueCount;
    public bool HasIssues => _issueCount > 0;
    public bool HasErrorIssue => _hasErrorIssue;
    public string IssueSummary => _issueCount > 0 ? $"{_issueCount} 异常" : string.Empty;

    private readonly Action<ModFolderRow, bool> _applySwitch;

    internal ModFolderRow(Action<ModFolderRow, bool> applySwitch) => _applySwitch = applySwitch;

    // 混合态点一次补齐启用，下一次全部禁用。刷新后的磁盘状态始终优先。
    public bool? EnabledState
    {
        get => _enabledState;
        set
        {
            if (value is null || value == _enabledState || !HasMods) return;
            _applySwitch(this, _enabledState != true);
            if (value != _enabledState) Raise();
        }
    }

    internal void UpdateSwitch(int count, int enabled, int issues, bool hasError, bool empty, bool filtered)
    {
        if (HasMods != (count > 0))
        {
            HasMods = count > 0;
            Raise(nameof(HasMods));
        }
        Set(ref _isEmpty, empty, nameof(IsEmpty));
        if (Set(ref _issueCount, issues, nameof(IssueCount)))
        {
            Raise(nameof(HasIssues));
            Raise(nameof(IssueSummary));
        }
        Set(ref _hasErrorIssue, hasError, nameof(HasErrorIssue));

        bool? state = enabled == 0 ? false : enabled == count ? true : null;
        Set(ref _enabledState, state, nameof(EnabledState));
        var verb = state == true ? "禁用" : "启用";
        var summary = count == 0 ? (empty ? "空文件夹" : "无模组")
            : state is null ? $"已启用 {enabled}/{count}"
            : filtered ? $"匹配 {count} 个" : $"{count} 个模组";
        Set(ref _summary, summary, nameof(Summary));
        Set(ref _switchHint, filtered ? $"仅{verb}匹配的 {count} 个模组" :
            $"{verb}「{Name}」及子文件夹内的全部模组", nameof(SwitchHint));
    }

    public string Name => Path.GetFileName(RelativePath);
    public bool CanExpand => Children.Count > 0;
    public bool IsExpanded
    {
        get => _expanded;
        internal set => Set(ref _expanded, value);
    }

    internal List<object> Children { get; set; } = [];
}

public sealed partial class ModsPageViewModel
{
    private static readonly HashSet<string> ReservedWindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    // 平铺仍用原 Rows。树只投影到同一个虚拟化列表，展开收起不扫描磁盘。
    private readonly ObservableCollection<object> _folderRows = [];
    private readonly HashSet<string> _expanded = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _collapsedMatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ModFolderRow> _branches = [];
    private Dictionary<string, ModFolderRow> _foldersByPath = new(StringComparer.OrdinalIgnoreCase);
    private List<object> _roots = [];

    internal Action? SaveViewPreference { get; set; }
    internal Func<string, Func<string, string?>, string?>? PromptRenameFolder { get; set; }
    internal Func<string, string, IReadOnlyList<ScannedMod>, bool>? ConfirmDeleteFolder { get; set; }

    public RelayCommand<ModFolderRow> ToggleFolderCommand { get; }
    public RelayCommand ToggleAllFoldersCommand { get; }
    public RelayCommand<ModFolderRow> OpenFolderRowCommand { get; }
    public RelayCommand<ModFolderRow> RenameFolderCommand { get; }
    public RelayCommand<ModFolderRow> DeleteFolderCommand { get; }

    public bool InFolderView => _settings.ModFolderView;
    public int ModViewIndex
    {
        get => InFolderView ? 1 : 0;
        set
        {
            if (value is not (0 or 1) || value == ModViewIndex) return;
            _settings.ModFolderView = value == 1;
            RefreshFolders();
            Raise();
            Raise(nameof(InFolderView));
            Raise(nameof(DisplayRows));
            SaveViewPreference?.Invoke();
        }
    }

    public IEnumerable<object> DisplayRows => InFolderView ? _folderRows : Rows;
    private IEnumerable<ModRowViewModel> VisibleMods => InFolderView ? _folderRows.OfType<ModRowViewModel>() : Rows;
    public bool HasVisibleMods => VisibleMods.Any();
    public bool HasBranches => InFolderView && _branches.Count > 0;
    public bool AllExpanded => HasBranches && _branches.All(f => f.IsExpanded);
    public string ExpandAllLabel => AllExpanded ? "全部收起" : "全部展开";
    private bool Filtering => _filterIndex != 0 || !string.IsNullOrWhiteSpace(_query);

    private sealed class DirectoryNode(string path)
    {
        public string Path { get; } = path;
        public string Name => System.IO.Path.GetFileName(Path);
        public bool Empty { get; set; }
        public List<DirectoryNode> Folders { get; } = [];
        public List<ModRowViewModel> Mods { get; } = [];
        public int Total { get; set; }
        public int Matches { get; set; }
        public int Enabled { get; set; }
        public int Issues { get; set; }
        public bool HasError { get; set; }
    }

    internal void RefreshFolderPreferences()
    {
        RefreshFolders();
        Raise(nameof(ModViewIndex));
        Raise(nameof(InFolderView));
        Raise(nameof(DisplayRows));
    }

    internal void RefreshFolders()
    {
        _branches.Clear();
        if (!InFolderView)
        {
            if (_folderRows.Count != 0)
                foreach (var row in Rows) row.Indent = new Thickness(0, 0, 12, 0);
            _folderRows.Clear();
            _foldersByPath.Clear();
            _roots = [];
            Raise(nameof(HasVisibleMods));
            Raise(nameof(IsEmpty));
            Raise(nameof(HasBranches));
            RaiseSelectionChanged();
            return;
        }

        var nodes = new Dictionary<string, DirectoryNode>(StringComparer.OrdinalIgnoreCase);
        DirectoryNode GetNode(string path)
        {
            if (nodes.TryGetValue(path, out var existing)) return existing;
            var node = new DirectoryNode(path);
            nodes.Add(path, node);
            if (path.Length != 0) GetNode(Path.GetDirectoryName(path) ?? "").Folders.Add(node);
            return node;
        }

        var root = GetNode("");
        foreach (var folder in _result.Folders) GetNode(folder.RelativePath).Empty = folder.IsEmpty;
        // 按全部模组判断哪些目录可合并，不能因筛选只剩一个结果就改变层级。
        foreach (var mod in _result.Mods) GetNode(Path.GetDirectoryName(mod.RelativePath) ?? "").Total++;
        foreach (var row in Rows) GetNode(Path.GetDirectoryName(row.RelativePath) ?? "").Mods.Add(row);
        Count(root);
        var next = new Dictionary<string, ModFolderRow>(StringComparer.OrdinalIgnoreCase);
        _roots = Project(root, 0, next);
        _foldersByPath = next;
        UpdateVisibleRows();
        Raise(nameof(HasBranches));

        static void Count(DirectoryNode node)
        {
            node.Matches = node.Mods.Count;
            node.Enabled = node.Mods.Count(row => row.IsEnabled);
            node.Issues = node.Mods.Count(row => row.Mod.HasIssue);
            node.HasError = node.Mods.Any(row => row.StatusKind == "error");
            foreach (var child in node.Folders)
            {
                Count(child);
                node.Total += child.Total;
                node.Matches += child.Matches;
                node.Enabled += child.Enabled;
                node.Issues += child.Issues;
                node.HasError |= child.HasError;
            }
        }
    }

    private List<object> Project(DirectoryNode parent, int depth, Dictionary<string, ModFolderRow> next)
    {
        var items = new List<object>();
        var mods = new List<ModRowViewModel>(parent.Mods);
        var indent = Math.Min(6, depth) * 20;
        foreach (var first in parent.Folders.OrderBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (Filtering && first.Matches == 0) continue;
            var node = first;
            // 只有独占一条路径时才合并，不能吞掉同级分支或空目录。
            while (node.Folders.Count == 1 && node.Total == node.Folders[0].Total &&
                   (node.Name.Equals(node.Folders[0].Name, StringComparison.OrdinalIgnoreCase) ||
                    (_settings.FoldSingleModFolders && node.Total == 1)))
                node = node.Folders[0];

            if (_settings.FoldSingleModFolders && node.Folders.Count == 0 && node.Total == 1)
            {
                mods.AddRange(node.Mods);
                continue;
            }

            var children = Project(node, depth + 1, next);
            // 开关单个模组时复用目录行，避免滚动位置和当前开关动画被重置。
            if (!_foldersByPath.TryGetValue(node.Path, out var folder) || folder.RelativePath != node.Path ||
                folder.Indent.Left != indent || folder.Depth != depth || folder.CanExpand != (children.Count > 0))
            {
                folder = new ModFolderRow(SetFolderEnabled)
                {
                    RelativePath = node.Path,
                    Indent = new Thickness(indent, 0, 0, 0),
                    Depth = depth
                };
            }
            folder.Children = children;
            folder.UpdateSwitch(node.Matches, node.Enabled, node.Issues, node.HasError, node.Empty, Filtering);
            next.Add(node.Path, folder);
            if (folder.CanExpand)
            {
                folder.IsExpanded = Filtering ? !_collapsedMatches.Contains(node.Path) : _expanded.Contains(node.Path);
                _branches.Add(folder);
            }
            items.Add(folder);
        }
        if (mods.Count != parent.Mods.Count)
            mods.Sort((a, b) => StringComparer.CurrentCultureIgnoreCase.Compare(SortName(a.Mod), SortName(b.Mod)));
        foreach (var mod in mods)
        {
            mod.Indent = new Thickness(indent, 0, 12, 0);
            items.Add(mod);
        }
        return items;
    }

    private void SetFolderEnabled(ModFolderRow folder, bool enabled)
    {
        if (!InFolderView || !_folderRows.Contains(folder)) return;
        // 遍历当前筛选结果的整棵子树，含收起的分支，不碰筛选外的模组和其它勾选项。
        var targets = new List<ModRowViewModel>();
        Collect(folder);
        SetRowsEnabled(targets, enabled);

        void Collect(ModFolderRow parent)
        {
            foreach (var item in parent.Children)
            {
                if (item is ModRowViewModel row) targets.Add(row);
                else if (item is ModFolderRow nested) Collect(nested);
            }
        }
    }

    private void OpenFolderRow(ModFolderRow? folder)
    {
        if (folder is null) return;
        if (!TryResolveSafeFolder(folder.RelativePath, out var fullPath, out var error))
        {
            ShowFailure(error!);
            return;
        }

        if (OpenFolderPath is not null)
        {
            OpenFolderPath(fullPath);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowFailure($"无法打开文件夹：{ex.Message}");
        }
    }

    private void RenameFolder(ModFolderRow? folder)
    {
        if (folder is null || !CheckTarget(out _, write: true)) return;
        if (!TryResolveSafeFolder(folder.RelativePath, out var fullPath, out var error))
        {
            ShowFailure(error!);
            return;
        }

        if (HasReparsePointOnPath(_settings.ModsPath!, fullPath))
        {
            ShowFailure("该文件夹或上级目录是符号链接/联接，请手动在资源管理器中处理。");
            return;
        }

        var parentDir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrWhiteSpace(parentDir))
        {
            ShowFailure("无法重命名 Mods 根目录。");
            return;
        }

        var currentName = folder.Name;
        // 只编辑名称部分。前导点属于目录自身的禁用状态，与父目录、子模组的开关无关。
        var editableName = currentName.TrimStart('.');
        var prefix = currentName[..(currentName.Length - editableName.Length)];
        var nextName = PromptRenameFolder?.Invoke(editableName, candidate =>
            ValidateFolderRename(parentDir, currentName, candidate));
        if (string.IsNullOrWhiteSpace(nextName)) return;

        var trimmed = nextName.Trim();
        var diskName = prefix + trimmed;
        if (diskName == currentName) return;

        if (ValidateFolderRename(parentDir, currentName, trimmed) is { } validationError)
        {
            ShowFailure(validationError);
            return;
        }

        if (!CheckTarget(out _, write: true)) return;

        var targetPath = Path.Combine(parentDir, diskName);
        try
        {
            if (!TryResolveSafeFolder(folder.RelativePath, out var currentPath, out error)
                || !string.Equals(currentPath, fullPath, StringComparison.OrdinalIgnoreCase)
                || HasReparsePointOnPath(_settings.ModsPath!, fullPath))
            {
                ShowFailure(error ?? "文件夹路径已变化，请重新扫描。");
                return;
            }
            if (string.Equals(fullPath, targetPath, StringComparison.OrdinalIgnoreCase))
            {
                // NTFS 仅改大小写时需经临时名中转。
                var tempPath = Path.Combine(parentDir, $".vl-rename-{Guid.NewGuid():N}");
                Directory.Move(fullPath, tempPath);
                try { Directory.Move(tempPath, targetPath); }
                catch
                {
                    Directory.Move(tempPath, fullPath);
                    throw;
                }
            }
            else
            {
                Directory.Move(fullPath, targetPath);
            }
        }
        catch (Exception ex)
        {
            Scan();
            ShowFailure($"重命名文件夹失败：{ex.Message}");
            return;
        }

        var parentRel = Path.GetDirectoryName(folder.RelativePath) ?? string.Empty;
        var nextRel = string.IsNullOrEmpty(parentRel) ? diskName : Path.Combine(parentRel, diskName);
        MigrateExpandedPrefix(_expanded, folder.RelativePath, nextRel);
        MigrateExpandedPrefix(_collapsedMatches, folder.RelativePath, nextRel);
        ShowMessage($"已将文件夹重命名为「{diskName}」。");
        Scan();
    }

    private void DeleteFolder(ModFolderRow? folder)
    {
        if (folder is null || ConfirmDeleteFolder is null || !CheckTarget(out _, write: true)) return;
        if (!TryResolveSafeFolder(folder.RelativePath, out var fullPath, out var error))
        {
            Scan();
            ShowFailure(error!);
            return;
        }

        var root = _settings.ModsPath!;
        ModFolderDeletion plan;
        try
        {
            plan = new ModFolderDeletion(root, fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Scan();
            ShowFailure($"无法核对文件夹：{ex.Message}");
            return;
        }

        var containedMods = plan.Mods;
        if (!ConfirmDeleteFolder(folder.Name, folder.RelativePath, containedMods)
            || !CheckTarget(out _, write: true)
            || !string.Equals(root, _settings.ModsPath, StringComparison.OrdinalIgnoreCase)) return;

        string? failure = null;
        try
        {
            plan.Execute();
            RemoveExpandedPrefix(_expanded, folder.RelativePath);
            RemoveExpandedPrefix(_collapsedMatches, folder.RelativePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure = ex.Message;
        }

        // 只从当前方案移除确实删掉的模组。其余同 ID 副本由 PublishScan 再核对。
        var deletedIds = plan.DeletedIds;
        if (failure is not null)
            ShowFailure($"删除已停止。{failure}");
        else
            ShowMessage(containedMods.Count > 0
                ? $"已永久删除文件夹「{folder.Name}」（含 {containedMods.Count} 个模组）。"
                : $"已删除文件夹「{folder.Name}」。");
        Scan(toggled: null, enabled: false, deletedUniqueIds: deletedIds);
    }

    internal static string? ValidateFolderRename(string parentDir, string currentName, string? candidate)
    {
        var trimmed = (candidate ?? string.Empty).Trim();
        if (trimmed.Length == 0) return "文件夹名称不能为空。";
        if (trimmed.StartsWith('.')) return "名称不能以英文句点「.」开头（SMAPI 会忽略点开头的目录）。";
        if (trimmed.EndsWith('.')) return "名称不能以英文句点「.」结尾。";
        if (trimmed.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || trimmed.Contains('/') || trimmed.Contains('\\'))
            return "名称包含系统不允许的字符。";

        var baseName = Path.GetFileNameWithoutExtension(trimmed);
        if (ReservedWindowsNames.Contains(trimmed) || ReservedWindowsNames.Contains(baseName))
            return "不能使用 Windows 保留设备名。";

        var editableName = currentName.TrimStart('.');
        if (!string.Equals(trimmed, editableName, StringComparison.OrdinalIgnoreCase))
        {
            var prefix = currentName[..(currentName.Length - editableName.Length)];
            foreach (var name in new[] { trimmed, "." + trimmed, prefix + trimmed }.Distinct())
            {
                var target = Path.Combine(parentDir, name);
                if (Directory.Exists(target) || File.Exists(target))
                    return $"同级目录下已存在「{name}」。";
            }
        }

        return null;
    }

    private bool TryResolveSafeFolder(string relativePath, out string fullPath, out string? error)
    {
        fullPath = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(_settings.ModsPath) || string.IsNullOrWhiteSpace(relativePath))
        {
            error = "该文件夹路径不可用，请重新扫描后再试。";
            return false;
        }

        var rootFull = Path.GetFullPath(_settings.ModsPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var candidate = Path.GetFullPath(Path.Combine(rootFull, relativePath));
        var rootPrefix = rootFull + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            error = "目标目录不在 Mods 文件夹内，已拒绝操作。";
            return false;
        }

        if (!Directory.Exists(candidate))
        {
            error = "这个文件夹不存在，请重新扫描后再试。";
            return false;
        }

        fullPath = candidate;
        return true;
    }

    private static bool HasReparsePointOnPath(string modsRoot, string targetDir)
    {
        var root = Path.GetFullPath(modsRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var current = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        while (current.Length > root.Length && current.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            if (Directory.Exists(current) && File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
            {
                return true;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
            current = parent;
        }

        return false;
    }

    private static void MigrateExpandedPrefix(HashSet<string> set, string oldRel, string newRel)
    {
        var oldPrefix = oldRel + Path.DirectorySeparatorChar;
        var matches = set
            .Where(p => p.Equals(oldRel, StringComparison.OrdinalIgnoreCase)
                || p.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var path in matches)
        {
            set.Remove(path);
            var updated = path.Equals(oldRel, StringComparison.OrdinalIgnoreCase)
                ? newRel
                : newRel + path[oldRel.Length..];
            set.Add(updated);
        }
    }

    private static void RemoveExpandedPrefix(HashSet<string> set, string oldRel)
    {
        var oldPrefix = oldRel + Path.DirectorySeparatorChar;
        set.RemoveWhere(p => p.Equals(oldRel, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase));
    }

    private void SetExpanded(ModFolderRow folder, bool expand)
    {
        folder.IsExpanded = expand;
        // 搜索、筛选强制展开命中路径，不覆盖浏览时的开合状态。
        var exceptions = Filtering ? _collapsedMatches : _expanded;
        if (expand != Filtering) exceptions.Add(folder.RelativePath);
        else exceptions.Remove(folder.RelativePath);
    }

    private void ToggleFolder(ModFolderRow? folder)
    {
        if (folder is not { CanExpand: true } || !_folderRows.Contains(folder)) return;
        SetExpanded(folder, !folder.IsExpanded);
        UpdateVisibleRows();
    }

    private void ToggleAllFolders()
    {
        var expand = !AllExpanded;
        foreach (var folder in _branches) SetExpanded(folder, expand);
        UpdateVisibleRows();
    }

    private void UpdateVisibleRows()
    {
        var next = new List<object>();
        void Append(List<object> items)
        {
            foreach (var item in items)
            {
                next.Add(item);
                if (item is ModFolderRow { IsExpanded: true } folder) Append(folder.Children);
            }
        }
        Append(_roots);

        // 只替换发生变化的区间，点击文件夹时保留原行、焦点和下方已生成的容器。
        var start = 0;
        var common = Math.Min(next.Count, _folderRows.Count);
        while (start < common && _folderRows[start] == next[start]) start++;
        var tail = 0;
        while (tail < common - start && _folderRows[^(tail + 1)] == next[^(tail + 1)]) tail++;
        for (var i = _folderRows.Count - tail - 1; i >= start; i--) _folderRows.RemoveAt(i);
        for (var i = start; i < next.Count - tail; i++) _folderRows.Insert(i, next[i]);

        // 收起目录时取消隐藏的勾选，避免批量操作误伤不可见模组。
        var visible = next.OfType<ModRowViewModel>().ToHashSet();
        SetSelection(Rows.Where(row => row.IsSelected && !visible.Contains(row)), false);
        Raise(nameof(HasVisibleMods));
        Raise(nameof(IsEmpty));
        Raise(nameof(AllExpanded));
        Raise(nameof(ExpandAllLabel));
    }
}
