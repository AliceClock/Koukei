using System.Data.Common;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Koukei.Data;
using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Koukei.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

// Always create an isolated database. Never accept an existing database as a benchmark target.
if (args.FirstOrDefault() is "--validate-location-interruption" or "--location-worker")
{
    try { return await CrossProcessLocationValidation.RunAsync(args); }
    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
}
if (args.FirstOrDefault() is "--validate-rebuild-interruption" or "--rebuild-worker")
{
    try { return await CrossProcessRebuildValidation.RunAsync(args); }
    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
}
if (args.FirstOrDefault() is "--validate-artwork-interruption" or "--artwork-writer")
{
    try { return await CrossProcessArtworkValidation.RunAsync(args); }
    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
}
if (args.FirstOrDefault() is "--validate-credit-concurrency" or "--credit-writer")
{
    try { return await CrossProcessCreditValidation.RunAsync(args); }
    catch (Exception error) { Console.Error.WriteLine(error); return 1; }
}
var output = Path.GetFullPath(args.FirstOrDefault(x => !x.StartsWith("--")) ?? ".benchmark/database");
var run = Path.Combine(output, DateTime.UtcNow.ToString("yyyyMMddTHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
Directory.CreateDirectory(run);
var counter = new CommandCounter();
var options = new DbContextOptionsBuilder<KoukeiDbContext>()
    .UseSqlite(new SqliteConnectionStringBuilder { DataSource = Path.Combine(run, "scale.db"), ForeignKeys = true }.ToString())
    .AddInterceptors(counter).Options;
await using var db = new KoukeiDbContext(options);
await db.Database.MigrateAsync();
await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
Console.WriteLine($"Seeding isolated database: {run}");
var seed = Stopwatch.StartNew();
await using (var tx = await db.Database.BeginTransactionAsync())
{
    var sourceLibrary = new Koukei.Data.Entities.MediaLibrary { Name = "Synthetic benchmark", ItemKind = MediaItemKind.Movie };
    db.Add(sourceLibrary);
    await db.SaveChangesAsync();
    await db.Database.ExecuteSqlRawAsync("""
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<100000)
        INSERT INTO MediaItems(Id, Name, SortName, ProductionYear, DateCreated, IsLocked, ItemKind,
            IdentificationStatus, MetadataStatus, OrganizationStatus, Revision)
        SELECT printf('10000000-0000-0000-0000-%012d',i),
            CASE i%4 WHEN 0 THEN '同名作品 ' WHEN 1 THEN 'Namesake ' WHEN 2 THEN 'Été ' ELSE '作品集 ' END || printf('%04d',i%1000),
            printf('TITLE %06d',i), 1950+i%75, 0, 0, 102, 0, 0, 0, 1 FROM n;
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<10000)
        INSERT INTO People(Id, Name, SortName)
        SELECT printf('20000000-0000-0000-0000-%012d',i), '同名人物 ' || printf('%03d',i%100), printf('PERSON %05d',i) FROM n;
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<1000000)
        INSERT INTO ItemPeople(CreditId, ItemId, PersonId, Role, RoleNameKey, GroupOrder, SortOrder)
        SELECT printf('30000000-0000-0000-0000-%012d',i),
            printf('10000000-0000-0000-0000-%012d',(i-1)/10+1),
            printf('20000000-0000-0000-0000-%012d',CASE WHEN (i-1)%10=0 THEN 1 ELSE (i-1)%10000+1 END), 0, '', (i-1)%10, 0 FROM n;
        """);
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO LibraryMembership (LibraryId, ItemId, DateAdded) SELECT {sourceLibrary.Id}, Id, 0 FROM MediaItems");
    for (var i = 0; i < 20; i++)
    {
        var root = FileLocationPreparation.RootPath(Path.Combine(run, "files", i.ToString()));
        var id = Guid.Parse($"40000000-0000-0000-0000-{i:000000000000}");
        var key = OperatingSystem.IsWindows() ? root.ToUpperInvariant() : root;
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO StorageRoots(Id,Path,NormalizedPath,Revision,DateCreated) VALUES({id},{root},{key},1,0)");
    }
    await db.Database.ExecuteSqlRawAsync("""
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<100000)
        INSERT INTO MediaFiles(Id,StorageRootId,RelativePath,NormalizedRelativePath,ContentRevision,FileName,DateDiscovered,ProbeStatus,SourceType,Availability)
        SELECT printf('50000000-0000-0000-0000-%012d',i),printf('40000000-0000-0000-0000-%012d',i%20),
            printf('file-%06d.mkv',i),koukei_relative_key(printf('file-%06d.mkv',i)),1,printf('file-%06d.mkv',i),0,0,0,0 FROM n;
        INSERT INTO MediaVersions(Id,ItemId,IsDefault) SELECT Id,Id,1 FROM MediaItems;
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<100000)
        INSERT INTO VersionParts(Id,VersionId,FileId,SortOrder,AssociationSource,AssociationConfidence)
        SELECT printf('60000000-0000-0000-0000-%012d',i),printf('10000000-0000-0000-0000-%012d',i),
            printf('50000000-0000-0000-0000-%012d',i),0,0,0 FROM n;
        """);
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO FileDiscoveryStates(FileId,LibraryId) SELECT Id,{sourceLibrary.Id} FROM MediaFiles");
    await tx.CommitAsync();
}
await db.Database.ExecuteSqlRawAsync("ANALYZE; PRAGMA wal_checkpoint(TRUNCATE);");
seed.Stop();
Console.WriteLine($"Seeded 100,000 media and 1,000,000 credits in {seed.Elapsed.TotalSeconds:F1}s.");
var library = new MediaLibraryService(db);
var people = new MediaCreditAssociationStore(db);
var query = new MediaLibraryQuery { Kind = MediaItemKind.Movie, SortField = MediaLibrarySortField.SortName, SortDirection = SortDirection.Ascending, Take = 60 };
var anchor = await db.MediaItems.AsNoTracking().OrderBy(x => x.SortName).ThenBy(x => x.Id).Skip(59999)
    .Select(x => new MediaLibraryPageKey(x.Id, x.Name, x.ForcedSortName ?? x.SortName ?? x.Name, x.ProductionYear, x.DateCreated,
        x.Versions.SelectMany(version => version.Parts).Select(part => part.File.FileModifiedAt).Max(), null)).FirstAsync();
var cursor = MediaLibraryCursor.Create(query, anchor, 100000, 60000);
var sourceId = Guid.Parse("10000000-0000-0000-0000-000000050000");
var results = new List<Measurement>();
await Measure("list-first-60", 300, async () => (await library.SearchAsync(query)).Items.Count);
await Measure("list-cursor-after-60000", 300, async () => (await library.SearchAsync(new()
    { Kind = query.Kind, SortField = query.SortField, SortDirection = query.SortDirection, Take = 60, Cursor = cursor })).Items.Count);
await Measure("search-trigram", 500, async () => (await library.SearchAsync(new() { SearchText = "Namesake", Take = 60 })).Items.Count);
await Measure("search-short-chinese", 500, async () => (await library.SearchAsync(new() { SearchText = "同名", Take = 60 })).Items.Count);
await Measure("person-candidates-60", 500, async () => (await people.SearchAsync("同名人物", null, 60, default)).Items.Count);
var candidateAnchor = await db.People.AsNoTracking().OrderBy(person => person.SortName ?? person.Name).ThenBy(person => person.Id)
    .Skip(5999).Select(person => new { person.Id, Name = person.SortName ?? person.Name }).FirstAsync();
var candidateCursor = CreditCandidateCursor.Create("同名人物", candidateAnchor.Name, candidateAnchor.Id, 10000, 6000);
await Measure("person-candidates-cursor-after-6000", 500,
    async () => (await people.SearchAsync("同名人物", candidateCursor, 60, default)).Items.Count);
await Measure("similar-12", 500, async () => (await library.GetSimilarAsync(sourceId)).Count);
var credits = new MediaCreditsService(db);
var prolificPerson = Guid.Parse("20000000-0000-0000-0000-000000000001");
var worksQuery = new CreditWorksQuery { Section = 4, Take = 60 };
var worksAnchor = await db.MediaItems.AsNoTracking().OrderByDescending(x => x.ProductionYear)
    .ThenBy(x => x.ForcedSortName ?? x.SortName ?? x.Name).ThenBy(x => x.Id).Skip(59999)
    .Select(x => new CreditWorkPageKey(x.Id, x.ProductionYear, x.ForcedSortName ?? x.SortName ?? x.Name)).FirstAsync();
var worksCursor = CreditWorksCursor.Create(true, prolificPerson, worksQuery, worksAnchor, 100000, 60000);
await Measure("credit-works-first-60", 300, async () => (await credits.GetWorksAsync(true, prolificPerson, worksQuery)).Items.Count);
await Measure("credit-works-cursor-after-60000", 300, async () => (await credits.GetWorksAsync(true, prolificPerson,
    new() { Section = 4, Take = 60, Cursor = worksCursor })).Items.Count);
var lookupPaths = Enumerable.Range(60001, 400).Select(i => Path.Combine(run, "files", (i % 20).ToString(), $"file-{i:000000}.mkv")).ToArray();
var files = new MediaFileService(db);
await Measure("file-location-exact", 500, async () => await files.GetByPathAsync(lookupPaths[0], includeDetails: false) is null ? 0 : 1, 1);
await Measure("file-location-batch-400", 500, async () => (await FileLocationLookup.Match(db, lookupPaths).ToListAsync()).Count, 400);
var importer = new MediaImportService(db);
await Measure("import-preflight-400", 500, async () => (await importer.PreflightPathsAsync(lookupPaths)).Count, 400);
// Only after the ordinary inventory measurements, make every synthetic file need attention.
await db.Database.ExecuteSqlRawAsync("UPDATE MediaFiles SET ProbeStatus=3");
await Measure("attention-files-first-60", 300, async () => (await files.SearchAttentionAsync(null, 60)).Items.Count);
// Offset is used only to prepare the benchmark anchor, outside measured production queries.
var attentionAnchorRow = await db.MediaFiles.IgnoreAutoIncludes().AsNoTracking()
    .OrderByDescending(file => file.LastProbeAt ?? file.DateDiscovered)
    .ThenBy(file => SqliteQueryFunctions.SearchKey(file.FileName)).ThenBy(file => file.Id)
    .Skip(59999).Select(file => new { file.Id, file.LastProbeAt, file.DateDiscovered, file.FileName }).FirstAsync();
var attentionAnchor = new MediaAttentionAnchor(attentionAnchorRow.LastProbeAt ?? attentionAnchorRow.DateDiscovered,
    SqliteSearchIndex.Normalize(attentionAnchorRow.FileName), 1, attentionAnchorRow.Id);
await Measure("attention-files-cursor-after-60000", 300,
    async () => (await files.SearchAttentionAsync(null, 60, after: attentionAnchor, knownTotal: 100000)).Items.Count);
// Exercise artwork selection against many candidates, not an empty artwork table.
// Shared bytes are intentional: this measures placement selection, not image decoding.
var artworkAsset = new Koukei.Data.Entities.ArtworkAsset
{
    ContentHash = new string('a', 64), RelativePath = $"Images/{new string('a', 64)}.png",
    ContentType = "image/png", FileSize = 128
};
db.Add(artworkAsset);
await db.SaveChangesAsync();
await using (var tx = await db.Database.BeginTransactionAsync())
{
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        WITH RECURSIVE positions(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM positions WHERE i<49),
        targets AS (SELECT Id, row_number() OVER (ORDER BY SortName,Id) AS n FROM MediaItems ORDER BY SortName,Id LIMIT 10000)
        INSERT INTO MediaArtwork(Id,ItemId,AssetId,ImageType,ImageIndex,SourceKind,IsUserSelected,ModifiedAt)
        SELECT printf('a0000000-0000-0000-0000-%012d',targets.n*50+positions.i),targets.Id,{artworkAsset.Id},
            positions.i/10,positions.i%10,0,0,0 FROM targets CROSS JOIN positions
        """);
    await tx.CommitAsync();
}
await db.Database.ExecuteSqlRawAsync("ANALYZE; PRAGMA wal_checkpoint(TRUNCATE);");
await Measure("list-first-60-with-500000-artworks", 300, async () =>
{
    var page = await library.SearchAsync(query);
    if (page.Items.Any(item => item.Artwork.Count != 4 || item.Artwork.Any(image => image.ImageIndex != 0 || image.ImageType == LinkedImageType.Logo)))
        throw new InvalidOperationException("Cards must load exactly the first artwork for each of four used purposes.");
    return page.Items.Count;
});
var artworkAnchor = await db.MediaItems.IgnoreAutoIncludes().AsNoTracking()
    .OrderBy(item => item.SortName).ThenBy(item => item.Id).Skip(5999)
    .Select(item => new MediaLibraryPageKey(item.Id, item.Name, item.ForcedSortName ?? item.SortName ?? item.Name,
        item.ProductionYear, item.DateCreated, null, null)).FirstAsync();
var artworkCursor = MediaLibraryCursor.Create(query, artworkAnchor, 100000, 6000);
await Measure("list-cursor-after-6000-with-500000-artworks", 300, async () =>
{
    var page = await library.SearchAsync(new() { Kind = query.Kind, SortField = query.SortField,
        SortDirection = query.SortDirection, Take = 60, Cursor = artworkCursor });
    if (page.Items.Any(item => item.Artwork.Count != 4 || item.Artwork.Any(image => image.ImageIndex != 0)))
        throw new InvalidOperationException("Artwork-dense cursor page must retain all four first-choice images.");
    return page.Items.Count;
});
// Independent WAL connection keeps committing short state writes while cards are read.
// These are synthetic physical writes, not a replacement for business conflict tests.
var writeSamples = new List<double>();
using var stopWriter = new CancellationTokenSource();
var writerReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
var writerTask = Task.Run(async () =>
{
    try
    {
        await using var connection = new SqliteConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO UserMediaStates(ItemId,IsFavorite,PlayCount,DateModified)
            VALUES($id,0,1,0) ON CONFLICT(ItemId) DO UPDATE SET PlayCount=PlayCount+1
            """;
        command.Parameters.AddWithValue("$id", sourceId.ToString().ToUpperInvariant());
        while (!stopWriter.IsCancellationRequested)
        {
            var elapsed = Stopwatch.StartNew();
            if (await command.ExecuteNonQueryAsync() != 1)
                throw new InvalidOperationException("Concurrent state write did not affect one row.");
            writeSamples.Add(elapsed.Elapsed.TotalMilliseconds);
            writerReady.TrySetResult();
            try { await Task.Delay(20, stopWriter.Token); }
            catch (OperationCanceledException) when (stopWriter.IsCancellationRequested) { break; }
        }
    }
    catch (Exception error) { writerReady.TrySetException(error); throw; }
});
try
{
    await writerReady.Task;
    await Measure("list-first-60-during-state-writes", 300, async () => (await library.SearchAsync(query)).Items.Count);
    await Measure("list-cursor-during-state-writes", 300, async () => (await library.SearchAsync(new()
    {
        Kind = query.Kind, SortField = query.SortField, SortDirection = query.SortDirection, Take = 60, Cursor = artworkCursor
    })).Items.Count);
}
finally
{
    stopWriter.Cancel();
    await writerTask;
}
var committedWrites = await db.UserMediaStates.AsNoTracking().Where(state => state.ItemId == sourceId)
    .Select(state => state.PlayCount).SingleAsync();
