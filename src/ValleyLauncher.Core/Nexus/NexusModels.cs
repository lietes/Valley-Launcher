namespace ValleyLauncher.Core.Nexus;

/// <summary>Stable facts about the supported Nexus game and endpoints.</summary>
public static class NexusConstants
{
    public const string GameDomain = "stardewvalley";
    public const string GameName = "Stardew Valley";
    public const long GameId = 1303;

    public const string GraphQlEndpoint = "https://api.nexusmods.com/v2/graphql";
    public const string RestBase = "https://api.nexusmods.com";
    public const string WebBase = "https://www.nexusmods.com";

    /// <summary>Version sent in the Application-Version header.</summary>
    public const string ApplicationVersion = "0.2.0";

    /// <summary>Protocol version required by the GraphQL endpoint (node-nexus-api uses 1.5.0).</summary>
    public const string ProtocolVersion = "1.5.0";

    public static string ModPage(long modId) => $"{WebBase}/{GameDomain}/mods/{modId}";

    // nmm=1 让 Nexus 页面偏向 Mod Manager 下载入口，减少免费账号误点 Manual/Slow download。
    public static string ModFilesPage(long modId, long? fileId = null) =>
        fileId is > 0
            ? $"{WebBase}/{GameDomain}/mods/{modId}?tab=files&file_id={fileId}&nmm=1"
            : $"{WebBase}/{GameDomain}/mods/{modId}?tab=files&nmm=1";

    public static string FileInformationPage(long modId, long fileId) =>
        $"{WebBase}/{GameDomain}/mods/{modId}?tab=files&file_id={fileId}&nmm=1";
}

public sealed record NexusGame(long Id, string Domain, string Name);

public enum NexusFileCategory
{
    Unknown = 0,
    Main,
    Update,
    Optional,
    OldVersion,
    Miscellaneous,
    Removed,
    Archived
}

public static class NexusFileCategories
{
    public static NexusFileCategory Parse(string? value) => value?.ToUpperInvariant() switch
    {
        "MAIN" => NexusFileCategory.Main,
        "UPDATE" => NexusFileCategory.Update,
        "OPTIONAL" => NexusFileCategory.Optional,
        "OLD_VERSION" => NexusFileCategory.OldVersion,
        "MISCELLANEOUS" => NexusFileCategory.Miscellaneous,
        "REMOVED" => NexusFileCategory.Removed,
        "ARCHIVED" => NexusFileCategory.Archived,
        _ => NexusFileCategory.Unknown
    };

    public static string ToDisplayName(this NexusFileCategory category) => category switch
    {
        NexusFileCategory.Main => "主要文件",
        NexusFileCategory.Update => "更新补丁",
        NexusFileCategory.Optional => "可选文件",
        NexusFileCategory.OldVersion => "旧版本",
        NexusFileCategory.Miscellaneous => "其它文件",
        NexusFileCategory.Removed => "已移除",
        NexusFileCategory.Archived => "已归档",
        _ => "未分类"
    };

    /// <summary>Files users may reasonably pick for a manual install (Archived stays blocked).</summary>
    public static bool IsSelectable(this NexusFileCategory category) =>
        category is NexusFileCategory.Main or NexusFileCategory.Update
            or NexusFileCategory.Optional or NexusFileCategory.Miscellaneous
            or NexusFileCategory.OldVersion or NexusFileCategory.Unknown;
}

public sealed record NexusModFile(
    long FileId,
    long ModId,
    string Name,
    string Version,
    NexusFileCategory Category,
    string? Extension,
    long SizeBytes,
    DateTimeOffset? UploadedAt,
    string Description,
    bool Primary,
    long TotalDownloads)
{
    public bool SizeIsEstimate { get; init; }

    public bool IsZip => string.Equals(Extension, "zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>用户已选定文件时允许缺少扩展名，实际安装仍须通过 ZIP 检查。自动选包另有更严格的规则。</summary>
    public bool CanDownloadFromLink => Category.IsSelectable() && (IsZip || string.IsNullOrWhiteSpace(Extension));

    public string SizeText => FormatBytes(SizeBytes);

    internal static string FormatBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return "未知大小";
        }

        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }
}

