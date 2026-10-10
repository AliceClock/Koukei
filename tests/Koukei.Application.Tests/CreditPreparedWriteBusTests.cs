using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Metadata.Infrastructure;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Application.Tests;

public sealed class CreditPreparedWriteBusTests
{
    [Theory]
    [InlineData(false, false)] [InlineData(false, true)]
    [InlineData(true, false)] [InlineData(true, true)]
    public async Task Prepared_public_request_freezes_draft_retries_fault_and_respects_outer_commit(bool person, bool borrow)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("credit-prepared-bus");
        var source = Path.Combine(temp.Path, "source.png");
        await File.WriteAllBytesAsync(source, [137, 80, 78, 71, 13, 10, 26, 10, 1, 2], token);
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(temp.Path, "Assets", "Images"))).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var id = Guid.NewGuid();
        if (person) db.Add(new Person { Id = id, Name = "Identity" }); else db.Add(new Studio { Id = id, Name = "Identity" });
        await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var target = new CreditTarget(person ? CreditEntityKind.Person : CreditEntityKind.Studio, id);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        var fields = new HashSet<CreditMetadataField> { CreditMetadataField.Overview, CreditMetadataField.Portrait, CreditMetadataField.Background, CreditMetadataField.Links };
        var links = new List<Koukei.Application.Models.CreditExternalLink> { new("Original", "https://example.com") };
        var locks = new Dictionary<CreditMetadataField, bool> { [CreditMetadataField.Portrait] = true };
        using var prepared = await bus.PrepareEditorAsync(target, new(0, fields, "Frozen", links, source, source, locks), token);
        Assert.Equal(target, prepared.Target); Assert.Equal(0, prepared.ExpectedRevision);
        Assert.Equal(baseline, changes.Revision); Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token));
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bus.SavePreparedAsync(prepared, cancellation.Token));
            Assert.Null(db.Database.CurrentTransaction); Assert.Equal(baseline, changes.Revision);
        }
        fields.Clear(); links.Clear(); locks.Clear(); File.Delete(source); // Commit must use prepared asset, not input path.
        await using var outer = borrow ? await db.Database.BeginTransactionAsync(token) : null;
        await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER RejectPreparedBus BEFORE INSERT ON CreditFieldStates BEGIN SELECT RAISE(ABORT, 'failure'); END", token);
        var error = await Assert.ThrowsAsync<DbUpdateException>(() => bus.SavePreparedAsync(prepared, token));
        Assert.Contains("failure", error.InnerException!.Message); Assert.Equal(baseline, changes.Revision);
        Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token)); Assert.Equal(0, (await bus.GetEditorAsync(target, token))!.Revision);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectPreparedBus", token);
        await bus.SavePreparedAsync(prepared, token);
        var editor = (await bus.GetEditorAsync(target, token))!;
        Assert.Equal("Frozen", editor.Overview); Assert.Equal("Original", Assert.Single(editor.Links).Label);
        Assert.True(Assert.Single(editor.Fields, x => x.Field == CreditMetadataField.Portrait).IsLocked);
        Assert.NotNull(editor.PortraitPath); Assert.Equal(editor.PortraitPath, editor.BackgroundPath);
        Assert.Single(await db.ArtworkAssets.ToArrayAsync(token));
        Assert.Equal(baseline + (borrow ? 0 : 1), changes.Revision);
        if (outer is not null)
        {
            await outer.RollbackAsync(token); db.ChangeTracker.Clear();
            Assert.Equal(0, (await bus.GetEditorAsync(target, token))!.Revision);
            Assert.Empty(await db.ArtworkAssets.ToArrayAsync(token)); Assert.Equal(baseline, changes.Revision);
        }
        else
        {
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => bus.SavePreparedAsync(prepared, token));
            Assert.Equal(baseline + 1, changes.Revision);
        }
        prepared.Dispose(); prepared.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => bus.SavePreparedAsync(prepared, token));
    }
}

