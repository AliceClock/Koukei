using Koukei.Application.Models;
using Koukei.Application.Playback;
using Koukei.UI.Services;
using Koukei.Video;
using KoukeiSonar.Exchange;
using System.Diagnostics;

namespace Koukei.Application.Tests;

[Trait("Category", "NativeIntegration")]
[Collection("Audio devices")]
public sealed class VideoSeekTests
{
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "Fixtures", "seek-resume.mkv");

    [Fact]
    public async Task FractionalLoopWrapsTwiceThenPlaysPastEndAfterCancellation()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var video = new MpvVideoPlaybackService();
        await video.PrepareLoadAsync(true, token);
        await video.PlayWithD3D11CompositionAsync(Fixture, 640, 360, token);
        while (await video.GetPlaybackStateAsync(token) is not { IsSeekable: true, Duration: > 0 })
            await Task.Delay(15, token);
        const double a = 2.25, b = 3.125;
        var session = video.SessionId;
        await video.LoopAsync(session, a, b);
        await video.UserSeekAsync(session, a, token: token);
        await WaitForPositionAsync(video, a - .04, token);
        Assert.True((await video.GetPlaybackStateAsync(token)).IsPaused);
        await video.SetPausedAsync(false, token);
        var last = a;
        int wraps = 0;
        while (wraps < 2)
        {
            await Task.Delay(15, token);
            var state = await video.GetPlaybackStateAsync(token);
            Assert.Equal(session, state.SessionId);
            Assert.InRange(state.Position, a - .05, b + .05);
            if (last > b - .25 && state.Position < a + .25) wraps++;
            last = state.Position;
        }

        await video.LoopAsync(session, null, null);
        await WaitForPositionAsync(video, b + .25, token);
        Assert.False((await video.GetPlaybackStateAsync(token)).IsPaused);
    }

    [Theory]
    [InlineData(HardwareDecodingMode.Auto, 16.5)]
    [InlineData(HardwareDecodingMode.Software, 28.5)]
    public async Task ReopeningVideoResumesHistoryAfterRememberedSubtitle(HardwareDecodingMode mode, double target)
    {
        using var temp = new TempDirectory("resume-subtitle");
        using var options = new PlayerOptionStore(temp.Path);
        var history = new PlayerHistory(new PlaybackExchange(temp.Path), options, temp.Path);
        var choices = new PlaybackCoordinatorTests.Choices();
        await using var video = new MpvVideoPlaybackService(mode);
        var player = new PlaybackCoordinator(new PlaybackCoordinatorTests.Audio(), video, history,
            new Presentation(video), new PlaybackCoordinatorTests.Preferences(), options, choices);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var item = new PlaybackQueueEntry(null, "Resume", Fixture, MediaLibraryItemKind.Video);
        await player.PlayPlaylistAsync([item], 0, token);
        var tracks = await video.GetTracksAsync(token);
        await WaitForPositionAsync(video, .1, token);
        var subtitle = Assert.Single(tracks, t => t.Type == VideoTrackType.Subtitle);
        Assert.False(subtitle.IsSelected);
        var session = video.SessionId;
        await video.SetPausedAsync(true, token);
        await video.SeekAbsoluteAsync(target, token);
        await WaitForPositionAsync(video, target - .04, token);
        await player.ChooseTrackAsync(session, VideoTrackType.Subtitle, subtitle, null, token);
        Assert.NotNull(choices.Read(Fixture).SubtitleIndex);
        await video.CloseAsync(token);
        await player.FlushPlaybackProgressAsync();
        var saved = ReadPosition();
        Assert.InRange(saved, target - .04, target + .04);

        var next = new PlaybackQueueEntry(null, "Resume", Fixture, MediaLibraryItemKind.Video,
            PlaybackPosition: TimeSpan.FromSeconds(saved));
        // Replaying index zero after loadlist could stop the first load and
        // discard the selected subtitle before the resumed frame was presented.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        video.PlaybackStateChanged += (_, args) =>
        {
            if (args.State.Status == VideoPlaybackStatus.Stopped) stopped.TrySetResult();
        };
        await player.PlayPlaylistAsync([next], 0, token);
        Assert.NotEqual(session, video.SessionId);
        Assert.Contains(await video.GetTracksAsync(token), t => t.Type == VideoTrackType.Subtitle && t.IsSelected);
        var resumed = target - options.Current.VideoBehavior.ResumeRewind;
        await WaitForPositionAsync(video, resumed - .04, token);
        var watch = Stopwatch.StartNew();
        await Task.Delay(650, token);
        var after = await video.GetPlaybackStateAsync(token);
        Assert.Equal(VideoPlaybackStatus.Playing, after.Status);
        Assert.InRange(after.Position - resumed - watch.Elapsed.TotalSeconds, -.1, .1);
        Assert.False(stopped.Task.IsCompleted, "Unexpected stop while restoring a single video.");
        Assert.Contains(await video.GetTracksAsync(token), t => t.Type == VideoTrackType.Subtitle && t.IsSelected);
        await video.SetPausedAsync(true, token);
        await video.CloseAsync(token);
        await player.FlushPlaybackProgressAsync();
        Assert.InRange(ReadPosition(), after.Position - .1, after.Position + .1);

        double ReadPosition() => TimeSpan.FromTicks(Assert.Single(history.ReadRecent()).PositionTicks!.Value).TotalSeconds;
    }

    [Theory]
    [InlineData(HardwareDecodingMode.Software)]
    [InlineData(HardwareDecodingMode.Auto)]
    public async Task PausedTrackSwitchAndNewerSeekKeepTheirExactTargets(HardwareDecodingMode mode)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        await using var video = new MpvVideoPlaybackService(mode);
        await video.PrepareLoadAsync(true, token);
        await video.PlayWithD3D11CompositionAsync(Fixture, 640, 360, token);
        var subtitle = Assert.Single(await video.GetTracksAsync(token), t => t.Type == VideoTrackType.Subtitle);
        while (await video.GetPlaybackStateAsync(token) is not { IsSeekable: true, Duration: > 0 })
            await Task.Delay(10, token);

        await video.SelectSubtitleTrackAsync(subtitle.Id, token);
        await video.SeekAbsoluteAsync(16.5, token);
        await AssertStableAsync(16.5);

        await video.SelectSubtitleTrackAsync(null, token);
        await video.SeekRelativeAsync(-5, token);
        await AssertStableAsync(11.5);

        await video.SelectSubtitleTrackAsync(subtitle.Id, token);
        var earlier = video.SeekAbsoluteAsync(28.5, token);
        var latest = video.SeekAbsoluteAsync(7.5, token);
        await Task.WhenAll(earlier, latest);
        await AssertStableAsync(7.5);

        await video.SelectSubtitleTrackAsync(null, token);
        var closing = video.SeekAbsoluteAsync(20.5, token);
        await video.CloseAsync(token);
        await closing.WaitAsync(TimeSpan.FromSeconds(1), token);
        Assert.Equal(Guid.Empty, video.SessionId);

        async Task AssertStableAsync(double target)
        {
            // Check the settled frame too: the first observed time-pos can be the request itself.
            await Task.Delay(400, token);
            var state = await video.GetPlaybackStateAsync(token);
            Assert.True(state.IsPaused);
            Assert.InRange(state.Position, target - .04, target + .04);
        }
    }

    private static async Task WaitForPositionAsync(MpvVideoPlaybackService video, double position, CancellationToken token)
    {
        while ((await video.GetPlaybackStateAsync(token)).Position < position)
            await Task.Delay(10, token);
    }

    [Fact]
    public async Task SubtitlePairTranscriptScreenshotAndUserJumpRoundTrip()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        var token = timeout.Token;
        using var temp = new TempDirectory("video-tools");
        var extra = Path.Combine(temp.Path, "second.srt");
        await File.WriteAllTextAsync(extra, "1\n00:00:00,000 --> 00:00:08,000\nSecond line\n\n2\n00:00:08,000 --> 00:00:11,000\nAnother one\n", token);
        using var options = new PlayerOptionStore(temp.Path);
        var history = new PlayerHistory(new PlaybackExchange(temp.Path), options, temp.Path);
        var choices = new PlaybackCoordinatorTests.Choices();
        await using var video = new MpvVideoPlaybackService(HardwareDecodingMode.Software);
        var player = new PlaybackCoordinator(new PlaybackCoordinatorTests.Audio(), video, history,
            new Presentation(video), new PlaybackCoordinatorTests.Preferences(), options, choices);
        var item = new PlaybackQueueEntry(null, "Tools", Fixture, MediaLibraryItemKind.Video);
        await player.PlayPlaylistAsync([item], 0, token);
        var session = video.SessionId;
        await WaitForPositionAsync(video, .1, token);
        await video.SetPausedAsync(true, token);
        var sub = Assert.Single(await video.GetTracksAsync(token), t => t.Type == VideoTrackType.Subtitle);
        await player.ChooseTrackAsync(session, VideoTrackType.Subtitle, sub, null, token);
        await player.ConfigureSubtitlesAsync(session, new(sub.Id, null, 0, .25, 8), extra, token);
        await video.SeekAbsoluteAsync(1.5, token);
        await WaitForPositionAsync(video, 1.47, token);
        Assert.False(video.CanUndoSeek(session));
        var second = Assert.Single(await video.GetTracksAsync(token), t => t.IsSecondary);
        Assert.Equal(extra, second.ExternalPath);
        Assert.Equal(8, second.SubtitlePosition);
        Assert.Equal(.25, second.SubtitleDelay, 3);
        Assert.Contains(await video.GetSubtitleLinesAsync(session, false, token), x => x.Text == "Cue 1");
        Assert.Equal("Second line", (await video.GetSubtitleLinesAsync(session, true, token))[0].Text);
        var clean = await video.CapturePictureAsync(session, false, token);
        var captions = await video.CapturePictureAsync(session, true, token);
        Assert.Equal(256 * 144 * 4, clean.Pixels.Length);
        Assert.False(clean.Pixels.AsSpan().SequenceEqual(captions.Pixels));
        await player.ConfigureSubtitlesAsync(session, new(sub.Id, null, 0, 0, 0), token: token);
        var primaryOnly = await video.CapturePictureAsync(session, true, token);
        Assert.False(primaryOnly.Pixels.AsSpan().SequenceEqual(clean.Pixels));
        Assert.False(primaryOnly.Pixels.AsSpan().SequenceEqual(captions.Pixels));
        await player.ConfigureSubtitlesAsync(session, new(sub.Id, second.Id, 0, .25, 8), token: token);
        foreach (var ext in new[] { "png", "jpg" })
        {
            var saved = await video.SavePictureAsync(session, true, Path.Combine(temp.Path, "picture." + ext), token);
            var data = await File.ReadAllBytesAsync(saved, token);
            Assert.Equal((byte)(ext == "png" ? 137 : 255), data[0]);
        }
        await Assert.ThrowsAsync<ArgumentException>(() =>
            video.SetSubtitlesAsync(session, new(sub.Id, sub.Id, 0, 0, 0), token));
        Assert.Equal(second.Id, Assert.Single(await video.GetTracksAsync(token), t => t.IsSecondary).Id);
        await player.ConfigureSubtitlesAsync(session, new(second.Id, sub.Id, .25, 0, 4), token: token);
        Assert.Equal(sub.Id, Assert.Single(await video.GetTracksAsync(token), t => t.IsSecondary).Id);
        await video.UserSeekAsync(session, 16.5, token: token);
        await WaitForPositionAsync(video, 16.45, token);
        Assert.True(video.CanUndoSeek(session));
        await video.SeekAbsoluteAsync(22.5, token);
        await WaitForPositionAsync(video, 22.45, token);
        await video.UndoSeekAsync(session, token);
        await Task.Delay(220, token);
        Assert.InRange((await video.GetPlaybackStateAsync(token)).Position, 1.45, 1.55);
        await video.UndoSeekAsync(session, token);
        await WaitForPositionAsync(video, 22.45, token);
        var previewStyle = new VideoDisplayOptions(Size: 68, Background: 55) { Appearance = new(Color: "#FFE080") };
        await video.SetSubtitleStyleAsync(session, previewStyle, token);
        await player.SuspendAsync(token);
        await player.ResumeAsync(token);
        Assert.Equal(previewStyle, video.CurrentDisplay);
        Assert.False(video.CanUndoSeek(video.SessionId));
        await CheckPair();
        await video.CloseAsync(token);
        await player.PlayPlaylistAsync([item], 0, token);
        await CheckPair();

        // The same native handle may be reused. A different file must not inherit
        // the old secondary slot, even if it has a subtitle with the same mpv ID.
        var next = Path.Combine(temp.Path, "next.mkv");
        File.Copy(Fixture, next);
        await player.PlayPlaylistAsync([item with { FilePath = next }], 0, token);
        Assert.Equal(new VideoDisplayOptions(), video.CurrentDisplay);
        Assert.DoesNotContain(await video.GetTracksAsync(token), t => t.IsSecondary);
        await player.PlayPlaylistAsync([item], 0, token);
        await CheckPair();
        await player.ChooseTrackAsync(video.SessionId, VideoTrackType.Subtitle, null, null, token);
        Assert.DoesNotContain(await video.GetTracksAsync(token), t => t.Type == VideoTrackType.Subtitle && t.IsSelected);
        Assert.Null(choices.Read(Fixture).SecondaryIndex);
        await video.CloseAsync(token);

        async Task CheckPair()
        {
            var selected = (await video.GetTracksAsync(token)).Where(t => t.Type == VideoTrackType.Subtitle && t.IsSelected).ToArray();
            Assert.Equal(2, selected.Length);
            Assert.Equal(extra, Assert.Single(selected, t => !t.IsSecondary).ExternalPath);
            Assert.Equal(.25, Assert.Single(selected, t => !t.IsSecondary).SubtitleDelay, 3);
            var restored = Assert.Single(selected, t => t.IsSecondary);
            Assert.Equal(sub.FfIndex, restored.FfIndex);
            Assert.Equal(4, restored.SubtitlePosition);
        }
    }

    private sealed class Presentation(MpvVideoPlaybackService video) : IPlaybackPresentation
    {
        public Task ShowPlaylistAsync(IReadOnlyList<(string Title, string FilePath)> items, int startIndex,
            PlayerActivationIntent intent, bool defer, CancellationToken token) =>
            video.PlayPlaylistWithD3D11CompositionAsync(items.Select(i => i.FilePath).ToArray(), startIndex, 640, 360, token);
        public Task ClearQueueAsync() => Task.CompletedTask;
        public Task CloseCurrentAsync() => video.CloseAsync();
        public Task RequestCurrentForegroundActivationAsync() => Task.CompletedTask;
        public void ShowAudio() => throw new InvalidOperationException();
    }
}
