using System.Text;

namespace ValleyLauncher.Infrastructure.Downloads;

/// <summary>
/// Builds a safe local file name for a downloaded archive. Remote names are untrusted:
/// illegal characters are replaced, path traversal is neutralised, reserved device names are
/// escaped and the length is capped.
/// </summary>
public static class DownloadFileName
{
    private const int MaxStemLength = 100;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    public static string BuildFileName(string? remoteName, string? extension, Uri uri, string? version = null)
    {
        var uriName = string.Empty;
        try
        {
            uriName = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
        }
        catch (Exception)
        {
            // Fall back to the remote display name.
        }

        var uriExtension = Path.GetExtension(uriName);
        var suffix = NormalizeExtension(extension)
                     ?? NormalizeExtension(uriExtension)
                     ?? NormalizeExtension(Path.GetExtension(remoteName))
                     ?? ".download";

        var stem = Clean(remoteName);
        if (stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^suffix.Length];
        }

        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = Clean(Path.GetFileNameWithoutExtension(uriName));
        }

        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = "nexus-download";
        }

        if (stem.Length > MaxStemLength)
        {
            stem = stem[..MaxStemLength].TrimEnd('.', ' ');
        }

        if (ReservedNames.Contains(stem))
        {
            stem = "_" + stem;
        }

        return stem + suffix;
    }

    /// <summary>Returns a path in <paramref name="directory"/> that does not overwrite an existing file.</summary>
    public static string UniquePath(string directory, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!Path.Exists(path))
        {
            return path;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        var extension = Path.GetExtension(fileName);
        for (var index = 2; index < 1000; index++)
        {
            path = Path.Combine(directory, $"{stem} ({index}){extension}");
            if (!Path.Exists(path))
            {
                return path;
            }
        }

        return Path.Combine(directory, $"{stem} {Guid.NewGuid():N}{extension}");
    }

    private static string? NormalizeExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
        {
            return null;
        }

        var value = extension.Trim();
        if (value.StartsWith('.'))
        {
            value = value[1..];
        }

        if (value.Length is < 1 or > 10 || !value.All(char.IsLetterOrDigit))
        {
            return null;
        }

        return "." + value.ToLowerInvariant();
    }

    private static string Clean(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            if (char.IsControl(ch) || ch is '\\' or '/' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
            {
                builder.Append('_');
            }
            else
            {
                builder.Append(ch);
            }
        }

        var cleaned = builder.ToString().Trim(' ', '.');
        while (cleaned.Contains("..", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("..", "_", StringComparison.Ordinal);
        }

        return cleaned;
    }
}
