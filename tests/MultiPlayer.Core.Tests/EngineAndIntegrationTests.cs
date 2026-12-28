using MultiPlayer.Core.Abstractions;
using MultiPlayer.Core.Layout;
using MultiPlayer.Core.Models;
using MultiPlayer.Core.Services;
using MultiPlayer.Engine.Mpv;
using MultiPlayer.Engine.SystemIntegration;
using MultiPlayer.Engine.YouTube;
using Xunit;

namespace MultiPlayer.Core.Tests;

internal sealed class NullLogger : IAppLogger
{
    public void Info(string category, string message) { }
    public void Warn(string category, string message) { }
    public void Error(string category, string message, Exception? exception = null) { }
    public void Dispose() { }
}

public sealed class EngineAndAudioFilterTests
{
    [Fact]
    public void MpvAudioFilterBuilder_ProducesSoftLimiterAndStereoPan()
    {
        var single = new AudioMixDirective(AudioOutputMode.WasapiExclusive, 100, false, false, 1.0, 0.0);
        Assert.Equal(string.Empty, MpvAudioFilterBuilder.BuildFilterGraph(single));

        var multiLeft = new AudioMixDirective(AudioOutputMode.WasapiShared, 100, false, true, 0.85, -1.0);
        string graph = MpvAudioFilterBuilder.BuildFilterGraph(multiLeft);
        Assert.Contains("alimiter", graph);
        Assert.Contains("pan=stereo|c0=1.00*c0|c1=0.00*c1", graph);

        var multiRight = new AudioMixDirective(AudioOutputMode.WasapiShared, 100, false, true, 0.85, 1.0);
        string graphR = MpvAudioFilterBuilder.BuildFilterGraph(multiRight);
        Assert.Contains("pan=stereo|c0=0.00*c0|c1=1.00*c1", graphR);
    }

    [Theory]
    [InlineData("ERROR: Sign in to confirm you’re not a bot", YtDlpFailureKind.BotCheck, true)]
    [InlineData("ERROR: Join this channel to get access to members-only content", YtDlpFailureKind.LoginOrMembershipRequired, true)]
    [InlineData("ERROR: HTTP Error 429: Too Many Requests", YtDlpFailureKind.RateLimited, true)]
    [InlineData("ERROR: Connection timed out", YtDlpFailureKind.NetworkOrTimeout, false)]
    public void YtDlpService_ClassifiesFailuresAndFallbackPolicy(string stderr, YtDlpFailureKind expectedKind, bool shouldFallback)
    {
        var kind = YtDlpService.ClassifyFailure(stderr);
        Assert.Equal(expectedKind, kind);

        var res = new YtDlpExtractionResult(false, null, null, null, null, false, kind, stderr);
        Assert.Equal(shouldFallback, res.ShouldFallbackToWebView);
    }

    [Fact]
    public void YtDlpService_FormatSelectorRespectsHeightCap()
    {
        Assert.Equal("bestvideo+bestaudio/best", YtDlpService.BuildFormatSelector(0));
        Assert.Contains("height<=1080", YtDlpService.BuildFormatSelector(1080));
        Assert.Contains("height<=480", YtDlpService.BuildFormatSelector(480));
    }

    [Fact]
    public void LayoutGridModel_MaximizeAndReturnToSingle_PreservesSelectedCell()
    {
        var p0 = new FakeMediaPane(PaneKind.LocalMpv);
        var p1 = new FakeMediaPane(PaneKind.YtDlpMpv);
        var p2 = new FakeMediaPane(PaneKind.WebView2Embed);
        var queue = new Queue<IMediaPane>([p1, p2]);

        var layout = new LayoutGridModel(p0);
        layout.ApplyDimensions(3, 1, () => queue.Dequeue());

        Assert.True(layout.ToggleMaximizeCell(2));
        Assert.Equal(2, layout.MaximizedCellIndex);
        Assert.False(layout.ToggleMaximizeCell(2));
        Assert.Null(layout.MaximizedCellIndex);

        var ret = layout.ReturnToSingleMode(1);
        Assert.Equal(ViewMode.Single, ret.CurrentMode);
        Assert.Same(p1, layout.Cells[0].Pane);
        Assert.Equal(2, ret.RemovedPanes.Count);
    }

    [Fact]
    public async Task ResumeHistoryStore_PersistsAndSkipsNearEnd()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "multiplayer-resume-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ResumeHistoryStore(tempDir);
            var src = new MediaSource(MediaSourceKind.YouTubeUrl, "https://www.youtube.com/watch?v=dQw4w9WgXcQ");

            await store.SavePositionAsync(src, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(600));
            var resumed = await store.GetResumePositionAsync(src);
            Assert.NotNull(resumed);
            Assert.Equal(120, (int)resumed!.Value.TotalSeconds);

