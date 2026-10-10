using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Koukei.Data.Migrations
{
    /// <inheritdoc />
    public partial class RebuiltDatabaseBaseline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArtworkAssets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContentHash = table.Column<string>(type: "TEXT", nullable: false),
                    RelativePath = table.Column<string>(type: "TEXT", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false),
                    FileSize = table.Column<long>(type: "INTEGER", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UnreferencedSince = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArtworkAssets", x => x.Id);
                    table.CheckConstraint("CK_ArtworkAssets_ContentType", "ContentType LIKE 'image/%'");
                    table.CheckConstraint("CK_ArtworkAssets_Dimensions", "(Width IS NULL OR Width > 0) AND (Height IS NULL OR Height > 0)");
                    table.CheckConstraint("CK_ArtworkAssets_Hash", "length(ContentHash) = 64 AND ContentHash NOT GLOB '*[^0-9a-f]*'");
                    table.CheckConstraint("CK_ArtworkAssets_Path", "length(RelativePath) > 0 AND substr(RelativePath, 1, 1) <> '/' AND instr(RelativePath, char(92)) = 0 AND instr(RelativePath, ':') = 0 AND instr('/' || RelativePath || '/', '/../') = 0 AND instr('/' || RelativePath || '/', '/./') = 0 AND instr(RelativePath, '//') = 0");
                    table.CheckConstraint("CK_ArtworkAssets_Size", "FileSize > 0");
                });

            migrationBuilder.CreateTable(
                name: "DatabaseIdentities",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OriginId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DatabaseIdentities", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Genres",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Genres", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Disambiguation = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    IdentificationStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    MetadataStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    OrganizationStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    OriginalTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    ForcedSortName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Overview = table.Column<string>(type: "TEXT", nullable: true),
                    Tagline = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    OfficialRating = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ProductionYear = table.Column<int>(type: "INTEGER", nullable: true),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false),
                    DateLastSaved = table.Column<long>(type: "INTEGER", nullable: true),
                    DateLastRefreshed = table.Column<long>(type: "INTEGER", nullable: true),
                    IsLocked = table.Column<bool>(type: "INTEGER", nullable: false),
                    IndexNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    ParentIndexNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    ItemKind = table.Column<int>(type: "INTEGER", nullable: false),
                    AlbumTitle = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    AudioBookReleaseDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    AudioBook_VolumeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    RecordingDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    MusicReleaseDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    TrackNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    AirDate = table.Column<long>(type: "INTEGER", nullable: true),
                    SeasonNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    EpisodeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    MusicAlbumReleaseDate = table.Column<long>(type: "INTEGER", nullable: true),
                    BookPublicationDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    Book_VolumeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    Isbn = table.Column<string>(type: "TEXT", nullable: true),
                    SerialPublicationDate = table.Column<DateTime>(type: "TEXT", nullable: true),
                    JournalIssue_VolumeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    JournalIssue_IssueNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    Year = table.Column<int>(type: "INTEGER", nullable: true),
                    MagazineIssue_IssueNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    MagazineIssue_Year = table.Column<int>(type: "INTEGER", nullable: true),
                    Day = table.Column<int>(type: "INTEGER", nullable: true),
                    Month = table.Column<int>(type: "INTEGER", nullable: true),
                    NewspaperIssue_Year = table.Column<int>(type: "INTEGER", nullable: true),
                    Journal_PublicationFrequency = table.Column<int>(type: "INTEGER", nullable: true),
                    Journal_Issn = table.Column<string>(type: "TEXT", nullable: true),
                    Magazine_PublicationFrequency = table.Column<int>(type: "INTEGER", nullable: true),
                    Magazine_Issn = table.Column<string>(type: "TEXT", nullable: true),
                    PublicationFrequency = table.Column<int>(type: "INTEGER", nullable: true),
                    Issn = table.Column<string>(type: "TEXT", nullable: true),
                    IsBook = table.Column<bool>(type: "INTEGER", nullable: true),
                    IsMagazine = table.Column<bool>(type: "INTEGER", nullable: true),
                    VolumeNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    IssueNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    ChapterNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    AirDays = table.Column<string>(type: "TEXT", nullable: true),
                    AirTime = table.Column<TimeOnly>(type: "TEXT", nullable: true),
                    MoviePremiereDate = table.Column<DateOnly>(type: "TEXT", nullable: true),
                    TvEpisodePremiereDate = table.Column<long>(type: "INTEGER", nullable: true),
                    VideoRecording_RecordingDate = table.Column<DateTime>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaItems", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Disambiguation = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    ItemKind = table.Column<int>(type: "INTEGER", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    ScanOnStartup = table.Column<bool>(type: "INTEGER", nullable: false),
                    EnableRealtimeMonitoring = table.Column<bool>(type: "INTEGER", nullable: false),
                    ConfigurationStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false),
                    DateLastSaved = table.Column<long>(type: "INTEGER", nullable: true),
                    ContentTypeLockedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationOperations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    RelatedOperationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    AppliedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ExcludedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationOperations", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationSuggestionTasks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ProcessedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedCount = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationSuggestionTasks", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "MetadataProviderCaches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    RequestKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Culture = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", maxLength: 4194304, nullable: false),
                    ETag = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    ResponseLastModified = table.Column<long>(type: "INTEGER", nullable: true),
                    ExpiresAt = table.Column<long>(type: "INTEGER", nullable: false),
                    FailureUntil = table.Column<long>(type: "INTEGER", nullable: true),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetadataProviderCaches", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "People",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Disambiguation = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_People", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Playlists",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    Disambiguation = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    Description = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false),
                    DateLastSaved = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Playlists", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Ratings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Source = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Ratings", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Studios",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Disambiguation = table.Column<string>(type: "TEXT", maxLength: 1024, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Studios", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Tags",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    SortName = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Tags", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ItemGenres",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GenreId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemGenres", x => new { x.ItemId, x.GenreId });
                    table.ForeignKey(
                        name: "FK_ItemGenres_Genres_GenreId",
                        column: x => x.GenreId,
                        principalTable: "Genres",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemGenres_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaArtwork",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AssetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ImageType = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    BlurHash = table.Column<string>(type: "TEXT", nullable: true),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: true),
                    RemoteUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Language = table.Column<string>(type: "TEXT", nullable: true),
                    IsUserSelected = table.Column<bool>(type: "INTEGER", nullable: false),
                    ModifiedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaArtwork", x => x.Id);
                    table.CheckConstraint("CK_MediaArtwork_Position", "ImageIndex >= 0");
                    table.ForeignKey(
                        name: "FK_MediaArtwork_ArtworkAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "ArtworkAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MediaArtwork_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaMembership",
                columns: table => new
                {
                    ChildId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ParentId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaMembership", x => x.ChildId);
                    table.CheckConstraint("CK_MediaMembership_NotSelf", "\"ChildId\" <> \"ParentId\"");
                    table.CheckConstraint("CK_MediaMembership_Order", "\"SortOrder\" >= 0");
                    table.ForeignKey(
                        name: "FK_MediaMembership_MediaItems_ChildId",
                        column: x => x.ChildId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaMembership_MediaItems_ParentId",
                        column: x => x.ParentId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaMetadataExternalIds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    CanonicalUri = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    IsPrimary = table.Column<bool>(type: "INTEGER", nullable: false),
                    DateVerified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaMetadataExternalIds", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaMetadataExternalIds_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaMetadataFieldLocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Field = table.Column<int>(type: "INTEGER", nullable: false),
                    DateLocked = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaMetadataFieldLocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaMetadataFieldLocks_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaMetadataFieldSources",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Field = table.Column<int>(type: "INTEGER", nullable: false),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    PayloadHash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    DateApplied = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaMetadataFieldSources", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaMetadataFieldSources_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationEvidences",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    DateObserved = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationEvidences", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_MediaOrganizationEvidences_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationResolutions",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Origin = table.Column<int>(type: "INTEGER", nullable: false),
                    EvidenceFingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    OperationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationResolutions", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_MediaOrganizationResolutions_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationSuggestions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EvidenceFingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    TargetKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ExistingCollectionId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CollectionDraftKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    CollectionName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    ExistingSeasonId = table.Column<Guid>(type: "TEXT", nullable: true),
                    SeasonDraftKey = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SeasonName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    IndexNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    ParentIndexNumber = table.Column<int>(type: "INTEGER", nullable: true),
                    Confidence = table.Column<int>(type: "INTEGER", nullable: false),
                    Reason = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    ReasonCode = table.Column<string>(type: "TEXT", maxLength: 256, nullable: false),
                    EvidenceJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ProviderExternalId = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    SeasonProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    SeasonProviderExternalId = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationSuggestions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaOrganizationSuggestions_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaRelatedVideos",
                columns: table => new
                {
                    VideoItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaRelatedVideos", x => x.VideoItemId);
                    table.CheckConstraint("CK_MediaRelatedVideos_NoSelfReference", "\"OwnerItemId\" <> \"VideoItemId\"");
                    table.CheckConstraint("CK_MediaRelatedVideos_SortOrder", "\"SortOrder\" >= 0");
                    table.ForeignKey(
                        name: "FK_MediaRelatedVideos_MediaItems_OwnerItemId",
                        column: x => x.OwnerItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaRelatedVideos_MediaItems_VideoItemId",
                        column: x => x.VideoItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaRelations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TargetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaRelations", x => x.Id);
                    table.CheckConstraint("CK_MediaRelations_Kind", "\"Kind\" IN (0, 1)");
                    table.CheckConstraint("CK_MediaRelations_NotSelf", "\"SourceId\" <> \"TargetId\"");
                    table.CheckConstraint("CK_MediaRelations_Order", "\"SortOrder\" >= 0");
                    table.ForeignKey(
                        name: "FK_MediaRelations_MediaItems_SourceId",
                        column: x => x.SourceId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaRelations_MediaItems_TargetId",
                        column: x => x.TargetId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Edition = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaVersions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaVersions_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserMediaStates",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    IsFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    UserRating = table.Column<int>(type: "INTEGER", nullable: true),
                    PlayCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastPlayedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastOpenedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserMediaStates", x => x.ItemId);
                    table.CheckConstraint("CK_UserMediaStates_PlayCount", "\"PlayCount\" >= 0");
                    table.CheckConstraint("CK_UserMediaStates_UserRating", "\"UserRating\" IS NULL OR (\"UserRating\" >= 1 AND \"UserRating\" <= 5)");
                    table.ForeignKey(
                        name: "FK_UserMediaStates_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LibraryMembership",
                columns: table => new
                {
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DateAdded = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LibraryMembership", x => new { x.LibraryId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_LibraryMembership_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LibraryMembership_MediaLibraries_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraryMetadataOptions",
                columns: table => new
                {
                    MediaLibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PreferredLanguage = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Region = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ProviderOrderJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    ImageProviderOrderJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    EnabledProviderKeys = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    ReadLocalNfo = table.Column<bool>(type: "INTEGER", nullable: false),
                    WriteLocalNfo = table.Column<bool>(type: "INTEGER", nullable: false),
                    DiscoverLocalImages = table.Column<bool>(type: "INTEGER", nullable: false),
                    AutomaticallySearchAfterImport = table.Column<bool>(type: "INTEGER", nullable: false),
                    ImagePolicy = table.Column<int>(type: "INTEGER", nullable: false),
                    AutoMatchMode = table.Column<int>(type: "INTEGER", nullable: false),
                    MinimumAutoMatchScore = table.Column<double>(type: "REAL", nullable: false),
                    MinimumAutoMatchScoreGap = table.Column<double>(type: "REAL", nullable: false),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraryMetadataOptions", x => x.MediaLibraryId);
                    table.CheckConstraint("CK_MediaLibraryMetadataOptions_MinimumAutoMatchScore", "\"MinimumAutoMatchScore\" >= 0 AND \"MinimumAutoMatchScore\" <= 1");
                    table.CheckConstraint("CK_MediaLibraryMetadataOptions_MinimumAutoMatchScoreGap", "\"MinimumAutoMatchScoreGap\" >= 0 AND \"MinimumAutoMatchScoreGap\" <= 1");
                    table.ForeignKey(
                        name: "FK_MediaLibraryMetadataOptions_MediaLibraries_MediaLibraryId",
                        column: x => x.MediaLibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraryRoots",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaLibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    NormalizedPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    SourceType = table.Column<int>(type: "INTEGER", nullable: false),
                    IncludeSubdirectories = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsEnabled = table.Column<bool>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    LastStatusChangedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false),
                    DateLastSaved = table.Column<long>(type: "INTEGER", nullable: true),
                    LastScanStartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastScanCompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastScanStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraryRoots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaLibraryRoots_MediaLibraries_MediaLibraryId",
                        column: x => x.MediaLibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraryScanRuns",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaLibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraryScanRuns", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaLibraryScanRuns_MediaLibraries_MediaLibraryId",
                        column: x => x.MediaLibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MetadataRefreshJobs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaLibraryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Trigger = table.Column<int>(type: "INTEGER", nullable: false),
                    Mode = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    PreferredLanguage = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Region = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    TotalItems = table.Column<int>(type: "INTEGER", nullable: false),
                    CompletedItems = table.Column<int>(type: "INTEGER", nullable: false),
                    FailedItems = table.Column<int>(type: "INTEGER", nullable: false),
                    AmbiguousItems = table.Column<int>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CancellationRequestedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetadataRefreshJobs", x => x.Id);
                    table.CheckConstraint("CK_MetadataRefreshJobs_AmbiguousItems", "\"AmbiguousItems\" >= 0");
                    table.CheckConstraint("CK_MetadataRefreshJobs_CompletedItems", "\"CompletedItems\" >= 0");
                    table.CheckConstraint("CK_MetadataRefreshJobs_FailedItems", "\"FailedItems\" >= 0");
                    table.CheckConstraint("CK_MetadataRefreshJobs_TotalItems", "\"TotalItems\" >= 0");
                    table.ForeignKey(
                        name: "FK_MetadataRefreshJobs_MediaLibraries_MediaLibraryId",
                        column: x => x.MediaLibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationOperationItems",
                columns: table => new
                {
                    MediaOrganizationOperationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    BeforeSnapshotJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    AfterSnapshotJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    ExpectedAfterFingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationOperationItems", x => new { x.MediaOrganizationOperationId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_MediaOrganizationOperationItems_MediaOrganizationOperations_MediaOrganizationOperationId",
                        column: x => x.MediaOrganizationOperationId,
                        principalTable: "MediaOrganizationOperations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationOperationStructures",
                columns: table => new
                {
                    MediaOrganizationOperationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CollectionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CollectionKind = table.Column<int>(type: "INTEGER", nullable: false),
                    WasCreated = table.Column<bool>(type: "INTEGER", nullable: false),
                    SnapshotJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: false),
                    ExpectedFingerprint = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationOperationStructures", x => new { x.MediaOrganizationOperationId, x.CollectionId });
                    table.ForeignKey(
                        name: "FK_MediaOrganizationOperationStructures_MediaOrganizationOperations_MediaOrganizationOperationId",
                        column: x => x.MediaOrganizationOperationId,
                        principalTable: "MediaOrganizationOperations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaOrganizationSuggestionTaskItems",
                columns: table => new
                {
                    MediaOrganizationSuggestionTaskId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaOrganizationSuggestionTaskItems", x => new { x.MediaOrganizationSuggestionTaskId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_MediaOrganizationSuggestionTaskItems_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MediaOrganizationSuggestionTaskItems_MediaOrganizationSuggestionTasks_MediaOrganizationSuggestionTaskId",
                        column: x => x.MediaOrganizationSuggestionTaskId,
                        principalTable: "MediaOrganizationSuggestionTasks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemPeople",
                columns: table => new
                {
                    CreditId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PersonId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    RoleName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    CreditedAs = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    RoleNameKey = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    GroupOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemPeople", x => x.CreditId);
                    table.CheckConstraint("CK_ItemPeople_Order", "SortOrder >= 0 AND GroupOrder >= 0");
                    table.ForeignKey(
                        name: "FK_ItemPeople_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemPeople_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PersonArtwork",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AssetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ImageType = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    BlurHash = table.Column<string>(type: "TEXT", nullable: true),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: true),
                    RemoteUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Language = table.Column<string>(type: "TEXT", nullable: true),
                    IsUserSelected = table.Column<bool>(type: "INTEGER", nullable: false),
                    ModifiedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    PersonId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PersonArtwork", x => x.Id);
                    table.CheckConstraint("CK_PersonArtwork_Position", "ImageIndex >= 0");
                    table.ForeignKey(
                        name: "FK_PersonArtwork_ArtworkAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "ArtworkAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PersonArtwork_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "PlaylistItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlaylistId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    DateAdded = table.Column<long>(type: "INTEGER", nullable: false),
                    Note = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlaylistItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlaylistItems_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_PlaylistItems_Playlists_PlaylistId",
                        column: x => x.PlaylistId,
                        principalTable: "Playlists",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemRatings",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    RatingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Value = table.Column<float>(type: "REAL", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemRatings", x => new { x.ItemId, x.RatingId });
                    table.ForeignKey(
                        name: "FK_ItemRatings_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemRatings_Ratings_RatingId",
                        column: x => x.RatingId,
                        principalTable: "Ratings",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CreditMetadataProfiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PersonId = table.Column<Guid>(type: "TEXT", nullable: true),
                    StudioId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Overview = table.Column<string>(type: "TEXT", nullable: true),
                    Revision = table.Column<long>(type: "INTEGER", nullable: false),
                    LastRefreshedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditMetadataProfiles", x => x.Id);
                    table.CheckConstraint("CK_CreditMetadataProfiles_Owner", "(PersonId IS NOT NULL AND StudioId IS NULL) OR (PersonId IS NULL AND StudioId IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_CreditMetadataProfiles_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CreditMetadataProfiles_Studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "Studios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemStudios",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StudioId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemStudios", x => new { x.ItemId, x.StudioId });
                    table.CheckConstraint("CK_ItemStudios_Order", "SortOrder >= 0");
                    table.ForeignKey(
                        name: "FK_ItemStudios_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemStudios_Studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "Studios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "StudioArtwork",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AssetId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ImageType = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    BlurHash = table.Column<string>(type: "TEXT", nullable: true),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: true),
                    RemoteUrl = table.Column<string>(type: "TEXT", nullable: true),
                    Language = table.Column<string>(type: "TEXT", nullable: true),
                    IsUserSelected = table.Column<bool>(type: "INTEGER", nullable: false),
                    ModifiedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    StudioId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StudioArtwork", x => x.Id);
                    table.CheckConstraint("CK_StudioArtwork_Position", "ImageIndex >= 0");
                    table.ForeignKey(
                        name: "FK_StudioArtwork_ArtworkAssets_AssetId",
                        column: x => x.AssetId,
                        principalTable: "ArtworkAssets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StudioArtwork_Studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "Studios",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemTags",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TagId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemTags", x => new { x.ItemId, x.TagId });
                    table.ForeignKey(
                        name: "FK_ItemTags_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemTags_Tags_TagId",
                        column: x => x.TagId,
                        principalTable: "Tags",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraryScans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ScanRunId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryRootId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Stage = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsDiscovered = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsAdded = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsUpdated = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsMoved = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsRecovered = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsMissing = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsSkipped = table.Column<int>(type: "INTEGER", nullable: false),
                    ItemsFailed = table.Column<int>(type: "INTEGER", nullable: false),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraryScans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaLibraryScans_MediaLibraryRoots_LibraryRootId",
                        column: x => x.LibraryRootId,
                        principalTable: "MediaLibraryRoots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MediaLibraryScans_MediaLibraryScanRuns_ScanRunId",
                        column: x => x.ScanRunId,
                        principalTable: "MediaLibraryScanRuns",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MetadataRefreshJobItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MetadataRefreshJobId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    CandidateScore = table.Column<double>(type: "REAL", nullable: true),
                    ChangeSummaryJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: true),
                    ErrorMessage = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    CompletedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MetadataRefreshJobItems", x => x.Id);
                    table.CheckConstraint("CK_MetadataRefreshJobItems_CandidateScore", "\"CandidateScore\" IS NULL OR (\"CandidateScore\" >= 0 AND \"CandidateScore\" <= 1)");
                    table.ForeignKey(
                        name: "FK_MetadataRefreshJobItems_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_MetadataRefreshJobItems_MetadataRefreshJobs_MetadataRefreshJobId",
                        column: x => x.MetadataRefreshJobId,
                        principalTable: "MetadataRefreshJobs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CreditExternalIdentities",
                columns: table => new
                {
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: false),
                    ResourceType = table.Column<string>(type: "TEXT", nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", nullable: false),
                    CanonicalUrl = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditExternalIdentities", x => new { x.ProfileId, x.ProviderKey, x.ResourceType });
                    table.ForeignKey(
                        name: "FK_CreditExternalIdentities_CreditMetadataProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "CreditMetadataProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CreditExternalLinks",
                columns: table => new
                {
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    Label = table.Column<string>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditExternalLinks", x => new { x.ProfileId, x.SortOrder });
                    table.ForeignKey(
                        name: "FK_CreditExternalLinks_CreditMetadataProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "CreditMetadataProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CreditFieldStates",
                columns: table => new
                {
                    ProfileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Field = table.Column<int>(type: "INTEGER", nullable: false),
                    IsLocked = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsManual = table.Column<bool>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", nullable: true),
                    AppliedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CreditFieldStates", x => new { x.ProfileId, x.Field });
                    table.ForeignKey(
                        name: "FK_CreditFieldStates_CreditMetadataProfiles_ProfileId",
                        column: x => x.ProfileId,
                        principalTable: "CreditMetadataProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContentRevision = table.Column<long>(type: "INTEGER", nullable: false),
                    MediaLibraryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    LibraryRootId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    NormalizedPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    FileName = table.Column<string>(type: "TEXT", maxLength: 512, nullable: false),
                    Extension = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    MimeType = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    Container = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    FileSize = table.Column<long>(type: "INTEGER", nullable: true),
                    FileCreatedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    FileModifiedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    DateDiscovered = table.Column<long>(type: "INTEGER", nullable: false),
                    ProbeStatus = table.Column<int>(type: "INTEGER", nullable: false),
                    LastProbeAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ProbeError = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    ProbeErrorCode = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    ProbeEvidenceJson = table.Column<string>(type: "TEXT", maxLength: 65536, nullable: true),
                    Hash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SourceType = table.Column<int>(type: "INTEGER", nullable: false),
                    FileIdentity = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    LastSeenScanId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Availability = table.Column<int>(type: "INTEGER", nullable: false),
                    MissingSince = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaFiles", x => x.Id);
                    table.CheckConstraint("CK_MediaFiles_ContentRevision", "ContentRevision > 0");
                    table.ForeignKey(
                        name: "FK_MediaFiles_MediaLibraries_MediaLibraryId",
                        column: x => x.MediaLibraryId,
                        principalTable: "MediaLibraries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaFiles_MediaLibraryRoots_LibraryRootId",
                        column: x => x.LibraryRootId,
                        principalTable: "MediaLibraryRoots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaFiles_MediaLibraryScans_LastSeenScanId",
                        column: x => x.LastSeenScanId,
                        principalTable: "MediaLibraryScans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "MediaLibraryScanIssues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaLibraryScanId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Severity = table.Column<int>(type: "INTEGER", nullable: false),
                    Kind = table.Column<int>(type: "INTEGER", nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    Message = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: false),
                    DateCreated = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaLibraryScanIssues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaLibraryScanIssues_MediaLibraryScans_MediaLibraryScanId",
                        column: x => x.MediaLibraryScanId,
                        principalTable: "MediaLibraryScans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "DocumentInfos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PageCount = table.Column<int>(type: "INTEGER", nullable: true),
                    WordCount = table.Column<int>(type: "INTEGER", nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Format = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    IsScanned = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DocumentInfos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DocumentInfos_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FileAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    OwnerFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AttachmentFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Role = table.Column<int>(type: "INTEGER", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FileAttachments", x => x.Id);
                    table.CheckConstraint("CK_FileAttachments_NotSelf", "\"OwnerFileId\" <> \"AttachmentFileId\"");
                    table.CheckConstraint("CK_FileAttachments_Order", "\"SortOrder\" >= 0");
                    table.CheckConstraint("CK_FileAttachments_Role", "\"Role\" IN (1, 2, 3, 5)");
                    table.ForeignKey(
                        name: "FK_FileAttachments_MediaFiles_AttachmentFileId",
                        column: x => x.AttachmentFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FileAttachments_MediaFiles_OwnerFileId",
                        column: x => x.OwnerFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImageInfos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true),
                    ColorDepth = table.Column<int>(type: "INTEGER", nullable: true),
                    ColorSpace = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Channels = table.Column<int>(type: "INTEGER", nullable: true),
                    HasAlpha = table.Column<bool>(type: "INTEGER", nullable: true),
                    Format = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImageInfos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImageInfos_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "LinkedImages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: true),
                    PersonId = table.Column<Guid>(type: "TEXT", nullable: true),
                    StudioId = table.Column<Guid>(type: "TEXT", nullable: true),
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: true),
                    ImageType = table.Column<int>(type: "INTEGER", nullable: false),
                    ImageIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: true),
                    BlurHash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    SourceKind = table.Column<int>(type: "INTEGER", nullable: false),
                    ProviderKey = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    RemoteUrl = table.Column<string>(type: "TEXT", maxLength: 4096, nullable: true),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    ContentHash = table.Column<string>(type: "TEXT", maxLength: 256, nullable: true),
                    IsUserSelected = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LinkedImages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LinkedImages_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_LinkedImages_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_LinkedImages_People_PersonId",
                        column: x => x.PersonId,
                        principalTable: "People",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_LinkedImages_Studios_StudioId",
                        column: x => x.StudioId,
                        principalTable: "Studios",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "MediaFileMetadataSnapshots",
                columns: table => new
                {
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SchemaVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    PayloadJson = table.Column<string>(type: "TEXT", maxLength: 1048576, nullable: false),
                    DateExtracted = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaFileMetadataSnapshots", x => x.MediaFileId);
                    table.ForeignKey(
                        name: "FK_MediaFileMetadataSnapshots_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaMetadataDocuments",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaMetadataDocuments", x => x.ItemId);
                    table.ForeignKey(
                        name: "FK_MediaMetadataDocuments_MediaFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_MediaMetadataDocuments_MediaItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "MediaItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaStreams",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    StreamIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    Duration = table.Column<double>(type: "REAL", nullable: true),
                    Codec = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Language = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    BitRate = table.Column<long>(type: "INTEGER", nullable: true),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsForced = table.Column<bool>(type: "INTEGER", nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    StreamType = table.Column<int>(type: "INTEGER", nullable: false),
                    Channels = table.Column<int>(type: "INTEGER", nullable: true),
                    ChannelLayout = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    SampleRate = table.Column<int>(type: "INTEGER", nullable: true),
                    BitDepth = table.Column<int>(type: "INTEGER", nullable: true),
                    Width = table.Column<int>(type: "INTEGER", nullable: true),
                    Height = table.Column<int>(type: "INTEGER", nullable: true),
                    FrameRate = table.Column<double>(type: "REAL", nullable: true),
                    CodecProfile = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    PixelFormat = table.Column<string>(type: "TEXT", maxLength: 128, nullable: true),
                    Rotation = table.Column<int>(type: "INTEGER", nullable: true),
                    ColorDepth = table.Column<string>(type: "TEXT", nullable: true),
                    IsHdr = table.Column<bool>(type: "INTEGER", nullable: true),
                    IsDolbyVision = table.Column<bool>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaStreams", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaStreams_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserMediaFileStates",
                columns: table => new
                {
                    MediaFileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PreferredLyricsPath = table.Column<string>(type: "TEXT", nullable: true),
                    LyricsOffsetMilliseconds = table.Column<int>(type: "INTEGER", nullable: false),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserMediaFileStates", x => x.MediaFileId);
                    table.ForeignKey(
                        name: "FK_UserMediaFileStates_MediaFiles_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "VersionParts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    VersionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FileId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SortOrder = table.Column<int>(type: "INTEGER", nullable: false),
                    AssociationSource = table.Column<int>(type: "INTEGER", nullable: false),
                    AssociationConfidence = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VersionParts", x => x.Id);
                    table.UniqueConstraint("AK_VersionParts_VersionId_Id", x => new { x.VersionId, x.Id });
                    table.CheckConstraint("CK_VersionParts_Order", "\"SortOrder\" >= 0");
                    table.ForeignKey(
                        name: "FK_VersionParts_MediaFiles_FileId",
                        column: x => x.FileId,
                        principalTable: "MediaFiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VersionParts_MediaVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "MediaVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserMediaVersionStates",
                columns: table => new
                {
                    VersionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PartId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlaybackPositionTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    PlayCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastPlayedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastOpenedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    DateModified = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserMediaVersionStates", x => x.VersionId);
                    table.CheckConstraint("CK_UserMediaVersionStates_PlayCount", "\"PlayCount\" >= 0");
                    table.CheckConstraint("CK_UserMediaVersionStates_Position", "\"PlaybackPositionTicks\" IS NULL OR \"PlaybackPositionTicks\" >= 0");
                    table.ForeignKey(
                        name: "FK_UserMediaVersionStates_MediaVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "MediaVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserMediaVersionStates_VersionParts_VersionId_PartId",
                        columns: x => new { x.VersionId, x.PartId },
                        principalTable: "VersionParts",
                        principalColumns: new[] { "VersionId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ArtworkAssets_ContentHash",
                table: "ArtworkAssets",
                column: "ContentHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArtworkAssets_RelativePath",
                table: "ArtworkAssets",
                column: "RelativePath",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArtworkAssets_UnreferencedSince",
                table: "ArtworkAssets",
                column: "UnreferencedSince");

            migrationBuilder.CreateIndex(
                name: "IX_CreditExternalIdentities_ProviderKey_ResourceType_ExternalId",
                table: "CreditExternalIdentities",
                columns: new[] { "ProviderKey", "ResourceType", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditMetadataProfiles_PersonId",
                table: "CreditMetadataProfiles",
                column: "PersonId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CreditMetadataProfiles_StudioId",
                table: "CreditMetadataProfiles",
                column: "StudioId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DocumentInfos_MediaFileId",
                table: "DocumentInfos",
                column: "MediaFileId");

            migrationBuilder.CreateIndex(
                name: "IX_FileAttachments_AttachmentFileId",
                table: "FileAttachments",
                column: "AttachmentFileId");

            migrationBuilder.CreateIndex(
                name: "IX_FileAttachments_OwnerFileId_AttachmentFileId_Role",
                table: "FileAttachments",
                columns: new[] { "OwnerFileId", "AttachmentFileId", "Role" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileAttachments_OwnerFileId_SortOrder_Id",
                table: "FileAttachments",
                columns: new[] { "OwnerFileId", "SortOrder", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_Genres_Name",
                table: "Genres",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Genres_SortName",
                table: "Genres",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_ImageInfos_MediaFileId",
                table: "ImageInfos",
                column: "MediaFileId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemGenres_GenreId",
                table: "ItemGenres",
                column: "GenreId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemPeople_ItemId_PersonId_Role_RoleNameKey",
                table: "ItemPeople",
                columns: new[] { "ItemId", "PersonId", "Role", "RoleNameKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ItemPeople_PersonId",
                table: "ItemPeople",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemPeople_PersonId_ItemId",
                table: "ItemPeople",
                columns: new[] { "PersonId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_ItemRatings_RatingId",
                table: "ItemRatings",
                column: "RatingId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemStudios_StudioId",
                table: "ItemStudios",
                column: "StudioId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemStudios_StudioId_ItemId",
                table: "ItemStudios",
                columns: new[] { "StudioId", "ItemId" });

            migrationBuilder.CreateIndex(
                name: "IX_ItemTags_TagId",
                table: "ItemTags",
                column: "TagId");

            migrationBuilder.CreateIndex(
                name: "IX_LibraryMembership_ItemId_LibraryId",
                table: "LibraryMembership",
                columns: new[] { "ItemId", "LibraryId" });

            migrationBuilder.CreateIndex(
                name: "IX_LinkedImages_ItemId_ImageType_ImageIndex",
                table: "LinkedImages",
                columns: new[] { "ItemId", "ImageType", "ImageIndex" },
                unique: true,
                filter: "\"ItemId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LinkedImages_MediaFileId",
                table: "LinkedImages",
                column: "MediaFileId");

            migrationBuilder.CreateIndex(
                name: "IX_LinkedImages_PersonId_ImageType_ImageIndex",
                table: "LinkedImages",
                columns: new[] { "PersonId", "ImageType", "ImageIndex" },
                unique: true,
                filter: "\"PersonId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_LinkedImages_StudioId_ImageType_ImageIndex",
                table: "LinkedImages",
                columns: new[] { "StudioId", "ImageType", "ImageIndex" },
                unique: true,
                filter: "\"StudioId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MediaArtwork_AssetId",
                table: "MediaArtwork",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaArtwork_ItemId_ImageType_ImageIndex",
                table: "MediaArtwork",
                columns: new[] { "ItemId", "ImageType", "ImageIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_Availability",
                table: "MediaFiles",
                column: "Availability");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_LastSeenScanId",
                table: "MediaFiles",
                column: "LastSeenScanId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_LibraryRootId",
                table: "MediaFiles",
                column: "LibraryRootId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_LibraryRootId_FileIdentity",
                table: "MediaFiles",
                columns: new[] { "LibraryRootId", "FileIdentity" },
                filter: "\"LibraryRootId\" IS NOT NULL AND \"FileIdentity\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_MediaLibraryId",
                table: "MediaFiles",
                column: "MediaLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_NormalizedPath",
                table: "MediaFiles",
                column: "NormalizedPath",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_ProbeStatus",
                table: "MediaFiles",
                column: "ProbeStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFiles_Role",
                table: "MediaFiles",
                column: "Role");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_DateCreated",
                table: "MediaItems",
                column: "DateCreated");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_IdentificationStatus",
                table: "MediaItems",
                column: "IdentificationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_ItemKind",
                table: "MediaItems",
                column: "ItemKind");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_ItemKind_DateCreated",
                table: "MediaItems",
                columns: new[] { "ItemKind", "DateCreated" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_ItemKind_Name",
                table: "MediaItems",
                columns: new[] { "ItemKind", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_ItemKind_SortName",
                table: "MediaItems",
                columns: new[] { "ItemKind", "SortName" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_MetadataStatus",
                table: "MediaItems",
                column: "MetadataStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_Name",
                table: "MediaItems",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_OrganizationStatus",
                table: "MediaItems",
                column: "OrganizationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaItems_SortName",
                table: "MediaItems",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraries_ConfigurationStatus",
                table: "MediaLibraries",
                column: "ConfigurationStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraries_IsEnabled",
                table: "MediaLibraries",
                column: "IsEnabled");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraries_ItemKind",
                table: "MediaLibraries",
                column: "ItemKind");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraries_Name",
                table: "MediaLibraries",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryRoots_IsEnabled",
                table: "MediaLibraryRoots",
                column: "IsEnabled");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryRoots_LastScanStatus",
                table: "MediaLibraryRoots",
                column: "LastScanStatus");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryRoots_MediaLibraryId",
                table: "MediaLibraryRoots",
                column: "MediaLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryRoots_NormalizedPath",
                table: "MediaLibraryRoots",
                column: "NormalizedPath",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryRoots_Status",
                table: "MediaLibraryRoots",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanIssues_Kind",
                table: "MediaLibraryScanIssues",
                column: "Kind");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanIssues_MediaLibraryScanId",
                table: "MediaLibraryScanIssues",
                column: "MediaLibraryScanId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanIssues_Severity",
                table: "MediaLibraryScanIssues",
                column: "Severity");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanRuns_CreatedAt",
                table: "MediaLibraryScanRuns",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanRuns_MediaLibraryId",
                table: "MediaLibraryScanRuns",
                column: "MediaLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanRuns_Status",
                table: "MediaLibraryScanRuns",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScanRuns_Status_CompletedAt_Id",
                table: "MediaLibraryScanRuns",
                columns: new[] { "Status", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScans_LibraryRootId",
                table: "MediaLibraryScans",
                column: "LibraryRootId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScans_ScanRunId",
                table: "MediaLibraryScans",
                column: "ScanRunId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScans_StartedAt",
                table: "MediaLibraryScans",
                column: "StartedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MediaLibraryScans_Status",
                table: "MediaLibraryScans",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaMembership_ParentId_SortOrder_ChildId",
                table: "MediaMembership",
                columns: new[] { "ParentId", "SortOrder", "ChildId" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataDocuments_FileId",
                table: "MediaMetadataDocuments",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataExternalIds_ItemId_ProviderKey",
                table: "MediaMetadataExternalIds",
                columns: new[] { "ItemId", "ProviderKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataExternalIds_ProviderKey_ExternalId",
                table: "MediaMetadataExternalIds",
                columns: new[] { "ProviderKey", "ExternalId" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataFieldLocks_ItemId_Field",
                table: "MediaMetadataFieldLocks",
                columns: new[] { "ItemId", "Field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataFieldSources_ItemId_Field",
                table: "MediaMetadataFieldSources",
                columns: new[] { "ItemId", "Field" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaMetadataFieldSources_ProviderKey",
                table: "MediaMetadataFieldSources",
                column: "ProviderKey");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationEvidences_Fingerprint",
                table: "MediaOrganizationEvidences",
                column: "Fingerprint");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationOperationItems_ItemId",
                table: "MediaOrganizationOperationItems",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationOperations_DateCreated",
                table: "MediaOrganizationOperations",
                column: "DateCreated");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationOperations_Kind",
                table: "MediaOrganizationOperations",
                column: "Kind");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationOperations_RelatedOperationId",
                table: "MediaOrganizationOperations",
                column: "RelatedOperationId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationOperationStructures_CollectionId",
                table: "MediaOrganizationOperationStructures",
                column: "CollectionId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationResolutions_Kind",
                table: "MediaOrganizationResolutions",
                column: "Kind");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationResolutions_OperationId",
                table: "MediaOrganizationResolutions",
                column: "OperationId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationResolutions_Origin",
                table: "MediaOrganizationResolutions",
                column: "Origin");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestions_Confidence",
                table: "MediaOrganizationSuggestions",
                column: "Confidence");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestions_ItemId",
                table: "MediaOrganizationSuggestions",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestions_ItemId_SortOrder",
                table: "MediaOrganizationSuggestions",
                columns: new[] { "ItemId", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestionTaskItems_ItemId",
                table: "MediaOrganizationSuggestionTaskItems",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestionTaskItems_Status",
                table: "MediaOrganizationSuggestionTaskItems",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestionTasks_DateCreated",
                table: "MediaOrganizationSuggestionTasks",
                column: "DateCreated");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestionTasks_Status",
                table: "MediaOrganizationSuggestionTasks",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaOrganizationSuggestionTasks_Status_CompletedAt_Id",
                table: "MediaOrganizationSuggestionTasks",
                columns: new[] { "Status", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaRelatedVideos_OwnerItemId_Kind_SortOrder",
                table: "MediaRelatedVideos",
                columns: new[] { "OwnerItemId", "Kind", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaRelations_SourceId_TargetId_Kind",
                table: "MediaRelations",
                columns: new[] { "SourceId", "TargetId", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaRelations_TargetId_Kind_SortOrder_Id",
                table: "MediaRelations",
                columns: new[] { "TargetId", "Kind", "SortOrder", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaStreams_MediaFileId_StreamIndex",
                table: "MediaStreams",
                columns: new[] { "MediaFileId", "StreamIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaStreams_StreamType",
                table: "MediaStreams",
                column: "StreamType");

            migrationBuilder.CreateIndex(
                name: "IX_MediaVersions_Default",
                table: "MediaVersions",
                column: "ItemId",
                unique: true,
                filter: "\"IsDefault\" = 1");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataProviderCaches_ExpiresAt",
                table: "MetadataProviderCaches",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataProviderCaches_FailureUntil",
                table: "MetadataProviderCaches",
                column: "FailureUntil");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataProviderCaches_ProviderKey_RequestKey_Culture",
                table: "MetadataProviderCaches",
                columns: new[] { "ProviderKey", "RequestKey", "Culture" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobItems_ItemId",
                table: "MetadataRefreshJobItems",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobItems_MetadataRefreshJobId_ItemId",
                table: "MetadataRefreshJobItems",
                columns: new[] { "MetadataRefreshJobId", "ItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobItems_Status",
                table: "MetadataRefreshJobItems",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobs_CreatedAt",
                table: "MetadataRefreshJobs",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobs_MediaLibraryId",
                table: "MetadataRefreshJobs",
                column: "MediaLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobs_Status",
                table: "MetadataRefreshJobs",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MetadataRefreshJobs_Status_CompletedAt_Id",
                table: "MetadataRefreshJobs",
                columns: new[] { "Status", "CompletedAt", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_People_Name",
                table: "People",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_People_SortName",
                table: "People",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_PersonArtwork_AssetId",
                table: "PersonArtwork",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_PersonArtwork_PersonId_ImageType_ImageIndex",
                table: "PersonArtwork",
                columns: new[] { "PersonId", "ImageType", "ImageIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlaylistItems_ItemId",
                table: "PlaylistItems",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaylistItems_PlaylistId_ItemId",
                table: "PlaylistItems",
                columns: new[] { "PlaylistId", "ItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PlaylistItems_PlaylistId_SortOrder",
                table: "PlaylistItems",
                columns: new[] { "PlaylistId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Playlists_Name",
                table: "Playlists",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Playlists_SortName",
                table: "Playlists",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_Ratings_Source",
                table: "Ratings",
                column: "Source",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StudioArtwork_AssetId",
                table: "StudioArtwork",
                column: "AssetId");

            migrationBuilder.CreateIndex(
                name: "IX_StudioArtwork_StudioId_ImageType_ImageIndex",
                table: "StudioArtwork",
                columns: new[] { "StudioId", "ImageType", "ImageIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Studios_Name",
                table: "Studios",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Studios_SortName",
                table: "Studios",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_Tags_Name",
                table: "Tags",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Tags_SortName",
                table: "Tags",
                column: "SortName");

            migrationBuilder.CreateIndex(
                name: "IX_UserMediaStates_IsFavorite",
                table: "UserMediaStates",
                column: "IsFavorite");

            migrationBuilder.CreateIndex(
                name: "IX_UserMediaStates_LastPlayedAt",
                table: "UserMediaStates",
                column: "LastPlayedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UserMediaVersionStates_LastPlayedAt",
                table: "UserMediaVersionStates",
                column: "LastPlayedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UserMediaVersionStates_VersionId_PartId",
                table: "UserMediaVersionStates",
                columns: new[] { "VersionId", "PartId" });

            migrationBuilder.CreateIndex(
                name: "IX_VersionParts_FileId",
                table: "VersionParts",
                column: "FileId");

            migrationBuilder.CreateIndex(
                name: "IX_VersionParts_VersionId_FileId",
                table: "VersionParts",
                columns: new[] { "VersionId", "FileId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VersionParts_VersionId_SortOrder",
                table: "VersionParts",
                columns: new[] { "VersionId", "SortOrder" },
                unique: true);
            migrationBuilder.Sql("INSERT INTO DatabaseIdentities (Id, OriginId) VALUES (1, lower(hex(randomblob(4))) || '-' || lower(hex(randomblob(2))) || '-' || lower(hex(randomblob(2))) || '-' || lower(hex(randomblob(2))) || '-' || lower(hex(randomblob(6))));");
            migrationBuilder.Sql(SqliteMediaRoots.CreateSql);
            migrationBuilder.Sql(SqliteHierarchyConstraints.CreateSql);
            migrationBuilder.Sql(SqliteArtworkLifecycle.CreateSql);
            migrationBuilder.Sql(SqliteFileAttachmentConstraints.CreateSql);
            migrationBuilder.Sql(SqliteSearchIndex.OrderingIndexesSql);
            foreach (var (source, fields) in SqliteSearchIndex.Sources)
                migrationBuilder.Sql(SqliteSearchIndex.CreateSql(source, fields));
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Restore the archived database with its matching application version instead of downgrading the rebuilt schema.");
        }
    }
}
