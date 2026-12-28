using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Layout;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using Xunit;

namespace MultiPlayer.Core.Tests;

internal sealed class FakeMediaPane : IMediaPane
{
    public FakeMediaPane(PaneKind kind = PaneKind.EmptySlot, MediaSource? source = null)
    {
        Kind = kind;
        Source = source;
        Title = source?.EffectiveTitle ?? "Empty";
    }

    public Guid PaneId { get; } = Guid.NewGuid();
    public PaneKind Kind { get; }
    public PanePlaybackState State { get; private set; } = PanePlaybackState.Idle;
    public MediaSource? Source { get; private set; }
    public string Title { get; private set; }
    public bool IsWebFallback => Kind == PaneKind.WebView2Embed;
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public bool IsSeekable => true;
    public double PlaybackSpeed { get; private set; } = 1.0;
    public (TimeSpan? A, TimeSpan? B) AbLoop { get; private set; }
    public IReadOnlyList<MediaTrackInfo> AudioTracks => [];
    public IReadOnlyList<MediaTrackInfo> SubtitleTracks => [];
    public AudioPaneState AudioState { get; set; } = new();
    public string? LastErrorMessage => null;

    public event EventHandler<PanePlaybackState>? StateChanged;
    public event EventHandler<TimeSpan>? PositionChanged;
#pragma warning disable CS0067
    public event EventHandler<TimeSpan>? DurationChanged;
    public event EventHandler? TracksChanged;
    public event EventHandler<PaneErrorEventArgs>? ErrorOccurred;
    public event EventHandler? EndOfFileReached;
#pragma warning restore CS0067

    public Task LoadAsync(MediaSource source, MediaLoadOptions? options = null, CancellationToken ct = default)
    {
        Source = source;
        Title = source.EffectiveTitle;
        State = PanePlaybackState.Playing;
        StateChanged?.Invoke(this, State);
        return Task.CompletedTask;
    }

    public Task PlayAsync(CancellationToken ct = default) { State = PanePlaybackState.Playing; return Task.CompletedTask; }
    public Task PauseAsync(CancellationToken ct = default) { State = PanePlaybackState.Paused; return Task.CompletedTask; }
    public Task TogglePlayPauseAsync(CancellationToken ct = default) => State == PanePlaybackState.Playing ? PauseAsync(ct) : PlayAsync(ct);
    public Task StopAsync(CancellationToken ct = default) { State = PanePlaybackState.Idle; return Task.CompletedTask; }
    public Task SeekAsync(TimeSpan target, SeekMode mode = SeekMode.Absolute, CancellationToken ct = default) { Position = target; PositionChanged?.Invoke(this, Position); return Task.CompletedTask; }
    public Task StepFrameAsync(int deltaFrames, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSpeedAsync(double speed, CancellationToken ct = default) { PlaybackSpeed = speed; return Task.CompletedTask; }
    public Task SetAbLoopAsync(TimeSpan? pointA, TimeSpan? pointB, CancellationToken ct = default) { AbLoop = (pointA, pointB); return Task.CompletedTask; }
    public Task SetVideoTransformAsync(VideoTransformOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetVideoQualityAsync(VideoQualityOptions options, CancellationToken ct = default) => Task.CompletedTask;
    public Task CaptureScreenshotAsync(string outputPngPath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectAudioTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task SelectSubtitleTrackAsync(int? trackId, CancellationToken ct = default) => Task.CompletedTask;
    public Task AddExternalSubtitleAsync(string filePath, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetSubtitleStyleAsync(SubtitleStyleOptions style, CancellationToken ct = default) => Task.CompletedTask;
    public Task SetAudioDelayAsync(TimeSpan delay, CancellationToken ct = default) => Task.CompletedTask;
    public Task ApplyAudioDirectiveAsync(AudioMixDirective directive, CancellationToken ct = default) => Task.CompletedTask;
    public Task<PlaybackStatsSnapshot> GetStatsAsync(CancellationToken ct = default) => Task.FromResult(PlaybackStatsSnapshot.Empty);
    public void Dispose() { State = PanePlaybackState.Disposed; }
    public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
}

public sealed class LayoutGridModelTests
{
    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(3, 1, true)]
    [InlineData(1, 3, true)]
    [InlineData(2, 2, true)]
    [InlineData(3, 3, true)]
    [InlineData(9, 1, true)]
    [InlineData(1, 9, true)]
    [InlineData(4, 2, true)]
    [InlineData(4, 3, false)]
    [InlineData(4, 4, false)]
    [InlineData(3, 4, false)]
    [InlineData(0, 1, false)]
    [InlineData(10, 1, false)]
    public void IsValidDimensions_EnforcesMaxNineCells(int cols, int rows, bool expected)
    {
        Assert.Equal(expected, LayoutGridModel.IsValidDimensions(cols, rows));
    }

    [Fact]
    public void ApplyDimensions_PreservesCellZeroContinuously_AndSwitchesToMultiView()
    {
        var originalPane = new FakeMediaPane(PaneKind.LocalMpv, new MediaSource(MediaSourceKind.LocalFile, @"C:\video.mkv"));
        var layout = new LayoutGridModel(originalPane);

        Assert.Equal(ViewMode.Single, layout.Mode);

        var transition = layout.ApplyDimensions(2, 2, () => new FakeMediaPane());

        Assert.Equal(ViewMode.Single, transition.PreviousMode);
        Assert.Equal(ViewMode.MultiView, transition.CurrentMode);
        Assert.True(transition.AudioModeSwitchedToShared);
        Assert.Equal(4, layout.TotalCells);
        Assert.Same(originalPane, layout.Cells[0].Pane);
        Assert.All(layout.Cells.Skip(1), slot => Assert.Equal(PaneKind.EmptySlot, slot.Pane.Kind));
    }

    [Fact]
    public void ApplyDimensions_ReturnTo1x1_RestoresSingleModeAndReturnsRemovedPanes()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(3, 1, () => new FakeMediaPane());

        var transition = layout.ApplyDimensions(1, 1, () => new FakeMediaPane());

        Assert.Equal(ViewMode.MultiView, transition.PreviousMode);
        Assert.Equal(ViewMode.Single, transition.CurrentMode);
        Assert.Equal(2, transition.RemovedPanes.Count);
        Assert.Same(p0, layout.Cells[0].Pane);
    }

    [Fact]
    public void CloseCell_WhenTwoCellsRemain_ReturnsAutomaticallyToSingleMode()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var p1 = new FakeMediaPane(PaneKind.YtDlpMpv);
        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(2, 1, () => p1);

        var result = layout.CloseCell(0, compactGrid: true, () => new FakeMediaPane());

        Assert.Equal(ViewMode.Single, result.CurrentMode);
        Assert.Single(layout.Cells);
        Assert.Same(p1, layout.Cells[0].Pane);
        Assert.Single(result.RemovedPanes);
        Assert.Same(p0, result.RemovedPanes[0]);
    }

    [Fact]
    public void SwapCells_SwapsPanesAndFollowsFocusWithoutInterruption()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var p1 = new FakeMediaPane(PaneKind.YtDlpMpv);
        var p2 = new FakeMediaPane(PaneKind.EmptySlot);
        var p3 = new FakeMediaPane(PaneKind.WebView2Embed);
        var q = new Queue<IMediaPane>([p1, p2, p3]);

        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(2, 2, () => q.Dequeue());
        layout.SetFocus(1);

        Assert.True(layout.SwapCells(1, 3));
        Assert.Same(p3, layout.Cells[1].Pane);
        Assert.Same(p1, layout.Cells[3].Pane);
        Assert.Equal(3, layout.FocusedCellIndex);
        Assert.False(layout.SwapCells(2, 2));
    }

