using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Services;

public enum HolodexApiStatus
{
    Ok,
    MissingApiKey,
    Unauthorized,
    RateLimited,
    NetworkError
}

public sealed record HolodexFetchResult(
    HolodexApiStatus Status,
    IReadOnlyList<HolodexVideoItem> Videos,
    string? ErrorMessage = null);

/// <summary>
/// Official Holodex API v2 client based on https://docs.holodex.net/
/// Uses X-APIKEY header against https://holodex.net/api/v2 endpoints (/live, /videos, /search/videoSearch).
/// </summary>
public sealed class HolodexApiClient : IDisposable
{
    private const string BaseUrl = "https://holodex.net/api/v2";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _http;
    private bool _disposed;

    public HolodexApiClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiPlayer/1.0");
        }
    }

    public async Task<HolodexFetchResult> GetLiveAsync(
        string? apiKey,
        string? org = "Hololive",
        string status = "live",
        int limit = 40,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new HolodexFetchResult(HolodexApiStatus.MissingApiKey, [], "Holodex API 키가 설정되지 않았습니다.");

        var query = new List<string>
        {
            $"status={Uri.EscapeDataString(status)}",
            "type=stream",
            $"limit={Math.Clamp(limit, 1, 50)}",
            "sort=start_scheduled",
            "order=asc"
        };
        if (!string.IsNullOrWhiteSpace(org) && !string.Equals(org, "All", StringComparison.OrdinalIgnoreCase))
        {
            query.Add($"org={Uri.EscapeDataString(org)}");
        }

        string endpoint = status == "past" ? "/videos" : "/live";
        if (status == "past")
        {
            query =
            [
                "status=past",
                "type=stream",
                $"limit={Math.Clamp(limit, 1, 50)}",
                "sort=published_at",
                "order=desc"
            ];
            if (!string.IsNullOrWhiteSpace(org) && !string.Equals(org, "All", StringComparison.OrdinalIgnoreCase))
            {
                query.Add($"org={Uri.EscapeDataString(org)}");
            }
        }

        string url = $"{BaseUrl}{endpoint}?{string.Join("&", query)}";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-APIKEY", apiKey.Trim());

        return await SendAndParseListAsync(req, ct).ConfigureAwait(false);
    }

    public async Task<HolodexFetchResult> SearchVideosAsync(
        string? apiKey,
        string queryText,
        string? org = null,
        int limit = 30,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return new HolodexFetchResult(HolodexApiStatus.MissingApiKey, [], "Holodex API 키가 설정되지 않았습니다.");

        var payload = new Dictionary<string, object>
        {
            ["sort"] = "newest",
            ["target"] = new[] { "stream" },
            ["conditions"] = new[] { new Dictionary<string, string> { ["text"] = queryText.Trim() } },
            ["limit"] = Math.Clamp(limit, 1, 50),
            ["offset"] = 0
        };

        if (!string.IsNullOrWhiteSpace(org) && !string.Equals(org, "All", StringComparison.OrdinalIgnoreCase))
        {
            payload["org"] = new[] { org };
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/search/videoSearch");
        req.Headers.Add("X-APIKEY", apiKey.Trim());
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        return await SendAndParseListAsync(req, ct).ConfigureAwait(false);
    }

    public static IReadOnlyList<HolodexVideoItem> ParseVideoListJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            return doc.RootElement.Deserialize<List<HolodexVideoItem>>(JsonOptions) ?? [];
        }

        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("items", out var itemsEl) &&
            itemsEl.ValueKind == JsonValueKind.Array)
        {
            return itemsEl.Deserialize<List<HolodexVideoItem>>(JsonOptions) ?? [];
        }

        return [];
    }

    private async Task<HolodexFetchResult> SendAndParseListAsync(HttpRequestMessage req, CancellationToken ct)
    {
        try
        {
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new HolodexFetchResult(HolodexApiStatus.Unauthorized, [],
                    "Holodex API 키가 유효하지 않거나 거부되었습니다 (HTTP 401/403).");
            }

            if (resp.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new HolodexFetchResult(HolodexApiStatus.RateLimited, [],
                    "Holodex API 요청 한도를 초과했습니다 (HTTP 429). 잠시 후 다시 시도하세요.");
            }

            if (!resp.IsSuccessStatusCode)
            {
                return new HolodexFetchResult(HolodexApiStatus.NetworkError, [],
                    $"Holodex API 오류 ({(int)resp.StatusCode})");
            }

            var videos = ParseVideoListJson(body)
                .Where(v => !string.IsNullOrWhiteSpace(v.Id) && v.Type != "placeholder")
                .ToList();

            return new HolodexFetchResult(HolodexApiStatus.Ok, videos);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new HolodexFetchResult(HolodexApiStatus.NetworkError, [], $"네트워크 오류: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
