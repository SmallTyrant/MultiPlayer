using System.Text.Json;
using System.Text.Json.Serialization;
using MultiPlayer.Core.Models;

namespace MultiPlayer.Core.Services;

public sealed class ResumeHistoryStore
{
    private const int MaxEntries = 300;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _historyPath;
    private readonly SemaphoreSlim _ioLock = new(1, 1);
    private Dictionary<string, ResumeHistoryEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _loaded;

    public ResumeHistoryStore(string baseDirectory)
    {
        Directory.CreateDirectory(baseDirectory);
        _historyPath = Path.Combine(baseDirectory, "resume-history.json");
    }

    public async Task<TimeSpan?> GetResumePositionAsync(MediaSource source, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        string key = NormalizeKey(source);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_entries.TryGetValue(key, out var entry))
                return null;

            // Skip resuming if within first 3 seconds or already > 97% finished.
            if (entry.PositionSeconds < 3.0)
                return null;

            if (entry.DurationSeconds > 30.0 && (entry.PositionSeconds / entry.DurationSeconds) > 0.97)
                return null;

            return TimeSpan.FromSeconds(entry.PositionSeconds);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SavePositionAsync(
        MediaSource source,
        TimeSpan position,
        TimeSpan duration,
        CancellationToken ct = default)
    {
        if (duration.TotalSeconds < 10.0)
            return;

        await EnsureLoadedAsync(ct).ConfigureAwait(false);
        string key = NormalizeKey(source);

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _entries[key] = new ResumeHistoryEntry(
                key,
                source.Kind,
                source.EffectiveTitle,
                Math.Max(0, position.TotalSeconds),
                duration.TotalSeconds,
                DateTimeOffset.UtcNow);

            if (_entries.Count > MaxEntries)
            {
                var ordered = _entries.Values
                    .OrderByDescending(e => e.UpdatedAtUtc)
                    .Take(MaxEntries)
                    .ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
                _entries = ordered;
            }

            string tempPath = _historyPath + ".tmp";
            await using (var stream = File.Create(tempPath))
            {
                await JsonSerializer.SerializeAsync(stream, _entries.Values.ToList(), JsonOptions, ct).ConfigureAwait(false);
            }

            File.Move(tempPath, _historyPath, overwrite: true);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken ct)
    {
        if (_loaded) return;

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_loaded) return;
            if (File.Exists(_historyPath))
            {
                try
                {
                    await using var stream = File.OpenRead(_historyPath);
                    var list = await JsonSerializer.DeserializeAsync<List<ResumeHistoryEntry>>(stream, JsonOptions, ct).ConfigureAwait(false);
                    if (list is not null)
                    {
                        _entries = list.ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
                    }
                }
                catch
                {
                    _entries = new Dictionary<string, ResumeHistoryEntry>(StringComparer.OrdinalIgnoreCase);
                }
            }

            _loaded = true;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private static string NormalizeKey(MediaSource source)
    {
        if (source.Kind == MediaSourceKind.YouTubeUrl && YouTubeUrlParser.TryParse(source.Location, out var parsed) && parsed is not null)
            return $"yt:{parsed.VideoId}";

        return source.Location.Trim();
    }
}