public sealed record NexusModSummary(
    long ModId,
    string Name,
    string Author,
    string Summary,
    string Version,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt,
    long Downloads,
    long Endorsements,
    string Category,
    string? ThumbnailUrl,
    string? PictureUrl,
    bool AdultContent)
{
    public string WebUrl => NexusConstants.ModPage(ModId);
}

public sealed record NexusRequirement(
    long? ModId,
    string Name,
    string? Url,
    string? Notes,
    bool External);

public sealed record NexusDlcRequirement(string Name, string? Notes);

public sealed record NexusRequirements(
    IReadOnlyList<NexusRequirement> Mods,
    IReadOnlyList<NexusDlcRequirement> Dlc,
    bool Known)
{
    public static readonly NexusRequirements Unknown =
        new([], [], false);

    public static readonly NexusRequirements None =
        new([], [], true);

    public bool HasAny => Mods.Count > 0 || Dlc.Count > 0;
}

public sealed record NexusModDetail(
    long ModId,
    string Name,
    string Author,
    string Summary,
    string Version,
    string Description,
    DateTimeOffset? CreatedAt,
    DateTimeOffset? UpdatedAt,
    long Downloads,
    long Endorsements,
    string Category,
    IReadOnlyList<string> Tags,
    string? ThumbnailUrl,
    string? PictureUrl,
    bool AdultContent,
    bool DirectDownloadEnabled,
    long FileSizeKb,
    NexusRequirements Requirements,
    IReadOnlyList<NexusModFile> Files)
{
    public string WebUrl => NexusConstants.ModPage(ModId);

    public NexusModFile? PrimaryFile =>
        Files.FirstOrDefault(file => file.Primary) ?? Files.FirstOrDefault();
}

public sealed record NexusPage<T>(IReadOnlyList<T> Items, int TotalCount)
{
    public static NexusPage<T> Empty { get; } = new([], 0);
}

public enum NexusModSort
{
    Popular = 0,
    Newest = 1,
    Updated = 2,
    Relevance = 3,
    Trending = 4,
    Endorsed = 5
}

public sealed record NexusModQuery(
    string? SearchText,
    NexusModSort Sort,
    int Offset,
    int Count,
    long? ModId = null,
    string? Category = null)
{
    public bool IsSearch => !string.IsNullOrWhiteSpace(SearchText);

    /// <summary>按模组尾号查一条结果：仍然走搜索列表，不直接跳详情。</summary>
    public bool IsModId => ModId.HasValue;

    public bool HasCategory => !string.IsNullOrWhiteSpace(Category);

    public static NexusModQuery Browse(NexusModSort sort, int offset, int count, string? category = null) =>
        new(null, sort, offset, count, null, category);

    public static NexusModQuery Search(string text, int offset, int count, string? category = null) =>
        new(text, NexusModSort.Relevance, offset, count, null, category);

    public static NexusModQuery ById(long modId, NexusModSort sort, int offset, int count) =>
        new(null, sort, offset, count, modId);
}

public sealed record NexusUser(long UserId, string Name, bool IsPremium);

public sealed record NexusRateLimitInfo(
    int? HourlyRemaining,
    int? DailyRemaining,
    DateTimeOffset? DailyReset)
{
    public static readonly NexusRateLimitInfo Unknown = new(null, null, null);

    public string Describe()
    {
        if (DailyRemaining is null && HourlyRemaining is null)
        {
            return string.Empty;
        }

        var parts = new List<string>(2);
        if (HourlyRemaining is { } hourly)
        {
            parts.Add($"本小时剩余 {hourly}");
        }

        if (DailyRemaining is { } daily)
        {
            parts.Add($"今日剩余 {daily}");
        }

        return string.Join(" · ", parts);
    }
}
