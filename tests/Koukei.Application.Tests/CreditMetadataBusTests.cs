using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Providers;
using Koukei.Tests.Shared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Core = Koukei.Metadata.Models;

namespace Koukei.Application.Tests;

public sealed class CreditMetadataBusTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Staged_images_and_failed_profile_commit_preserve_existing_company_and_allow_same_draft_retry(bool failCommit, bool failPublication)
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("credit-assets-rollback");
        var original = Path.Combine(temp.Path, "original.png");
        var replacement = Path.Combine(temp.Path, "replacement.png");
        var background = Path.Combine(temp.Path, "background.png");
        byte[] oldBytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        byte[] newBytes = [137, 80, 78, 71, 13, 10, 26, 10, 5, 6, 7, 8];
        await File.WriteAllBytesAsync(original, oldBytes, token);
        await File.WriteAllBytesAsync(replacement, newBytes, token);
        byte[] backgroundBytes = [137, 80, 78, 71, 13, 10, 26, 10, 9, 10, 11, 12];
        await File.WriteAllBytesAsync(background, failPublication ? backgroundBytes : failCommit ? newBytes : [0, 1, 2, 3], token);
        var assetsDirectory = Path.Combine(temp.Path, "Assets", "Images");
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, assetsDirectory)).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var studio = new Studio { Name = "Existing company" };
        db.Add(studio);
        await db.SaveChangesAsync(token);
        var target = new CreditTarget(CreditEntityKind.Studio, studio.Id);
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var changes = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        var notifications = 0;
        changes.Changed += (_, _) => notifications++;
        await bus.SaveEditorAsync(target, new(0, Fields, "Original biography",
            [new("Original site", "https://example.invalid/original")], original, original,
            Fields.ToDictionary(field => field, _ => true)), token);
        var before = (await bus.GetEditorAsync(target, token))!;
        var oldPlacements = await db.StudioArtwork.AsNoTracking().OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.AssetId, x.ImageType }).ToArrayAsync(token);
        var draft = new CreditMetadataEdit(before.Revision, Fields, "Replacement biography",
            [new("Replacement site", "https://example.invalid/replacement")], replacement, background,
            Fields.ToDictionary(field => field, _ => false));
        // Occupying the final content-addressed path with a directory blocks real asset publication.
        var blockedPath = Path.Combine(assetsDirectory,
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(backgroundBytes)).ToLowerInvariant() + ".png");
        if (failPublication)
            Directory.CreateDirectory(blockedPath);
        if (failCommit)
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER FailCreditSave BEFORE UPDATE ON CreditMetadataProfiles BEGIN SELECT RAISE(ABORT, 'injected profile failure'); END", token);

        if (failCommit)
            await Assert.ThrowsAsync<DbUpdateException>(() => bus.SaveEditorAsync(target, draft, token));
        else if (failPublication)
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => bus.SaveEditorAsync(target, draft, token));
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => bus.SaveEditorAsync(target, draft, token));

        // A fresh scope proves persisted state rather than a tracked in-memory copy.
        using (var verification = services.CreateScope())
        {
            var current = (await verification.ServiceProvider.GetRequiredService<ICreditMetadataBus>().GetEditorAsync(target, token))!;
            Assert.Equal(before.Revision, current.Revision);
            Assert.Equal(before.Name, current.Name);
            Assert.Equal(before.Overview, current.Overview);
            Assert.Equal(before.Links, current.Links);
            Assert.Equal(before.Fields, current.Fields);
            Assert.Equal(before.Identities, current.Identities);
            Assert.Equal(before.PortraitPath, current.PortraitPath);
            Assert.Equal(before.BackgroundPath, current.BackgroundPath);
            var persisted = verification.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            Assert.Equal(oldPlacements, await persisted.StudioArtwork.AsNoTracking().OrderBy(x => x.Id)
                .Select(x => new { x.Id, x.AssetId, x.ImageType }).ToArrayAsync(token));
            Assert.Single(await persisted.ArtworkAssets.ToListAsync(token));
        }
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(before.PortraitPath!, token));
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(original, token));
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(replacement, token));
        Assert.Equal(1, notifications);
        Assert.Equal(1L, changes.Revision);
        Assert.Empty(Directory.GetFiles(assetsDirectory, "*.tmp"));
        // The first image was published before the failure; leave it for retry/grace-period cleanup.
        Assert.Equal(2, Directory.GetFiles(assetsDirectory, "*.png").Length);

        if (failCommit)
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER FailCreditSave", token);
        else
        {
            if (failPublication) Directory.Delete(blockedPath); // Empty directory owned by this test only.
            await File.WriteAllBytesAsync(background, newBytes, token);
        }
        await bus.SaveEditorAsync(target, draft, token);
        var saved = (await bus.GetEditorAsync(target, token))!;
        Assert.Equal(before.Revision + 1, saved.Revision);
        Assert.Equal(draft.Overview, saved.Overview);
        Assert.Equal(draft.Links, saved.Links);
        Assert.All(saved.Fields, field => { Assert.True(field.IsManual); Assert.False(field.IsLocked); });
        Assert.NotEqual(before.PortraitPath, saved.PortraitPath);
        Assert.Equal(saved.PortraitPath, saved.BackgroundPath);
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(saved.PortraitPath!, token));
        Assert.True(File.Exists(before.PortraitPath));
        Assert.Equal(2, notifications);
        Assert.Equal(2L, changes.Revision);
    }

    [Fact]
    public async Task Manual_portrait_is_copied_to_assets_and_shared_with_company_without_media_file_rows()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("credit-assets");
        var original = Path.Combine(temp.Path, "selected.png");
        byte[] bytes = [137, 80, 78, 71, 13, 10, 26, 10, 1, 2, 3, 4];
        await File.WriteAllBytesAsync(original, bytes, token);
        using var http = new HttpClient();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<IMetadataImageStore>(new MetadataImageStore(http, Path.Combine(temp.Path, "Assets", "Images")))
            .BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Same" }; var studio = new Studio { Name = "Same" };
        db.AddRange(person, studio); await db.SaveChangesAsync(token);
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var target = new CreditTarget(CreditEntityKind.Person, person.Id);
        var edit = new CreditMetadataEdit(0, new HashSet<CreditMetadataField> { CreditMetadataField.Portrait },
            null, [], original, null, new Dictionary<CreditMetadataField, bool>());
        await bus.SaveEditorAsync(target, edit, token);
        await bus.SaveEditorAsync(new(CreditEntityKind.Studio, studio.Id), edit, token);
        db.ChangeTracker.Clear();
        var editor = (await bus.GetEditorAsync(target, token))!;
        Assert.NotNull(editor.PortraitPath);
        Assert.StartsWith(Path.Combine(temp.Path, "Assets", "Images"), editor.PortraitPath);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(editor.PortraitPath, token));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, token));
        Assert.Single(await db.ArtworkAssets.ToListAsync(token));
        Assert.Single(await db.PersonArtwork.ToListAsync(token));
        Assert.Single(await db.StudioArtwork.ToListAsync(token));
        Assert.Empty(await db.MediaFiles.ToListAsync(token));
        Assert.Empty(await db.LinkedImages.ToListAsync(token));
        await bus.SaveEditorAsync(target, edit with { ExpectedRevision = editor.Revision, PortraitPath = null }, token);
        Assert.Null((await bus.GetEditorAsync(target, token))!.PortraitPath);
        Assert.True(File.Exists(editor.PortraitPath));
    }

    [Fact]
    public async Task Preview_binds_only_selected_entity_protects_manual_fields_and_rejects_tampering_or_stale_versions()
    {
        using var temp = new TempDirectory("credit-metadata");
        var provider = new Provider();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<ICreditMetadataProvider>(provider).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(cancellationToken: TestContext.Current.CancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var person = new Person { Name = "Local name", SortName = "Local sort" }; var other = new Person { Name = "Other" };
        db.AddRange(person, other); await db.SaveChangesAsync(cancellationToken: TestContext.Current.CancellationToken);
        var target = new CreditTarget(CreditEntityKind.Person, person.Id);
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var before = (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!;
        var changes = scope.ServiceProvider.GetRequiredService<MediaContentChangeNotifier>();
        Assert.Equal(0, provider.Calls); Assert.Empty(before.Identities);
        await bus.SaveEditorAsync(target, new(0, new HashSet<CreditMetadataField> { CreditMetadataField.Overview }, "Manual",
            [], null, null, new Dictionary<CreditMetadataField, bool> { [CreditMetadataField.Overview] = true }), cancellationToken: TestContext.Current.CancellationToken);
        var candidate = Assert.Single(await bus.SearchAsync(target, "tmdb", "Name", "zh-CN", cancellationToken: TestContext.Current.CancellationToken));
        var preview = await bus.PreviewAsync(target, candidate.Identity, "zh-CN", cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.ApplyAsync(preview with { Overview = "Tampered" }, Fields, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1L, changes.Revision);
        await bus.ApplyAsync(preview, Fields, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2L, changes.Revision);
        var current = (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!;
        Assert.Equal("Manual", current.Overview); Assert.Single(current.Identities); Assert.Single(current.Links);
        Assert.Equal(person.Name, current.Name); Assert.Equal("Local sort", person.SortName);
        Assert.Empty((await bus.GetEditorAsync(new(CreditEntityKind.Person, other.Id), cancellationToken: TestContext.Current.CancellationToken))!.Identities);
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.ApplyAsync(preview, Fields, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(2L, changes.Revision);
        preview = await bus.PreviewAsync(target, candidate.Identity, "zh-CN", cancellationToken: TestContext.Current.CancellationToken);
        await bus.ApplyAsync(preview, Fields, true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("Remote biography", (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!.Overview);
        await Assert.ThrowsAsync<ArgumentException>(() => bus.PreviewAsync(target, candidate.Identity with { ResourceType = "company" }, "en-US", cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PreviewAsync(target, candidate.Identity with { ExternalId = "99" }, "en-US", cancellationToken: TestContext.Current.CancellationToken));
        var revision = (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!.Revision;
        using var concurrentScope = services.CreateScope();
        var concurrent = concurrentScope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        await concurrent.SaveEditorAsync(target, new(revision, new HashSet<CreditMetadataField> { CreditMetadataField.Overview }, "Concurrent", [], null, null, new Dictionary<CreditMetadataField, bool>()), cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<Exception>(() => bus.SaveEditorAsync(target, new(revision, Fields, "Stale", [], null, null, new Dictionary<CreditMetadataField, bool>()), cancellationToken: TestContext.Current.CancellationToken));
        db.ChangeTracker.Clear();
        Assert.Equal("Concurrent", (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!.Overview);
    }

    [Fact]
    public async Task Image_failure_and_changed_provider_preview_commit_no_partial_profile_or_binding()
    {
        using var temp = new TempDirectory("credit-image-failure");
        var provider = new Provider { IncludeImage = true };
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<ICreditMetadataProvider>(provider).AddSingleton<IMetadataImageStore>(new BrokenImageStore()).BuildServiceProvider();
        using var scope = services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(cancellationToken: TestContext.Current.CancellationToken);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
        var studio = new Studio { Name = "Local company" }; db.Add(studio); await db.SaveChangesAsync(cancellationToken: TestContext.Current.CancellationToken);
        var target = new CreditTarget(CreditEntityKind.Studio, studio.Id);
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>();
        var identity = Assert.Single(await bus.SearchAsync(target, "tmdb", "Company", "en-US", cancellationToken: TestContext.Current.CancellationToken)).Identity;
        var preview = await bus.PreviewAsync(target, identity, "en-US", cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(() => bus.ApplyAsync(preview, Fields, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(await db.Set<CreditMetadataProfile>().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(await db.LinkedImages.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        provider.Biography = "Changed after preview";
        await Assert.ThrowsAsync<InvalidOperationException>(() => bus.ApplyAsync(preview, Fields, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(0, (await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken))!.Revision);
        db.Remove(studio); await db.SaveChangesAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(await bus.GetEditorAsync(target, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => bus.ApplyAsync(preview, Fields, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Remote_preparation_precedes_transaction_and_prepared_apply_rolls_back_without_network_or_notification()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("credit-remote-prepared"); var provider = new Provider();
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(temp.Path, "db.sqlite"))
            .AddSingleton<ICreditMetadataProvider>(provider).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
        var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); var person = new Person { Name = "Identity" };
        db.Add(person); await db.SaveChangesAsync(token); db.ChangeTracker.Clear();
        var bus = scope.ServiceProvider.GetRequiredService<ICreditMetadataBus>(); var target = new CreditTarget(CreditEntityKind.Person, person.Id);
        var identity = Assert.Single(await bus.SearchAsync(target, "tmdb", "Identity", "en-US", token)).Identity;
        var preview = await bus.PreviewAsync(target, identity, "en-US", token);
        var changes = services.GetRequiredService<MediaContentChangeNotifier>(); var baseline = changes.Revision;
        using var prepared = await bus.PrepareApplyAsync(preview, Fields, cancellationToken: token);
        Assert.Equal(0, (await bus.GetEditorAsync(target, token))!.Revision);
        var calls = provider.Calls; provider.Biography = "Changed after preparation";
        await using (var outer = await db.Database.BeginTransactionAsync(token))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.PrepareApplyAsync(preview, Fields, cancellationToken: token));
            await Assert.ThrowsAsync<InvalidOperationException>(() => bus.ApplyAsync(preview, Fields, cancellationToken: token));
            Assert.Equal(calls, provider.Calls);
            await bus.SavePreparedAsync(prepared, token);
            var editor = (await bus.GetEditorAsync(target, token))!;
            Assert.Equal("Remote biography", editor.Overview); Assert.Single(editor.Identities);
            Assert.Equal(calls, provider.Calls); Assert.Equal(baseline, changes.Revision);
            await outer.RollbackAsync(token);
        }
        db.ChangeTracker.Clear(); Assert.Equal(0, (await bus.GetEditorAsync(target, token))!.Revision);
        await bus.SavePreparedAsync(prepared, token);
        Assert.Equal(baseline + 1, changes.Revision); Assert.Equal(calls, provider.Calls);
        Assert.Equal("Remote biography", (await bus.GetEditorAsync(target, token))!.Overview);
    }

    private static readonly IReadOnlySet<CreditMetadataField> Fields = Enum.GetValues<CreditMetadataField>().ToHashSet();
    private sealed class Provider : ICreditMetadataProvider
    {
        public string Key => "tmdb";
        public int Calls { get; private set; }
        public bool IncludeImage { get; set; }
        public string Biography { get; set; } = "Remote biography";
        private CreditProviderCandidate Candidate(bool person) => new(Key, person ? "person" : "company", "42", "Remote name", null, "https://www.themoviedb.org/" + (person ? "person" : "company") + "/42");
        public Task<IReadOnlyList<CreditProviderCandidate>> SearchCreditsAsync(bool person, string query, string language, CancellationToken token = default)
        { Calls++; return Task.FromResult<IReadOnlyList<CreditProviderCandidate>>([Candidate(person)]); }
        public Task<CreditProviderDocument> FetchCreditAsync(bool person, string externalId, string language, CancellationToken token = default)
        { Calls++; return Task.FromResult(new CreditProviderDocument(Candidate(person), Biography, [new("Source", Candidate(person).CanonicalUrl)],
            IncludeImage ? new(Core.MetadataImageType.Logo, new Uri("https://image.tmdb.org/logo.png"), Key) : null, null)); }
    }
    private sealed class BrokenImageStore : IMetadataImageStore
    {
        public ValueTask<StoredMetadataImage> StoreAsync(Core.MetadataImageCandidate candidate, CancellationToken cancellationToken = default) => throw new IOException("Image unavailable");
    }
}