    [Theory]
    [InlineData("https://holodex.net/watch/AbCdEf12345", "AbCdEf12345")]
    [InlineData("/watch/AbCdEf12345?t=30", "AbCdEf12345")]
    [InlineData("https://www.youtube.com/watch?v=AbCdEf12345", "AbCdEf12345")]
    public void HolodexUrlHelper_ExtractsVideoId(string input, string expectedId)
    {
        Assert.True(HolodexUrlHelper.TryExtractVideoId(input, out var id));
        Assert.Equal(expectedId, id);
    }

    [Fact]
    public void HolodexApiClient_ParsesLiveJsonResponse()
    {
        const string json = """
        [
          {
            "id": "AbCdEf12345",
            "title": "Test VTuber Live",
            "type": "stream",
            "status": "live",
            "live_viewers": 12345,
            "channel": { "id": "UC123", "name": "TestCh", "english_name": "Test Channel", "org": "Hololive" }
          }
        ]
        """;

        var items = HolodexApiClient.ParseVideoListJson(json);
        Assert.Single(items);
        Assert.Equal("AbCdEf12345", items[0].Id);
        Assert.Equal("https://www.youtube.com/watch?v=AbCdEf12345", items[0].YouTubeWatchUrl);
        Assert.True(items[0].IsLive);
        Assert.Contains("12,345", items[0].StatusBadgeText);
    }

    [Fact]
    public void GitHubUpdateService_ParsesReleaseAndComparesSemVer()
    {
        const string releaseJson = """
        {
          "tag_name": "v1.2.0",
          "name": "MultiPlayer v1.2.0",
          "body": "- New features\n- Bug fixes",
          "html_url": "https://github.com/SmallTyrant/MultiPlayer/releases/tag/v1.2.0",
          "draft": false,
          "prerelease": false,
          "published_at": "2026-12-29T00:00:00Z",
          "assets": [
            {
              "name": "MultiPlayer-v1.2.0-win-x64-portable.zip",
              "browser_download_url": "https://github.com/SmallTyrant/MultiPlayer/releases/download/v1.2.0/MultiPlayer-v1.2.0-win-x64-portable.zip"
            }
          ]
        }
        """;

        var rel = GitHubUpdateService.ParseLatestReleaseJson(releaseJson);
        Assert.NotNull(rel);
        Assert.Equal("v1.2.0", rel!.TagName);
        Assert.Equal(new Version(1, 2, 0), rel.ParsedVersion);
        Assert.EndsWith(".zip", rel.PortableZipDownloadUrl);

        var current = GitHubUpdateService.ParseVersion("1.0.1+abc1234");
        Assert.NotNull(current);
        Assert.True(rel.ParsedVersion > current);
        Assert.False(GitHubUpdateService.ParseVersion("v1.2.0")! > rel.ParsedVersion);
    }
}

