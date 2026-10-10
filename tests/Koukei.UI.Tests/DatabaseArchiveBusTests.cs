using Koukei.Application;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Koukei.UI.Helpers;

namespace Koukei.UI.Tests;

public sealed class DatabaseArchiveBusTests
{
    [Fact]
    public async Task Rebuild_prepares_an_empty_independent_database_before_committing_the_location()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("rebuild-bus");
        var source = Path.Combine(temp.Path, "old");
        var settings = new DataLocationSettings(new Dictionary<string, object>(), source);
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(source, "koukei.db")).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var archives = scope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>();
        var oldOrigin = await archives.GetOriginIdAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        db.Add(new Person { Name = "Archived person" }); await db.SaveChangesAsync(token);
        var request = settings.QueueRebuild(temp.Path);
        var preparation = await archives.PrepareRebuildAsync(request.ArchiveDirectory, request.DestinationDirectory, cancellationToken: token);
        Assert.Equal(source, settings.Current);
        Assert.NotEqual(oldOrigin, preparation.OriginId);
        await using var candidate = new ServiceCollection().AddKoukeiApplication(Path.Combine(request.DestinationDirectory, "koukei.db")).BuildServiceProvider();
        using var candidateScope = candidate.CreateScope();
        await candidateScope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        Assert.Equal(preparation.OriginId, await candidateScope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>().GetOriginIdAsync(token));
        Assert.Empty(await candidateScope.ServiceProvider.GetRequiredService<KoukeiDbContext>().People.ToListAsync(token));
        settings.Commit(request);
        Assert.Equal(preparation.DestinationDirectory, settings.Current);
        Assert.Equal("Archived person", (await db.People.SingleAsync(token)).Name);
        Assert.True(File.Exists(Path.Combine(request.ArchiveDirectory, "manifest.json")));
    }

    [Fact]
    public async Task Deferred_location_change_captures_later_writes_and_commits_only_after_the_candidate_initializes()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("location-bus");
        var settings = new DataLocationSettings(new Dictionary<string, object>(), temp.Path);
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "koukei.db")).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Before request" }; db.Add(person); await db.SaveChangesAsync(token);
        var request = settings.Queue(Path.Combine(temp.Path, "destination-parent"), (await db.DatabaseIdentities.SingleAsync(token)).OriginId);
        Assert.Equal(temp.Path, settings.Current);
        person.Name = "Saved before restarting"; await db.SaveChangesAsync(token);
        var archive = scope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>();
        await archive.CreateAsync(request.ArchiveDirectory, cancellationToken: token);
        await archive.RestoreToNewDirectoryAsync(request.ArchiveDirectory, request.DestinationDirectory, token);
        Assert.Equal(temp.Path, settings.Current);
        await using var candidate = new ServiceCollection().AddKoukeiApplication(Path.Combine(request.DestinationDirectory, "koukei.db")).BuildServiceProvider();
        using var candidateScope = candidate.CreateScope();
        await candidateScope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        Assert.Equal(request.ExpectedOrigin, await candidateScope.ServiceProvider.GetRequiredService<IDatabaseArchiveBus>().GetOriginIdAsync(token));
        var copy = candidateScope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        Assert.Equal("Saved before restarting", (await copy.People.SingleAsync(token)).Name);
        settings.Commit(request);
        Assert.Equal(request.DestinationDirectory, settings.Current); Assert.Null(settings.Pending);
        Assert.True(File.Exists(Path.Combine(temp.Path, "koukei.db")));
        Assert.True(File.Exists(Path.Combine(request.ArchiveDirectory, "manifest.json")));
    }


}
