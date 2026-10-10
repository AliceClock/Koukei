using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class MediaFileFactsBusTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Multi_part_refresh_is_atomic_preserves_manual_metadata_and_respects_outer_transaction(bool outerTransaction)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("file-facts-batch");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "data.db")).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var first = new MediaFile { Path = Path.Combine(directory.Path, "first.mkv"), FileSize = 100,
            MediaStreams = [new VideoStreamInfo { StreamIndex = 0, Width = 96, Height = 64 }] };
        var second = new MediaFile { Path = Path.Combine(directory.Path, "second.mkv"), FileSize = 200 };
        var subtitle = new MediaFile { Path = Path.Combine(directory.Path, "first.srt"), FileSize = 25 };
        var attachment = new FileAttachment { OwnerFile = first, AttachmentFile = subtitle, Role = Koukei.Data.Enums.MediaFileRole.Subtitle };
        var version = new MediaVersion { Name = "Curated version", IsDefault = true,
            Parts = [new() { File = first, SortOrder = 0 }, new() { File = second, SortOrder = 1 }] };
        var credit = new ItemPerson { Person = new() { Name = "Identity" }, Role = Koukei.Data.Enums.RoleKind.Actor, CreditedAs = "Stage name", RoleName = "Character" };
        var movie = new Movie { Name = "Manual title", Overview = "Manual overview", Versions = [version], RelatedPeople = [credit],
            IdentificationStatus = Koukei.Data.Enums.MediaIdentificationStatus.Identified,
            OrganizationStatus = Koukei.Data.Enums.MediaOrganizationStatus.UserResolved,
            MetadataFieldLocks = [new() { Field = Koukei.Data.Enums.MetadataField.People }, new() { Field = Koukei.Data.Enums.MetadataField.Overview }] };
        version.UserState = new() { Part = version.Parts.Single(part => part.SortOrder == 1), PlaybackPositionTicks = TimeSpan.FromSeconds(8).Ticks };
        db.AddRange(movie, attachment); await db.SaveChangesAsync(token);
        var revision = movie.Revision;
        var partIds = version.Parts.OrderBy(part => part.SortOrder).Select(part => part.Id).ToArray();
        var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
        var changes = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        var notifications = 0; changes.Changed += (_, _) => notifications++;
        var updates = new MediaFileProbeUpdate[]
        {
            new() { OriginalConfirmation = await bus.ReadProbeConfirmationAsync(first.Id, movie.Id, cancellationToken: token), MediaItemId = movie.Id, ProbeResult = new() { Path = first.Path, FileSize = 101, Duration = TimeSpan.FromSeconds(30) } },
            new() { OriginalConfirmation = await bus.ReadProbeConfirmationAsync(second.Id, movie.Id, cancellationToken: token), MediaItemId = movie.Id, ProbeResult = new() { Path = second.Path, FileSize = 201, Duration = TimeSpan.FromSeconds(31) } }
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareFileFactsAsync(
            [updates[0], new() { OriginalConfirmation = updates[1].OriginalConfirmation, MediaItemId = Guid.NewGuid(), ProbeResult = updates[1].ProbeResult }], token));
        await Assert.ThrowsAsync<ArgumentException>(() => bus.PrepareFileFactsAsync([updates[0], updates[0]], token));
        using var prepared = await bus.PrepareFileFactsAsync(updates, token);
        await using var outer = outerTransaction ? await db.Database.BeginTransactionAsync(token) : null;
        var unrelated = new Studio { Name = "Unrelated pending transaction" };
        if (outerTransaction) { db.Add(unrelated); await db.SaveChangesAsync(token); }
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectSecondProbe BEFORE UPDATE ON MediaFiles WHEN OLD.FileSize = 200 BEGIN SELECT RAISE(ABORT, 'injected second file failure'); END", token);
            await Assert.ThrowsAsync<DbUpdateException>(() => bus.RefreshPreparedFileFactsAsync(prepared, token));
        db.ChangeTracker.Clear();
        Assert.Equal(new long?[] { 100, 200 }, await db.MediaFiles.Where(file => file.Id == first.Id || file.Id == second.Id)
            .OrderBy(file => file.FileSize).Select(file => file.FileSize).ToArrayAsync(token));
        Assert.Equal(revision, (await db.MediaItems.SingleAsync(token)).Revision);
        Assert.Single(await db.MediaStreams.ToListAsync(token));
        Assert.Equal(0, notifications);
        if (outerTransaction) Assert.True(await db.Studios.AnyAsync(studio => studio.Id == unrelated.Id, token));
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectSecondProbe", token);

        await bus.RefreshPreparedFileFactsAsync(prepared, token);
        db.ChangeTracker.Clear();
        Assert.Equal(new long?[] { 101, 201 }, await db.MediaFiles.Where(file => file.Id == first.Id || file.Id == second.Id)
            .OrderBy(file => file.FileSize).Select(file => file.FileSize).ToArrayAsync(token));
        var saved = await db.MediaItems.SingleAsync(token);
        Assert.Equal(movie.Name, saved.Name); Assert.Equal(movie.Overview, saved.Overview);
        Assert.Equal(movie.IdentificationStatus, saved.IdentificationStatus);
        Assert.Equal(movie.OrganizationStatus, saved.OrganizationStatus);
        Assert.Equal(credit.CreditId, (await db.ItemPeople.SingleAsync(token)).CreditId);
        Assert.Equal("Stage name", (await db.ItemPeople.SingleAsync(token)).CreditedAs);
        Assert.Equal(2, await db.Set<MediaMetadataFieldLock>().CountAsync(token));
        Assert.Equal(partIds, await db.VersionParts.OrderBy(part => part.SortOrder).Select(part => part.Id).ToArrayAsync(token));
        Assert.Equal(attachment.Id, (await db.FileAttachments.SingleAsync(token)).Id);
        Assert.Equal(TimeSpan.FromSeconds(8).Ticks, (await db.UserMediaVersionStates.SingleAsync(token)).PlaybackPositionTicks);
        Assert.Equal(outerTransaction ? 0 : 1, notifications);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(100, (await db.MediaFiles.SingleAsync(file => file.Id == first.Id, token)).FileSize);
            Assert.Equal(200, (await db.MediaFiles.SingleAsync(file => file.Id == second.Id, token)).FileSize);
            Assert.False(await db.Studios.AnyAsync(studio => studio.Id == unrelated.Id, token));
        }
    }
}
