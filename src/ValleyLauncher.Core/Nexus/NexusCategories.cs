namespace ValleyLauncher.Core.Nexus;

public sealed record NexusCategoryInfo(string RawName, string DisplayName, string GroupName);

public sealed record NexusCategoryGroup(string Title, IReadOnlyList<NexusCategoryInfo> Items);

public sealed record NexusSortOption(NexusModSort Sort, string Label, string? Hint);

/// <summary>
/// Nexus Mods 星露谷物语（gameId=1303）官方 26 个分类、6 大逻辑分组与中英映射表。
/// </summary>
public static class NexusCategories
{
    public static IReadOnlyList<NexusCategoryGroup> Groups { get; } =
    [
        new("玩法与扩展",
        [
            new("Gameplay Mechanics", "游戏机制", "玩法与扩展"),
            new("Expansions", "扩展包", "玩法与扩展"),
            new("Items", "物品", "玩法与扩展"),
            new("Crops", "作物", "玩法与扩展"),
            new("Crafting", "制作与加工", "玩法与扩展"),
            new("Fishing", "钓鱼", "玩法与扩展"),
        ]),
        new("角色与剧情",
        [
            new("Characters", "NPC", "角色与剧情"),
            new("New Characters", "新增 NPC", "角色与剧情"),
            new("Portraits", "立绘", "角色与剧情"),
            new("Dialogue", "对话", "角色与剧情"),
            new("Events", "剧情事件", "角色与剧情"),
        ]),
        new("地图与建筑",
        [
            new("Maps", "地图", "地图与建筑"),
            new("Locations", "场景和地点", "地图与建筑"),
            new("Buildings", "建筑", "地图与建筑"),
            new("Furniture", "家具", "地图与建筑"),
            new("Interiors", "内饰", "地图与建筑"),
        ]),
        new("动物与宠物",
        [
            new("Livestock and Animals", "畜牧与动物", "动物与宠物"),
            new("Pets / Horses", "宠物与马匹", "动物与宠物"),
        ]),
        new("外观与视听",
        [
            new("Visuals and Graphics", "画面美化", "外观与视听"),
            new("Player", "玩家外观", "外观与视听"),
            new("Clothing", "服饰", "外观与视听"),
            new("Audio", "音乐与音效", "外观与视听"),
        ]),
        new("界面与工具",
        [
            new("User Interface", "界面", "界面与工具"),
            new("Modding Tools", "前置与工具", "界面与工具"),
            new("Cheats", "辅助与作弊", "界面与工具"),
            new("Miscellaneous", "其他", "界面与工具"),
        ]),
    ];

    public static IReadOnlyList<NexusCategoryInfo> All { get; } =
        Groups.SelectMany(g => g.Items).ToArray();

    private static readonly Dictionary<string, string> DisplayByRaw =
        All.ToDictionary(c => c.RawName, c => c.DisplayName, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Nexus GraphQL 的 categoryName 走分词匹配：筛选 "Characters" 会连带命中 "New Characters"。
    /// 返回名称包含当前分类名的同级官方分类，供查询层用 NOT_EQUALS 精确排除。
    /// </summary>
    public static IReadOnlyList<string> GetExcludedSiblingCategories(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return [];
        }

        var trimmed = rawName.Trim();
        List<string>? excluded = null;
        foreach (var item in All)
        {
            if (item.RawName.Equals(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (item.RawName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                excluded ??= [];
                excluded.Add(item.RawName);
            }
        }

        return excluded is null ? [] : excluded;
    }

    public static IReadOnlyList<NexusSortOption> SortOptions { get; } =
    [
        new(NexusModSort.Popular, "下载最多", null),
        new(NexusModSort.Trending, "近期热门", "近 30 天"),
        new(NexusModSort.Endorsed, "推荐最多", null),
        new(NexusModSort.Newest, "最新发布", null),
        new(NexusModSort.Updated, "最近更新", null),
    ];

    public static string Translate(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return string.Empty;
        }

        var trimmed = rawName.Trim();
        return DisplayByRaw.TryGetValue(trimmed, out var label) ? label : trimmed;
    }

    public static string SortLabel(NexusModSort sort) => sort switch
    {
        NexusModSort.Trending => "近期热门",
        NexusModSort.Endorsed => "推荐最多",
        NexusModSort.Newest => "最新发布",
        NexusModSort.Updated => "最近更新",
        NexusModSort.Relevance => "相关度",
        _ => "下载最多"
    };
}
