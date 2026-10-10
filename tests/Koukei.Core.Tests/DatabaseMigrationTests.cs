using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class DatabaseMigrationTests
{
    [Fact]
    public async Task Baseline_keeps_explicit_person_ids_and_allows_namesakes()
    {
        using var temp = new TempDirectory();
        await using var context = SqliteTestDatabase.CreateContext(temp.GetPath("people-upgrade.db"));
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync();
        var person = new Person { Name = "Shared name" };
        var movie = new Movie { Name = "Existing film" };
        movie.RelatedPeople.Add(new() { Person = person, Role = RoleKind.Actor, RoleName = "Lead" });
        context.Add(movie); await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await migrator.MigrateAsync();
        context.Add(new Person { Name = person.Name }); await context.SaveChangesAsync();
        Assert.Equal(2, await context.People.CountAsync(x => x.Name == person.Name));
        var link = Assert.Single(await context.ItemPeople.AsNoTracking().ToListAsync());
        Assert.Equal(person.Id, link.PersonId); Assert.Equal(movie.Id, link.ItemId); Assert.Equal("Lead", link.RoleName);
    }

    [Fact]
    public async Task Empty_database_migrates_to_separated_media_and_file_schema()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("koukei.db");

        await SqliteTestDatabase.EnsureReadyAsync(databasePath);
        var verification = await SqliteTestDatabase.VerifySchemaAsync(databasePath);

        Assert.True(
            verification.IsValid,
            $"Missing tables: {string.Join(", ", verification.MissingTables)}; " +
            $"missing indexes: {string.Join(", ", verification.MissingIndexes)}; " +
            $"missing unique indexes: {string.Join(", ", verification.MissingUniqueIndexes)}; invalid definitions: {string.Join(", ", verification.InvalidDefinitions)}");

        await using var context = SqliteTestDatabase.CreateContext(databasePath);
        Assert.True(await context.Database.CanConnectAsync());
        Assert.Empty(await context.MediaItems.ToListAsync());
        Assert.Empty(await context.UserMediaStates.ToListAsync());
        Assert.Empty(await context.MediaMetadataExternalIds.ToListAsync());
        Assert.Empty(await context.MediaMetadataFieldSources.ToListAsync());
        Assert.Empty(await context.MediaMetadataFieldLocks.ToListAsync());
        Assert.Empty(await context.MediaFileMetadataSnapshots.ToListAsync());
        await context.Database.OpenConnectionAsync();
        await using (var command = context.Database.GetDbConnection().CreateCommand()) {
            command.CommandText = "PRAGMA foreign_keys";
            Assert.Equal(1L, await command.ExecuteScalarAsync());
            command.CommandText = "PRAGMA foreign_key_check";
            Assert.Null(await command.ExecuteScalarAsync());
        }
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.Equal("20260928154756_RebuiltDatabaseBaseline", context.Database.GetMigrations().First());
        Assert.True(await TableExistsAsync(context, "MediaRelatedVideos"));
        Assert.False(await TableExistsAsync(context, "MediaCollectionScopes"));
        Assert.True(await TableExistsAsync(context, "UserMediaFileStates"));

        var mediaColumns = await ReadColumnsAsync(context, "MediaItems");
        Assert.DoesNotContain("MediaLibraryId", mediaColumns);
        Assert.Contains("Overview", mediaColumns);
        Assert.Contains("Tagline", mediaColumns);
        Assert.Contains("OfficialRating", mediaColumns);
        Assert.DoesNotContain("PreferredMediaFileId", mediaColumns);
        Assert.DoesNotContain("ArtistName", mediaColumns);
        Assert.DoesNotContain("PeopleResolutionState", mediaColumns);
        Assert.True(await TableExistsAsync(context, "MediaVersions"));
        Assert.True(await TableExistsAsync(context, "VersionParts"));
        Assert.DoesNotContain("Path", mediaColumns);
        Assert.DoesNotContain("NormalizedPath", mediaColumns);
        Assert.DoesNotContain("FileSize", mediaColumns);
        Assert.DoesNotContain("Hash", mediaColumns);
        Assert.DoesNotContain("Availability", mediaColumns);
        foreach (var removed in new[] { "AlbumId", "AudioBookSeriesId", "RadioId", "MovieSeriesId",
                     "ParentId", "TopParentId", "SeriesId", "SeasonId", "TvSeason_SeriesId", "BookSeriesId", "SerialId", "MagazineId", "NewspaperId", "JournalId" })
            Assert.DoesNotContain(removed, mediaColumns);

        var fileColumns = await ReadColumnsAsync(context, "MediaFiles");
        Assert.DoesNotContain("Role", fileColumns);
        Assert.DoesNotContain("MediaLibraryId", fileColumns);
        Assert.DoesNotContain("LibraryRootId", fileColumns);
        Assert.DoesNotContain("LastSeenScanId", fileColumns);
        Assert.DoesNotContain("MediaItemId", fileColumns);
        Assert.DoesNotContain("LinkedBookId", mediaColumns);
        Assert.DoesNotContain("LinkedBookSeriesId", mediaColumns);
        Assert.DoesNotContain("LinkedMusicId", mediaColumns);
        Assert.True(await TableExistsAsync(context, "MediaRelations"));
        Assert.DoesNotContain("Path", fileColumns);
        Assert.DoesNotContain("NormalizedPath", fileColumns);
        Assert.Contains("FileSize", fileColumns);
        Assert.Contains("Availability", fileColumns);
        Assert.Contains("ProbeStatus", fileColumns);
        Assert.Contains("LastProbeAt", fileColumns);
        Assert.Contains("ProbeError", fileColumns);
        Assert.DoesNotContain("VersionLabel", fileColumns);
        Assert.DoesNotContain("EditionName", fileColumns);
        Assert.DoesNotContain("PartIndex", fileColumns);
        Assert.DoesNotContain("AssociationSource", fileColumns);
        Assert.DoesNotContain("AssociationConfidence", fileColumns);
        Assert.DoesNotContain("Overview", fileColumns);
        Assert.DoesNotContain("ProductionYear", fileColumns);
        Assert.DoesNotContain("ItemKind", fileColumns);

        var linkedImageColumns = await ReadColumnsAsync(context, "LinkedImages");
        Assert.Contains("MediaFileId", linkedImageColumns);
        Assert.DoesNotContain("Path", linkedImageColumns);

        var resolutionColumns = await ReadColumnsAsync(context, "MediaOrganizationResolutions");
        Assert.Contains("Origin", resolutionColumns);

        var itemPeopleColumns = await ReadColumnsAsync(context, "ItemPeople");
        Assert.Contains("RoleName", itemPeopleColumns);
    }

    [Fact]
    public async Task Incomplete_database_reports_missing_required_schema_objects()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("incomplete.db");

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            await context.Database.ExecuteSqlRawAsync(
                "CREATE TABLE MediaItems (Id TEXT NOT NULL PRIMARY KEY);");
        }

        var verification = await SqliteTestDatabase.VerifySchemaAsync(databasePath);

        Assert.False(verification.IsValid);
        Assert.DoesNotContain("MediaItems", verification.MissingTables);
        Assert.Contains("MediaFiles", verification.MissingTables);
        Assert.Contains("IX_MediaItems_ItemKind", verification.MissingIndexes);
        Assert.Contains("IX_MediaFiles_StorageRootId_NormalizedRelativePath", verification.MissingUniqueIndexes);
    }

    [Fact]
    public async Task File_preferences_do_not_infer_version_progress()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("media-versions.db");
        var movieId = Guid.NewGuid();
        var preferredFileId = Guid.NewGuid();

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            await context.Database.MigrateAsync();
            var movie = new Movie { Id = movieId, Name = "Versioned movie" };
            var file = new MediaFile
            {
                Id = preferredFileId,

                Path = temp.GetPath("movie.mkv"),

                FileName = "movie.mkv",
                
            };
            context.Add(movie); await context.SaveChangesAsync();
            context.Add(file); await context.SaveChangesAsync();
            context.UserMediaFileStates.Add(new UserMediaFileState { MediaFileId = file.Id });
            context.UserMediaStates.Add(new UserMediaState
            {
                ItemId = movie.Id,
                PlayCount = 3,
                LastPlayedAt = DateTimeOffset.UtcNow
            });
            await context.SaveChangesAsync();
            await context.Database.MigrateAsync();
        }

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            var fileState = await context.UserMediaFileStates.AsNoTracking().SingleAsync();
            Assert.Equal(preferredFileId, fileState.MediaFileId);
            Assert.Empty(await context.UserMediaVersionStates.ToListAsync());
            Assert.Null(fileState.PreferredLyricsPath);

            context.UserMediaFileStates.Add(new UserMediaFileState
            {
                MediaFileId = Guid.NewGuid()
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task Baseline_persists_cinematic_details_and_credits()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("cinematic-details.db");
        var itemId = Guid.NewGuid();

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            await context.Database.MigrateAsync();
            context.Add(new Movie { Id = itemId, Name = "Imported before detail editing" });
            await context.SaveChangesAsync();
            await context.Database.MigrateAsync();
        }

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            var movie = await context.Movies.SingleAsync(item => item.Id == itemId);
            Assert.Equal("Imported before detail editing", movie.Name);
            Assert.Null(movie.Tagline);
            Assert.Null(movie.OfficialRating);

            var person = new Person { Name = "Cast member" };
            movie.Tagline = "A concise promise.";
            movie.OfficialRating = "PG-13";
            context.ItemPeople.Add(new ItemPerson
            {
                ItemId = movie.Id,
                Person = person,
                Role = RoleKind.Actor,
                RoleName = "Lead",
                SortOrder = 0
            });
            await context.SaveChangesAsync();
        }

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            var movie = await context.Movies.AsNoTracking().SingleAsync(item => item.Id == itemId);
            Assert.Equal("A concise promise.", movie.Tagline);
            Assert.Equal("PG-13", movie.OfficialRating);
            var credit = await context.ItemPeople.AsNoTracking().SingleAsync(link => link.ItemId == itemId);
            Assert.Equal("Lead", credit.RoleName);
        }
    }

    [Fact]
    public async Task Unknown_applied_history_rows_do_not_block_the_current_migration_chain()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("additional-history.db");

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            await context.GetService<IMigrator>()
                .MigrateAsync();
            await context.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ('20990101000000_ExternalHistoryMarker', '8.0.0');
                """);
            await context.Database.MigrateAsync();
        }

        await using var migrated = SqliteTestDatabase.CreateContext(databasePath);
        Assert.Empty(await migrated.Database.GetPendingMigrationsAsync());
        Assert.Contains(
            "20990101000000_ExternalHistoryMarker",
            await migrated.Database.GetAppliedMigrationsAsync());
        Assert.True(await TableExistsAsync(migrated, "MediaRelatedVideos"));
        Assert.True(await TableExistsAsync(migrated, "UserMediaFileStates"));
    }

    [Fact]
    public async Task One_media_item_can_persist_multiple_files_and_a_preferred_file()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("versions.db");
        await SqliteTestDatabase.EnsureReadyAsync(databasePath);

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            var item = new Movie { Name = "Movie" };
            var first = CreateFile(item, temp.GetPath("movie-1080p.mkv"), 1_000);
            var second = CreateFile(item, temp.GetPath("movie-4k.mkv"), 2_000);
            item.Versions.Add(MediaVersion.ForFile(first.Id, false));
            context.Add(first);
            context.Add(second);
            item.SetDefaultFileId(second.Id);
            context.Movies.Add(item);
            await context.SaveChangesAsync();
        }

        await using (var context = SqliteTestDatabase.CreateContext(databasePath))
        {
            var item = await context.Movies.AsNoTracking().Include(media => media.Versions).ThenInclude(version => version.Parts).ThenInclude(part => part.File).SingleAsync();
            Assert.Equal(2, item.Versions.SelectMany(version => version.Parts).Count());
            Assert.Equal(item.Versions.SelectMany(version => version.Parts).Select(part => part.File).Single(file => file.FileSize == 2_000).Id, item.GetDefaultFileId());
            Assert.All(item.Versions, version => Assert.Equal(item.Id, version.ItemId));
        }
    }

    [Fact]
    public async Task File_foreign_keys_use_safe_delete_actions()
    {
        using var temp = new TempDirectory();
        var databasePath = temp.GetPath("foreign-keys.db");
        await SqliteTestDatabase.EnsureReadyAsync(databasePath);

        await using var context = SqliteTestDatabase.CreateContext(databasePath);
        var fileKeys = await ReadForeignKeysAsync(context, "MediaFiles");
        Assert.DoesNotContain(fileKeys, key => key.From == "MediaItemId");
        var documentKeys = await ReadForeignKeysAsync(context, "MediaMetadataDocuments");
        Assert.Contains(documentKeys, key => key.From == "ItemId" && key.OnDelete == "CASCADE");
        Assert.Contains(documentKeys, key => key.From == "FileId" && key.OnDelete == "RESTRICT");
        Assert.DoesNotContain(fileKeys, key => key.PrincipalTable == "MediaLibraryRoots");
        var discoveryKeys = await ReadForeignKeysAsync(context, "FileDiscoveryStates");
        Assert.Contains(discoveryKeys, key => key.From == "RootId" && key.PrincipalTable == "MediaLibraryRoots" && key.OnDelete == "SET NULL");
        Assert.Contains(discoveryKeys, key => key.From == "FileId" && key.OnDelete == "CASCADE");
        Assert.DoesNotContain(fileKeys, key => key.From == "ParentFileId");
        var streamKeys = await ReadForeignKeysAsync(context, "MediaStreams");
        Assert.Contains(streamKeys, key => key.From == "MediaFileId" && key.PrincipalTable == "MediaFiles" && key.OnDelete == "CASCADE");
    }

    private static MediaFile CreateFile(MediaItem item, string path, long size) => new()
    {


        
        Path = path,

        FileName = System.IO.Path.GetFileName(path),
        Extension = System.IO.Path.GetExtension(path),
        FileSize = size,
        Availability = MediaFileAvailability.Available
    };

    private static async Task<HashSet<string>> ReadColumnsAsync(DbContext context, string table)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{table}\");";
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) result.Add(reader.GetString(1));
        return result;
    }

    private static async Task<bool> TableExistsAsync(DbContext context, string table)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "$name";
        parameter.Value = table;
        command.Parameters.Add(parameter);
        return Convert.ToInt64(await command.ExecuteScalarAsync()) == 1;
    }

    private static async Task<IReadOnlyList<ForeignKeyDefinition>> ReadForeignKeysAsync(DbContext context, string table)
    {
        var connection = context.Database.GetDbConnection();
        await context.Database.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA foreign_key_list(\"{table}\");";
        var result = new List<ForeignKeyDefinition>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(new ForeignKeyDefinition(reader.GetString(2), reader.GetString(3), reader.GetString(6)));
        }
        return result;
    }

    private sealed record ForeignKeyDefinition(string PrincipalTable, string From, string OnDelete);
}
