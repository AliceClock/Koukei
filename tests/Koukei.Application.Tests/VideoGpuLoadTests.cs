using Koukei.Video;

namespace Koukei.Application.Tests;

public sealed class VideoGpuLoadTests
{
    private static readonly VideoPlaybackState Playing = VideoPlaybackState.Empty with { Status = VideoPlaybackStatus.Playing };

    [Theory]
    [InlineData(3840, 2160, 60, 1, true)]
    [InlineData(3840, 2160, 59.94, 1, true)]
    [InlineData(2160, 3840, 50, 1, true)]
    [InlineData(7680, 4320, 24, 1, true)]
    [InlineData(3840, 2160, 23.976, 1, false)]
    [InlineData(3840, 2160, 30, 2, true)]
    [InlineData(3840, 2160, 60, .5, false)]
    [InlineData(1920, 1080, 60, 4, false)]
    [InlineData(3840, 2160, 0, 1, false)]
    [InlineData(3840, 2160, double.NaN, 1, false)]
    [InlineData(0, 0, 60, 1, false)]
    public void ScalesWithActualSourceAndSpeed(int w, int h, double fps, double speed, bool expected)
    {
        var load = new VideoGpuLoad(w, h, fps);
        Assert.Equal(expected, load.NeedsBoost(Playing with { Speed = speed }, RenderPreset.Balanced, false));
    }

    [Fact]
    public void NoBoostDuringHoldsOrOutsideActivePlayback()
    {
        var load = new VideoGpuLoad(3840, 2160, 60);
        foreach (var status in Enum.GetValues<VideoPlaybackStatus>())
            Assert.Equal(status == VideoPlaybackStatus.Playing,
                load.NeedsBoost(Playing with { Status = status }, RenderPreset.HighQuality, false));
        Assert.False(load.NeedsBoost(Playing with { IsPaused = true }, RenderPreset.Balanced, false));
        Assert.False(load.NeedsBoost(Playing, RenderPreset.PowerSaving, false));
        Assert.False(load.NeedsBoost(Playing, RenderPreset.Balanced, true));
        Assert.False(default(VideoGpuLoad).NeedsBoost(Playing, RenderPreset.Balanced, false));
    }

    [Fact]
    public void RequiresConfirmedMainsWithoutEnergySaver()
    {
        Assert.True(VideoGpuLoad.PowerAllowsBoost(1, 0));
        Assert.False(VideoGpuLoad.PowerAllowsBoost(0, 0));
        Assert.False(VideoGpuLoad.PowerAllowsBoost(255, 0));
        Assert.False(VideoGpuLoad.PowerAllowsBoost(1, 1));
    }
}
