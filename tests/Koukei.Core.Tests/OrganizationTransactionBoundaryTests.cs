using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using AudioItem = Koukei.Data.Entities.Audio.Audio;

namespace Koukei.Core.Tests;

public sealed class OrganizationTransactionBoundaryTests
{
    [Theory]
    [InlineData("commit", false)]
    [InlineData("commit", true)]
    [InlineData("automatic", false)]
    [InlineData("automatic", true)]
    [InlineData("import", false)]
    [InlineData("import", true)]
    [InlineData("undo", false)]
    [InlineData("undo", true)]
    [InlineData("suggestions", false)]
    [InlineData("suggestions", true)]
    public async Task Late_failure_rolls_back_only_this_operation_and_allows_retry(string mode, bool borrow)
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Context;
        var movie = new Movie { Name = "Existing" };
        db.Add(movie);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var service = new MediaOrganizationService(db);
        var input = Assert.Single((await service.GetSuggestionInputsAsync(new() { ItemIds = [movie.Id] })).Items);
        var request = new MediaOrganizationPreviewRequest
        {
            Assignments = [new() { ItemId = movie.Id, ExpectedRevision = input.Revision,
                TargetKind = MediaItemKind.Movie, Resolution = MediaOrganizationResolutionKind.KeepIndependent }]
        };
        var preview = await service.PreviewAsync(request);
        Guid? originalOperation = null;
        if (mode == "undo")
            originalOperation = (await service.CommitAsync(new() { PreviewRequest = request,
                PreviewToken = preview.PreviewToken })).OperationId;
        using var directory = new TempDirectory();
        var imported = new AudioItem { Name = "Imported" }.WithMediaFile(directory.GetPath("new.flac"));
        var importRequest = new MediaOrganizationImportPreviewRequest
        {
            Items = [imported.ToProbeRequest()],
            Organization = new() { Assignments = [new() { ItemId = imported.Id, TargetKind = MediaItemKind.AudioRecording }] }
        };
        var importPreview = await service.PreviewImportAsync(importRequest);
        var revision = await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync();
        var originalOperations = await db.MediaOrganizationOperations.CountAsync();
        var originalResolutions = await db.MediaOrganizationResolutions.AsNoTracking()
            .Select(x => new { x.ItemId, x.Kind, x.Origin, x.OperationId }).ToListAsync();
        await using var outer = borrow ? await db.Database.BeginTransactionAsync() : null;
        var sentinel = new MediaLibrary { Name = "Earlier saved work" };
        db.Add(sentinel);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var table = mode == "suggestions" ? "MediaOrganizationSuggestionTasks" : "MediaOrganizationOperations";
        await db.Database.ExecuteSqlRawAsync($"CREATE TRIGGER reject_organization BEFORE INSERT ON \"{table}\" BEGIN SELECT RAISE(ABORT, 'late failure'); END");
        async Task Run()
        {
            switch (mode)
            {
                case "commit":
                    await service.CommitAsync(new() { PreviewRequest = request, PreviewToken = preview.PreviewToken }); break;
                case "automatic":
                    await service.AutoResolveAsync(new() { ItemIds = [movie.Id] }); break;
                case "import":
                    await service.CommitImportAsync(new() { PreviewRequest = importRequest, PreviewToken = importPreview.PreviewToken }); break;
                case "undo":
                    await service.UndoPreparedAsync(new() { OperationId = originalOperation!.Value }); break;
                case "suggestions":
                    await service.RefreshSuggestionsAsync(new() { Items = [new() { ItemId = movie.Id,
                        EvidenceFingerprint = "new evidence", EvidencePayloadJson = "{}" }] }); break;
            }
        }
        var failure = await Assert.ThrowsAnyAsync<Exception>(Run);
        Assert.Contains("late failure", failure.ToString());
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
        Assert.Equal(originalOperations, await db.MediaOrganizationOperations.CountAsync());
        Assert.Equal(originalResolutions, await db.MediaOrganizationResolutions.AsNoTracking()
            .Select(x => new { x.ItemId, x.Kind, x.Origin, x.OperationId }).ToListAsync());
        Assert.False(await db.MediaItems.AnyAsync(x => x.Id == imported.Id));
        Assert.Empty(await db.MediaFiles.ToListAsync());
        Assert.Empty(await db.MediaOrganizationEvidences.ToListAsync());
        Assert.Empty(await db.MediaOrganizationSuggestionTasks.ToListAsync());
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_organization");
        await Run();
        Assert.Same(outer, db.Database.CurrentTransaction);
        Assert.True(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
        if (mode == "suggestions") Assert.Single(await db.MediaOrganizationEvidences.ToListAsync());
        else Assert.Equal(originalOperations + 1, await db.MediaOrganizationOperations.CountAsync());
        if (mode == "import") Assert.True(await db.MediaItems.AnyAsync(x => x.Id == imported.Id));
        if (outer is not null)
        {
            await outer.RollbackAsync();
            db.ChangeTracker.Clear();
            Assert.False(await db.MediaLibraries.AnyAsync(x => x.Id == sentinel.Id));
            Assert.Equal(originalOperations, await db.MediaOrganizationOperations.CountAsync());
            Assert.Equal(revision, await db.MediaItems.Where(x => x.Id == movie.Id).Select(x => x.Revision).SingleAsync());
            Assert.False(await db.MediaItems.AnyAsync(x => x.Id == imported.Id));
            Assert.Empty(await db.MediaFiles.ToListAsync());
            Assert.Empty(await db.MediaOrganizationEvidences.ToListAsync());
            Assert.Empty(await db.MediaOrganizationSuggestionTasks.ToListAsync());
        }
    }
}
