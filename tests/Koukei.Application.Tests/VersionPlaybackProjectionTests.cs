using Koukei.Application.Services;
using Koukei.Data.Entities;

namespace Koukei.Application.Tests;

public sealed class VersionPlaybackProjectionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Resume_position_only_applies_to_the_recorded_part(bool samePart)
    {
        var part = Guid.NewGuid(); var version = Guid.NewGuid();
        var item = new Koukei.Data.Dtos.MediaLibraryPlaybackItem
        {
            MediaItemId = Guid.NewGuid(), MediaFileId = Guid.NewGuid(), VersionId = version, VersionPartId = part
        };
        var state = new UserMediaVersionState
        {
            VersionId = version, PartId = samePart ? part : Guid.NewGuid(), PlaybackPositionTicks = TimeSpan.FromMinutes(5).Ticks
        };
        var aggregate = new UserMediaState();
        var result = MediaBusMapper.ToPlaybackItem(item, aggregate, state);
        Assert.Equal(part, result.VersionPartId);
        Assert.Equal(version, result.VersionId);
        Assert.Equal(samePart ? TimeSpan.FromMinutes(5) : (TimeSpan?)null, result.PlaybackPosition);
    }
}
