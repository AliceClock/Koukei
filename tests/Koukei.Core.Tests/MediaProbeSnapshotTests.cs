using System.Text.Json;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Core.Tests;

public sealed class MediaProbeSnapshotTests
{
    [Fact]
    public async Task Probe_graph_persists_through_version_parts_without_a_physical_owner()
    {
        await using var database = await TestDatabase.CreateAsync();
        var item = MediaItemFactory.CreateFromProbe(new()
        {
            Media = new() { Kind = MediaItemKind.Movie, Name = "Probe" },
            File = new() { Path = "probe-graph.mkv", Attachments = [new() { Path = "probe-graph.nfo", Role = MediaFileRole.Metadata }] }
        });

        var part = Assert.Single(Assert.Single(item.Versions).Parts);
        Assert.NotNull(part.File);

        database.Context.Add(item);
        await database.Context.SaveChangesAsync();
        database.Context.ChangeTracker.Clear();
        Assert.Equal(2, await database.Context.MediaFiles.CountAsync());
        Assert.Equal(item.Id, await database.Context.VersionParts.Select(value => value.Version.ItemId).SingleAsync());
        Assert.Equal(2, await database.Context.MediaFiles.CountAsync());
        Assert.Equal(part.FileId, (await database.Context.FileAttachments.SingleAsync()).OwnerFileId);
    }

    [Theory]
    [InlineData("{\"customTag\":\"keep\"}", "customTag")]
    [InlineData("[1,2]", "sourceMetadata")]
    [InlineData("broken json", "sourcePayload")]
    public void Capturing_probe_preserves_existing_source_payload_and_replaces_only_its_own_section(string original, string key)
    {
        var file = new MediaFile { MetadataSnapshot = new() { PayloadJson = original } };
        MediaProbeSnapshot.Capture(file, new() { Kind = MediaItemKind.AudioBook, Artist = "A & B" });
        MediaProbeSnapshot.Capture(file, new() { Kind = MediaItemKind.AudioBook, Artist = "C / D" });
        using var parsed = JsonDocument.Parse(file.MetadataSnapshot.PayloadJson);
        Assert.True(parsed.RootElement.TryGetProperty(key, out _));
        Assert.Equal("C / D", parsed.RootElement.GetProperty("koukeiProbe").GetProperty("Artist").GetString());
    }

    [Fact]
    public async Task Import_and_reprobe_keep_artist_in_file_snapshot_without_creating_formal_credits()
    {
        using var temp = new TempDirectory(); var path = temp.GetPath("probe.db");
        await SqliteTestDatabase.EnsureReadyAsync(path);
        await using var db = SqliteTestDatabase.CreateContext(path);
        var mediaPath = temp.GetPath("book.m4b");
        MediaProbeRequest Probe(string artist) => new()
        {
            Media = new() { Kind = MediaItemKind.AudioBook, Name = "Book", Artist = artist },
            File = new() { Path = mediaPath, Extension = ".m4b" }
        };
        await new MediaImportService(db).CommitPreparedAsync(new() { Probe = Probe("A & B") });
        db.ChangeTracker.Clear();
        var file = await db.MediaFiles.Include(x => x.MetadataSnapshot).SingleAsync();
        using (var original = JsonDocument.Parse(file.MetadataSnapshot!.PayloadJson))
            Assert.Equal("A & B", original.RootElement.GetProperty("koukeiProbe").GetProperty("Artist").GetString());
        file.MetadataSnapshot!.PayloadJson = "{\"customTag\":\"keep\"}";
        await db.SaveChangesAsync();
        await new MediaFileService(db).CompleteProbeFixtureAsync(file.Id, Probe("New / pen name"));
        db.ChangeTracker.Clear();
        var snapshot = await db.MediaFileMetadataSnapshots.SingleAsync();
        using var parsed = JsonDocument.Parse(snapshot.PayloadJson);
        Assert.Equal("keep", parsed.RootElement.GetProperty("customTag").GetString());
        Assert.Equal("New / pen name", parsed.RootElement.GetProperty("koukeiProbe").GetProperty("Artist").GetString());
        Assert.Null(MediaCreditProjection.Artist(await db.AudioBooks.SingleAsync()));
        Assert.Empty(await db.ItemPeople.ToListAsync());
        Assert.Null(Assert.Single(await new MediaFileService(db).GetPlaybackItemsByPathsAsync([mediaPath])).Artist);
    }
}