if (committedWrites != writeSamples.Count || committedWrites < 2)
    throw new InvalidOperationException("Concurrent writer count must match committed state and include ongoing writes.");
writeSamples.Sort();
var writerP95 = writeSamples[(int)Math.Ceiling(writeSamples.Count * 0.95) - 1];
Console.WriteLine($"Concurrent writes: {committedWrites} committed, P95 {writerP95:F1} ms, max {writeSamples[^1]:F1} ms.");
try
{
    await db.Database.ExecuteSqlRawAsync("UPDATE MediaFiles SET Availability=CASE WHEN CAST(substr(Id,-6) AS INTEGER)%2=0 THEN 3 ELSE 0 END;");
    await db.Database.ExecuteSqlRawAsync("ANALYZE;");
    await Measure("list-first-60-half-excluded", 300, async () =>
    {
        var page = await library.SearchAsync(query);
        if (page.TotalCount != 50000 || page.Items.Any(item => item.PrimaryFile!.Availability == MediaFileAvailability.Excluded))
            throw new InvalidOperationException("Half-excluded inventory must have exactly 50,000 visible works.");
        return page.Items.Count;
    });
    await db.Database.ExecuteSqlRawAsync("UPDATE MediaFiles SET Availability=3; ANALYZE;");
    await Measure("list-all-excluded", 300, async () =>
    {
        var page = await library.SearchAsync(query);
        if (page.TotalCount != 0 || page.NextCursor is not null)
            throw new InvalidOperationException("Fully excluded inventory must have no visible work or continuation.");
        return page.Items.Count;
    }, 0);
}
finally
{
    await db.Database.ExecuteSqlRawAsync("UPDATE MediaFiles SET Availability=0; ANALYZE;");
}
// A shared source must not materialize one ownership row per work during preflight.
var sharedFileId = Guid.Parse("50000000-0000-0000-0000-000000060001");
var sharedItemId = Guid.Parse("10000000-0000-0000-0000-000000060001");
await db.Database.ExecuteSqlInterpolatedAsync($"""
    INSERT INTO VersionParts(Id,VersionId,FileId,SortOrder,AssociationSource,AssociationConfidence)
    SELECT replace(Id,'10000000-','90000000-'),Id,{sharedFileId},1,0,0 FROM MediaItems WHERE Id<>{sharedItemId}
    """);
