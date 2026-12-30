using System.Globalization;
using System.Text.RegularExpressions;
using ValleyLauncher.Core.Models;

namespace ValleyLauncher.Core.Nexus;

/// <summary>
/// Shared helper for extracting Nexus mod IDs from SMAPI manifest UpdateKeys
/// (supports "Nexus:1915", "Nexus: 1915", "Nexus:1915@subkey").
/// </summary>
public static class NexusUpdateKeyParser
{
    public static long? TryParseNexusModId(IReadOnlyList<string>? updateKeys)
    {
        if (updateKeys is null || updateKeys.Count == 0)
        {
            return null;
        }

        foreach (var raw in updateKeys)
        {
            if (TryParseSingle(raw, out var id))
            {
                return id;
            }
        }

        return null;
    }

    public static bool HasAnyNexusKey(IReadOnlyList<string>? updateKeys)
    {
        if (updateKeys is null || updateKeys.Count == 0)
        {
            return false;
        }

        foreach (var raw in updateKeys)
        {
            if (!string.IsNullOrWhiteSpace(raw)
                && raw.TrimStart().StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static bool MatchesNexusModId(IReadOnlyList<string>? updateKeys, long modId)
    {
        if (modId <= 0 || updateKeys is null || updateKeys.Count == 0)
        {
            return false;
        }

        foreach (var raw in updateKeys)
        {
            if (TryParseSingle(raw, out var id) && id == modId)
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryParseSingle(string? raw, out long modId)
    {
        modId = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("Nexus:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var value = trimmed["Nexus:".Length..].Trim();
        var subkey = value.IndexOf('@');
        if (subkey >= 0)
        {
            value = value[..subkey].Trim();
        }

        return value.Length > 0
            && value.All(char.IsAsciiDigit)
            && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out modId)
            && modId > 0;
    }
}

/// <summary>
/// Conservatively extracts a prerequisite's minimum required version from Nexus requirement notes.
/// Designed for high precision / zero false positives: rejects notes that mention the parent mod's
/// own version (e.g. "Required for FTM v1.16.0 or newer", "(> 1.24 has no other dependencies)") or
/// the Stardew Valley game version ("For SDV 1.6+").
/// </summary>
public static partial class NexusRequirementVersionParser
{
    // A semver token with at least major.minor (never matches bare integers like "2" or "2024").
    private const string VersionPattern = @"(?<ver>\d+\.\d+(?:\.\d+){0,2}(?:-[0-9A-Za-z.-]+)?)";

    [GeneratedRegex(
        @"^(?:(?:>=|≥|>)\s*)?v?" + VersionPattern + @"(?:\s*(?:\+|or\s+(?:newer|higher|later|greater|above)|and\s+(?:up|above|newer|higher|later)|以上|及以上))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BareVersionRegex();

    [GeneratedRegex(
        @"^(?:至少|最低|需要?|需)\s*(?:(?:>=|≥)\s*)?v?" + VersionPattern + @"(?:\s*(?:\+|以上|及以上))?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChineseBareRequirementRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9_])(?:requires?|needs?|minimum(?:\s+versions?)?|min\.?(?:\s+versions?)?|at\s+least|versions?|ver\.?|需要?|最低(?:版本)?|至少)\s*[:：]?\s*(?:(?:>=|≥)\s*)?v?" + VersionPattern + @"(?:\s*(?:\+|or\s+(?:newer|higher|later|greater|above)|and\s+(?:up|above|newer|higher|later)|以上|及以上))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExplicitRequirementRegex();

    [GeneratedRegex(
        @"(?:>=|≥)\s*v?" + VersionPattern + @"(?![A-Za-z0-9.])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OperatorVersionRegex();

    [GeneratedRegex(
        @"(?<![A-Za-z0-9.])v?" + VersionPattern + @"\s*(?:\+|or\s+(?:newer|higher|later|greater|above)|and\s+(?:up|above|newer|higher|later)|以上|及以上)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SuffixPlusVersionRegex();

    // Contexts right before a version that indicate the version belongs to the parent mod, game, or a "tested on" note rather than a minimum requirement.
    [GeneratedRegex(
        @"(?:\bfor\b|\bin\b|\bsince\b|\bbefore\b|\bafter\b|\bfrom\b|\buntil\b|\btested\s+(?:on|with)\b|\bolder\s+versions?\b|\bno\s+other\s+dependencies\b|\bstardew\s+valley\b|\bsdv\b|\bgame(?:\s+version)?\b|星露谷|游戏版本)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForeignSubjectContextRegex();

    // Rejects strictly-greater parent-mod changelog notes like "(> 1.24 has no other dependencies, ...)".
    [GeneratedRegex(
        @"(?:\bno\s+other\s+dependencies\b|\bolder\s+versions?\b|\bneed\s+\w+\b|\brequires?\s+pytk\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ParentChangelogTrapRegex();

    [GeneratedRegex(
        @"^\s*(?:of\s+(?:this\s+mod|the\s+game|stardew(?:\s+valley)?|sdv)|(?:stardew(?:\s+valley)?|sdv)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForeignObjectAfterRegex();

    public static bool TryExtractMinimumVersion(
        string? notes,
        string? requirementName,
        out SemanticVersion minimumVersion,
        out bool isBareVersionNote)
    {
        minimumVersion = SemanticVersion.Zero;
        isBareVersionNote = false;

        if (string.IsNullOrWhiteSpace(notes))
        {
            return false;
        }

        var cleaned = NormalizeNote(notes);
        if (cleaned.Length == 0 || ParentChangelogTrapRegex().IsMatch(cleaned))
        {
            return false;
        }

        // 1. Pure version note ("4.0.6", "v4.1.7+", ">= 2.0", "v1.16.0 or higher", "至少 4.0")
        var bare = BareVersionRegex().Match(cleaned);
        if (bare.Success && SemanticVersion.TryParse(bare.Groups["ver"].Value, out minimumVersion))
        {
            // Exclude lone ">" without "=" only when it looks like a sentence fragment; bare "> 4.0" is accepted if pure.
            isBareVersionNote = true;
            return true;
        }

        var zhBare = ChineseBareRequirementRegex().Match(cleaned);
        if (zhBare.Success && SemanticVersion.TryParse(zhBare.Groups["ver"].Value, out minimumVersion))
        {
            isBareVersionNote = true;
            return true;
        }

        // 2. Named prerequisite prefix ("SMAPI 4.0+", "Content Patcher v2.0 or higher", "SpaceCore >= 1.17")
        if (!string.IsNullOrWhiteSpace(requirementName)
            && TryMatchNamedPrerequisite(cleaned, requirementName, out minimumVersion, out isBareVersionNote))
        {
            return true;
        }

        // 3. Explicit requirement keyword immediately before the version ("Requires v2.0+", "Minimum version: 1.16.0")
        foreach (Match match in ExplicitRequirementRegex().Matches(cleaned))
        {
            if (IsPrecededByForeignSubject(cleaned, match.Index)
                || IsFollowedByForeignObject(cleaned, match.Index + match.Length))
            {
                continue;
            }

            if (SemanticVersion.TryParse(match.Groups["ver"].Value, out minimumVersion))
            {
                isBareVersionNote = match.Index == 0 && match.Length == cleaned.Length;
                return true;
            }
        }

        // 4. Operator ">= v2.0" or "v2.0+" / "v2.0 or higher" ONLY if not referring to parent mod / game version.
        foreach (Match match in OperatorVersionRegex().Matches(cleaned))
        {
            if (IsPrecededByForeignSubject(cleaned, match.Index)
                || IsFollowedByForeignObject(cleaned, match.Index + match.Length))
            {
                continue;
            }

            if (SemanticVersion.TryParse(match.Groups["ver"].Value, out minimumVersion))
            {
                return true;
            }
        }

        foreach (Match match in SuffixPlusVersionRegex().Matches(cleaned))
        {
            if (IsPrecededByForeignSubject(cleaned, match.Index)
                || IsFollowedByForeignObject(cleaned, match.Index + match.Length))
            {
                continue;
            }

            if (SemanticVersion.TryParse(match.Groups["ver"].Value, out minimumVersion))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMatchNamedPrerequisite(
        string cleaned,
        string requirementName,
        out SemanticVersion minimumVersion,
        out bool isBareVersionNote)
    {
        minimumVersion = SemanticVersion.Zero;
        isBareVersionNote = false;

        var candidates = new List<string>(3);
        var fullName = requirementName.Trim();
        if (fullName.Length >= 3)
        {
            candidates.Add(fullName);
        }

        // Common Nexus format: "SMAPI - Stardew Modding API" -> also match "SMAPI".
        var dashIdx = fullName.IndexOf(" - ", StringComparison.Ordinal);
        if (dashIdx >= 3)
        {
            candidates.Add(fullName[..dashIdx].Trim());
        }

        // Common Nexus format: "Generic Mod Config Menu (GMCM)" -> also match "GMCM" and base name.
        var openParen = fullName.IndexOf('(');
        var closeParen = fullName.IndexOf(')');
        if (openParen > 0 && closeParen > openParen + 2)
        {
            var baseName = fullName[..openParen].Trim();
            if (baseName.Length >= 3) candidates.Add(baseName);
            var abbr = fullName[(openParen + 1)..closeParen].Trim();
            if (abbr.Length >= 3) candidates.Add(abbr);
        }

        foreach (var alias in candidates)
        {
            var idx = cleaned.IndexOf(alias, StringComparison.OrdinalIgnoreCase);
            if (idx < 0 || IsPrecededByForeignSubject(cleaned, idx)) continue;

            var after = cleaned[(idx + alias.Length)..].TrimStart(' ', ':', '：', '-');
            var m = Regex.Match(
                after,
                @"^(?:(?:version|ver\.?)\s*)?(?:(?:>=|≥)\s*)?v?" + VersionPattern + @"(?:\s*(?:\+|or\s+(?:newer|higher|later|greater|above)|and\s+(?:up|above|newer|higher|later)|以上|及以上))?",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (m.Success && SemanticVersion.TryParse(m.Groups["ver"].Value, out minimumVersion))
            {
                var matchedEnd = idx + alias.Length + (cleaned[(idx + alias.Length)..].Length - after.Length) + m.Length;
                isBareVersionNote = idx == 0 && matchedEnd == cleaned.Length;
                return true;
            }
        }

        return false;
    }

    private static bool IsPrecededByForeignSubject(string text, int matchStart)
    {
        if (matchStart <= 0)
        {
            return false;
        }

        // Look at the clause before the match (after the last sentence separator).
        var clauseStart = text.LastIndexOfAny(['.', ';', '\n', '。', '；'], matchStart - 1) + 1;
        var prefix = text[clauseStart..matchStart];
        return ForeignSubjectContextRegex().IsMatch(prefix);
    }

    private static bool IsFollowedByForeignObject(string text, int matchEnd)
    {
        if (matchEnd >= text.Length)
        {
            return false;
        }

        var suffix = text[matchEnd..];
        return ForeignObjectAfterRegex().IsMatch(suffix);
    }

    private static string NormalizeNote(string raw)
    {
        var text = raw.Trim();
        // Strip matching outer parentheses/brackets and trailing sentence period.
        while (text.Length >= 2
               && ((text[0] == '(' && text[^1] == ')')
                   || (text[0] == '[' && text[^1] == ']')
                   || (text[0] == '（' && text[^1] == '）')))
        {
            text = text[1..^1].Trim();
        }

        return text.TrimEnd('.', '。', '!', '！').Trim();
    }
}
