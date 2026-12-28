using System.Text.Json;

namespace MultiPlayer.Core.Services;

public sealed record GitHubReleaseInfo(
    string TagName,
    Version ParsedVersion,
    string ReleaseName,
    string ReleaseNotes,
    string HtmlUrl,
    string? PortableZipDownloadUrl,
    DateTimeOffset? PublishedAt);

public sealed record UpdateCheckResult(
    bool UpdateAvailable,
    Version CurrentVersion,
    GitHubReleaseInfo? LatestRelease,
    string? ErrorMessage = null);

public sealed class GitHubUpdateService : IDisposable
{
    private readonly HttpClient _http;
    private readonly string _owner;
    private readonly string _repo;
    private bool _disposed;

    public GitHubUpdateService(string owner = "SmallTyrant", string repo = "MultiPlayer", HttpClient? httpClient = null)
    {
        _owner = owner;
        _repo = repo;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("MultiPlayer-UpdateChecker/1.0");
        }
    }

    public async Task<UpdateCheckResult> CheckForUpdateAsync(
        string currentVersionString,
        string? skippedTag = null,
        CancellationToken ct = default)
    {
        Version current = ParseVersion(currentVersionString) ?? new Version(1, 0, 0);
        string apiUrl = $"https://api.github.com/repos/{_owner}/{_repo}/releases/latest";

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(false, current, null, $"GitHub API HTTP {(int)resp.StatusCode}");
            }

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var release = ParseLatestReleaseJson(json);
            if (release is null)
            {
                return new UpdateCheckResult(false, current, null, "릴리즈 정보를 파싱할 수 없습니다.");
            }

            bool isNewer = release.ParsedVersion > current;
            bool isSkipped = !string.IsNullOrWhiteSpace(skippedTag) &&
                             string.Equals(skippedTag.Trim(), release.TagName, StringComparison.OrdinalIgnoreCase);

            return new UpdateCheckResult(isNewer && !isSkipped, current, release);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, current, null, ex.Message);
        }
    }

    public static GitHubReleaseInfo? ParseLatestReleaseJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
            return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
            return null;

        string tagName = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() ?? "" : "";
        Version? parsedVersion = ParseVersion(tagName);
        if (parsedVersion is null)
            return null;

        string name = root.TryGetProperty("name", out var nameEl) ? nameEl.GetString() ?? tagName : tagName;
        string body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() ?? "" : "";
        string htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() ?? "" : "";
        DateTimeOffset? publishedAt = root.TryGetProperty("published_at", out var pubEl) &&
                                      DateTimeOffset.TryParse(pubEl.GetString(), out var dt)
            ? dt
            : null;

        string? zipUrl = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                string assetName = asset.TryGetProperty("name", out var an) ? an.GetString() ?? "" : "";
                string dlUrl = asset.TryGetProperty("browser_download_url", out var du) ? du.GetString() ?? "" : "";
                if (assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(dlUrl))
                {
                    zipUrl = dlUrl;
                    break;
                }
            }
        }

        return new GitHubReleaseInfo(tagName, parsedVersion, name, body, htmlUrl, zipUrl, publishedAt);
    }

    public static Version? ParseVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        string clean = raw.Trim();
        if (clean.StartsWith('v') || clean.StartsWith('V'))
            clean = clean[1..];

        // Strip SemVer build metadata (+sha) or pre-release suffix (-beta)
        int cut = clean.IndexOfAny(['+', '-']);
        if (cut > 0)
            clean = clean[..cut];

        if (!Version.TryParse(clean, out var v))
            return null;

        // Normalize Major.Minor.Build (treat missing revision as 0 so 1.0.1 == 1.0.1.0)
        return new Version(
            Math.Max(0, v.Major),
            Math.Max(0, v.Minor),
            Math.Max(0, v.Build));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
    }
}