await db.Database.ExecuteSqlRawAsync("ANALYZE; PRAGMA wal_checkpoint(TRUNCATE);");
await Measure("import-preflight-shared-100000", 500, async () =>
{
    var matches = await importer.PreflightPathsAsync([lookupPaths[0]]);
    if (matches.Count != 1 || matches[0].MediaItemId is not null)
        throw new InvalidOperationException("Shared source preflight must preserve ambiguous work identity.");
    return matches.Count;
}, 1);
// Populate actual containment before measuring recursive ancestry reads.
await using (var tx = await db.Database.BeginTransactionAsync())
{
    await db.Database.ExecuteSqlRawAsync("""
        WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<200)
        INSERT INTO MediaItems(Id,Name,DateCreated,IsLocked,ItemKind,IdentificationStatus,MetadataStatus,OrganizationStatus,Revision)
        SELECT printf('B0000000-0000-0000-0000-%012d',i),'Hierarchy group ' || i,0,0,103,0,0,0,1 FROM n;
        INSERT INTO MediaMembership(ChildId,ParentId,SortOrder)
        SELECT Id,printf('B0000000-0000-0000-0000-%012d',(CAST(substr(Id,-6) AS INTEGER)-1)/500+1),
            (CAST(substr(Id,-6) AS INTEGER)-1)%500 FROM MediaItems WHERE ItemKind=102;
        """);
    await tx.CommitAsync();
}
await db.Database.ExecuteSqlRawAsync("ANALYZE;");
await Measure("list-first-60-with-100000-memberships", 300, async () =>
{
    var page = await library.SearchAsync(query);
    if (page.TotalCount != 100000 || page.Items.Any(item => item.ParentId is null || item.RootAncestorKind != MediaItemKind.MovieSeries))
        throw new InvalidOperationException("Hierarchy cards must retain their direct parent and terminal collection.");
    return page.Items.Count;
});
var collections = new MediaCollectionService(db);
await Measure("collections-first-60-with-100000-members", 300, async () =>
{
    var page = await collections.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, Take = 60 });
    if (page.TotalCount != 200 || page.Items.Any(item => item.ItemCount != 500))
        throw new InvalidOperationException("Collection cards must retain all 500 direct members per group.");
    return page.Items.Count;
});
var collectionAnchor = await collections.SearchAsync(new() { Kind = MediaItemKind.MovieSeries, Take = 120 });
await Measure("collections-cursor-after-120-with-100000-members", 300, async () =>
{
    var page = await collections.SearchAsync(new() { Kind = MediaItemKind.MovieSeries,
        Cursor = collectionAnchor.NextCursor, Take = 60 });
    if (page.Skip != 120 || page.TotalCount != 200 || page.Items.Any(item => item.ItemCount != 500) ||
        page.Items.Select(item => item.Id).Intersect(collectionAnchor.Items.Select(item => item.Id)).Any())
        throw new InvalidOperationException("Collection continuation must advance without losing member counts.");
    return page.Items.Count;
});
// A separate final distribution exercises one genuinely large collection, not many small groups.
await db.Database.ExecuteSqlRawAsync("""
    UPDATE MediaMembership SET ParentId='B0000000-0000-0000-0000-000000000001',
        SortOrder=CAST(substr(ChildId,-6) AS INTEGER)-1;
    ANALYZE;
    """);
