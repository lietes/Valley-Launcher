namespace ValleyLauncher.Core.Models;

/// <summary>
/// 一个够用的语义化版本：major.minor.patch[-prerelease][+build]。
/// 缺少的段按 0 处理（"1.2" == "1.2.0"）；无法解析时 <see cref="TryParse"/> 返回 false，
/// 调用方负责显示「未知」而不是猜一个值。
/// </summary>
public sealed class SemanticVersion : IComparable<SemanticVersion>, IEquatable<SemanticVersion>
{
    private SemanticVersion(int major, int minor, int patch, string? prerelease, int revision = 0)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        Revision = revision;
        Prerelease = prerelease ?? string.Empty;
    }

    public int Major { get; }

    public int Minor { get; }

    public int Patch { get; }

    public int Revision { get; }

    public string Prerelease { get; }

    public bool IsPrerelease => Prerelease.Length > 0;

    public static SemanticVersion Zero { get; } = new(0, 0, 0, null);

    public static bool TryParse(string? text, out SemanticVersion version)
    {
        version = Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();

        // 去掉 build 元数据（+xxx），它不参与比较。
        var plus = value.IndexOf('+');
        if (plus >= 0)
        {
            value = value[..plus];
        }

        string? prerelease = null;
        var dash = value.IndexOf('-');
        if (dash > 0)
        {
            prerelease = value[(dash + 1)..];
            value = value[..dash];
        }

        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4)
        {
            return false;
        }

        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out var number) || number < 0)
            {
                return false;
            }

            numbers[i] = number;
        }

        version = new SemanticVersion(numbers[0], numbers[1], numbers[2], prerelease, numbers[3]);
        return true;
    }

    public static SemanticVersion Parse(string text)
        => TryParse(text, out var version)
            ? version
            : throw new FormatException($"不是合法的版本号：{text}");

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var result = Major.CompareTo(other.Major);
        if (result != 0)
        {
            return result;
        }

        result = Minor.CompareTo(other.Minor);
        if (result != 0)
        {
            return result;
        }

        result = Patch.CompareTo(other.Patch);
        if (result != 0)
        {
            return result;
        }

        result = Revision.CompareTo(other.Revision);
        if (result != 0) return result;

        // 带预发布标记的版本低于同号正式版。
        if (IsPrerelease && !other.IsPrerelease)
        {
            return -1;
        }

        if (!IsPrerelease && other.IsPrerelease)
        {
            return 1;
        }

        if (string.Equals(Prerelease, other.Prerelease, StringComparison.OrdinalIgnoreCase)) return 0;
        var left = Prerelease.Split('.');
        var right = other.Prerelease.Split('.');
        for (var i = 0; i < Math.Min(left.Length, right.Length); i++)
        {
            var a = left[i];
            var b = right[i];
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) continue;
            var aNumeric = a.Length > 0 && a.All(char.IsAsciiDigit);
            var bNumeric = b.Length > 0 && b.All(char.IsAsciiDigit);
            if (aNumeric != bNumeric) return aNumeric ? -1 : 1;
            if (aNumeric)
            {
                var aNorm = NormalizeDigits(a);
                var bNorm = NormalizeDigits(b);
                if (aNorm.Length != bNorm.Length) return aNorm.Length.CompareTo(bNorm.Length);
                var numCmp = string.CompareOrdinal(aNorm, bNorm);
                if (numCmp != 0) return numCmp;
                continue;
            }
            var cmp = string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            if (cmp != 0) return cmp;
        }
        return left.Length.CompareTo(right.Length);
    }

    private static string NormalizeDigits(string digits)
    {
        var trimmed = digits.TrimStart('0');
        return trimmed.Length == 0 ? "0" : trimmed;
    }

    public bool Equals(SemanticVersion? other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemanticVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Major);
        hash.Add(Minor);
        hash.Add(Patch);
        hash.Add(Revision);
        if (IsPrerelease)
        {
            foreach (var part in Prerelease.Split('.'))
            {
                var norm = part.Length > 0 && part.All(char.IsAsciiDigit)
                    ? NormalizeDigits(part)
                    : part.ToLowerInvariant();
                hash.Add(norm, StringComparer.Ordinal);
            }
        }
        return hash.ToHashCode();
    }

    public override string ToString()
    {
        var core = $"{Major}.{Minor}.{Patch}";
        if (Revision > 0) core += $".{Revision}";
        return IsPrerelease ? $"{core}-{Prerelease}" : core;
    }

    public static bool operator <(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) < 0;

    public static bool operator >(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) > 0;

    public static bool operator <=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) <= 0;

    public static bool operator >=(SemanticVersion left, SemanticVersion right) => left.CompareTo(right) >= 0;
}
