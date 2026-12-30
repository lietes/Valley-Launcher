using System.Net;
using System.Text.Json;
using ValleyLauncher.Core.Nexus;

namespace ValleyLauncher.Infrastructure.Nexus;

public sealed record NexusValidationResult(NexusUser User, NexusRateLimitInfo RateLimit);

/// <summary>Minimal Nexus REST v1 client: key validation and premium download links.</summary>
public sealed class NexusRestClient(HttpClient http, NexusRequestThrottle? throttle = null)
{
    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        MaxDepth = 32
    };

    public async Task<NexusValidationResult> ValidateAsync(
        string apiKey,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);

        var body = await ExecuteAsync(
                () =>
                {
                    var request = new HttpRequestMessage(
                        HttpMethod.Get,
                        $"{NexusConstants.RestBase}/v1/users/validate.json");
                    request.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
                    return request;
                },
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            using var document = JsonDocument.Parse(body.Json, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new NexusException(
                    NexusErrorKind.InvalidResponse,
                    "Nexus 返回了无法识别的账户信息。");
            }

            var userId = root.GetLong("user_id");
            var name = root.GetString("name");
            var premium = root.GetBool("is_premium");

            if (userId <= 0 || string.IsNullOrWhiteSpace(name))
            {
                throw new NexusException(
                    NexusErrorKind.InvalidResponse,
                    "Nexus 返回了无法识别的账户信息。");
            }

            return new NexusValidationResult(new NexusUser(userId, name.Trim(), premium), body.RateLimit);
        }
        catch (JsonException ex)
        {
            throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 账户信息格式不正确。", ex);
        }
    }

    /// <summary>
    /// Requests direct mirrors for one file. Without key/expires this succeeds only for
    /// Premium accounts; the response is a list whose first entry is the preferred mirror.
    /// </summary>
    public async Task<IReadOnlyList<Uri>> GetDownloadLinksAsync(
        string? apiKey,
        long modId,
        long fileId,
        string? nxmKey,
        long? nxmExpires,
        CancellationToken cancellationToken)
    {
        var query = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(nxmKey))
        {
            query.Add("key=" + Uri.EscapeDataString(nxmKey));
        }

        if (nxmExpires is > 0)
        {
            query.Add("expires=" + nxmExpires.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var url = $"{NexusConstants.RestBase}/v1/games/{NexusConstants.GameDomain}/mods/{modId}/files/{fileId}/download_link.json";
        if (query.Count > 0)
        {
            url += "?" + string.Join('&', query);
        }

        var body = await ExecuteAsync(
                () =>
                {
                    var request = new HttpRequestMessage(HttpMethod.Get, url);
                    if (!string.IsNullOrWhiteSpace(apiKey))
                    {
                        request.Headers.TryAddWithoutValidation("apikey", apiKey.Trim());
                    }

                    return request;
                },
                cancellationToken)
            .ConfigureAwait(false);

        try
        {
            using var document = JsonDocument.Parse(body.Json, DocumentOptions);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 没有返回下载地址列表。");
            }

            var result = new List<Uri>();
            foreach (var item in document.RootElement.EnumerateArray())
            {
                var uriText = item.GetNullableString("URI");
                if (Uri.TryCreate(uriText, UriKind.Absolute, out var uri)
                    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                {
                    result.Add(uri);
                }
            }

            if (result.Count == 0)
            {
                throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 返回的下载地址为空。");
            }

            return result;
        }
        catch (JsonException ex)
        {
            throw new NexusException(NexusErrorKind.InvalidResponse, "Nexus 下载地址格式不正确。", ex);
        }
    }

    private async Task<(string Json, NexusRateLimitInfo RateLimit)> ExecuteAsync(
        Func<HttpRequestMessage> requestFactory,
        CancellationToken cancellationToken)
    {
        async Task<(string, NexusRateLimitInfo)> Send(CancellationToken token)
        {
            using var request = requestFactory();
            HttpResponseMessage response;
            try
            {
                response = await http
                    .SendAsync(request, HttpCompletionOption.ResponseContentRead, token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                throw new NexusException(NexusErrorKind.Timeout, "连接 Nexus 超时，请稍后重试。", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new NexusException(NexusErrorKind.Offline, "无法连接 Nexus，请检查网络。", ex);
            }

            using (response)
            {
                string text;
                try
                {
                    text = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
                {
                    throw new NexusException(NexusErrorKind.Timeout, "连接 Nexus 超时，请稍后重试。", ex);
                }
                catch (HttpRequestException ex)
                {
                    throw new NexusException(NexusErrorKind.Offline, "无法连接 Nexus，请检查网络。", ex);
                }

                var rateLimit = RateLimitInfo.FromHeaders(response);

                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode == HttpStatusCode.TooManyRequests)
                    {
                        var wait = RetryAfter(response);
                        throttle?.ReportRateLimited(wait);
                        throw new NexusException(
                            NexusErrorKind.RateLimited,
                            $"Nexus 请求过于频繁，请在 {Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds))} 秒后重试。",
                            statusCode: 429,
                            retryAfter: wait);
                    }

                    throw NexusException.FromStatus((int)response.StatusCode, Describe(text), RetryAfter(response));
                }

                return (text, rateLimit);
            }
        }

        return throttle is null ? await Send(cancellationToken) : await throttle.ExecuteAsync(Send, cancellationToken);
    }

    private static string Describe(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(body, DocumentOptions);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "message", "error" })
                {
                    var message = document.RootElement.GetNullableString(name);
                    if (!string.IsNullOrWhiteSpace(message))
                    {
                        return message;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // Body was not JSON; fall back to raw text.
        }

        return body.Trim();
    }

    private static TimeSpan RetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            return NexusRequestThrottle.ClampRetryAfter(delta);
        }

        if (response.Headers.RetryAfter?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return NexusRequestThrottle.ClampRetryAfter(wait);
        }

        return TimeSpan.FromSeconds(60);
    }
}

internal static class RateLimitInfo
{
    private const long MaxUnixSeconds = 253402300799L;

    public static NexusRateLimitInfo FromHeaders(HttpResponseMessage response)
    {
        var hourly = ReadInt(response, "x-rl-hourly-remaining");
        var daily = ReadInt(response, "x-rl-daily-remaining");
        DateTimeOffset? reset = null;
        if (ReadLong(response, "x-rl-daily-reset") is { } epoch && epoch is > 0 and <= MaxUnixSeconds)
        {
            reset = DateTimeOffset.FromUnixTimeSeconds(epoch);
        }

        return new NexusRateLimitInfo(hourly, daily, reset);
    }

    private static int? ReadInt(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values))
        {
            return null;
        }

        foreach (var raw in values)
        {
            if (int.TryParse(raw, out var value))
            {
                return value;
            }
        }

        return null;
    }

    private static long? ReadLong(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values))
        {
            return null;
        }

        foreach (var raw in values)
        {
            if (long.TryParse(raw, out var value))
            {
                return value;
            }
        }

        return null;
    }
}
