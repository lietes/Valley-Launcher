namespace ValleyLauncher.Core.Nexus;

public enum NxmParseError
{
    None = 0,
    Empty,
    NotNxm,
    Malformed,
    UnsupportedGame,
    UnsupportedLink,
    MissingFileId,
    InvalidId
}

/// <summary>A validated nxm:// link for the supported game.</summary>
public sealed record NxmLink(
    string Raw,
    string GameDomain,
    long ModId,
    long FileId,
    string? Key,
    long? Expires,
    long? UserId)
{
    public const long MinUnixSeconds = -62135596800L;
    public const long MaxUnixSeconds = 253402300799L;

    public bool HasCredentials => !string.IsNullOrWhiteSpace(Key) && Expires is > 0 and <= MaxUnixSeconds;

    public DateTimeOffset? ExpiresAtUtc => Expires is > 0 and <= MaxUnixSeconds
        ? DateTimeOffset.FromUnixTimeSeconds(Expires.Value)
        : null;

    public bool IsExpired(DateTimeOffset now) =>
        ExpiresAtUtc is { } expires && expires <= now;

    public string WebUrl => NexusConstants.ModFilesPage(ModId, FileId);
}

public static class NxmLinkParser
{
    public static bool TryParse(string? raw, out NxmLink? link, out NxmParseError error)
    {
        link = null;
        error = NxmParseError.None;

        var text = raw?.Trim().Trim('"', '\'');
        if (string.IsNullOrWhiteSpace(text))
        {
            error = NxmParseError.Empty;
            return false;
        }

        if (!text.StartsWith("nxm:", StringComparison.OrdinalIgnoreCase))
        {
            error = NxmParseError.NotNxm;
            return false;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            error = NxmParseError.Malformed;
            return false;
        }

        if (!string.Equals(uri.Scheme, "nxm", StringComparison.OrdinalIgnoreCase))
        {
            error = NxmParseError.NotNxm;
            return false;
        }

        var domain = uri.Host;
        if (string.IsNullOrWhiteSpace(domain))
        {
            // Uri may fold the authority into UserInfo for unknown schemes on some inputs.
            domain = uri.UserInfo;
        }

        domain = domain?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.Equals(domain, NexusConstants.GameDomain, StringComparison.OrdinalIgnoreCase))
        {
            error = string.IsNullOrEmpty(domain) ? NxmParseError.Malformed : NxmParseError.UnsupportedGame;
            return false;
        }

        var segments = uri.AbsolutePath
            .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (segments.Length < 3
            || !string.Equals(segments[0], "mods", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(segments[2], "files", StringComparison.OrdinalIgnoreCase))
        {
            error = NxmParseError.UnsupportedLink;
            return false;
        }

        if (segments.Length < 4)
        {
            error = NxmParseError.MissingFileId;
            return false;
        }

        if (!long.TryParse(segments[1], out var modId) || modId <= 0)
        {
            error = NxmParseError.InvalidId;
            return false;
        }

        if (!long.TryParse(segments[3], out var fileId) || fileId <= 0)
        {
            error = NxmParseError.InvalidId;
            return false;
        }

        var query = ParseQuery(uri.Query);
        var key = query.TryGetValue("key", out var keyValue) && !string.IsNullOrWhiteSpace(keyValue)
            ? keyValue
            : null;

        long? expires = null;
        if (query.TryGetValue("expires", out var expireText) && !string.IsNullOrWhiteSpace(expireText))
        {
            if (!long.TryParse(expireText, out var parsedExpires)
                || parsedExpires < NxmLink.MinUnixSeconds
                || parsedExpires > NxmLink.MaxUnixSeconds)
            {
                error = NxmParseError.Malformed;
                return false;
            }

            expires = parsedExpires;
        }

        long? userId = null;
        if (query.TryGetValue("user_id", out var userText) && long.TryParse(userText, out var parsedUser))
        {
            userId = parsedUser;
        }

        link = new NxmLink(text, domain, modId, fileId, key, expires, userId);
        return true;
    }

    public static string DescribeError(NxmParseError error) => error switch
    {
        NxmParseError.Empty => "链接为空。",
        NxmParseError.NotNxm => "这不是 nxm:// 链接。",
        NxmParseError.Malformed => "nxm 链接格式不正确。",
        NxmParseError.UnsupportedGame => $"该链接属于其它游戏，当前只支持 {NexusConstants.GameName}（{NexusConstants.GameDomain}）。",
        NxmParseError.UnsupportedLink => "该链接不是模组文件链接（目前不支持收藏集链接）。",
        NxmParseError.MissingFileId => "链接缺少文件编号。",
        NxmParseError.InvalidId => "链接中的模组或文件编号无效。",
        _ => "未知的 nxm 链接问题。"
    };

    private static Dictionary<string, string> ParseQuery(string? query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(query))
        {
            return result;
        }

        var trimmed = query.TrimStart('?');
        foreach (var pair in trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }

            var name = Uri.UnescapeDataString(pair[..index]);
            var value = Uri.UnescapeDataString(pair[(index + 1)..]);
            if (!string.IsNullOrEmpty(name))
            {
                result[name] = value;
            }
        }

        return result;
    }
}
