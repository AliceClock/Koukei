using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class OrganizationSourceIdentityTests
{
    [Theory]
    [InlineData(false, false, false)] [InlineData(false, false, true)]
    [InlineData(false, true, false)] [InlineData(false, true, true)]
    [InlineData(true, false, false)] [InlineData(true, false, true)]
    [InlineData(true, true, false)] [InlineData(true, true, true)]
    public async Task Qualified_and_unknown_draft_identities_round_trip_and_rollback(bool import, bool borrow, bool qualified)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        using var directory = new TempDirectory();
        var source = new AudioItem { Name = "Song" }.WithMediaFile(directory.GetPath("song.flac"));
        if (!import) { db.Add(source); await db.SaveChangesAsync(); db.ChangeTracker.Clear(); }
        var service = new MediaOrganizationService(db);
        var revision = import ? "" : (await service.GetItemAsync(source.Id))!.Revision;
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [new() { ItemId = source.Id, ExpectedRevision = revision, TargetKind = MediaItemKind.Music,
                CollectionTarget = new() { DraftKey = "album" } }],
            DraftTargets = [new() { DraftKey = "album", Kind = MediaItemKind.MusicAlbum, Name = "Same",
                ExternalIds = [new(" MusicBrainz ", " Release-A ", IsPrimary: true),
                    new("musicbrainz", "Release-A", ResourceType: qualified ? " Release " : null)] }]
        };
        var importRequest = new MediaOrganizationImportPreviewRequest { Items = [source.ToProbeRequest()], Organization = request };
        var preview = import ? await service.PreviewImportAsync(importRequest) : await service.PreviewAsync(request);
        Assert.Equal(1, preview.ValidCount);
        var identity = Assert.Single(Assert.Single(preview.DraftTargets).ExternalIds);
        Assert.Equal("musicbrainz", identity.ProviderKey); Assert.Equal("Release-A", identity.ExternalId);
        Assert.Equal(qualified ? "release" : null, identity.ResourceType); Assert.True(identity.IsPrimary);
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Earlier" }; db.Add(sentinel); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        async Task<MediaOrganizationCommitResult> Commit() => import
            ? await service.CommitImportAsync(new() { PreviewRequest = importRequest, PreviewToken = preview.PreviewToken })
            : await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken });
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER reject_source_identity BEFORE INSERT ON MediaOrganizationOperations BEGIN SELECT RAISE(ABORT, 'failure'); END");
        await Assert.ThrowsAsync<DbUpdateException>(Commit);
        Assert.Empty(await db.MediaMetadataExternalIds.ToListAsync()); Assert.Empty(await db.MusicAlbums.ToListAsync());
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        if (import) Assert.False(await db.MediaItems.AnyAsync(x => x.Id == source.Id));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_source_identity");
        var committed = await Commit(); var id = committed.CreatedTargets["album"];
        var stored = Assert.Single(await db.MediaMetadataExternalIds.AsNoTracking().ToListAsync());
        Assert.Equal(id, stored.ItemId); Assert.Equal("musicbrainz", stored.ProviderKey);
        Assert.Equal("Release-A", stored.ExternalId); Assert.Equal(qualified ? "release" : null, stored.ResourceType);
        Assert.Equal(qualified ? "release" : null, Assert.Single((await new MetadataStore(db).GetItemSnapshotAsync(id))!.ExternalIds).ResourceType);
        var target = Assert.Single((await service.GetTargetsAsync(new() { Kind = MediaItemKind.MusicAlbum, OnlyUnmanaged = true })).Items);
        Assert.Equal(qualified ? "release" : null, Assert.Single(target.ExternalIds).ResourceType);
        Assert.Same(outer, db.Database.CurrentTransaction);
        if (outer is not null)
        {
            await outer.RollbackAsync(); db.ChangeTracker.Clear();
            Assert.Empty(await db.MediaMetadataExternalIds.ToListAsync()); Assert.Empty(await db.MusicAlbums.ToListAsync());
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        }
    }

    [Theory]
    [InlineData("types")] [InlineData("case-sensitive-id")]
    [InlineData("blank-type")] [InlineData("long-type")]
    public async Task Ambiguous_and_invalid_draft_identity_is_rejected_before_writes(string mode)
    {
        await using var database = await TestDatabase.CreateAsync(); var db = database.Context;
        var source = new AudioItem { Name = "Song" }.WithMediaFile(Path.GetFullPath("invalid-identity.flac"));
        db.Add(source); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db); var input = (await service.GetItemAsync(source.Id))!;
        IReadOnlyList<MetadataExternalIdValue> ids = mode switch
        {
            "types" => [new("musicbrainz", "A", ResourceType: "release"), new("MUSICBRAINZ", "A", ResourceType: "release-group")],
            "case-sensitive-id" => [new("musicbrainz", "A"), new("musicbrainz", "a")],
            "blank-type" => [new("musicbrainz", "A", ResourceType: " ")],
            _ => [new("musicbrainz", "A", ResourceType: new string('a', 129))]
        };
        var request = new MediaOrganizationPreviewRequest { Assignments = [new() { ItemId = source.Id,
            ExpectedRevision = input.Revision, TargetKind = MediaItemKind.Music, CollectionTarget = new() { DraftKey = "album" } }],
            DraftTargets = [new() { DraftKey = "album", Name = "Album", Kind = MediaItemKind.MusicAlbum, ExternalIds = ids }] };
        await Assert.ThrowsAsync<ArgumentException>(() => service.PreviewAsync(request));
        Assert.Null(db.Database.CurrentTransaction); Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.MusicAlbums.ToListAsync()); Assert.Empty(await db.MediaMetadataExternalIds.ToListAsync());
    }
}
