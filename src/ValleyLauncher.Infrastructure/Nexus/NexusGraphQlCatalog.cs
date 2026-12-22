using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

/// <summary>
/// Anonymous GraphQL v2 catalog access (list, keyword search, detail, files).
/// Authenticated requests are never required for browsing; the personal API key is only
/// used by the REST client for validation and download links.
/// </summary>
public sealed class NexusGraphQlCatalog : INexusCatalog
{
    private const string BrowseQuery = """
        query Mods($facets: ModsFacet, $filter: ModsFilter, $sort: [ModsSort!], $offset: Int, $count: Int) {
          mods(facets: $facets, filter: $filter, sort: $sort, offset: $offset, count: $count) {
            totalCount
            nodes {
              modId name author summary version createdAt updatedAt downloads endorsements
              category thumbnailUrl pictureUrl adultContent
            }
          }
        }
        """;

    private const string DetailQuery = """
        query Detail($gameId: ID!, $modId: ID!) {
          mod(gameId: $gameId, modId: $modId) {
            modId name author summary version description createdAt updatedAt downloads endorsements
            category tags { name } thumbnailUrl pictureUrl adultContent directDownloadEnabled fileSize
            modRequirements {
              nexusRequirements {
                totalCount
                nodes { modId modName url notes externalRequirement }
              }
              dlcRequirements { notes gameExpansion { name } }
            }
          }
          files: modFiles(gameId: $gameId, modId: $modId) {
            fileId name version category description date size sizeInBytes detectedFileExtension primary totalDownloads
          }
        }
        """;

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        MaxDepth = 64
    };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly HttpClient _http;
    private readonly NexusRequestThrottle _throttle;

    public NexusGraphQlCatalog(HttpClient http, NexusRequestThrottle throttle)
    {
        _http = http;
        _throttle = throttle;
    }

    public async Task<NexusPage<NexusModSummary>> GetModsAsync(
        NexusModQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var variables = new Dictionary<string, object?>
        {
            ["facets"] = new Dictionary<string, object?>
            {
                ["gameDomainName"] = new[] { NexusConstants.GameDomain }
            },
            ["sort"] = new[] { BuildSort(query.Sort) },
            ["offset"] = Math.Max(0, query.Offset),
            ["count"] = Math.Clamp(query.Count, 1, 100)
        };

        if (query.IsModId)
        {
            // 尾号搜索也走列表：只筛出这一条结果，用户点卡片再进详情。
            // Nexus 要求按 modId 过滤时必须同时带 gameId。
            variables["filter"] = new Dictionary<string, object?>
            {
                ["gameId"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["value"] = NexusConstants.GameId.ToString(CultureInfo.InvariantCulture),
                        ["op"] = "EQUALS"
                    }
                },
                ["modId"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["value"] = query.ModId!.Value.ToString(CultureInfo.InvariantCulture),
                        ["op"] = "EQUALS"
                    }
                }
            };
        }
        else if (query.IsSearch)
        {
            variables["filter"] = new Dictionary<string, object?>
            {
                ["nameStemmed"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["value"] = query.SearchText!.Trim(),
                        ["op"] = "MATCHES"
                    }
                }
            };
        }

        using var document = await ExecuteAsync(BrowseQuery, variables, cancellationToken)
            .ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("mods", out var mods)
            || mods.ValueKind != JsonValueKind.Object)
        {
            throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 没有返回模组列表。");
        }

        var total = mods.GetInt("totalCount");
        var items = new List<NexusModSummary>();
        if (mods.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var node in nodes.EnumerateArray())
            {
                items.Add(ParseSummary(node));
            }
        }

        return new NexusPage<NexusModSummary>(items, total);
    }

    public async Task<NexusModDetail> GetModAsync(
        long modId,
        CancellationToken cancellationToken = default)
    {
        if (modId <= 0)
        {
            throw new NexusException(NexusErrorKind.NotFound, "模组编号无效。");
        }

        var variables = new Dictionary<string, object?>
        {
            ["gameId"] = NexusConstants.GameId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["modId"] = modId.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        using var document = await ExecuteAsync(DetailQuery, variables, cancellationToken)
            .ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("data", out var data)
            || !data.TryGetProperty("mod", out var mod)
            || mod.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            throw new NexusException(NexusErrorKind.NotFound, $"找不到编号为 {modId} 的模组。");
        }

        var summary = ParseSummary(mod);
        var tags = new List<string>();
        if (mod.TryGetProperty("tags", out var tagArray) && tagArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var tag in tagArray.EnumerateArray())
            {
                var name = tag.GetNullableString("name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    tags.Add(name);
                }
            }
        }

        var requirements = ParseRequirements(mod);
        var files = ParseFiles(data, modId);

        return new NexusModDetail(
            summary.ModId,
            summary.Name,
            summary.Author,
            summary.Summary,
            summary.Version,
            mod.GetString("description"),
            summary.CreatedAt,
            summary.UpdatedAt,
            summary.Downloads,
            summary.Endorsements,
            summary.Category,
            tags,
            summary.ThumbnailUrl,
            summary.PictureUrl,
            summary.AdultContent,
            mod.GetBool("directDownloadEnabled"),
            mod.GetLong("fileSize"),
            requirements,
            files);
    }

    private static NexusModSummary ParseSummary(JsonElement node)
    {
        return new NexusModSummary(
            node.GetLong("modId"),
            node.GetString("name").Trim(),
            node.GetString("author").Trim(),
            node.GetString("summary").Trim(),
            node.GetString("version").Trim(),
            node.GetDate("createdAt"),
            node.GetDate("updatedAt"),
            node.GetLong("downloads"),
            node.GetLong("endorsements"),
            node.GetString("category").Trim(),
            node.GetNullableString("thumbnailUrl") ?? node.GetNullableString("pictureUrl"),
            node.GetNullableString("pictureUrl") ?? node.GetNullableString("thumbnailUrl"),
            node.GetBool("adultContent"));
    }

    private static NexusRequirements ParseRequirements(JsonElement mod)
    {
        if (!mod.TryGetProperty("modRequirements", out var requirements)
            || requirements.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return NexusRequirements.Unknown;
        }

        var mods = new List<NexusRequirement>();
        if (requirements.TryGetProperty("nexusRequirements", out var nexus)
            && nexus.ValueKind == JsonValueKind.Object
            && nexus.TryGetProperty("nodes", out var nodes)
            && nodes.ValueKind == JsonValueKind.Array)
        {
            foreach (var node in nodes.EnumerateArray())
            {
                var parsedId = node.GetLong("modId");
                mods.Add(new NexusRequirement(
                    parsedId > 0 ? parsedId : null,
                    node.GetString("modName").Trim(),
                    node.GetNullableString("url"),
                    node.GetNullableString("notes"),
                    node.GetBool("externalRequirement")));
            }
        }

        var dlc = new List<NexusDlcRequirement>();
        if (requirements.TryGetProperty("dlcRequirements", out var dlcArray)
            && dlcArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in dlcArray.EnumerateArray())
            {
                var name = item.TryGetProperty("gameExpansion", out var expansion)
                    ? expansion.GetNullableString("name")
                    : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    dlc.Add(new NexusDlcRequirement(name, item.GetNullableString("notes")));
                }
            }
        }

        return new NexusRequirements(mods, dlc, true);
    }

    private static IReadOnlyList<NexusModFile> ParseFiles(JsonElement data, long modId)
    {
        if (!data.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<NexusModFile>();
        foreach (var file in files.EnumerateArray())
        {
            var sizeBytes = file.GetLong("sizeInBytes");
            var estimated = sizeBytes <= 0;
            if (sizeBytes <= 0)
            {
                // Older API payloads only carry KB in `size`.
                sizeBytes = file.GetLong("size") * 1024L;
            }

            result.Add(new NexusModFile(
                file.GetLong("fileId"),
                modId,
                file.GetString("name").Trim(),
                file.GetString("version").Trim(),
                NexusFileCategories.Parse(file.GetNullableString("category")),
                file.GetNullableString("detectedFileExtension"),
                sizeBytes,
                file.FromUnixSeconds("date"),
                file.GetString("description").Trim(),
                file.GetBool("primary"),
                file.GetLong("totalDownloads")) { SizeIsEstimate = estimated });
        }

        return result
            .Where(file => file.FileId > 0)
            .OrderByDescending(file => file.Category == NexusFileCategory.Main)
            .ThenBy(file => file.Category)
            .ThenByDescending(file => file.UploadedAt ?? DateTimeOffset.MinValue)
            .ToList();
    }

    private static Dictionary<string, object?> BuildSort(NexusModSort sort)
    {
        var field = sort switch
        {
            NexusModSort.Newest => "createdAt",
            NexusModSort.Updated => "updatedAt",
            NexusModSort.Relevance => "relevance",
            _ => "downloads"
        };

        return new Dictionary<string, object?>
        {
            [field] = new Dictionary<string, object?>
            {
                ["direction"] = "DESC"
            }
        };
    }

    private async Task<JsonDocument> ExecuteAsync(
        string query,
        Dictionary<string, object?> variables,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["query"] = query,
            ["variables"] = variables
        }, SerializerOptions);

        async Task<JsonDocument> Send(CancellationToken token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, NexusConstants.GraphQlEndpoint)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, token)
                    .ConfigureAwait(false);
            }
            catch (TaskCanceledException ex) when (!token.IsCancellationRequested)
            {
                throw new NexusException(NexusErrorKind.Timeout, "连接 Nexus 超时。", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new NexusException(NexusErrorKind.Offline, "无法连接 Nexus，请检查网络。", ex);
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                        _throttle.ReportRateLimited(wait);
                        throw new NexusException(
                            NexusErrorKind.RateLimited,
                            $"Nexus 请求过于频繁，请在 {Math.Max(1, (int)wait.TotalSeconds)} 秒后重试。",
                            statusCode: 429,
                            retryAfter: wait);
                    }

                    throw NexusException.FromStatus((int)response.StatusCode, text);
                }

                JsonDocument document;
                try
                {
                    document = JsonDocument.Parse(text, DocumentOptions);
                }
                catch (JsonException ex)
                {
                    throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 返回了无法解析的数据。", ex);
                }

                if (document.RootElement.TryGetProperty("errors", out var errors)
                    && errors.ValueKind == JsonValueKind.Array
                    && errors.GetArrayLength() > 0)
                {
                    var message = errors[0].GetNullableString("message") ?? "Nexus 返回了未知错误。";
                    var code = errors[0].TryGetProperty("extensions", out var extensions)
                        ? extensions.GetNullableString("code")
                        : null;
                    document.Dispose();

                    // Nexus 用 GraphQL 错误表达「这个模组不存在」：errors[0].extensions.code = NOT_FOUND，
                    // message = "Mod not found"。这和网络/协议错误不是一回事，交给上层当成「没有结果」处理。
                    if (string.Equals(code, "NOT_FOUND", StringComparison.OrdinalIgnoreCase)
                        || message.Contains("not found", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new NexusException(NexusErrorKind.NotFound, "Nexus 上没有找到对应的模组或文件。");
                    }

                    throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 请求失败：" + message);
                }

                return document;
            }
        }

        return await _throttle.ExecuteAsync(Send, cancellationToken).ConfigureAwait(false);
    }
}