var denseCollection = Guid.Parse("B0000000-0000-0000-0000-000000000001");
await Measure("collection-members-first-60-of-100000", 300, async () =>
{
    var page = await collections.GetItemsAsync(new() { CollectionId = denseCollection, Take = 60 });
    if (page.TotalCount != 100000 || page.Items.Any(item => item.ParentId != denseCollection))
        throw new InvalidOperationException("Dense collection member identities/counts must be preserved.");
    return page.Items.Count;
});
var memberAnchor = await CollectionMemberPageKey.Order(CollectionMemberPageKey.Project(
    db.Movies.Where(item => item.Membership != null && item.Membership.ParentId == denseCollection)
        .Cast<Koukei.Data.Entities.MediaItem>(), MediaItemKind.MovieSeries), MediaItemKind.MovieSeries)
    .Skip(59999).FirstAsync();
var memberCursor = CollectionMemberCursor.Create(new() { CollectionId = denseCollection },
    MediaItemKind.MovieSeries, memberAnchor, 100000, 60000);
await Measure("collection-members-cursor-after-60000", 300, async () =>
{
    var page = await collections.GetItemsAsync(new() { CollectionId = denseCollection, Cursor = memberCursor, Take = 60 });
    if (page.Skip != 60000 || page.TotalCount != 100000 || page.Items.Any(item => item.ParentId != denseCollection))
        throw new InvalidOperationException("Dense collection continuation must retain scope and progress.");
    return page.Items.Count;
});
var radioId = Guid.Parse("D0000000-0000-0000-0000-000000000001");
var radioInstant = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
var encodeTimestamp = new Microsoft.EntityFrameworkCore.Storage.ValueConversion.DateTimeOffsetToBinaryConverter()
    .ConvertToProviderExpression.Compile();
