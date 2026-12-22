namespace ValleyLauncher.Core.Nexus;

public enum NexusInputKind
{
    Empty = 0,
    Keyword,
    ModId,
    NexusUrl,
    NxmLink,
    Invalid
}

public sealed record NexusInput(
    NexusInputKind Kind,
    string Keyword,
    long ModId,
    string? Error)
{
    public bool IsDirect => Kind is NexusInputKind.ModId
        or NexusInputKind.NexusUrl
        or NexusInputKind.NxmLink;

    public static NexusInput Empty { get; } = new(NexusInputKind.Empty, string.Empty, 0, null);

    public static NexusInput Search(string keyword) =>
        new(NexusInputKind.Keyword, keyword, 0, null);

    public static NexusInput Direct(NexusInputKind kind, long modId) =>
        new(kind, string.Empty, modId, null);

    public static NexusInput Invalid(string error) =>
        new(NexusInputKind.Invalid, string.Empty, 0, error);
}

/// <summary>
/// Classifies what the user typed in the Discover search box: free-text keyword,
/// a bare mod id, a www.nexusmods.com mod URL, or an nxm:// link.
/// </summary>
public static class NexusInputParser
{
    public static NexusInput Parse(string? raw)
    {
        var text = raw?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return NexusInput.Empty;
        }

        if (text.StartsWith("nxm:", StringComparison.OrdinalIgnoreCase))
        {
            if (!NxmLinkParser.TryParse(text, out var link, out var error))
            {
                return NexusInput.Invalid(NxmLinkParser.DescribeError(error));
            }

            return NexusInput.Direct(NexusInputKind.NxmLink, link!.ModId);
        }

        if (LooksLikeUrl(text))
        {
            return ParseUrl(text);
        }

        if (IsDigits(text) && text.Length <= 9 && long.TryParse(text, out var id) && id > 0)
        {
            return NexusInput.Direct(NexusInputKind.ModId, id);
        }

        return NexusInput.Search(text);
    }

    private static NexusInput ParseUrl(string text)
    {
        var candidate = text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? text
                : "https://" + text;

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return NexusInput.Invalid("链接格式不正确。");
        }

        var host = uri.Host.TrimEnd('.').ToLowerInvariant();
        if (!host.Equals("nexusmods.com", StringComparison.Ordinal)
            && !host.EndsWith(".nexusmods.com", StringComparison.Ordinal))
        {
            return NexusInput.Invalid("只支持 nexusmods.com 的模组链接。");
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // /{game}/mods/{modId}
        if (segments.Length < 3 || !string.Equals(segments[1], "mods", StringComparison.Ordinal))
        {
            return NexusInput.Invalid("链接不是模组页面。请使用 /stardewvalley/mods/<编号> 形式的链接。");
        }

        if (!string.Equals(segments[0], NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
        {
            return NexusInput.Invalid($"该链接属于其它游戏，当前只支持 {NexusConstants.GameName}。");
        }

        if (!long.TryParse(segments[2], out var modId) || modId <= 0)
        {
            return NexusInput.Invalid("链接中的模组编号无效。");
        }

        return NexusInput.Direct(NexusInputKind.NexusUrl, modId);
    }

    private static bool LooksLikeUrl(string text) =>
        text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase)
        || text.Contains("nexusmods.com", StringComparison.OrdinalIgnoreCase);

    private static bool IsDigits(string text)
    {
        foreach (var ch in text)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return text.Length > 0;
    }
}
