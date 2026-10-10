using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

public sealed class FileTechnicalDetailsTests
{
    [Fact]
    public async Task Technical_read_loads_only_requested_file_streams_and_keeps_the_context_untracked()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("technical.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var file = new MediaFile { Path = temp.GetPath("selected.mkv"), Container = "matroska",
            MetadataSnapshot = new() { PayloadJson = "{\"title\":\"Not required for properties\"}" } };
        file.MediaStreams.Add(new VideoStreamInfo { StreamIndex = 0, Codec = "h264", Width = 1920, Height = 1080 });
        db.Add(file); db.Add(new MediaFile { Path = temp.GetPath("other.mkv") });
        await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaFileService(db);
        var read = await service.GetTechnicalDetailsAsync(file.Id);
        Assert.NotNull(read); Assert.Equal(file.Path, read.Path);
        Assert.Equal("h264", Assert.Single(read.MediaStreams).Codec);
        Assert.Null(read.MetadataSnapshot); Assert.Null(read.Discovery); Assert.Empty(read.AttachmentLinks);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Null(await service.GetTechnicalDetailsAsync(Guid.NewGuid()));
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetTechnicalDetailsAsync(Guid.Empty));
    }
}
