using System.Text.Json;

namespace ValleyLauncher.Infrastructure.Nexus;

internal static class JsonHelpers
{
    public static bool TryGetObjectProperty(this JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value))
        {
            return true;
        }

        value = default;
        return false;
    }

    public static string GetString(this JsonElement element, string name)
    {
        if (!element.TryGetObjectProperty(name, out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return string.Empty;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : value.ToString();
    }

    public static string? GetNullableString(this JsonElement element, string name)
    {
        var value = GetString(element, name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static long GetLong(this JsonElement element, string name)
    {
        if (!element.TryGetObjectProperty(name, out var value))
        {
            return 0;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var number) => number,
            JsonValueKind.String when long.TryParse(value.GetString(), out var parsed) => parsed,
            _ => 0
        };
    }

    public static int GetInt(this JsonElement element, string name) =>
        (int)Math.Clamp(GetLong(element, name), int.MinValue, int.MaxValue);

    public static bool GetBool(this JsonElement element, string name) =>
        element.TryGetObjectProperty(name, out var value) &&
        value.ValueKind == JsonValueKind.True;

    public static DateTimeOffset? GetDate(this JsonElement element, string name)
    {
        var text = GetNullableString(element, name);
        return DateTimeOffset.TryParse(text, out var parsed) ? parsed : null;
    }

    private const long MaxUnixSeconds = 253402300799L;

    public static DateTimeOffset? FromUnixSeconds(this JsonElement element, string name)
    {
        var value = GetLong(element, name);
        return value is > 0 and <= MaxUnixSeconds ? DateTimeOffset.FromUnixTimeSeconds(value) : null;
    }
}