            // Near end (>97%) should not resume
            await store.SavePositionAsync(src, TimeSpan.FromSeconds(590), TimeSpan.FromSeconds(600));
            Assert.Null(await store.GetResumePositionAsync(src));
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MpvEngine_InitializesAndDisposesCleanlyWithD3D11Composition()
    {
        using var engine = new MpvEngine(new NullLogger());
        engine.Initialize(640, 360, AudioOutputMode.WasapiShared);
        Assert.True(engine.IsInitialized);

        engine.ResizeComposition(1280, 720);
        engine.SetSpeed(1.5);
        Assert.Equal(1.5, engine.PlaybackSpeed);

        engine.ApplyAudioDirective(new AudioMixDirective(AudioOutputMode.WasapiShared, 110, false, true, 0.85, 0.0));
        var stats = engine.GetStats();
        Assert.NotNull(stats);
    }

    [Fact]
    public async Task MpvEngine_LoadsSplitYouTubeVideoAndAudioStreamWithSelectedAudioTrack()
    {
        string ytDlpPath = Path.Combine(AppContext.BaseDirectory, "yt-dlp.exe");
        if (!File.Exists(ytDlpPath))
            return;

        using var yt = new YtDlpService(new NullLogger(), ytDlpPath);
        var extraction = await yt.ExtractAsync("https://www.youtube.com/watch?v=jNQXAC9IVRw", activeTotalCells: 1);
        Assert.True(extraction.Success, extraction.ErrorMessage);
        Assert.False(string.IsNullOrWhiteSpace(extraction.VideoStreamUrl));
        Assert.False(string.IsNullOrWhiteSpace(extraction.AudioStreamUrl));

        using var engine = new MpvEngine(new NullLogger());
        engine.Initialize(640, 360, AudioOutputMode.WasapiShared);

        var loadedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.FileLoaded += (_, _) => loadedTcs.TrySetResult();

        engine.LoadFile(
            extraction.VideoStreamUrl!,
            extraction.AudioStreamUrl,
            startPosition: null,
            autoPlay: true,
            userAgent: extraction.UserAgent,
            referer: extraction.Referer);

        var completed = await Task.WhenAny(loadedTcs.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.Same(loadedTcs.Task, completed);

        // Give mpv a short moment to finalize track selection & codec init.
        await Task.Delay(500);
        var (audioTracks, _) = engine.GetTrackList();
        Assert.NotEmpty(audioTracks);
        Assert.Contains(audioTracks, t => t.IsSelected);
    }

    [Fact]
    public void YtDlpService_ExtractsAudioFromHlsLiveJsonWhenAcodecIsNull()
    {
        const string sampleHlsJson = """
        {
          "title": "Sample Live Stream",
          "is_live": true,
          "requested_formats": [
            {
              "format_id": "312",
              "vcodec": "avc1.4D402A",
              "acodec": "none",
              "protocol": "m3u8_native",
              "url": "https://example.com/hls/video/index.m3u8",
              "http_headers": { "User-Agent": "TestAgent/1.0" }
            },
            {
              "format_id": "234",
              "vcodec": "none",
              "acodec": null,
              "protocol": "m3u8_native",
              "url": "https://example.com/hls/audio/index.m3u8"
            }
          ]
        }
        """;

        var extraction = YtDlpService.ParseYtDlpJson(sampleHlsJson);
        Assert.True(extraction.Success);
        Assert.True(extraction.IsLive);
        Assert.Equal("https://example.com/hls/video/index.m3u8", extraction.VideoStreamUrl);
        Assert.Equal("https://example.com/hls/audio/index.m3u8", extraction.AudioStreamUrl);
        Assert.Equal("TestAgent/1.0", extraction.UserAgent);
    }

    [Fact]
    public void FileAssociationService_CoversMajorFormatsAndFormatsOpenCommand()
    {
        Assert.Contains(".mkv", FileAssociationService.SupportedVideoExtensions);
        Assert.Contains(".mp4", FileAssociationService.SupportedVideoExtensions);
        Assert.Contains(".webm", FileAssociationService.SupportedVideoExtensions);
        Assert.Contains(".flac", FileAssociationService.SupportedAudioExtensions);

        string cmd = FileAssociationService.BuildOpenCommand(@"C:\Apps\MultiPlayer\MultiPlayer.App.exe");
        Assert.Equal("\"C:\\Apps\\MultiPlayer\\MultiPlayer.App.exe\" \"%1\"", cmd);
        Assert.Equal(@"C:\Apps\MultiPlayer\MultiPlayer.App.exe", FileAssociationService.ExtractExecutableFromCommand(cmd));
    }
}
