namespace ValleyLauncher.Core.Models;

using System.Text.Json.Serialization;

/// <summary>
/// 一套模组方案：只记录「哪些 UniqueID 是启用的」。
/// 不隔离存档、不隔离配置，切换方案只是改 Mods 里的目录名。
/// </summary>
public sealed class ModProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    public string Name { get; set; } = "默认方案";

    /// <summary>启用中的模组 UniqueID（大小写不敏感）。</summary>
    public HashSet<string> Enabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public ModProfile Clone(string name)
    {
        return new ModProfile
        {
            Id = Guid.NewGuid().ToString("N")[..8],
            Name = name,
            Enabled = new HashSet<string>(Enabled, StringComparer.OrdinalIgnoreCase),
            CreatedAt = DateTimeOffset.Now,
        };
    }
}

/// <summary>方案集合 + 当前方案。</summary>
public class ProfileSet
{
    public string? ModsPath { get; set; }

    public List<ModProfile> Profiles { get; set; } = new();

    public string? ActiveId { get; set; }

    /// <summary>当前方案（由 ActiveId 推出来，不进 JSON）。</summary>
    [JsonIgnore]
    public ModProfile? Active =>
        Profiles.FirstOrDefault(p => p.Id == ActiveId) ?? Profiles.FirstOrDefault();
}

/// <summary>当前游戏继续使用旧版顶层字段，其他游戏的方案按 Mods 目录分别保存。</summary>
public sealed class ProfileState : ProfileSet
{
    public List<ProfileSet> OtherDirectories { get; set; } = [];

    [JsonIgnore]
    public bool IsNew { get; set; }

    public ProfileState Draft() => new()
    {
        ModsPath = ModsPath,
        ActiveId = Active?.Id,
        Profiles = Profiles.Select(p => new ModProfile
        {
            Id = p.Id, Name = p.Name, CreatedAt = p.CreatedAt,
            Enabled = new HashSet<string>(p.Enabled, StringComparer.OrdinalIgnoreCase)
        }).ToList(),
        OtherDirectories = [.. OtherDirectories]
    };

    // 同一份 profiles.json 保留每个 Mods 目录各自的当前方案。目录不可用时只展示空占位。
    public ProfileState ForDirectory(string? path)
    {
        if (path is not null) path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (string.Equals(ModsPath, path, StringComparison.OrdinalIgnoreCase)) return this;
        if (ModsPath is null && (!IsNew || OtherDirectories.Count == 0))
        {
            ModsPath = path;
            return this;
        }

        var prior = path is null ? null : OtherDirectories.FirstOrDefault(g =>
            string.Equals(g.ModsPath, path, StringComparison.OrdinalIgnoreCase));
        var next = new ProfileState
        {
            ModsPath = path,
            Profiles = prior?.Profiles ?? [],
            ActiveId = prior?.ActiveId,
            OtherDirectories = OtherDirectories.Where(g => g != prior).ToList(),
            IsNew = prior is null
        };
        if (next.Active is null)
        {
            var first = new ModProfile();
            next.Profiles.Add(first);
            next.ActiveId = first.Id;
        }
        if (ModsPath is not null)
            next.OtherDirectories.Add(new ProfileSet { ModsPath = ModsPath, Profiles = Profiles, ActiveId = ActiveId });
        return next;
    }
}
