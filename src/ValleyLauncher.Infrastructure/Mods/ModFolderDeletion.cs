using ValleyLauncher.Core.Mods;

namespace ValleyLauncher.Infrastructure.Mods;

/// <summary>只删除确认时看到的那一棵目录。读取失败或内容变化时，先中止再由界面刷新。</summary>
public sealed class ModFolderDeletion
{
    private sealed record Entry(string Path, FileAttributes Attributes, DateTime Created, DateTime Modified,
        long Size, string? Manifest);

    private readonly List<Entry> _entries = [];
    private readonly List<ScannedMod> _mods = [];
    public IReadOnlyList<ScannedMod> Mods => _mods;
    private readonly List<string> _deletedIds = [];
    public IReadOnlyList<string> DeletedIds => _deletedIds;
    private readonly string _root;
    private readonly string _folder;

    public ModFolderDeletion(string modsPath, string folder)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modsPath));
        _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var relative = Path.GetRelativePath(_root, _folder);
        if (Path.IsPathRooted(relative) || relative is "." or ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar))
            throw new IOException("只能删除 Mods 内的子文件夹。");

        var path = _root;
        var disabled = false;
        foreach (var name in relative.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, name);
            disabled |= name.StartsWith('.');
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("文件夹或上级目录是链接，请在资源管理器中处理。");
            if (File.Exists(Path.Combine(path, "manifest.json")))
                throw new IOException("目录已变为模组或模组资源，请重新确认。");
        }
        Collect(new DirectoryInfo(_folder), disabled, insideMod: false);
    }

    private void Collect(DirectoryInfo dir, bool disabled, bool insideMod)
    {
        var children = dir.GetFileSystemInfos();
        // 模组清单留到资源文件之后删除，减少文件占用导致清单提前丢失的情况。
        static bool IsManifest(FileSystemInfo f) => f is FileInfo &&
            f.Name.Equals("manifest.json", StringComparison.OrdinalIgnoreCase);
        var manifest = insideMod ? null : children.FirstOrDefault(IsManifest);
        string? json = null;
        if (manifest is not null)
        {
            if (dir.FullName.Equals(_folder, StringComparison.OrdinalIgnoreCase)
                || manifest.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("无法确认目录中的模组清单，请重新检查。");
            json = File.ReadAllText(manifest.FullName);
            ModManifest.TryParse(json, out var parsed, out var error);
            _mods.Add(new ScannedMod
            {
                FolderPath = dir.FullName, RelativePath = Path.GetRelativePath(_root, dir.FullName),
                IsDisabled = disabled, Manifest = parsed, LoadError = error
            });
        }

        foreach (var child in children.OrderBy(IsManifest).ThenBy(f => f.Name, StringComparer.Ordinal))
        {
            // 子链接只移除链接自身，绝不枚举目标。
            if (child is DirectoryInfo sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                Collect(sub, disabled || sub.Name.StartsWith('.'), insideMod || manifest is not null);
            else
                _entries.Add(Describe(child, child == manifest ? json : null));
        }
        _entries.Add(Describe(dir, null));
    }

    private static Entry Describe(FileSystemInfo item, string? manifest)
    {
        // 目录的修改时间可能延迟写回。目录按身份、属性和实际子项核对，文件另核对修改时间及长度。
        var file = item as FileInfo;
        return new(item.FullName, item.Attributes, item.CreationTimeUtc, file?.LastWriteTimeUtc ?? default,
            file?.Length ?? 0, manifest);
    }

    public void Execute()
    {
        var current = new ModFolderDeletion(_root, _folder);
        if (!_entries.SequenceEqual(current._entries))
            throw new IOException("确认期间文件夹内容已变化，请核对后再删除。");

        var ids = _mods.Where(m => !string.IsNullOrWhiteSpace(m.UniqueId))
            .ToDictionary(m => m.FolderPath, m => m.UniqueId, StringComparer.Ordinal);
        // 不再递归枚举并删除新发现的内容。若途中又有文件加入，非递归删除会保留它并报错。
        foreach (var entry in _entries)
        {
            var attrs = File.GetAttributes(entry.Path);
            if (attrs != entry.Attributes)
                throw new IOException("文件属性已变化，请核对后再删除。");
            if (attrs.HasFlag(FileAttributes.ReadOnly) && !attrs.HasFlag(FileAttributes.ReparsePoint))
                File.SetAttributes(entry.Path, attrs & ~FileAttributes.ReadOnly);
            if (attrs.HasFlag(FileAttributes.Directory))
            {
                Directory.Delete(entry.Path, recursive: false);
                if (ids.TryGetValue(entry.Path, out var id)) _deletedIds.Add(id);
            }
            else File.Delete(entry.Path);
        }
    }
}
