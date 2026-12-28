using System.Diagnostics;
using System.Text.Json;
using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;

namespace MultiPlayer.Engine.YouTube;

public enum YtDlpFailureKind
{
    None,
    BinaryMissing,
    BotCheck,
    LoginOrMembershipRequired,
    GeoOrAgeRestricted,
    RateLimited,
    NetworkOrTimeout,
    UnsupportedOrError,
    Cancelled
}

public sealed record YtDlpExtractionResult(
    bool Success,
    string? VideoStreamUrl,
    string? AudioStreamUrl,
    string? Title,
    double? DurationSeconds,
    bool IsLive,
    YtDlpFailureKind FailureKind,
    string? ErrorMessage,
    string? UserAgent = null,
    string? Referer = null)
{
    public bool ShouldFallbackToWebView =>
        !Success && FailureKind is
            YtDlpFailureKind.BotCheck or
            YtDlpFailureKind.LoginOrMembershipRequired or
            YtDlpFailureKind.GeoOrAgeRestricted or
            YtDlpFailureKind.RateLimited or
            YtDlpFailureKind.BinaryMissing or
            YtDlpFailureKind.UnsupportedOrError;
}

public sealed class YtDlpService : IDisposable
{
    private readonly IAppLogger _logger;
    private readonly string _ytDlpPath;
    private readonly SemaphoreSlim _concurrencyGate;
    private bool _disposed;

    public YtDlpService(IAppLogger logger, string? ytDlpExecutablePath = null, int maxConcurrentExtractions = 3)
    {
        _logger = logger;
        _ytDlpPath = ytDlpExecutablePath ?? Path.Combine(AppContext.BaseDirectory, "yt-dlp.exe");
        int maxConcurrency = Math.Clamp(maxConcurrentExtractions, 1, 3);
        _concurrencyGate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
    }

    public async Task<YtDlpExtractionResult> ExtractAsync(
        string youtubeUrl,
        int activeTotalCells,
        VideoQualityCap manualQualityOverride = VideoQualityCap.Original,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!File.Exists(_ytDlpPath))
        {
            return new YtDlpExtractionResult(
                false, null, null, null, null, false,
                YtDlpFailureKind.BinaryMissing,
                $"yt-dlp.exe not found at {_ytDlpPath}");
        }

        if (!YouTubeUrlParser.TryParse(youtubeUrl, out var parsed) || parsed is null)
        {
            return new YtDlpExtractionResult(
                false, null, null, null, null, false,
                YtDlpFailureKind.UnsupportedOrError,
                "Invalid or unsupported YouTube URL.");
        }

        int maxHeight = YouTubeUrlParser.DetermineAdaptiveQualityCap(activeTotalCells, manualQualityOverride);
        string formatSelector = BuildFormatSelector(maxHeight);

