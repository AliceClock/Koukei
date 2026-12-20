using System;
using System.Threading.Tasks;
using System.Linq;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Koukei.Audio;
using Koukei.UI.Helpers;
using KoukeiSonar.Exchange;
using Koukei.Mpv;
using Koukei.Video;
using Microsoft.UI.Xaml;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    internal async Task VerifyNetworkAsync()
    {
        try { await CheckStreamsAsync(); }
        // Window.Close() bypasses AppWindow.Closing. Exercise the same shutdown
        // sequence as the caption button even if an assertion fires mid-stream.
        finally { await ShutDownPlayerAsync(); }
    }

    private async Task ExtendedNetworkAsync(string origin, Func<string, NetworkMedia> link)
    {
        var token = _networkLifetime.Token;
        async Task ExpectFailure(string path, StreamFailure expected)
        {
            try { await link(path).ResolveAudioAsync(null, token); }
            catch (StreamException ex) when (ex.Reason == expected) { return; }
            throw new InvalidOperationException("Missing classification " + expected);
        }
        var timeout = ExpectFailure("/wait", StreamFailure.Timeout);
        if (Environment.GetEnvironmentVariable("KOUKEI_TEST_TLS") is { } tls)
            Check(await new NetworkMedia(tls).DiagnoseAsync(token) == StreamFailure.Certificate, "untrusted TLS certificate rejected");
        await ExpectFailure("/not-media", StreamFailure.Format);
        await ExpectFailure("/denied", StreamFailure.Access);
        await ExpectFailure("/expired?sig=secret", StreamFailure.Expired);
        await ExpectFailure("/gone", StreamFailure.Expired);
        await ExpectFailure("/missing", StreamFailure.Missing);
        Check(!await link("/video").ResolveAudioAsync(null, token), "tracks override incorrect audio MIME");
        var headers = $"--user-agent KoukeiTest --referer {origin}/player --header \"X-Koukei: red,blue\" --header \"X-Test: yes\"";
        await AcceptStreamAsync(LocalLaunch.ParseNetwork($"{headers} --title \"CLI 曲名\" --start 1.5 {origin}/opaque")!);
        await UntilAsync(() => _player.Snapshot.Audio is { Position: >= 1.45 and < 3 } &&
            _player.Snapshot.CurrentItem?.Title == "CLI 曲名", "CLI opaque audio and start", 12000);
        App.WriteStartupDiagnostic("NET opaque audio and MIME correction passed");
        var music = _player.Snapshot;
        await _player.SetPausedAsync(true, music.SessionId);
        await _player.SeekAbsoluteAsync(15, music.SessionId);
        await UntilAsync(() => _player.Snapshot.Audio is { Position: >= 14.9 and < 15.2 }, "streaming music seek");
        await _player.SuspendAsync();
        await _player.ResumeAsync();
        await UntilAsync(() => _player.Snapshot.Audio is { Status: AudioPlaybackStatus.Paused, Position: >= 14.9 and < 15.2 },
            "streaming music suspend and resume");
        await ReplaceStreamAsync(music.QueueEntryId!.Value, null, link("/music.mp3?sig=fresh"));
        await UntilAsync(() => _player.Snapshot.Audio is { Status: AudioPlaybackStatus.Paused, Position: >= 14.9 and < 15.2 },
            "streaming music paused renewal");
        Check(_player.Snapshot.CurrentItem?.Title == "CLI 曲名" && _player.Snapshot.QueueEntryId == music.QueueEntryId,
            "music renewal retains title and queue identity");
        var id = Guid.NewGuid();
        var command = LocalLaunch.ParseNetwork($"{headers} --entry-id {id} --title DASH --subtitle {origin}/test.srt {origin}/vod.mpd")!;
        await AcceptStreamAsync(command);
        await UntilAsync(() => _player.Snapshot.Video is { Position: > .5, Duration: > 28, IsSeekable: true }, "DASH playback", 12000);
        var view = _videoView!;
        await _player.SetPausedAsync(true);
        await _player.SeekAbsoluteAsync(12);
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 11.95 and < 12.15, IsPaused: true }, "DASH seek", 8000);
        await Task.Delay(500);
        await view.VerifyStreamTracksAsync("网络字幕", "dash");
        App.WriteStartupDiagnostic("NET DASH tracks seek subtitle passed");
        await CaptureShellAsync("network-dash");
        await _player.SuspendAsync();
        await _player.ResumeAsync();
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 11.95 and < 12.15, IsPaused: true }, "DASH app resume", 12000);
        await Task.Delay(500);
        await _videoView!.VerifyStreamTracksAsync("网络字幕");
        var previous = _player.Snapshot.SessionId;
        await AcceptStreamAsync(LocalLaunch.ParseNetwork($"{headers} --replace-url {id} {origin}/movie.mp4?sig=new")!);
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 11.95 and < 12.15, IsPaused: true }, "renew while paused", 10000);
        Check(_player.Snapshot.QueueEntryId == id && previous != _player.Snapshot.SessionId, "renew preserves queue identity");
        await Task.Delay(350);
        Check(_player.Snapshot.CurrentItem?.Title == "DASH", "renew preserves caller title");
        await _videoView!.VerifyStreamTracksAsync("网络字幕");
        try
        {
            await ReplaceStreamAsync(Guid.NewGuid(), null, link("/missing"));
            throw new InvalidOperationException("stale update accepted");
        }
        catch (StreamException ex) when (ex.Reason == StreamFailure.Stale) { }
        await _player.AddStreamSubtitleAsync(_player.Snapshot.SessionId, origin + "/test.vtt");
        await Task.Delay(500);
        await _videoView!.VerifyStreamTracksAsync("WEBVTT", "vtt");
        await _player.AddStreamSubtitleAsync(_player.Snapshot.SessionId, origin + "/test.ass");
        await Task.Delay(500);
        await _videoView!.VerifyStreamTracksAsync("Koukei ASS", "ass");
        try
        {
            await _player.AddStreamSubtitleAsync(_player.Snapshot.SessionId, origin + "/broken.srt");
            throw new InvalidOperationException("accepted HTML as subtitles");
        }
        catch (StreamException ex) when (ex.Reason == StreamFailure.Subtitle) { }
        await _videoView!.VerifyStreamTracksAsync("Koukei ASS");
        await timeout;
        App.WriteStartupDiagnostic("NET timeout and invalid subtitle passed");
        App.WriteStartupDiagnostic("NET suspend replace and WebVTT passed");
        await VideoPlayerView.CloseCurrentAsync();
        var requestId = Guid.NewGuid();
        var entry = new QueueItem(Guid.NewGuid(), origin + "/movie.mp4?sig=private", MediaKind.Video, "Sonar Video",
            null, null, null, TimeSpan.FromSeconds(11).Ticks, null, [], null, null, false, null, null)
        { Network = new() { Referer = origin + "/player", UserAgent = "KoukeiTest", Headers = "X-Koukei: red,blue\nX-Test: yes" } };
        var exchange = new PlaybackExchange(System.IO.Path.Combine(DataLocationHelper.UserDataLocation, "test-exchange"));
        await exchange.WriteRequestAsync(new(1, requestId, Guid.NewGuid(), 0, false, [entry]));
        await PlayRequestAsync(requestId, exchange);
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 10.95 and < 14 } &&
            _player.Snapshot.CurrentItem?.Title == "Sonar Video", "Sonar network activation");
        var retained = await System.IO.File.ReadAllTextAsync(exchange.RequestPath(requestId));
        Check(!retained.Contains("private") && !retained.Contains("X-Koukei"), "consume network credentials");
        var oldSession = _player.Snapshot.SessionId;
        var newRequest = Guid.NewGuid();
        var renewal = entry with { Path = origin + "/movie.mp4?sig=fresh", Network = new NetworkInput
        {
            ReplaceRequestId = requestId, UserAgent = entry.Network!.UserAgent,
            Headers = entry.Network.Headers, Referer = entry.Network.Referer
        }};
        await exchange.WriteRequestAsync(new(1, newRequest, Guid.NewGuid(), 0, false, [renewal]));
        await PlayRequestAsync(newRequest, exchange);
        await UntilAsync(() => _player.Snapshot.SessionId != oldSession && _player.Snapshot.Video is
            { Position: >= 10.95 and < 15, Status: VideoPlaybackStatus.Playing }, "Sonar renew playing");
        Check(_player.StreamEntry?.RequestId == requestId && _player.Snapshot.QueueEntryId == entry.EntryId,
            "renewal retains progress routing");
        await VideoPlayerView.CloseCurrentAsync();
        App.WriteStartupDiagnostic("NET Sonar exchange passed");
        try { await OpenStreamAsync(link("/forbidden.mp4?sig=private"), false, false); }
        catch (Exception) when (_player.Snapshot.Video?.Status == VideoPlaybackStatus.Failed) { }
        await UntilAsync(() => _diagnosedSession == _player.Snapshot.SessionId && _streamFailure == StreamFailure.Expired,
            "native playback HTTP failure classified", 6500);
        Check(!StreamMessage(_diagnosedSession).Contains("private"), "no token in playback error");
        await VideoPlayerView.CloseCurrentAsync();

        if (Environment.GetEnvironmentVariable("KOUKEI_TEST_HIGH_RATE") == "1")
        {
            await SetTestSizeAsync(1280, 800);
            await OpenStreamAsync(link("/high.mkv"), false, false);
            await UntilAsync(() => _player.Snapshot.Video is { Position: > 1, Network.HighRate: true }, "4K high rate", 10000);
            await _videoView!.VerifyHighRateAsync();
            await CaptureShellAsync("network-high");
            await VideoPlayerView.CloseCurrentAsync();
        }
        await SetTestSizeAsync(960, 680);
        await OpenStreamAsync(link("/restart.mp4"), false, false);
        var before = _player.Snapshot;
        await UntilAsync(() => _player.Snapshot.Video is { Position: > 2 }, "truncated source started", 8000);
        await UntilAsync(() => _player.Snapshot.Video?.Status == VideoPlaybackStatus.Failed,
            "truncation detected", 12000);
        var interrupted = _player.Snapshot.Video!.Position;
        await UntilAsync(() => _player.Snapshot.SessionId != before.SessionId &&
            _player.Snapshot.Video is { Position: > 0, Status: VideoPlaybackStatus.Playing }, "automatic recovery after premature EOF", 32000);
        var resumed = _player.Snapshot.Video!.Position;
        App.WriteStartupDiagnostic($"NET interrupted={interrupted:F3} resumed={resumed:F3}");
        Check(Math.Abs(resumed - interrupted) < .5, "network resumes at interrupted position");
        await UntilAsync(() => _player.Snapshot.Video is { Position: > 8, Status: VideoPlaybackStatus.Playing }, "network continues after recovery");
        Check(_player.Snapshot.QueueEntryId == before.QueueEntryId, "early EOF does not advance queue");
        App.WriteStartupDiagnostic("NET premature EOF restored at " + _player.Snapshot.Video!.Position);
        await OpenStreamAsync(link("/music.mp3?next=1"), true, true);
        await _player.SeekAbsoluteAsync(30.5);
        await UntilAsync(() => _player.Snapshot.Audio is { Status: AudioPlaybackStatus.Playing, Position: > .3 },
            "normal EOF advances after network recovery", 9000);
        Check(_player.Snapshot.QueueEntryId != before.QueueEntryId, "mixed network queue advances once");
        await _player.ClearQueueAsync();
    }

    private async Task CheckStreamsAsync()
    {
        await UntilAsync(() => Root.ActualWidth > 0, "shell ready");
        await _options.UpdateAsync(o => o with { Audio = new(0, true, 1), Video = new(0, true, 1) });
        await SetTestSizeAsync(480, 520);
        ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot)
            .Select(p => p.Child as ContentDialog ?? FindChild<ContentDialog>(p.Child)).FirstOrDefault(d => d != null);
        var pending = ShowNetworkAsync("https://media.invalid/track.mp3");
        await UntilAsync(() => Dialog()?.Content is ScrollViewer, "network address dialog");
        var dialog = Dialog()!;
        var fields = (StackPanel)((ScrollViewer)dialog.Content).Content;
        var address = fields.Children.OfType<TextBox>().Single();
        Check(address.Text == "https://media.invalid/track.mp3" && dialog.ActualTheme == Root.ActualTheme, "URL prefill and theme");
        await UntilAsync(() => FindChild<Button>(dialog, "SecondaryButton") is { IsLoaded: true, IsEnabled: true },
            "dialog buttons ready");
        var button = FindChild<Button>(dialog, "SecondaryButton")!;
        void Append() => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
        address.Text = "file:///C:/wrong";
        Append();
        await UntilAsync(() => fields.Children.OfType<InfoBar>().Single().IsOpen, "invalid URL stays in dialog");
        address.Text = "https://media.invalid/track.mp3";
        Append();
        await pending;
        Check(_player.PlaybackQueue.Single().Kind == Koukei.Application.Models.MediaLibraryItemKind.Audio && _player.Snapshot.CurrentItem == null,
            "dialog appends audio without starting playback");
        await _player.ClearQueueAsync();
        await SetTestSizeAsync(960, 680);
        var origin = Environment.GetEnvironmentVariable("KOUKEI_NETWORK_TEST");
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || !uri.IsLoopback || uri.Scheme != "http")
            throw new InvalidOperationException("Run the loopback network fixture first.");
        NetworkMedia Link(string path) => new(origin + path, "KoukeiTest", origin + "/player", "X-Koukei: red,blue\nX-Test: yes");
        await ExtendedNetworkAsync(origin!, Link);
        var vod = Link("/movie.mp4?token=test-only");
        await OpenStreamAsync(vod, false, false);
        await Task.Delay(1200);
        App.WriteStartupDiagnostic("NET video " + _player.Snapshot.Video + " " + _player.Snapshot.Video?.Network);
        Check(_videoView!.FramesRendered > 3, "network video presented using D3D11");
        await UntilAsync(() => _player.Snapshot.Video is { Position: > .5, Network.Seconds: > 0, IsSeekable: true }, "playing HTTP video", 15000);
        Check(_videoView!.HasBuffer, "video buffered timeline");
        await CaptureShellAsync("network-video");
        var session = _player.Snapshot.SessionId;
        await OpenStreamAsync(Link("/music.mp3"), true, true);
        Check(_player.PlaybackQueue.Count == 2 && _player.Snapshot.SessionId == session, "append without interrupting");
        Check(_player.CaptureLocalQueue().Files.Length == 0, "no stream in local session");
        await _player.SetPausedAsync(true, session);
        await _player.SeekAbsoluteAsync(14, session);
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 13.95 and < 14.2, IsPaused: true }, "HTTP seek");
        await VideoPlayerView.CloseCurrentAsync();
        await _player.FlushPlaybackProgressAsync();
        Check(_history.NetworkPosition(vod)?.TotalSeconds is >= 13.95 and < 14.2 && _history.ReadRecent().Count == 0, "private HTTP resume");
        await OpenStreamAsync(vod, false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Position: > 8 and < 16 }, "resume HTTP video");
        await VideoPlayerView.CloseCurrentAsync();
        await OpenStreamAsync(Link("/music.mp3"), true, false);
        await Task.Delay(1100);
        App.WriteStartupDiagnostic("NET music " + _audio.State + " " + _audio.State.Network);
        await UntilAsync(() => _audio.State is { Status: AudioPlaybackStatus.Playing, Position: > .4,
            Network: { Title: "Koukei Radio", Artist: "Loopback" } }, "HTTP music metadata", 10000);
        await UntilAsync(() => _player.Snapshot.CurrentItem?.Title == "Koukei Radio", "tags in queue");
        await SetTestSizeAsync(480, 520);
        Check(FindChild<TextBlock>(Root, "TrackTitle")?.Text == "Koukei Radio", "now-playing title follows network tags");
        await CaptureShellAsync("network-music");
        await OpenStreamAsync(new NetworkMedia(origin + "/radio", "KoukeiTest", origin + "/player",
            "X-Koukei: red,blue\nX-Test: yes", radio: true), true, false);
        await UntilAsync(() => _audio.State is { Network.Live: true, Position: > 2.5, IsSeekable: false }, "live radio", 12000);
        Check(!_audio.CanSeek, "internet radio disables seeking");
        await OpenStreamAsync(Link("/vod.m3u8"), false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Network.Live: false, IsSeekable: true, Duration: > 25, Position: > .5 }, "HLS VOD", 10000);
        await _player.SeekAbsoluteAsync(18);
        await UntilAsync(() => _player.Snapshot.Video is { Position: >= 18 and < 21 }, "HLS seek");
        await OpenStreamAsync(Link("/live.m3u8"), false, false);
        await Task.Delay(1100);
        App.WriteStartupDiagnostic("NET live " + _player.Snapshot.Video + " " + _player.Snapshot.Video?.Network);
        await UntilAsync(() => _player.Snapshot.Video is { Network.Live: true, IsSeekable: false, Position: > .3 }, "HLS live", 15000);
        Check(await _videoView!.CacheOption("cache-secs") == 6, "low latency cache for detected live stream");
        await CaptureShellAsync("network-live");
        await _player.SetPausedAsync(true);
        await Task.Delay(2150);
        var liveId = _player.Snapshot.QueueEntryId;
        session = _player.Snapshot.SessionId;
        ReturnToLive();
        await UntilAsync(() => _player.Snapshot.SessionId != session && _player.Snapshot.Video is { Position: > .3, Network.Live: true }, "reopen live", 15000);
        Check(_player.Snapshot.QueueEntryId == liveId, "live edge preserves identity");
        await SetTestSizeAsync(1280, 800);
        await OpenStreamAsync(Link("/retry.mp4"), false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Network: not null, Position: > 2 }, "503 and interrupted stream recovered", 20000);
        App.WriteStartupDiagnostic("NET retry recovered");
        await OpenStreamAsync(Link("/slow.mp4"), false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Position: > .4, Network.Buffering: true }, "underrun enters buffering", 8000);
        var position = _player.Snapshot.Video!.Position;
        Check(await _videoView!.CacheOption("cache-pause-wait") == 3, "longer refill after VOD underrun");
        await UntilAsync(() => _player.Snapshot.Video is { Network.Buffering: false } video && video.Position > position + .5,
            "buffer refill continues at position", 10000);
        App.WriteStartupDiagnostic("NET buffer recovered at " + position);
        await OpenStreamAsync(Link("/stall.mp4"), false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Network: not null, Position: > 1 }, "timeout recovered", 20000);
        await VideoPlayerView.CloseCurrentAsync();
        if (Environment.GetEnvironmentVariable("KOUKEI_NETWORK_PUBLIC") == "1")
        {
            const string baseUrl = "https://interactive-examples.mdn.mozilla.net/media/cc0-";
            await OpenStreamAsync(new NetworkMedia(baseUrl + "videos/flower.mp4"), false, false);
            await UntilAsync(() => _player.Snapshot.Video is { Position: > 1.2, Network: not null }, "HTTPS video", 15000);
            Check(_videoView!.FramesRendered > 5, "public HTTPS video frames");
            await VideoPlayerView.CloseCurrentAsync();
            await OpenStreamAsync(new NetworkMedia(baseUrl + "audio/t-rex-roar.mp3"), true, false);
            await UntilAsync(() => _audio.State is { Position: > .4, Network: not null, IsMuted: true }, "HTTPS audio", 15000);
            Check(_audio.State.Duration > 1, "public HTTPS audio playback");
            await _player.ClearQueueAsync();
        }
        ShowSettings();
        await UntilAsync(() => SettingsFrame.Content is Pages.SettingsPage { IsLoaded: true }, "settings for private playback");
        var settings = (Pages.SettingsPage)SettingsFrame.Content;
        await settings.VisitAsync("PrivacyPage");
        Check(_history.ReadRecent().Count == 0 && _history.NetworkPositionCount > 0 &&
            FindChild<Button>(settings, "ClearHistoryButton") is { IsEnabled: true }, "network-only history can be cleared in settings");
        await _history.ClearRecentAsync();
        Check(_history.NetworkPosition(vod) == null, "clear network positions");
        ReturnFromSettings();
        await OpenStreamAsync(vod, false, false);
        await UntilAsync(() => _player.Snapshot.Video is { Network: not null, Position: > .5 }, "active stream before shutdown");
        Check(_videoView!.FramesRendered > 2, "exit with active network video");
    }
}

