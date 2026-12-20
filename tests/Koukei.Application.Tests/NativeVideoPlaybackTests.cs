using Koukei.Video;
using Koukei.Mpv;

namespace Koukei.Application.Tests;

[Collection("Audio devices")]
public sealed class NativeVideoPlaybackTests
{
    [Fact]
    [Trait("Category", "NativeIntegration")]
    public async Task NativeVideoAcceptsDisplaySettingsAndSessionScopedLoop()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("display");
        var path = Path.Combine(temp.Path, "loop.wav");
        NativePlaybackTests.WriteWave(path, 48000, 2, 10);
        await using var player = new MpvVideoPlaybackService();
        await player.ConfigureAsync(new(3, 42, 95, 2, 50), token);
        await player.PrepareLoadAsync(true, token);
        await player.PlayAsync(path, token);
        await player.GetTracksAsync(token).WaitAsync(TimeSpan.FromSeconds(6), token);
        await player.ConfigureAsync(new(4, 68, 100, 1, 25), token);
        await player.SetPictureAsync(player.SessionId, new(10, -5, 8, 11));
        await player.LoopAsync(player.SessionId, 1, 4);
        await player.LoopAsync(player.SessionId, null, null);
        await player.PrepareLoadAsync(true, token);
        await player.CloseAsync(token);
    }

    [Fact]
    [Trait("Category", "NativeIntegration")]
    public async Task InvalidMediaFaultsTrackAndSubtitleWaitsAndClosePublishesItsSessionOnce()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("native-video-failure");
        var path = Path.Combine(temp.Path, "broken.mp4"); await File.WriteAllTextAsync(path, "not media", testToken);
        var subtitle = Path.Combine(temp.Path, "a.srt"); await File.WriteAllTextAsync(subtitle, "1\n00:00:00,000 --> 00:00:01,000\nCaption", testToken);
        await using var player = new MpvVideoPlaybackService();
        var closed = new List<VideoPlaybackClosedEventArgs>(); player.PlaybackClosed += (_, e) => closed.Add(e);
        var ended = 0; player.PlaybackEnded += (_, _) => ended++;
        await player.PlayAsync(path, testToken);
        var session = player.SessionId;
        await Assert.ThrowsAsync<MpvException>(() => player.GetTracksAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken));
        await Assert.ThrowsAsync<MpvException>(() => player.AddSubtitleTrackAsync(subtitle, testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken));
        Assert.NotNull((await player.GetPlaybackStateAsync(testToken)).ErrorMessage);
        Assert.Equal(0, ended);
        await player.StopAsync(testToken);
        Assert.Empty(await player.GetTracksAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken));
        await player.CloseAsync(testToken); await player.CloseAsync(testToken);
        Assert.Equal(session, Assert.Single(closed).SessionId);
        Assert.Equal(Guid.Empty, (await player.GetPlaybackStateAsync(testToken)).SessionId);
    }

    [Fact]
    [Trait("Category", "NativeIntegration")]
    public async Task NewVideoHandleRestoresControlsBeforePlaybackAndCloseKeepsTheFinalPosition()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("native-video-controls");
        var first = Path.Combine(temp.Path, "a.wav"); var second = Path.Combine(temp.Path, "b.wav");
        NativePlaybackTests.WriteWave(first, 48000, 2, 10); NativePlaybackTests.WriteWave(second, 48000, 2, 10);
        await using var player = new MpvVideoPlaybackService();
        await player.PlayAsync(first, testToken); await player.GetTracksAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
        await player.SetVolumeAsync(23, testToken); await player.SetMutedAsync(true, testToken); await player.SetSpeedAsync(1.5, testToken);
        var firstId = player.SessionId;
        await player.PlayAsync(second, testToken); await player.GetTracksAsync(testToken).WaitAsync(TimeSpan.FromSeconds(5), testToken);
        Assert.NotEqual(firstId, player.SessionId);
        await player.SetPausedAsync(true, testToken);
        var state = await player.GetPlaybackStateAsync(testToken);
        // A new handle emits its actual option values through the observed properties.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((state.Volume != 23 || !state.IsMuted || state.Speed != 1.5 || state.Duration <= 0) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            state = await player.GetPlaybackStateAsync(testToken);
        }
        Assert.Equal(23, state.Volume); Assert.True(state.IsMuted); Assert.Equal(1.5, state.Speed);
        await player.SeekAbsoluteAsync(2, testToken);
        var positioned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        player.PlaybackStateChanged += (_, e) => { if (e.State.Position >= 1.8) positioned.TrySetResult(); };
        if ((await player.GetPlaybackStateAsync(testToken)).Position >= 1.8) positioned.TrySetResult();
        await positioned.Task.WaitAsync(TimeSpan.FromSeconds(5), testToken);
        VideoPlaybackClosedEventArgs? closed = null; player.PlaybackClosed += (_, e) => closed = e;
        await player.CloseAsync(testToken);
        Assert.NotNull(closed); Assert.InRange(closed.State.Position, 1.8, 2.2);
    }
}
