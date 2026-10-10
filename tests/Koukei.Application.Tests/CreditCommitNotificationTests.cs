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

public sealed class CreditCommitNotificationTests
{
    [Theory]
    [InlineData("person")] [InlineData("studio")] [InlineData("association")]
    public async Task Only_owned_success_notifies_and_failed_or_outer_saves_leave_notifications_and_drafts_intact(string kind)
    {
        var token = TestContext.Current.CancellationToken; using var directory = new TempDirectory("credit-commit-notifications");
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, "koukei.db")).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Person" }; var studio = new Studio { Name = "Company" }; var movie = new Movie { Name = "Movie" };
        var library = new MediaLibrary { Name = "Library" }; db.AddRange(person, studio, movie, library); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var association = scope.ServiceProvider.GetRequiredService<IMediaCreditAssociationBus>();
        var metadata = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var target = new CreditTarget(kind == "person" ? CreditEntityKind.Person : CreditEntityKind.Studio,
            kind == "person" ? person.Id : studio.Id);
        async Task<long> Revision() => kind == "association" ? (await association.GetEditorAsync(movie.Id, token))!.Revision
            : (await metadata.GetEditorAsync(target, token))!.Revision;
        Task Save(long revision, string text) => kind == "association"
            ? association.SaveAsync(new(movie.Id, revision, [new(person.Id, null, MediaCreditRole.Actor, text)]), token)
            : metadata.SaveEditorAsync(target, new(revision, new HashSet<CreditMetadataField> { CreditMetadataField.Overview },
                text, [], null, null, new Dictionary<CreditMetadataField, bool>()), token);
        var original = await Revision(); await Save(original, "First"); Assert.Equal(baseline + 1, changes.Revision);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Save(original, "Stale")); Assert.Equal(baseline + 1, changes.Revision);
        var current = await Revision();
        var table = kind == "association" ? "MediaMetadataFieldSources" : "CreditMetadataProfiles";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER RejectCreditBus BEFORE UPDATE ON {table} BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => Save(current, "Retry"));
        Assert.Contains("failure", failure.InnerException!.Message); Assert.Equal(baseline + 1, changes.Revision);
        Assert.Equal(current, await Revision());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectCreditBus", token);
        await Save(current, "Retry"); Assert.Equal(baseline + 2, changes.Revision);
        current = await Revision();
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await Save(current, "Uncommitted"); Assert.Equal(baseline + 2, changes.Revision);
            await outer.RollbackAsync(token);
        }
        db.ChangeTracker.Clear(); Assert.Equal(current, await Revision()); Assert.Equal(baseline + 2, changes.Revision);
        var tracked = await db.MediaLibraries.SingleAsync(x => x.Id == library.Id, token); tracked.Name = "Unsaved draft";
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => Save(current, "Discard draft"));
        Assert.True(db.HasPendingChanges); Assert.Equal("Unsaved draft", tracked.Name);
        Assert.Equal("Library", await db.MediaLibraries.AsNoTracking().Select(x => x.Name).SingleAsync(token));
        Assert.Equal(baseline + 2, changes.Revision);
    }
}