        await _concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RunYtDlpProcessAsync(parsed.OriginalUrl, formatSelector, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new YtDlpExtractionResult(false, null, null, null, null, false, YtDlpFailureKind.Cancelled, "Cancelled");
        }
        finally
        {
            _concurrencyGate.Release();
        }
    }

    public static string BuildFormatSelector(int maxHeight)
    {
        if (maxHeight <= 0)
        {
            // Single mode / Original: best video + best audio (preferring mp4/webm/h264/vp9/av1)
            return "bestvideo+bestaudio/best";
        }

        return $"bestvideo[height<={maxHeight}]+bestaudio/best[height<={maxHeight}]/best";
    }

    private async Task<YtDlpExtractionResult> RunYtDlpProcessAsync(
        string url,
        string formatSelector,
        CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

        var psi = new ProcessStartInfo
        {
            FileName = _ytDlpPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        psi.ArgumentList.Add("--no-playlist");
        psi.ArgumentList.Add("--no-warnings");
        psi.ArgumentList.Add("--dump-single-json");
        psi.ArgumentList.Add("--skip-download");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add(formatSelector);
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(url);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new YtDlpExtractionResult(false, null, null, null, null, false,
                    YtDlpFailureKind.UnsupportedOrError, "Failed to start yt-dlp process.");
            }

            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                var failure = ClassifyFailure(stderr);
                _logger.Warn("YtDlpService", $"Extraction failed ({failure}): {stderr.Trim()}");
                return new YtDlpExtractionResult(false, null, null, null, null, false, failure,
                    string.IsNullOrWhiteSpace(stderr) ? $"yt-dlp exited with code {process.ExitCode}" : stderr.Trim());
            }

            return ParseYtDlpJson(stdout);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            KillProcessSafe(process);
            _logger.Warn("YtDlpService", $"yt-dlp timed out for {url}");
            return new YtDlpExtractionResult(false, null, null, null, null, false,
                YtDlpFailureKind.NetworkOrTimeout, "yt-dlp extraction timed out.");
        }
        catch (OperationCanceledException)
        {
            KillProcessSafe(process);
            throw;
        }
        catch (Exception ex)
        {
            KillProcessSafe(process);
            _logger.Error("YtDlpService", $"Unexpected yt-dlp error for {url}", ex);
            return new YtDlpExtractionResult(false, null, null, null, null, false,
                YtDlpFailureKind.UnsupportedOrError, ex.Message);
        }
    }

    internal static YtDlpExtractionResult ParseYtDlpJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string? title = root.TryGetProperty("title", out var t) ? t.GetString() : null;
        double? duration = root.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number
            ? d.GetDouble()
            : null;
        bool isLive = root.TryGetProperty("is_live", out var l) && l.ValueKind == JsonValueKind.True;

        string? videoUrl = null;
        string? audioUrl = null;
        string? userAgent = null;
        string? referer = null;

        ExtractHeaders(root, ref userAgent, ref referer);

        if (root.TryGetProperty("requested_formats", out var reqFormats) && reqFormats.ValueKind == JsonValueKind.Array)
        {
            var formatItems = new List<(string Url, string? VCodec, string? ACodec)>();

            foreach (var fmt in reqFormats.EnumerateArray())
            {
                string? url = fmt.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(url)) continue;

                ExtractHeaders(fmt, ref userAgent, ref referer);

                string? vcodec = fmt.TryGetProperty("vcodec", out var vc) && vc.ValueKind == JsonValueKind.String
                    ? vc.GetString()
                    : null;
                string? acodec = fmt.TryGetProperty("acodec", out var ac) && ac.ValueKind == JsonValueKind.String
                    ? ac.GetString()
                    : null;

                formatItems.Add((url, vcodec, acodec));

                bool hasVideo = !string.IsNullOrWhiteSpace(vcodec) && !string.Equals(vcodec, "none", StringComparison.OrdinalIgnoreCase);
                bool hasAudio = !string.IsNullOrWhiteSpace(acodec) && !string.Equals(acodec, "none", StringComparison.OrdinalIgnoreCase);
                bool isAudioOnlyHls = string.Equals(vcodec, "none", StringComparison.OrdinalIgnoreCase) && acodec is null;

                if (hasVideo && videoUrl is null)
                    videoUrl = url;
                else if ((hasAudio || isAudioOnlyHls) && audioUrl is null)
                    audioUrl = url;
            }

            // Safety net: yt-dlp's "bestvideo+bestaudio" always orders [0]=video, [1]=audio.
            // Some HLS live playlists omit acodec metadata (null), so map the remaining track to audioUrl.
            if (videoUrl is not null && audioUrl is null && formatItems.Count >= 2)
            {
                audioUrl = formatItems.FirstOrDefault(f => !string.Equals(f.Url, videoUrl, StringComparison.Ordinal)).Url;
            }
        }

        if (videoUrl is null && root.TryGetProperty("url", out var directUrl))
        {
            videoUrl = directUrl.GetString();
        }

        if (string.IsNullOrWhiteSpace(videoUrl))
        {
            return new YtDlpExtractionResult(false, null, null, title, duration, isLive,
                YtDlpFailureKind.UnsupportedOrError, "No playable stream URL returned by yt-dlp.");
        }

        return new YtDlpExtractionResult(true, videoUrl, audioUrl, title, duration, isLive, YtDlpFailureKind.None, null, userAgent, referer);
    }

    private static void ExtractHeaders(JsonElement element, ref string? userAgent, ref string? referer)
    {
        if (!element.TryGetProperty("http_headers", out var headers) || headers.ValueKind != JsonValueKind.Object)
            return;

        if (userAgent is null && headers.TryGetProperty("User-Agent", out var ua))
            userAgent = ua.GetString();
        if (referer is null && headers.TryGetProperty("Referer", out var rf))
            referer = rf.GetString();
    }

    public static YtDlpFailureKind ClassifyFailure(string stderr)
    {
        if (string.IsNullOrWhiteSpace(stderr))
            return YtDlpFailureKind.UnsupportedOrError;

        string lower = stderr.ToLowerInvariant();
        if (lower.Contains("sign in to confirm you") || lower.Contains("not a bot") || lower.Contains("captcha"))
            return YtDlpFailureKind.BotCheck;
        if (lower.Contains("members-only") || lower.Contains("join this channel") || lower.Contains("private video") || lower.Contains("login"))
            return YtDlpFailureKind.LoginOrMembershipRequired;
        if (lower.Contains("age") || lower.Contains("geo") || lower.Contains("country"))
            return YtDlpFailureKind.GeoOrAgeRestricted;
        if (lower.Contains("429") || lower.Contains("too many requests"))
            return YtDlpFailureKind.RateLimited;
        if (lower.Contains("timed out") || lower.Contains("unable to download webpage") || lower.Contains("connection"))
            return YtDlpFailureKind.NetworkOrTimeout;

        return YtDlpFailureKind.UnsupportedOrError;
    }

    private static void KillProcessSafe(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore cleanup errors.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _concurrencyGate.Dispose();
    }
}