public sealed class AudioMixerPolicyTests
{
    [Fact]
    public void ExclusiveMode_DowngradesToSharedInMultiView_AndAppliesSoftLimiter()
    {
        var policy = new AudioMixerPolicy
        {
            PreferredSingleModeOutput = AudioOutputMode.WasapiExclusive,
            EnableSoftLimiter = true,
            EnableAutoGainInMultiView = true
        };

        Assert.Equal(AudioOutputMode.WasapiExclusive, policy.ResolveEffectiveOutputMode(1));
        Assert.Equal(AudioOutputMode.WasapiShared, policy.ResolveEffectiveOutputMode(2));

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var directives = policy.ComputeDirectives(2, [
            (id1, new AudioPaneState(100, false, false), true),
            (id2, new AudioPaneState(100, false, false), true)
        ]);

        Assert.Equal(AudioOutputMode.WasapiShared, directives[id1].OutputMode);
        Assert.True(directives[id1].EnableSoftLimiter);
        Assert.False(directives[id1].EffectiveMute);
        Assert.False(directives[id2].EffectiveMute);
        Assert.True(directives[id1].AutoGainScale < 1.0);
    }

    [Fact]
    public void SoloMode_MutesOtherPanes_AndTwoPanePanSeparatesLeftRight()
    {
        var policy = new AudioMixerPolicy
        {
            EnableTwoPaneStereoPan = true
        };

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var directives = policy.ComputeDirectives(2, [
            (id1, new AudioPaneState(100, false, true), true),
            (id2, new AudioPaneState(100, false, false), true)
        ]);

        Assert.False(directives[id1].EffectiveMute);
        Assert.True(directives[id2].EffectiveMute);
        Assert.Equal(-1.0, directives[id1].StereoPan);
        Assert.Equal(1.0, directives[id2].StereoPan);
    }
}

public sealed class YouTubeAndStoreTests
{
    [Theory]
    [InlineData("https://www.youtube.com/watch?v=dQw4w9WgXcQ&t=1m30s", "dQw4w9WgXcQ", 90)]
    [InlineData("https://youtu.be/dQw4w9WgXcQ?t=45", "dQw4w9WgXcQ", 45)]
    [InlineData("https://www.youtube.com/shorts/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    [InlineData("https://www.youtube.com/live/dQw4w9WgXcQ", "dQw4w9WgXcQ", null)]
    public void YouTubeUrlParser_ParsesAllFormats(string url, string expectedId, int? expectedStart)
    {
        Assert.True(YouTubeUrlParser.TryParse(url, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal(expectedId, parsed!.VideoId);
        Assert.Equal(expectedStart, parsed.StartSeconds);
        Assert.Contains($"embed/{expectedId}", parsed.OfficialEmbedUrl);
    }

    [Fact]
    public void AdaptiveQualityCap_DefaultsToHighestResolutionAcrossAllSplitCounts()
    {
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(1, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(4, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(6, VideoQualityCap.Original));
        Assert.Equal(0, YouTubeUrlParser.DetermineAdaptiveQualityCap(9, VideoQualityCap.Original));
        Assert.Equal(1080, YouTubeUrlParser.DetermineAdaptiveQualityCap(9, VideoQualityCap.Max1080p));
        Assert.Equal(720, YouTubeUrlParser.DetermineAdaptiveQualityCap(4, VideoQualityCap.Max720p));
    }

    [Fact]
    public async Task PresetAndLocalization_RoundTripWorks()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new JsonSettingsStore(tempDir);
            var p0 = new FakeMediaPane(PaneKind.YtDlpMpv, new MediaSource(MediaSourceKind.YouTubeUrl, "https://youtu.be/dQw4w9WgXcQ", "Test YT"));
            var layout = new LayoutGridModel(p0);
            layout.ApplyDimensions(2, 1, () => new FakeMediaPane());
            var preset = layout.ExportPreset("WorkSpace");

            await store.SavePresetAsync(preset);
            var loaded = await store.LoadPresetsAsync();

            Assert.Single(loaded);
            Assert.Equal("WorkSpace", loaded[0].Name);
            Assert.Equal(2, loaded[0].Columns);
            Assert.Equal("https://youtu.be/dQw4w9WgXcQ", loaded[0].Cells[0].Location);

            var i18n = new EmbeddedLocalizationService("ko-KR");
            Assert.Equal("화면 분할", i18n.Get("MenuSplitScreen"));
            i18n.SetCulture("en-US");
            Assert.Equal("Split Screen", i18n.Get("MenuSplitScreen"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