var utcDate = encodeTimestamp(radioInstant);
var offsetDate = encodeTimestamp(radioInstant.ToOffset(TimeSpan.FromHours(-5)));
await using (var transaction = await db.Database.BeginTransactionAsync())
{
    await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO MediaItems(Id,Name,DateCreated,IsLocked,ItemKind,IdentificationStatus,MetadataStatus,OrganizationStatus,Revision)
        VALUES('D0000000-0000-0000-0000-000000000001','Radio benchmark',0,0,{(int)MediaItemKind.Radio},0,0,0,1);
        INSERT INTO MediaItems(Id,Name,DateCreated,IsLocked,ItemKind,IdentificationStatus,MetadataStatus,OrganizationStatus,Revision,
            SeasonNumber,EpisodeNumber,AirDate)
        SELECT 'C0000000-0000-0000-0000-' || substr(Id,-12),'Same episode',0,0,{(int)MediaItemKind.RadioEpisode},0,0,0,1,1,1,
            CASE WHEN CAST(substr(Id,-6) AS INTEGER)%5=0 THEN NULL
                 WHEN CAST(substr(Id,-6) AS INTEGER)%2=0 THEN {utcDate} ELSE {offsetDate} END
        FROM MediaItems WHERE ItemKind={(int)MediaItemKind.Movie};
        INSERT INTO MediaMembership(ChildId,ParentId,SortOrder)
        SELECT Id,'D0000000-0000-0000-0000-000000000001',CAST(substr(Id,-6) AS INTEGER)-1
        FROM MediaItems WHERE ItemKind={(int)MediaItemKind.RadioEpisode};
        """);
    await transaction.CommitAsync();
}
await db.Database.ExecuteSqlRawAsync("ANALYZE;");
await Measure("radio-members-first-60-mixed-offsets", 300, async () =>
{
    var page = await collections.GetItemsAsync(new() { CollectionId = radioId, Take = 60 });
    if (page.TotalCount != 100000 || page.Items.Any(item => item.AirDate != null))
        throw new InvalidOperationException("Unknown radio dates must remain first.");
    return page.Items.Count;
});
var radioAnchor = await CollectionMemberPageKey.Order(CollectionMemberPageKey.Project(
    db.RadioEpisodes.Where(item => item.Membership != null && item.Membership.ParentId == radioId)
        .Cast<Koukei.Data.Entities.MediaItem>(), MediaItemKind.Radio), MediaItemKind.Radio).Skip(59999).FirstAsync();
var radioCursor = CollectionMemberCursor.Create(new() { CollectionId = radioId }, MediaItemKind.Radio, radioAnchor, 100000, 60000);
await Measure("radio-members-cursor-after-60000-mixed-offsets", 300, async () =>
{
    var page = await collections.GetItemsAsync(new() { CollectionId = radioId, Cursor = radioCursor, Take = 60 });
    if (page.TotalCount != 100000 || page.Skip != 60000 || page.Items
        .Any(item => item.AirDate?.UtcTicks != radioInstant.UtcTicks))
        throw new InvalidOperationException("Mixed-offset continuation must preserve the UTC instant.");
    return page.Items.Count;
});
// Dense derived-thumbnail candidates, distinct from persistent artwork placements.
var thumbnailFile = new Koukei.Data.Entities.MediaFile { Path = Path.Combine(run, "derived", "shared.jpg") };
db.Add(thumbnailFile); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
await db.Database.ExecuteSqlInterpolatedAsync($"""
    WITH RECURSIVE positions(i) AS (SELECT 0 UNION ALL SELECT i+1 FROM positions WHERE i<49),
    targets AS (SELECT Id,row_number() OVER (ORDER BY SortName,Id) AS n FROM MediaItems
        WHERE ItemKind=102 ORDER BY SortName,Id LIMIT 10000)
    INSERT INTO LinkedImages(Id,ItemId,MediaFileId,ImageType,ImageIndex,SourceKind,IsUserSelected)
    SELECT printf('E0000000-0000-0000-0000-%012d',targets.n*50+positions.i),targets.Id,
        {thumbnailFile.Id},{(int)LinkedImageType.Thumb},positions.i,0,0 FROM targets CROSS JOIN positions
    """);
await db.Database.ExecuteSqlRawAsync("ANALYZE; PRAGMA wal_checkpoint(TRUNCATE);");
await Measure("list-first-60-with-500000-derived-thumbnails", 300, async () =>
{
    var page = await library.SearchAsync(query);
    if (page.Items.Any(item => item.DerivedThumbnailPath != thumbnailFile.Path))
        throw new InvalidOperationException("Derived thumbnails must select one first candidate with its resolved path.");
    return page.Items.Count;
});
await Measure("list-cursor-after-6000-with-500000-derived-thumbnails", 300, async () =>
{
    var page = await library.SearchAsync(new() { Kind = query.Kind, SortField = query.SortField,
        SortDirection = query.SortDirection, Cursor = artworkCursor, Take = 60 });
    if (page.Items.Any(item => item.DerivedThumbnailPath != thumbnailFile.Path))
        throw new InvalidOperationException("Derived thumbnail continuation must select exactly one candidate.");
    return page.Items.Count;
});
await db.Database.ExecuteSqlRawAsync("""
    WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<100000)
    INSERT INTO MetadataRefreshJobs(Id,Trigger,Mode,Status,TotalItems,CompletedItems,FailedItems,AmbiguousItems,CreatedAt)
    SELECT printf('D0000000-0000-0000-0000-%012d',i),0,0,0,1,0,0,0,0 FROM n;
    WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i<100000)
    INSERT INTO MetadataRefreshJobItems(Id,MetadataRefreshJobId,ItemId,Status)
    SELECT printf('E0000000-0000-0000-0000-%012d',i),printf('D0000000-0000-0000-0000-%012d',i),
        printf('10000000-0000-0000-0000-%012d',i),0 FROM n;
    ANALYZE;
    """);
var metadataStore = new MetadataStore(db);
var jobAnchor = await db.MetadataRefreshJobs.AsNoTracking().OrderByDescending(job => job.CreatedAt).ThenByDescending(job => job.Id)
    .Skip(59999).Select(job => new MetadataRefreshJobCard(job.Id, job.MediaLibraryId, job.Status,
        job.TotalItems, job.CompletedItems, job.AmbiguousItems, job.FailedItems, job.CreatedAt, job.CompletedAt, job.ErrorMessage)).FirstAsync();
var jobCursor = MetadataJobCursor.Create(null, jobAnchor, 100000, 60000);
await Measure("metadata-jobs-first-60-of-100000", 300, async () =>
{
    var page = await metadataStore.GetRefreshJobsAsync(take: 60);
    if (page.TotalCount != 100000 || page.NextCursor is null || page.Items.Any(job => job.TotalItems != 1))
        throw new InvalidOperationException("Job summaries must preserve count, continuation and persisted counters.");
    return page.Items.Count;
});
await Measure("metadata-jobs-cursor-after-60000", 300, async () =>
{
    var page = await metadataStore.GetRefreshJobsAsync(cursor: jobCursor, take: 60);
    if (page.Skip != 60000 || page.Items[0].Id != Guid.Parse("D0000000-0000-0000-0000-000000040000"))
        throw new InvalidOperationException("Job continuation must preserve descending identity ties at the deep anchor.");
    return page.Items.Count;
});
var report = new
{
    CreatedUtc = DateTimeOffset.UtcNow, Schema = (await db.Database.GetAppliedMigrationsAsync()).Last(),
    Runtime = RuntimeInformation.FrameworkDescription, OS = RuntimeInformation.OSDescription,
    Architecture = RuntimeInformation.ProcessArchitecture.ToString(), LogicalProcessors = Environment.ProcessorCount,
    Processor = Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
    AvailableMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,
    MediaCount = 100000, RelationCount = 1000000, FileCount = 100000, StorageRootCount = 20,
    PreflightSharedFileOwners = 100000, ArtworkPlacementCount = 500000, ArtworkCandidateWorks = 10000,
    ArtworkCandidatesPerWork = 50, SeedSeconds = seed.Elapsed.TotalSeconds,
    HierarchyParentCount = 200, MembershipCount = 100000,
    FinalDenseCollectionMemberCount = 100000,
    AdditionalRadioEpisodeCount = 100000, RadioUnknownDateCount = 20000, RadioFiles = 0,
    DerivedThumbnailPlacements = 500000, DerivedThumbnailCandidateWorks = 10000,
    AdditionalSharedThumbnailFiles = 1,
    MetadataRefreshJobCount = 100000, MetadataRefreshJobItemCount = 100000,
    ExclusionScenarios = new[] { "50 percent excluded", "100 percent excluded" },
    Scope = "Synthetic local warm-cache reads, current schema; no physical media/images or network. Two named scenarios include an independent same-process WAL writer. Not cold-cache, cross-process or complete release acceptance.",
    AllocationScope = "Whole process; concurrent scenarios include background writer allocations.",
    ConcurrentWriter = new { CommittedWrites = committedWrites, P95Milliseconds = writerP95,
        MaxMilliseconds = writeSamples[^1], DelayBetweenWritesMilliseconds = 20,
        TimingScope = "Statement execution and autocommit, including any wait; not isolated lock-wait time." },
    Measurements = results,
    Passed = results.All(x => x.P95Milliseconds <= x.TargetMilliseconds)
};
await File.WriteAllTextAsync(Path.Combine(run, "results.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"Report: {Path.Combine(run, "results.json")}");
if (args.Contains("--assert") && !report.Passed) Environment.ExitCode = 2;
return Environment.ExitCode;

async Task Measure(string name, int target, Func<Task<int>> action, int? expectedCount = null)
{
    counter.Capture = true;
    counter.Examples.Clear();
    var expectedRows = expectedCount ?? (name == "similar-12" ? 12 : 60);
    if (await action() != expectedRows) throw new InvalidOperationException($"{name} did not exercise the expected {expectedRows} results.");
    // JIT, EF compilation and first page cache warm-up excluded; explicitly reported above.
    counter.Capture = false;
    await File.WriteAllTextAsync(Path.Combine(run, name + ".sql"), string.Join("\n\n-- Next command\n", counter.Examples));
    var samples = new List<double>();
    var sql = new List<int>();
    var allocations = new List<long>();
    var rows = 0;
    for (var i = 0; i < 20; i++)
    {
        db.ChangeTracker.Clear();
        counter.Count = 0;
        var allocated = GC.GetTotalAllocatedBytes(true);
        var clock = Stopwatch.StartNew();
        rows = await action();
        if (rows != expectedRows) throw new InvalidOperationException($"Unexpected result count for {name}: {rows}");
        clock.Stop();
        samples.Add(clock.Elapsed.TotalMilliseconds);
        sql.Add(counter.Count);
        allocations.Add(GC.GetTotalAllocatedBytes(true) - allocated);
    }
    samples.Sort();
    var value = new Measurement(name, rows, samples[9], samples[18], target, sql.Max(), allocations.Max(), Process.GetCurrentProcess().WorkingSet64);
    results.Add(value);
    Console.WriteLine($"{name}: P95 {value.P95Milliseconds:F1} ms, SQL {value.MaxSqlCommands}, allocated {value.MaxAllocatedBytes / 1024.0:F0} KiB");
}

internal sealed record Measurement(string Name, int ReturnedRows, double MedianMilliseconds, double P95Milliseconds,
    int TargetMilliseconds, int MaxSqlCommands, long MaxAllocatedBytes, long WorkingSetBytes);

internal sealed class CommandCounter : DbCommandInterceptor
{
    public int Count { get; set; }
    public bool Capture { get; set; }
    public List<string> Examples { get; } = [];
    private void Record(DbCommand command)
    {
        Count++;
        if (!Capture) return;
        using var explain = command.Connection!.CreateCommand();
        explain.Transaction = command.Transaction;
        explain.CommandText = "EXPLAIN QUERY PLAN " + command.CommandText;
        foreach (DbParameter parameter in command.Parameters)
        {
            var copy = explain.CreateParameter();
            copy.ParameterName = parameter.ParameterName;
            copy.Value = parameter.Value;
            explain.Parameters.Add(copy);
        }
        using var reader = explain.ExecuteReader();
        var plan = new List<string>();
        while (reader.Read()) plan.Add("-- PLAN: " + reader.GetString(3));
        Examples.Add(string.Join("\n", plan) + "\n" + command.CommandText);
    }
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    { Record(command); return ValueTask.FromResult(result); }
    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result) { Record(command); return result; }
}
