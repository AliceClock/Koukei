using Microsoft.Data.Sqlite;

namespace Koukei.Data;

internal static class KoukeiSchemaVerifier
{
    private static readonly string[] RequiredTables =
    [
        "CreditMetadataProfiles", "CreditExternalIdentities", "CreditExternalLinks", "CreditFieldStates",
        "ImportCommitReceipts", "MediaItems", "DatabaseIdentities", "MediaMembership", "MediaNfoExports",
        "MediaFiles", "FileDiscoveryStates", "StorageRoots", "MediaMetadataDocuments",
        "MediaFileMetadataSnapshots",
        "Tags",
        "Genres",
        "People",
        "Studios",
        "Ratings",
        "ItemTags",
        "ItemGenres",
        "ItemPeople",
        "ItemStudios",
        "ItemRatings",
        "LinkedImages",
        "DocumentInfos",
        "ImageInfos",
        "MediaStreams",
        "MediaLibraries",
        "MediaLibraryRoots",
        "MediaLibraryScanRuns",
        "MediaLibraryScans",
        "MediaLibraryScanIssues",
        "MediaLibraryMetadataOptions",
        "MediaMetadataExternalIds",
        "MediaMetadataFieldLocks",
        "MediaMetadataFieldSources",
        "MetadataProviderCaches",
        "MetadataRefreshJobs",
        "MetadataRefreshJobItems",
        "MediaOrganizationEvidences",
        "MediaOrganizationSuggestions",
        "MediaOrganizationResolutions",
        "MediaOrganizationOperations",
        "MediaOrganizationOperationItems",
        "MediaOrganizationOperationStructures",
        "MediaOrganizationSuggestionTasks",
        "MediaOrganizationSuggestionTaskItems",
        "Playlists",
        "PlaylistItems",
        "UserMediaStates",
        "UserMediaFileStates",
        "UserMediaVersionStates",
        "MediaRelatedVideos"
    ];

    private static readonly string[] RequiredIndexes =
    [
        "IX_CreditMetadataProfiles_PersonId", "IX_CreditMetadataProfiles_StudioId",
        "IX_MediaItems_ItemKind",
        "IX_MediaItems_IdentificationStatus",
        "IX_MediaItems_MetadataStatus",
        "IX_MediaItems_OrganizationStatus",
        "IX_MediaItems_ItemKind_DateCreated",
        "IX_MediaItems_ItemKind_Name",
        "IX_MediaItems_ItemKind_SortName",
        "IX_MediaMetadataDocuments_FileId", "IX_MediaFiles_StorageRootId_NormalizedRelativePath", "IX_StorageRoots_NormalizedPath",
        "IX_FileDiscoveryStates_LibraryId",
        "IX_FileDiscoveryStates_RootId",
        "IX_FileDiscoveryStates_ScanId",
        "IX_MediaFiles_Availability",
        "IX_MediaFiles_DateDiscovered_Id",
        "IX_MediaFiles_AttentionOrder",
        "IX_MediaFiles_ProbeStatus",
        "IX_MediaStreams_MediaFileId_StreamIndex",
        "IX_ItemPeople_PersonId",
        "IX_ItemStudios_StudioId",
        "IX_ItemRatings_RatingId",
        "IX_MediaLibraryRoots_NormalizedPath",
        "IX_MediaLibraryRoots_MediaLibraryId",
        "IX_MediaLibraryRoots_Status",
        "IX_MediaLibraryScanRuns_MediaLibraryId",
        "IX_MediaLibraryScanRuns_Status",
        "IX_MediaLibraryScans_LibraryRootId",
        "IX_MediaLibraryScans_ScanRunId",
        "IX_MediaLibraryScanIssues_MediaLibraryScanId",
        "IX_MediaMetadataExternalIds_ItemId_ProviderKey",
        "IX_MediaMetadataExternalIds_ProviderKey_ExternalId",
        "IX_MediaMetadataExternalIds_ProviderKey_ResourceType_ExternalId",
        "IX_MediaMetadataFieldLocks_ItemId_Field",
        "IX_MediaMetadataFieldSources_ItemId_Field",
        "IX_MediaMetadataFieldSources_ProviderKey",
        "IX_MetadataProviderCaches_ExpiresAt",
        "IX_MetadataProviderCaches_FailureUntil",
        "IX_MetadataProviderCaches_ProviderKey_RequestKey_Culture",
        "IX_MetadataRefreshJobs_CreatedAt",
        "IX_MetadataRefreshJobs_MediaLibraryId",
        "IX_MetadataRefreshJobs_Status",
        "IX_MetadataRefreshJobItems_ItemId",
        "IX_MetadataRefreshJobItems_MetadataRefreshJobId_ItemId",
        "IX_MetadataRefreshJobItems_Status",
        "IX_MediaOrganizationEvidences_Fingerprint",
        "IX_MediaOrganizationSuggestions_ItemId",
        "IX_MediaOrganizationSuggestions_ItemId_SortOrder",
        "IX_MediaOrganizationSuggestions_Confidence",
        "IX_MediaOrganizationResolutions_Kind",
        "IX_MediaOrganizationResolutions_OperationId",
        "IX_MediaOrganizationResolutions_Origin",
        "IX_MediaOrganizationOperations_DateCreated",
        "IX_MediaOrganizationOperations_Kind",
        "IX_MediaOrganizationOperations_RelatedOperationId",
        "IX_MediaOrganizationOperationItems_ItemId",
        "IX_MediaOrganizationOperationStructures_CollectionId",
        "IX_MediaOrganizationSuggestionTasks_DateCreated",
        "IX_MediaOrganizationSuggestionTasks_Status",
        "IX_MediaOrganizationSuggestionTaskItems_ItemId",
        "IX_MediaOrganizationSuggestionTaskItems_Status",
        "IX_Playlists_SortName",
        "IX_PlaylistItems_ItemId",
        "IX_PlaylistItems_PlaylistId_ItemId",
        "IX_PlaylistItems_PlaylistId_SortOrder",
        "IX_UserMediaStates_IsFavorite",
        "IX_UserMediaStates_LastPlayedAt",
        "IX_UserMediaVersionStates_LastPlayedAt",
        "IX_MediaRelatedVideos_OwnerItemId_Kind_SortOrder"
    ];