public sealed partial class VideoPlayerView
{
    internal async Task VerifyStreamTracksAsync(string expected, string? capture = null)
    {
        var native = (MpvVideoPlaybackService)_player;
        var tracks = await _player.GetTracksAsync();
        var text = await native.TestOptionAsync("sub-text");
        if (capture != null)
        {
            var plain = await native.CapturePictureAsync(native.SessionId, false);
            var rendered = await native.CapturePictureAsync(native.SessionId, true);
            Check(plain.Width == rendered.Width && plain.Height == rendered.Height &&
                !plain.Pixels.AsSpan().SequenceEqual(rendered.Pixels), "visible pixels for " + capture);
            await native.SavePictureAsync(native.SessionId, true,
                System.IO.Path.Combine(DataLocationHelper.UserDataLocation, "network-" + capture + "-frame.png"));
        }
        App.WriteStartupDiagnostic($"NET tracks={tracks.Count} audio={tracks.Any(t => t.Type == VideoTrackType.Audio && t.IsSelected)} subtitle={text} frames={FramesRendered}");
        Check(tracks.Any(t => t.Type == VideoTrackType.Audio && t.IsSelected) && text.Contains(expected) && FramesRendered > 0, "decoded A/V and visible subtitle");
    }

    internal async Task VerifyHighRateAsync()
    {
        var native = (MpvVideoPlaybackService)_player;
        var start = FramesRendered;
        await Task.Delay(6000);
        var frames = FramesRendered - start;
        var drops = await CacheOption("frame-drop-count");
        var decode = await CacheOption("decoder-frame-drop-count");
        var width = await CacheOption("video-params/w");
        var gamma = await native.TestOptionAsync("video-params/gamma");
        var hw = await native.TestOptionAsync("hwdec-current");
        var limit = await CacheOption("demuxer-max-bytes");
        App.WriteStartupDiagnostic($"NET high rate width={width} gamma={gamma} hw={hw} limit={limit} presents6s={frames} drop={drops} decodeDrop={decode} " + await native.ReadTestRenderAsync());
        Check(width == 3840 && gamma == "pq" && limit >= 384 * 1024 * 1024 &&
            frames > 310 && drops == 0 && decode == 0, "4K HDR high bitrate smooth output");
    }

    internal async Task<double> CacheOption(string name) => double.Parse(
        await ((MpvVideoPlaybackService)_player).TestOptionAsync(name), System.Globalization.CultureInfo.InvariantCulture);
    internal long FramesRendered => ((MpvVideoPlaybackService)_player).TestPresentCount;
    internal bool HasBuffer => VideoNetwork.Visibility == Visibility.Visible && PlaybackSeekBar.BufferedUntil > PlaybackSeekBar.Value;
}
