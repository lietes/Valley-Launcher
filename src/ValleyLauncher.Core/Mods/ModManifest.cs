using System.Text.Json;

namespace ValleyLauncher.Core.Mods;

/// <summary>manifest.json 里的一条前置依赖。</summary>
public sealed record ModDependency(string UniqueId, bool IsRequired, string? MinimumVersion);

/// <summary>
/// 解析后的 manifest.json。字段缺失是常态（社区里大量 manifest 只有 Name/Author/Version/UniqueID），
/// 所以每个字段都可空，解析失败也不抛异常，交给调用方记成「损坏」问题。
/// </summary>
public sealed class ModManifest
{
    public required string Name { get; init; }

    public string? Author { get; init; }

    public string? Version { get; init; }

    public string? Description { get; init; }

    public required string UniqueId { get; init; }

    public string? EntryDll { get; init; }

    public string? MinimumApiVersion { get; init; }

    /// <summary>内容包指向的模组 UniqueID（ContentPackFor.UniqueID）。</summary>
    public string? ContentPackForUniqueId { get; init; }

    public string? ContentPackForMinimumVersion { get; init; }

    public IReadOnlyList<ModDependency> Dependencies { get; init; } = [];

    public IReadOnlyList<string> UpdateKeys { get; init; } = [];

    public bool IsContentPack => !string.IsNullOrWhiteSpace(ContentPackForUniqueId);

    /// <summary>
    /// 宽松解析：属性名大小写不敏感、缺失字段用占位值。只有「不是 JSON 对象」或
    /// 「没有 UniqueID」才算失败——这两条 SMAPI 也不会加载。
    /// </summary>
    public static bool TryParse(string json, out ModManifest manifest, out string? error)
    {
        manifest = null!;
        error = null;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            error = $"manifest.json 不是合法的 JSON：{ex.Message}";
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "manifest.json 的根节点不是对象。";
                return false;
            }

            var props = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in root.EnumerateObject())
            {
                props[property.Name] = property.Value;
            }

            var uniqueId = GetString(props, "UniqueID");
            if (string.IsNullOrWhiteSpace(uniqueId))
            {
                error = "manifest.json 缺少 UniqueID 字段。";
                return false;
            }

            string? contentPackForId = null;
            string? contentPackForMin = null;
            if (props.TryGetValue("ContentPackFor", out var cpf) && cpf.ValueKind == JsonValueKind.Object)
            {
                var cpfProps = Index(cpf);
                contentPackForId = GetString(cpfProps, "UniqueID");
                contentPackForMin = GetString(cpfProps, "MinimumVersion");
            }

            var dependencies = new List<ModDependency>();
            if (props.TryGetValue("Dependencies", out var deps) && deps.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in deps.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var depProps = Index(item);
                    var depId = GetString(depProps, "UniqueID");
                    if (string.IsNullOrWhiteSpace(depId))
                    {
                        continue;
                    }

                    var required = true;
                    if (depProps.TryGetValue("IsRequired", out var isRequired) &&
                        isRequired.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        required = isRequired.GetBoolean();
                    }

                    dependencies.Add(new ModDependency(depId, required, GetString(depProps, "MinimumVersion")));
                }
            }

            var updateKeys = new List<string>();
            if (props.TryGetValue("UpdateKeys", out var keys) && keys.ValueKind == JsonValueKind.Array)
            {
                foreach (var key in keys.EnumerateArray())
                {
                    if (key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } value)
                    {
                        updateKeys.Add(value);
                    }
                }
            }

            manifest = new ModManifest
            {
                Name = GetString(props, "Name") ?? Path.GetFileNameWithoutExtension(uniqueId),
                Author = GetString(props, "Author"),
                Version = GetString(props, "Version"),
                Description = GetString(props, "Description"),
                UniqueId = uniqueId,
                EntryDll = GetString(props, "EntryDll"),
                MinimumApiVersion = GetString(props, "MinimumApiVersion"),
                ContentPackForUniqueId = contentPackForId,
                ContentPackForMinimumVersion = contentPackForMin,
                Dependencies = dependencies,
                UpdateKeys = updateKeys
            };
            return true;
        }
    }

    private static Dictionary<string, JsonElement> Index(JsonElement obj)
    {
        var props = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in obj.EnumerateObject())
        {
            props[property.Name] = property.Value;
        }

        return props;
    }

    private static string? GetString(Dictionary<string, JsonElement> props, string name)
    {
        if (!props.TryGetValue(name, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }
}