    private static readonly string[] RequiredUniqueIndexes =
    [
        "IX_CreditMetadataProfiles_PersonId", "IX_CreditMetadataProfiles_StudioId",
        "IX_MediaFiles_StorageRootId_NormalizedRelativePath", "IX_StorageRoots_NormalizedPath",
        "IX_MediaStreams_MediaFileId_StreamIndex",
        "IX_LinkedImages_ItemId_ImageType_ImageIndex",
        "IX_LinkedImages_PersonId_ImageType_ImageIndex",
        "IX_LinkedImages_StudioId_ImageType_ImageIndex",
        "IX_MediaLibraryRoots_NormalizedPath",
        "IX_MediaMetadataExternalIds_ItemId_ProviderKey",
        "IX_MediaMetadataFieldLocks_ItemId_Field",
        "IX_MediaMetadataFieldSources_ItemId_Field",
        "IX_MetadataProviderCaches_ProviderKey_RequestKey_Culture",
        "IX_MetadataRefreshJobItems_MetadataRefreshJobId_ItemId",
        "IX_PlaylistItems_PlaylistId_ItemId",
        "IX_PlaylistItems_PlaylistId_SortOrder"
    ];

    public static async Task<KoukeiSchemaVerificationResult> VerifySqliteAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        await using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
            ForeignKeys = true, DefaultTimeout = 30
        }.ToString());
        await connection.OpenAsync(cancellationToken);

        var tables = await GetSqliteObjectsAsync(connection, "table", cancellationToken);
        var indexes = await GetSqliteObjectsAsync(connection, "index", cancellationToken);
        var uniqueIndexes = await GetUniqueIndexesAsync(connection, cancellationToken);

        return new KoukeiSchemaVerificationResult
        {
            MissingTables = RequiredTables.Where(table => !tables.Contains(table)).ToList(),
            MissingIndexes = RequiredIndexes.Where(index => !indexes.Contains(index)).ToList(),
            MissingUniqueIndexes = RequiredUniqueIndexes.Where(index => !uniqueIndexes.Contains(index)).ToList(),
            InvalidDefinitions = await SchemaDefinitionVerifier.CompareAsync(connection, cancellationToken)
        };
    }

    private static async Task<HashSet<string>> GetSqliteObjectsAsync(
        SqliteConnection connection,
        string objectType,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = $type";
        command.Parameters.AddWithValue("$type", objectType);

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    private static async Task<HashSet<string>> GetUniqueIndexesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT name
            FROM sqlite_master
            WHERE type = 'index'
              AND sql LIKE 'CREATE UNIQUE INDEX%'
            """;

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }
}
