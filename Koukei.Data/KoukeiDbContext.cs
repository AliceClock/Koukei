using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Entities.Audio.AudioBook;
using Koukei.Data.Entities.Audio.Music;
using Koukei.Data.Entities.Audio.Radio;
using Koukei.Data.Entities.Document;
using Koukei.Data.Entities.Document.Book;
using Koukei.Data.Entities.Document.Journal;
using Koukei.Data.Entities.Document.Magazine;
using Koukei.Data.Entities.Document.Newspaper;
using Koukei.Data.Entities.Image.Comic;
using Koukei.Data.Entities.Image.Illustration;
using Koukei.Data.Entities.Image.Photo;
using Koukei.Data.Entities.Video;
using Koukei.Data.Entities.Video.Movie;
using Koukei.Data.Entities.Video.TV;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System.Globalization;
using System.Text.Json;

using DocumentItem = Koukei.Data.Entities.Document.Document;
using ImageItem = Koukei.Data.Entities.Image.Image;

namespace Koukei.Data;

public class KoukeiDbContext : DbContext
{
    internal string? AssetsDirectory { get; set; }
    public DbSet<ImportCommitReceipt> ImportCommitReceipts => Set<ImportCommitReceipt>();

    public KoukeiDbContext(DbContextOptions<KoukeiDbContext> options) : base(options)
    {
        SqliteQueryFunctions.Register(Database.GetDbConnection());
    }
    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.AddInterceptors(SqliteQueryFunctions.Instance, ArtworkPathMaterialization.Instance, FilePathQueryExpansion.Instance);
    private static readonly ValueConverter<List<DayOfWeek>, string> AirDaysConverter = new(
        value => string.Join(',', value.Select(day => ((int)day).ToString(CultureInfo.InvariantCulture))),
        value => string.IsNullOrWhiteSpace(value)
            ? new List<DayOfWeek>()
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(day => (DayOfWeek)int.Parse(day, CultureInfo.InvariantCulture))
                .ToList());

    private static readonly ValueComparer<List<DayOfWeek>> AirDaysComparer = new(
        (left, right) => ReferenceEquals(left, right) || (left != null && right != null && left.SequenceEqual(right)),
        value => value.Aggregate(0, (hash, day) => HashCode.Combine(hash, day.GetHashCode())),
        value => value.ToList());

    private static readonly ValueConverter<List<string>, string> ProviderKeysConverter = new(
        value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
        value => JsonSerializer.Deserialize<List<string>>(value, (JsonSerializerOptions?)null) ?? new List<string>());

    private static readonly ValueComparer<List<string>> ProviderKeysComparer = new(
        (left, right) => ReferenceEquals(left, right) ||
            (left != null && right != null && left.SequenceEqual(right, StringComparer.Ordinal)),
        value => value.Aggregate(0, (hash, provider) => HashCode.Combine(hash, provider.GetHashCode(StringComparison.Ordinal))),
        value => value.ToList());

    public DbSet<MediaNfoExport> MediaNfoExports => Set<MediaNfoExport>();
    public DbSet<MediaItem> MediaItems => Set<MediaItem>();
    public DbSet<MediaMembership> MediaMemberships => Set<MediaMembership>();
    public DbSet<MediaRelation> MediaRelations => Set<MediaRelation>();
    public DbSet<MediaVersion> MediaVersions => Set<MediaVersion>();
    public DbSet<VersionPart> VersionParts => Set<VersionPart>();
    public DbSet<FileAttachment> FileAttachments => Set<FileAttachment>();
    public DbSet<MediaMetadataDocument> MediaMetadataDocuments => Set<MediaMetadataDocument>();

    public DbSet<MediaFile> MediaFiles => Set<MediaFile>();
    public DbSet<StorageRoot> StorageRoots => Set<StorageRoot>();
    public DbSet<ArtworkAsset> ArtworkAssets => Set<ArtworkAsset>();
    public DbSet<MediaArtwork> MediaArtwork => Set<MediaArtwork>();
    public DbSet<PersonArtwork> PersonArtwork => Set<PersonArtwork>();
    public DbSet<StudioArtwork> StudioArtwork => Set<StudioArtwork>();

    public DbSet<MediaFileMetadataSnapshot> MediaFileMetadataSnapshots => Set<MediaFileMetadataSnapshot>();

    public DbSet<Audio> AudioItems => Set<Audio>();

    public DbSet<AudioRecording> AudioRecordings => Set<AudioRecording>();

    public DbSet<Music> MusicTracks => Set<Music>();

    public DbSet<MusicAlbum> MusicAlbums => Set<MusicAlbum>();

    public DbSet<AudioBook> AudioBooks => Set<AudioBook>();

    public DbSet<AudioBookSeries> AudioBookSeries => Set<AudioBookSeries>();

    public DbSet<Radio> Radios => Set<Radio>();

    public DbSet<RadioEpisode> RadioEpisodes => Set<RadioEpisode>();

    public DbSet<Video> Videos => Set<Video>();

    public DbSet<VideoRecording> VideoRecordings => Set<VideoRecording>();

    public DbSet<Movie> Movies => Set<Movie>();

    public DbSet<MovieSeries> MovieSeries => Set<MovieSeries>();

    public DbSet<TvSeries> TvSeries => Set<TvSeries>();

    public DbSet<TvSeason> TvSeasons => Set<TvSeason>();

    public DbSet<TvEpisode> TvEpisodes => Set<TvEpisode>();

    public DbSet<MusicVideo> MusicVideos => Set<MusicVideo>();

    public DbSet<ImageItem> Images => Set<ImageItem>();

    public DbSet<Photo> Photos => Set<Photo>();

    public DbSet<PhotoAlbum> PhotoAlbums => Set<PhotoAlbum>();

    public DbSet<Illustration> Illustrations => Set<Illustration>();

    public DbSet<IllustrationCollection> IllustrationCollections => Set<IllustrationCollection>();

    public DbSet<Comic> Comics => Set<Comic>();

    public DbSet<ComicSeries> ComicSeries => Set<ComicSeries>();

    public DbSet<DocumentItem> Documents => Set<DocumentItem>();

    public DbSet<Book> Books => Set<Book>();

    public DbSet<BookSeries> BookSeries => Set<BookSeries>();

    public DbSet<Magazine> Magazines => Set<Magazine>();

    public DbSet<MagazineIssue> MagazineIssues => Set<MagazineIssue>();

    public DbSet<Newspaper> Newspapers => Set<Newspaper>();

    public DbSet<NewspaperIssue> NewspaperIssues => Set<NewspaperIssue>();

    public DbSet<Journal> Journals => Set<Journal>();

    public DbSet<JournalIssue> JournalIssues => Set<JournalIssue>();

    public DbSet<Tag> Tags => Set<Tag>();

    public DbSet<Genre> Genres => Set<Genre>();

    public DbSet<DatabaseIdentity> DatabaseIdentities => Set<DatabaseIdentity>();

    public DbSet<Person> People => Set<Person>();

    public DbSet<Studio> Studios => Set<Studio>();

    public DbSet<Rating> Ratings => Set<Rating>();

    public DbSet<ItemTag> ItemTags => Set<ItemTag>();

    public DbSet<ItemGenre> ItemGenres => Set<ItemGenre>();

    public DbSet<ItemPerson> ItemPeople => Set<ItemPerson>();

    public DbSet<ItemStudio> ItemStudios => Set<ItemStudio>();

    public DbSet<ItemRating> ItemRatings => Set<ItemRating>();

    public DbSet<LinkedImage> LinkedImages => Set<LinkedImage>();

    public DbSet<DocumentInfo> DocumentInfos => Set<DocumentInfo>();

    public DbSet<ImageInfo> ImageInfos => Set<ImageInfo>();

    public DbSet<MediaStreamInfo> MediaStreams => Set<MediaStreamInfo>();

    public DbSet<AudioStreamInfo> AudioStreams => Set<AudioStreamInfo>();

    public DbSet<VideoStreamInfo> VideoStreams => Set<VideoStreamInfo>();

    public DbSet<MediaMetadataExternalId> MediaMetadataExternalIds => Set<MediaMetadataExternalId>();

    public DbSet<MediaMetadataFieldLock> MediaMetadataFieldLocks => Set<MediaMetadataFieldLock>();

    public DbSet<MediaMetadataFieldSource> MediaMetadataFieldSources => Set<MediaMetadataFieldSource>();

    public DbSet<MetadataProviderCache> MetadataProviderCaches => Set<MetadataProviderCache>();

    public DbSet<MetadataRefreshJob> MetadataRefreshJobs => Set<MetadataRefreshJob>();

    public DbSet<MetadataRefreshJobItem> MetadataRefreshJobItems => Set<MetadataRefreshJobItem>();

    public DbSet<MediaLibraryMetadataOptions> MediaLibraryMetadataOptions => Set<MediaLibraryMetadataOptions>();

    public DbSet<MediaLibrary> MediaLibraries => Set<MediaLibrary>();

    public DbSet<LibraryMembership> LibraryMemberships => Set<LibraryMembership>();

    public DbSet<MediaLibraryRoot> MediaLibraryRoots => Set<MediaLibraryRoot>();

    public DbSet<MediaLibraryScanRun> MediaLibraryScanRuns => Set<MediaLibraryScanRun>();

    public DbSet<MediaLibraryScan> MediaLibraryScans => Set<MediaLibraryScan>();

    public DbSet<MediaLibraryScanIssue> MediaLibraryScanIssues => Set<MediaLibraryScanIssue>();


    public DbSet<MediaOrganizationEvidence> MediaOrganizationEvidences => Set<MediaOrganizationEvidence>();

    public DbSet<MediaOrganizationSuggestion> MediaOrganizationSuggestions => Set<MediaOrganizationSuggestion>();

    public DbSet<MediaOrganizationResolution> MediaOrganizationResolutions => Set<MediaOrganizationResolution>();

    public DbSet<MediaOrganizationOperation> MediaOrganizationOperations => Set<MediaOrganizationOperation>();

    public DbSet<MediaOrganizationOperationItem> MediaOrganizationOperationItems => Set<MediaOrganizationOperationItem>();

    public DbSet<MediaOrganizationOperationStructure> MediaOrganizationOperationStructures => Set<MediaOrganizationOperationStructure>();

    public DbSet<MediaOrganizationSuggestionTask> MediaOrganizationSuggestionTasks => Set<MediaOrganizationSuggestionTask>();

    public DbSet<MediaOrganizationSuggestionTaskItem> MediaOrganizationSuggestionTaskItems => Set<MediaOrganizationSuggestionTaskItem>();

    public DbSet<Playlist> Playlists => Set<Playlist>();

    public DbSet<PlaylistItem> PlaylistItems => Set<PlaylistItem>();

    public DbSet<UserMediaState> UserMediaStates => Set<UserMediaState>();

    public DbSet<UserMediaFileState> UserMediaFileStates => Set<UserMediaFileState>();
    public DbSet<UserMediaVersionState> UserMediaVersionStates => Set<UserMediaVersionState>();

    public DbSet<MediaRelatedVideo> MediaRelatedVideos => Set<MediaRelatedVideo>();

    // Absolute path inputs are resolved during SaveChanges and are not mapped EF properties.
    // Include those drafts in the same mutation guards as all other pending edits.
    internal bool HasPendingChanges => ChangeTracker.HasChanges() ||
        ChangeTracker.Entries<MediaFile>().Any(entry => entry.Entity.PendingPath is not null);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        using var transaction = Database.CurrentTransaction is null ? Database.BeginTransaction() : null;
        var outer = transaction is null ? Database.CurrentTransaction : null;
        var savepoint = "ContextSave_" + Guid.NewGuid().ToString("N");
        outer?.CreateSavepoint(savepoint);
        try
        {
            if (ChangeTracker.Entries<MediaFile>().Any(entry => entry.Entity.PendingPath is not null))
                FileLocationPreparation.Apply(this, StorageRoots.ToList());
            var deleted = DeletedMediaIds();
            if (deleted.Length > 0) MediaRelations.RemoveRange(MediaRelations.Where(x => deleted.Contains(x.SourceId) || deleted.Contains(x.TargetId)).ToList());
            var versionIds = ChangedPartVersionIds();
            if (versionIds.Length > 0) MediaVersions.Where(x => versionIds.Contains(x.Id)).Load();
            TouchRelationshipOwners();
            ValidateClassificationAndVersions();
            ValidateContainmentTypes();
            foreach (var episode in ChangeTracker.Entries<TvEpisode>().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
                EpisodeNumberingRules.Validate(episode.Entity);
            ClearFormerDefaultVersions();
            ApplyAuditTimestamps();
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            transaction?.Commit();
            outer?.ReleaseSavepoint(savepoint);
            return result;
        }
        catch
        {
            transaction?.Rollback();
            if (outer is not null) { outer.RollbackToSavepoint(savepoint); outer.ReleaseSavepoint(savepoint); }
            throw;
        }
    }

    public override async Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = Database.CurrentTransaction is null ? await Database.BeginTransactionAsync(cancellationToken) : null;
        var outer = transaction is null ? Database.CurrentTransaction : null;
        var savepoint = "ContextSave_" + Guid.NewGuid().ToString("N");
        if (outer is not null) await outer.CreateSavepointAsync(savepoint, cancellationToken);
        try
        {
            if (ChangeTracker.Entries<MediaFile>().Any(entry => entry.Entity.PendingPath is not null))
                FileLocationPreparation.Apply(this, await StorageRoots.ToListAsync(cancellationToken));
            var deleted = DeletedMediaIds();
            if (deleted.Length > 0) MediaRelations.RemoveRange(await MediaRelations.Where(x => deleted.Contains(x.SourceId) || deleted.Contains(x.TargetId)).ToListAsync(cancellationToken));
            var versionIds = ChangedPartVersionIds();
            if (versionIds.Length > 0) await MediaVersions.Where(x => versionIds.Contains(x.Id)).LoadAsync(cancellationToken);
            var ownerIds = RelationshipOwnerIds();
            if (ownerIds.Length > 0) await MediaItems.Where(x => ownerIds.Contains(x.Id)).LoadAsync(cancellationToken);
            TouchRelationshipOwners();
            ValidateClassificationAndVersions();
            ValidateContainmentTypes();
            foreach (var episode in ChangeTracker.Entries<TvEpisode>().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
                EpisodeNumberingRules.Validate(episode.Entity);
            await ClearFormerDefaultVersionsAsync(cancellationToken);
            ApplyAuditTimestamps();
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            if (outer is not null) await outer.ReleaseSavepointAsync(savepoint, cancellationToken);
            return result;
        }
        catch
        {
            if (transaction is not null) await transaction.RollbackAsync(CancellationToken.None);
            if (outer is not null)
            {
                await outer.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await outer.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
    }

    private Guid[] DeletedMediaIds() => ChangeTracker.Entries<MediaItem>().Where(x => x.State == EntityState.Deleted).Select(x => x.Entity.Id).ToArray();

    private Guid[] ChangedPartVersionIds() => ChangeTracker.Entries<VersionPart>()
        .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
        .SelectMany(x => new[] { x.Entity.VersionId, x.Property(p => p.VersionId).OriginalValue })
        .Where(x => x != Guid.Empty).Distinct().ToArray();

    private Guid[] RelationshipOwnerIds()
    {
        var partVersionIds = ChangedPartVersionIds().ToHashSet();
        return ChangeTracker.Entries()
        .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
        .Select(x => x.Entity switch
        {
            ItemPerson p => p.ItemId, ItemStudio s => s.ItemId, ItemTag t => t.ItemId,
            ItemGenre g => g.ItemId, ItemRating r => r.ItemId,
            MediaMetadataExternalId i => i.ItemId, MediaMetadataFieldLock l => l.ItemId,
            MediaMetadataFieldSource s => s.ItemId,
            MediaVersion version => version.ItemId,
            LibraryMembership membership => membership.ItemId,
            MediaMetadataDocument document => document.ItemId,
            MediaArtwork artwork => artwork.ItemId,
            VersionPart part => part.Version?.ItemId ?? Guid.Empty,
            LinkedImage image when image.ItemId is { } id && (image.IsUserSelected || image.ImageType != LinkedImageType.Thumb) => id,
            _ => Guid.Empty
        }).Concat(ChangeTracker.Entries<MediaVersion>()
            .Where(x => partVersionIds.Contains(x.Entity.Id))
            .Select(x => x.Entity.ItemId))
        .Concat(ChangeTracker.Entries<MediaArtwork>()
            .Where(x => x.State is EntityState.Modified or EntityState.Deleted)
            .Select(x => x.Property(p => p.ItemId).OriginalValue))
        .Concat(ChangeTracker.Entries<MediaMembership>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .SelectMany(x => new[] { x.Entity.ChildId, x.Entity.ParentId, x.Property(p => p.ParentId).OriginalValue }))
        .Concat(ChangeTracker.Entries<MediaRelatedVideo>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .SelectMany(x => new[] { x.Entity.OwnerItemId, x.Entity.VideoItemId,
                x.Property(p => p.OwnerItemId).OriginalValue, x.Property(p => p.VideoItemId).OriginalValue }))
        .Concat(ChangeTracker.Entries<MediaRelation>()
            .Where(x => x.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .SelectMany(x => new[] { x.Entity.SourceId, x.Entity.TargetId, x.Property(p => p.SourceId).OriginalValue, x.Property(p => p.TargetId).OriginalValue }))
        .Where(x => x != Guid.Empty).Distinct().ToArray();
    }

    private void TouchRelationshipOwners()
    {
        var ids = RelationshipOwnerIds();
        var loaded = ChangeTracker.Entries<MediaItem>().Select(x => x.Entity.Id).ToHashSet();
        var missing = ids.Where(x => !loaded.Contains(x)).ToArray();
        if (missing.Length > 0) MediaItems.Where(x => missing.Contains(x.Id)).Load();
        foreach (var entry in ChangeTracker.Entries<MediaItem>().Where(x => ids.Contains(x.Entity.Id) && x.State is not (EntityState.Added or EntityState.Deleted)))
            entry.Property(x => x.DateLastSaved).IsModified = true;
    }

    private void ValidateClassificationAndVersions()
    {
        foreach (var entry in ChangeTracker.Entries<MediaItem>().Where(e => e.State is EntityState.Added or EntityState.Modified))
        {
            PrimaryMediaCategories.Validate(entry.Entity.PrimaryCategory);
            MediaContentForms.Validate(entry.Entity.ContentForm);
            if ((entry.Entity.PrimaryCategory is null) != (entry.Entity.PrimaryCategoryOrigin is null))
                throw new InvalidOperationException("Classification and its origin must be set or cleared together.");
        }
        foreach (var entry in ChangeTracker.Entries<MediaVersion>().Where(e => e.State != EntityState.Deleted))
        {
            var version = entry.Entity;
            var detected = version.Parts.Select(p => p.File is null ? MediaType.Unknown : Services.MediaVersionSelection.Detect(p.File))
                .Where(c => c != MediaType.Unknown).Distinct().ToArray();
            if (detected.Length > 1) throw new InvalidOperationException("A version cannot mix audio and video parts.");
            if (version.MediaClass == MediaType.Unknown)
                version.MediaClass = detected.FirstOrDefault() is { } c && c != MediaType.Unknown ? c :
                    (version.Item ?? ChangeTracker.Entries<MediaItem>().Select(e => e.Entity).FirstOrDefault(i => i.Id == version.ItemId || i.Versions.Contains(version)))?.MediaType ?? MediaType.Unknown;
            if (detected.Length == 1 && detected[0] != version.MediaClass)
                throw new InvalidOperationException("Version media class differs from its probed parts.");
            if (version.MediaClass == MediaType.Unknown)
                throw new InvalidOperationException("A version requires an explicit media class.");
        }
    }

    private void ValidateContainmentTypes()
    {
        var items = ChangeTracker.Entries<MediaItem>()
            .Where(x => x.State != EntityState.Deleted).ToDictionary(x => x.Entity.Id, x => x.Entity);
        foreach (var edge in ChangeTracker.Entries<MediaMembership>()
                     .Where(x => x.State is EntityState.Added or EntityState.Modified).Select(x => x.Entity))
            if (items.TryGetValue(edge.ChildId, out var child) && items.TryGetValue(edge.ParentId, out var parent) &&
                !Services.MediaHierarchyStore.Allows(parent.Kind, child.Kind))
                throw new InvalidOperationException("These media types cannot form a containment relation.");
        foreach (var edge in ChangeTracker.Entries<MediaRelation>()
                     .Where(x => x.State is EntityState.Added or EntityState.Modified).Select(x => x.Entity))
            if (items.TryGetValue(edge.SourceId, out var source) && items.TryGetValue(edge.TargetId, out var target) &&
                !Services.MediaRelationStore.Allows(edge.Kind, source.Kind, target.Kind))
                throw new InvalidOperationException("These media types cannot form this relation.");
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ImportCommitReceipt>(b => {
            b.ToTable("ImportCommitReceipts"); b.HasKey(x => x.OperationId);
            b.Property(x => x.RequestsJson).IsRequired();
        });

        modelBuilder.HasDbFunction(typeof(SqliteQueryFunctions).GetMethod(nameof(SqliteQueryFunctions.SearchKey))!).HasName("koukei_search_key");
        modelBuilder.HasDbFunction(typeof(SqliteQueryFunctions).GetMethod(nameof(SqliteQueryFunctions.UtcTicks))!).HasName("koukei_utc_ticks");
        modelBuilder.HasDbFunction(typeof(SqliteQueryFunctions).GetMethod(nameof(SqliteQueryFunctions.NameSimilarity))!)
            .HasName("koukei_name_similarity");
        foreach (var method in new[] { nameof(SqliteQueryFunctions.AfterId), nameof(SqliteQueryFunctions.AfterText), nameof(SqliteQueryFunctions.BeforeText) })
            modelBuilder.HasDbFunction(typeof(SqliteQueryFunctions).GetMethod(method)!).HasTranslation(arguments =>
                new Microsoft.EntityFrameworkCore.Query.SqlExpressions.SqlBinaryExpression(
                    method == nameof(SqliteQueryFunctions.BeforeText) ? System.Linq.Expressions.ExpressionType.LessThan : System.Linq.Expressions.ExpressionType.GreaterThan,
                    arguments[0], arguments[1], typeof(bool), null));
        CreditMetadataConfiguration.Configure(modelBuilder);
        modelBuilder.Entity<MediaNfoExport>(entity =>
        {
            entity.ToTable("MediaNfoExports", table =>
            {
                table.HasCheckConstraint("CK_MediaNfoExports_Times", "RequestedAt >= 0 AND (LastAttemptAt IS NULL OR LastAttemptAt >= 0)");
                table.HasCheckConstraint("CK_MediaNfoExports_Attempts", "Attempts >= 0");
            });
            entity.HasKey(value => value.Id);
            entity.HasOne<MediaItem>().WithMany().HasForeignKey(value => value.ItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(value => value.ItemId);
            entity.HasIndex(value => new { value.LastAttemptAt, value.RequestedAt, value.Id });
        });
        ConfigureItems(modelBuilder);
        modelBuilder.Entity<MediaRoot>(builder =>
        {
            builder.ToView("MediaRoots");
            builder.HasKey(root => root.ItemId);
            builder.HasOne<MediaItem>().WithOne(item => item.Ancestry)
                .HasForeignKey<MediaRoot>(root => root.ItemId).OnDelete(DeleteBehavior.ClientNoAction);
            builder.HasOne(root => root.Root).WithMany().HasForeignKey(root => root.RootId)
                .OnDelete(DeleteBehavior.ClientNoAction);
        });
        modelBuilder.Entity<MediaItem>().Navigation(item => item.Ancestry).AutoInclude();
        modelBuilder.Entity<MediaMembership>(builder =>
        {
            builder.ToTable("MediaMembership", table =>
            {
                table.HasCheckConstraint("CK_MediaMembership_NotSelf", "\"ChildId\" <> \"ParentId\"");
                table.HasCheckConstraint("CK_MediaMembership_Order", "\"SortOrder\" >= 0");
            });
            builder.HasKey(x => x.ChildId);
            builder.HasIndex(x => new { x.ParentId, x.SortOrder, x.ChildId });
            builder.HasOne(x => x.Child).WithOne(x => x.Membership).HasForeignKey<MediaMembership>(x => x.ChildId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(x => x.Parent).WithMany(x => x.Members).HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MediaItem>().Navigation(x => x.Membership).AutoInclude();
        ConfigureVersions(modelBuilder);
        ConfigureMediaFiles(modelBuilder);
        ConfigureLookupEntities(modelBuilder);
        ConfigureJoinEntities(modelBuilder);
        ConfigureLinkedResources(modelBuilder);
        ArtworkModelConfiguration.Configure(modelBuilder);
        ConfigureMetadata(modelBuilder);
        ConfigureScraperMetadata(modelBuilder);
        ConfigureMediaStreams(modelBuilder);
        ConfigureMediaRelations(modelBuilder);
        ConfigureApplicationState(modelBuilder);
        ConfigureMediaOrganization(modelBuilder);
        ConfigurePlaylists(modelBuilder);
        ConfigureUserMediaState(modelBuilder);
        ConfigureRelatedVideos(modelBuilder);
        ConfigureUserMediaFileState(modelBuilder);
    }

    private static void ConfigureItems(ModelBuilder modelBuilder)
    {
        var item = modelBuilder.Entity<MediaItem>();
        item.ToTable("MediaItems");
        item.HasKey(entity => entity.Id);
        item.Property(entity => entity.Revision).IsConcurrencyToken();
        item.Property(entity => entity.Disambiguation).HasMaxLength(1024);
        item.Property(entity => entity.PrimaryCategory).HasMaxLength(32);
        item.Property(entity => entity.ContentForm).HasMaxLength(64);
        item.HasIndex(entity => new { entity.PrimaryCategory, entity.DateCreated });
        item.Ignore(entity => entity.Kind);
        item.Ignore(entity => entity.MediaType);
        item.Ignore(entity => entity.IsFolder);

        item.Property(entity => entity.Name).HasMaxLength(512).IsRequired();
        item.Property(entity => entity.SortName).HasMaxLength(512);
        item.Property(entity => entity.OriginalTitle).HasMaxLength(512);
        item.Property(entity => entity.ForcedSortName).HasMaxLength(512);
        item.Property(entity => entity.Tagline).HasMaxLength(2048);
        item.Property(entity => entity.OfficialRating).HasMaxLength(128);
        item.Property<MediaItemKind>("ItemKind");

        item.HasIndex("ItemKind");
        item.HasIndex(entity => entity.Name);
        item.HasIndex(entity => entity.SortName);
        item.HasIndex(entity => entity.DateCreated);
        item.HasIndex(entity => entity.IdentificationStatus);
        item.HasIndex(entity => entity.MetadataStatus);
        item.HasIndex(entity => entity.OrganizationStatus);
        item.HasIndex("ItemKind", nameof(MediaItem.DateCreated));
        item.HasIndex("ItemKind", nameof(MediaItem.Name));
        item.HasIndex("ItemKind", nameof(MediaItem.SortName));


        item.HasDiscriminator<MediaItemKind>("ItemKind")
            .HasValue<GenericMediaEntry>(MediaItemKind.Generic)
            .HasValue<Audio>(MediaItemKind.Audio)
            .HasValue<AudioRecording>(MediaItemKind.AudioRecording)
            .HasValue<Music>(MediaItemKind.Music)
            .HasValue<MusicAlbum>(MediaItemKind.MusicAlbum)
            .HasValue<AudioBook>(MediaItemKind.AudioBook)
            .HasValue<AudioBookSeries>(MediaItemKind.AudioBookSeries)
            .HasValue<RadioEpisode>(MediaItemKind.RadioEpisode)
            .HasValue<Radio>(MediaItemKind.Radio)
            .HasValue<Video>(MediaItemKind.Video)
            .HasValue<VideoRecording>(MediaItemKind.VideoRecording)
            .HasValue<Movie>(MediaItemKind.Movie)
            .HasValue<MovieSeries>(MediaItemKind.MovieSeries)
            .HasValue<TvEpisode>(MediaItemKind.TvEpisode)
            .HasValue<TvSeason>(MediaItemKind.TvSeason)
            .HasValue<TvSeries>(MediaItemKind.TvSeries)
            .HasValue<MusicVideo>(MediaItemKind.MusicVideo)
            .HasValue<ImageItem>(MediaItemKind.Image)
            .HasValue<Photo>(MediaItemKind.Photo)
            .HasValue<PhotoAlbum>(MediaItemKind.PhotoAlbum)
            .HasValue<Illustration>(MediaItemKind.Illustration)
            .HasValue<IllustrationCollection>(MediaItemKind.Artbook)
            .HasValue<Comic>(MediaItemKind.Comic)
            .HasValue<ComicSeries>(MediaItemKind.ComicSeries)
            .HasValue<DocumentItem>(MediaItemKind.Document)
            .HasValue<Book>(MediaItemKind.Book)
            .HasValue<BookSeries>(MediaItemKind.BookSeries)
            .HasValue<SerialIssue>(MediaItemKind.SerialIssue)
            .HasValue<MagazineIssue>(MediaItemKind.MagazineIssue)
            .HasValue<Magazine>(MediaItemKind.Magazine)
            .HasValue<NewspaperIssue>(MediaItemKind.NewspaperIssue)
            .HasValue<Newspaper>(MediaItemKind.Newspaper)
            .HasValue<JournalIssue>(MediaItemKind.JournalIssue)
            .HasValue<Journal>(MediaItemKind.Journal);

        modelBuilder.Entity<Music>().Property(entity => entity.ReleaseDate).HasColumnName("MusicReleaseDate");
        modelBuilder.Entity<Audio>().Property(entity => entity.AlbumTitle).HasMaxLength(512);
        modelBuilder.Entity<MusicAlbum>().Property(entity => entity.ReleaseDate).HasColumnName("MusicAlbumReleaseDate");
        modelBuilder.Entity<AudioBook>().Property(entity => entity.ReleaseDate).HasColumnName("AudioBookReleaseDate");
        modelBuilder.Entity<Book>().Property(entity => entity.PublicationDate).HasColumnName("BookPublicationDate");
        modelBuilder.Entity<SerialIssue>().Property(entity => entity.PublicationDate).HasColumnName("SerialPublicationDate");
        modelBuilder.Entity<Movie>().Property(entity => entity.PremiereDate).HasColumnName("MoviePremiereDate");
        modelBuilder.Entity<TvEpisode>().Property(entity => entity.PremiereDate).HasColumnName("TvEpisodePremiereDate");
        modelBuilder.Entity<TvEpisode>().Property(entity => entity.EpisodeNumberText).HasMaxLength(64);
        modelBuilder.Entity<TvEpisode>().Property(entity => entity.EpisodeType).HasMaxLength(16);

        modelBuilder.Entity<TvSeason>()
            .Property(entity => entity.AirDays)
            .HasConversion(AirDaysConverter)
            .Metadata.SetValueComparer(AirDaysComparer);
    }

    private static void ConfigureMediaFiles(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<StorageRoot>(builder =>
        {
            builder.ToTable("StorageRoots", table => table.HasCheckConstraint("CK_StorageRoots_Revision", "Revision > 0"));
            builder.HasKey(root => root.Id);
            builder.Property(root => root.Revision).IsConcurrencyToken();
            builder.Property(root => root.Path).HasMaxLength(2048).IsRequired();
            builder.Property(root => root.NormalizedPath).HasMaxLength(2048).IsRequired();
            builder.HasIndex(root => root.NormalizedPath).IsUnique();
        });
        modelBuilder.Entity<MediaMetadataDocument>(builder =>
        {
            builder.ToTable("MediaMetadataDocuments");
            builder.HasKey(document => document.ItemId);
            builder.HasIndex(document => document.FileId);
            builder.HasOne(document => document.Item).WithOne(item => item.MetadataDocument)
                .HasForeignKey<MediaMetadataDocument>(document => document.ItemId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(document => document.File).WithMany(file => file.MetadataDocuments)
                .HasForeignKey(document => document.FileId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<MediaFile>(builder =>
        {
            builder.ToTable("MediaFiles", table => table.HasCheckConstraint("CK_MediaFiles_ContentRevision", "ContentRevision > 0"));
            builder.Property(file => file.ContentRevision).IsConcurrencyToken();
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.RelativePath).HasMaxLength(2048).IsRequired();
            builder.Property(entity => entity.NormalizedRelativePath).HasMaxLength(2048).IsRequired();
            builder.HasOne(file => file.StorageRoot).WithMany(root => root.Files).HasForeignKey(file => file.StorageRootId).OnDelete(DeleteBehavior.Restrict);
            builder.Navigation(file => file.StorageRoot).AutoInclude();
            builder.Property(entity => entity.FileName).HasMaxLength(512).IsRequired();
            builder.Property(entity => entity.Extension).HasMaxLength(64);
            builder.Property(entity => entity.MimeType).HasMaxLength(256);
            builder.Property(entity => entity.Container).HasMaxLength(512);
            builder.Property(entity => entity.Hash).HasMaxLength(256);
            builder.Property(entity => entity.FileIdentity).HasMaxLength(512);
            builder.Property(entity => entity.ProbeError).HasMaxLength(4096);
            builder.Property(entity => entity.ProbeErrorCode).HasMaxLength(256);
            builder.Property(entity => entity.ProbeEvidenceJson).HasMaxLength(64 * 1024);
            builder.HasIndex(entity => new { entity.StorageRootId, entity.NormalizedRelativePath }).IsUnique();
            builder.HasIndex(entity => entity.Availability);
            builder.HasIndex(entity => entity.ProbeStatus);
            builder.HasIndex(entity => new { entity.DateDiscovered, entity.Id }).IsDescending(true, false);
            builder.Navigation(file => file.Discovery).AutoInclude();
        });
        modelBuilder.Entity<FileDiscoveryState>(builder =>
        {
            builder.ToTable("FileDiscoveryStates");
            builder.HasKey(state => state.FileId);
            builder.HasOne(state => state.File).WithOne(file => file.Discovery)
                .HasForeignKey<FileDiscoveryState>(state => state.FileId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(state => state.Library).WithMany(library => library.DiscoveredFiles)
                .HasForeignKey(state => state.LibraryId).OnDelete(DeleteBehavior.SetNull);
            builder.HasOne(state => state.Root).WithMany(root => root.DiscoveredFiles)
                .HasForeignKey(state => state.RootId).OnDelete(DeleteBehavior.SetNull);
            builder.HasOne(state => state.Scan).WithMany()
                .HasForeignKey(state => state.ScanId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MediaFileMetadataSnapshot>(builder =>
        {
            builder.ToTable("MediaFileMetadataSnapshots");
            builder.HasKey(entity => entity.MediaFileId);
            builder.Property(entity => entity.PayloadJson).HasMaxLength(1024 * 1024).IsRequired();
            builder.HasOne(entity => entity.MediaFile)
                .WithOne(entity => entity.MetadataSnapshot)
                .HasForeignKey<MediaFileMetadataSnapshot>(entity => entity.MediaFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

    }

    private static void ConfigureLookupEntities(ModelBuilder modelBuilder)
    {
        ConfigureNamedLookup<Tag>(modelBuilder, "Tags");
        ConfigureNamedLookup<Genre>(modelBuilder, "Genres");
        ConfigureNamedLookup<Person>(modelBuilder, "People");
        modelBuilder.Entity<Person>().HasIndex(x => x.Name).IsUnique(false);
        ConfigureNamedLookup<Studio>(modelBuilder, "Studios");
        modelBuilder.Entity<Studio>().HasIndex(x => x.Name).IsUnique(false);
        modelBuilder.Entity<Person>().Property(x => x.Disambiguation).HasMaxLength(1024);
        modelBuilder.Entity<Studio>().Property(x => x.Disambiguation).HasMaxLength(1024);

        modelBuilder.Entity<Rating>(builder =>
        {
            builder.ToTable("Ratings");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Source).HasMaxLength(256).IsRequired();
            builder.HasIndex(entity => entity.Source).IsUnique();
        });
    }

    private static void ConfigureNamedLookup<TEntity>(ModelBuilder modelBuilder, string tableName)
        where TEntity : class
    {
        modelBuilder.Entity<TEntity>(builder =>
        {
            builder.ToTable(tableName);
            builder.HasKey("Id");
            builder.Property<string>("Name").HasMaxLength(256).IsRequired();
            builder.Property<string?>("SortName").HasMaxLength(256);
            builder.HasIndex("Name").IsUnique();
            builder.HasIndex("SortName");
        });
    }

    private static void ConfigureJoinEntities(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ItemTag>(builder =>
        {
            builder.ToTable("ItemTags");
            builder.HasKey(entity => new { entity.ItemId, entity.TagId });
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.Tags).HasForeignKey(entity => entity.ItemId);
            builder.HasOne(entity => entity.Tag).WithMany(entity => entity.ItemLinks).HasForeignKey(entity => entity.TagId);
        });

        modelBuilder.Entity<ItemGenre>(builder =>
        {
            builder.ToTable("ItemGenres");
            builder.HasKey(entity => new { entity.ItemId, entity.GenreId });
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.Genres).HasForeignKey(entity => entity.ItemId);
            builder.HasOne(entity => entity.Genre).WithMany(entity => entity.ItemLinks).HasForeignKey(entity => entity.GenreId);
        });

        modelBuilder.Entity<ItemPerson>(builder =>
        {
            builder.ToTable("ItemPeople", table => table.HasCheckConstraint("CK_ItemPeople_Order", "SortOrder >= 0 AND GroupOrder >= 0"));
            builder.HasKey(entity => entity.CreditId);
            builder.Property(entity => entity.RoleNameKey).HasMaxLength(512).IsRequired();
            builder.HasIndex(entity => new { entity.ItemId, entity.PersonId, entity.Role, entity.RoleNameKey }).IsUnique();
            builder.HasIndex(entity => new { entity.PersonId, entity.ItemId });
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.RelatedPeople).HasForeignKey(entity => entity.ItemId);
            builder.HasOne(entity => entity.Person).WithMany(entity => entity.ItemLinks).HasForeignKey(entity => entity.PersonId);
            builder.Property(entity => entity.RoleName).HasMaxLength(512);
            builder.Property(entity => entity.CreditedAs).HasMaxLength(256);
            builder.HasIndex(entity => entity.PersonId);
        });

        modelBuilder.Entity<ItemStudio>(builder =>
        {
            builder.ToTable("ItemStudios", table => table.HasCheckConstraint("CK_ItemStudios_Order", "SortOrder >= 0"));
            builder.HasKey(entity => new { entity.ItemId, entity.StudioId });
            builder.HasIndex(entity => new { entity.StudioId, entity.ItemId });
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.Studios).HasForeignKey(entity => entity.ItemId);
            builder.HasOne(entity => entity.Studio).WithMany(entity => entity.ItemLinks).HasForeignKey(entity => entity.StudioId);
            builder.HasIndex(entity => entity.StudioId);
        });

        modelBuilder.Entity<ItemRating>(builder =>
        {
            builder.ToTable("ItemRatings");
            builder.HasKey(entity => new { entity.ItemId, entity.RatingId });
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.Ratings).HasForeignKey(entity => entity.ItemId);
            builder.HasOne(entity => entity.Rating).WithMany(entity => entity.ItemLinks).HasForeignKey(entity => entity.RatingId);
            builder.HasIndex(entity => entity.RatingId);
        });
    }

    private static void ConfigureLinkedResources(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LinkedImage>(builder =>
        {
            builder.ToTable("LinkedImages");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.BlurHash).HasMaxLength(256);
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128);
            builder.Property(entity => entity.RemoteUrl).HasMaxLength(4096);
            builder.Property(entity => entity.Language).HasMaxLength(64);
            builder.Property(entity => entity.ContentHash).HasMaxLength(256);
            builder.HasIndex(entity => new { entity.ItemId, entity.ImageType, entity.ImageIndex })
                .IsUnique()
                .HasFilter("\"ItemId\" IS NOT NULL");
            builder.HasIndex(entity => new { entity.PersonId, entity.ImageType, entity.ImageIndex })
                .IsUnique()
                .HasFilter("\"PersonId\" IS NOT NULL");
            builder.HasIndex(entity => new { entity.StudioId, entity.ImageType, entity.ImageIndex })
                .IsUnique()
                .HasFilter("\"StudioId\" IS NOT NULL");
            builder.HasIndex(entity => entity.MediaFileId);

            builder.HasOne(entity => entity.Item)
                .WithMany(entity => entity.Images)
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.Person).WithMany().HasForeignKey(entity => entity.PersonId);
            builder.HasOne(entity => entity.Studio).WithMany().HasForeignKey(entity => entity.StudioId);
            builder.HasOne(entity => entity.MediaFile)
                .WithMany(entity => entity.LinkedImages)
                .HasForeignKey(entity => entity.MediaFileId)
                .OnDelete(DeleteBehavior.SetNull);
        });
    }

    private static void ConfigureMetadata(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DocumentInfo>(builder =>
        {
            builder.ToTable("DocumentInfos");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Language).HasMaxLength(64);
            builder.Property(entity => entity.Format).HasMaxLength(64);
            builder.HasIndex(entity => entity.MediaFileId);
            builder.HasOne(entity => entity.MediaFile)
                .WithMany(entity => entity.DocumentInfo)
                .HasForeignKey(entity => entity.MediaFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ImageInfo>(builder =>
        {
            builder.ToTable("ImageInfos");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ColorSpace).HasMaxLength(64);
            builder.Property(entity => entity.Format).HasMaxLength(64);
            builder.HasIndex(entity => entity.MediaFileId);
            builder.HasOne(entity => entity.MediaFile)
                .WithMany(entity => entity.ImageInfo)
                .HasForeignKey(entity => entity.MediaFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureScraperMetadata(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaMetadataExternalId>(builder =>
        {
            builder.ToTable("MediaMetadataExternalIds");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128).IsRequired();
            builder.Property(entity => entity.ExternalId).HasMaxLength(512).IsRequired();
            builder.Property(entity => entity.ResourceType).HasMaxLength(128);
            builder.Property(entity => entity.CanonicalUri).HasMaxLength(2048);
            builder.HasIndex(entity => new { entity.ItemId, entity.ProviderKey }).IsUnique();
            builder.HasIndex(entity => new { entity.ProviderKey, entity.ExternalId });
            builder.HasIndex(entity => new { entity.ProviderKey, entity.ResourceType, entity.ExternalId });
            builder.HasOne(entity => entity.Item)
                .WithMany(entity => entity.MetadataExternalIds)
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaMetadataFieldLock>(builder =>
        {
            builder.ToTable("MediaMetadataFieldLocks");
            builder.HasKey(entity => entity.Id);
            builder.HasIndex(entity => new { entity.ItemId, entity.Field }).IsUnique();
            builder.HasOne(entity => entity.Item)
                .WithMany(entity => entity.MetadataFieldLocks)
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaMetadataFieldSource>(builder =>
        {
            builder.ToTable("MediaMetadataFieldSources");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128);
            builder.Property(entity => entity.ExternalId).HasMaxLength(512);
            builder.Property(entity => entity.PayloadHash).HasMaxLength(256);
            builder.HasIndex(entity => new { entity.ItemId, entity.Field }).IsUnique();
            builder.HasIndex(entity => entity.ProviderKey);
            builder.HasOne(entity => entity.Item)
                .WithMany(entity => entity.MetadataFieldSources)
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MetadataProviderCache>(builder =>
        {
            builder.ToTable("MetadataProviderCaches");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128).IsRequired();
            builder.Property(entity => entity.RequestKey).HasMaxLength(512).IsRequired();
            builder.Property(entity => entity.Culture).HasMaxLength(64).IsRequired();
            builder.Property(entity => entity.PayloadJson).HasMaxLength(4 * 1024 * 1024).IsRequired();
            builder.Property(entity => entity.ETag).HasMaxLength(512);
            builder.HasIndex(entity => new
            {
                entity.ProviderKey,
                entity.RequestKey,
                entity.Culture
            }).IsUnique();
            builder.HasIndex(entity => entity.ExpiresAt);
            builder.HasIndex(entity => entity.FailureUntil);
        });

        modelBuilder.Entity<MetadataRefreshJob>(builder =>
        {
            builder.ToTable("MetadataRefreshJobs", table =>
            {
                table.HasCheckConstraint("CK_MetadataRefreshJobs_TotalItems", "\"TotalItems\" >= 0");
                table.HasCheckConstraint("CK_MetadataRefreshJobs_CompletedItems", "\"CompletedItems\" >= 0");
                table.HasCheckConstraint("CK_MetadataRefreshJobs_FailedItems", "\"FailedItems\" >= 0");
                table.HasCheckConstraint("CK_MetadataRefreshJobs_AmbiguousItems", "\"AmbiguousItems\" >= 0");
            });
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.PreferredLanguage).HasMaxLength(64);
            builder.HasIndex(entity => new { entity.Status, entity.CompletedAt, entity.Id });
            builder.Property(entity => entity.Region).HasMaxLength(64);
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => entity.MediaLibraryId);
            builder.HasIndex(entity => entity.Status);
            builder.HasIndex(entity => entity.CreatedAt);
            builder.HasOne(entity => entity.MediaLibrary)
                .WithMany(entity => entity.MetadataRefreshJobs)
                .HasForeignKey(entity => entity.MediaLibraryId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<MetadataRefreshJobItem>(builder =>
        {
            builder.ToTable("MetadataRefreshJobItems", table =>
            {
                table.HasCheckConstraint(
                    "CK_MetadataRefreshJobItems_CandidateScore",
                    "\"CandidateScore\" IS NULL OR (\"CandidateScore\" >= 0 AND \"CandidateScore\" <= 1)");
            });
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128);
            builder.Property(entity => entity.ExternalId).HasMaxLength(512);
            builder.Property(entity => entity.ChangeSummaryJson).HasMaxLength(65536);
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => new { entity.MetadataRefreshJobId, entity.ItemId }).IsUnique();
            builder.HasIndex(entity => entity.ItemId);
            builder.HasIndex(entity => entity.Status);
            builder.HasOne(entity => entity.MetadataRefreshJob)
                .WithMany(entity => entity.Items)
                .HasForeignKey(entity => entity.MetadataRefreshJobId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.Item)
                .WithMany(entity => entity.MetadataRefreshItems)
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaLibraryMetadataOptions>(builder =>
        {
            builder.ToTable("MediaLibraryMetadataOptions", table =>
            {
                table.HasCheckConstraint(
                    "CK_MediaLibraryMetadataOptions_MinimumAutoMatchScore",
                    "\"MinimumAutoMatchScore\" >= 0 AND \"MinimumAutoMatchScore\" <= 1");
                table.HasCheckConstraint(
                    "CK_MediaLibraryMetadataOptions_MinimumAutoMatchScoreGap",
                    "\"MinimumAutoMatchScoreGap\" >= 0 AND \"MinimumAutoMatchScoreGap\" <= 1");
            });
            builder.HasKey(entity => entity.MediaLibraryId);
            builder.Property(entity => entity.PreferredLanguage).HasMaxLength(64).IsRequired();
            builder.Property(entity => entity.Region).HasMaxLength(64);
            builder.Property(entity => entity.ProviderOrderJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.ImageProviderOrderJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.EnabledProviderKeys)
                .HasConversion(ProviderKeysConverter)
                .HasMaxLength(65536)
                .Metadata.SetValueComparer(ProviderKeysComparer);
            builder.HasOne(entity => entity.MediaLibrary)
                .WithOne(entity => entity.MetadataOptions)
                .HasForeignKey<MediaLibraryMetadataOptions>(entity => entity.MediaLibraryId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureMediaStreams(ModelBuilder modelBuilder)
    {
        var stream = modelBuilder.Entity<MediaStreamInfo>();
        stream.ToTable("MediaStreams");
        stream.HasKey(entity => entity.Id);
        stream.Ignore(entity => entity.Type);
        stream.Property<MediaStreamType>("StreamType");
        stream.Property(entity => entity.Codec).HasMaxLength(128);
        stream.Property(entity => entity.Language).HasMaxLength(64);
        stream.Property(entity => entity.Title).HasMaxLength(512);
        stream.HasIndex("StreamType");
        stream.HasIndex(entity => new { entity.MediaFileId, entity.StreamIndex }).IsUnique();
        stream.HasOne(entity => entity.MediaFile)
            .WithMany(entity => entity.MediaStreams)
            .HasForeignKey(entity => entity.MediaFileId)
            .OnDelete(DeleteBehavior.Cascade);

        stream.HasDiscriminator<MediaStreamType>("StreamType")
            .HasValue<AudioStreamInfo>(MediaStreamType.Audio)
            .HasValue<VideoStreamInfo>(MediaStreamType.Video)
            .HasValue<SubtitleStreamInfo>(MediaStreamType.Subtitle);

        modelBuilder.Entity<AudioStreamInfo>()
            .Property(entity => entity.ChannelLayout)
            .HasMaxLength(128);
        modelBuilder.Entity<VideoStreamInfo>()
            .Property(entity => entity.CodecProfile)
            .HasMaxLength(128);
        modelBuilder.Entity<VideoStreamInfo>()
            .Property(entity => entity.PixelFormat)
            .HasMaxLength(128);
    }

    private static void ConfigureVersions(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaVersion>(builder =>
        {
            builder.ToTable("MediaVersions");
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.Property(x => x.Name).HasMaxLength(256);
            builder.Property(x => x.Edition).HasMaxLength(256);
            builder.HasIndex(x => x.ItemId).IsUnique().HasFilter("\"IsDefault\" = 1").HasDatabaseName("IX_MediaVersions_Default");
            // The filtered default-version index cannot serve lookups for all versions of a work.
            builder.HasIndex(x => new { x.ItemId, x.Id });
            builder.HasOne(x => x.Item).WithMany(x => x.Versions).HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            builder.Navigation(x => x.Parts).AutoInclude();
        });
        modelBuilder.Entity<VersionPart>(builder =>
        {
            builder.ToTable("VersionParts", table => table.HasCheckConstraint("CK_VersionParts_Order", "\"SortOrder\" >= 0"));
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.HasAlternateKey(x => new { x.VersionId, x.Id });
            builder.HasIndex(x => new { x.VersionId, x.SortOrder }).IsUnique();
            builder.HasIndex(x => new { x.VersionId, x.FileId }).IsUnique();
            builder.HasOne(x => x.Version).WithMany(x => x.Parts).HasForeignKey(x => x.VersionId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(x => x.File).WithMany(x => x.VersionParts).HasForeignKey(x => x.FileId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<FileAttachment>(builder =>
        {
            builder.ToTable("FileAttachments", table =>
            {
                table.HasCheckConstraint("CK_FileAttachments_Order", "\"SortOrder\" >= 0");
                table.HasCheckConstraint("CK_FileAttachments_NotSelf", "\"OwnerFileId\" <> \"AttachmentFileId\"");
                table.HasCheckConstraint("CK_FileAttachments_Role", "\"Role\" IN (1, 2, 3, 5)");
            });
            builder.HasKey(x => x.Id);
            builder.Property(x => x.Id).ValueGeneratedNever();
            builder.HasOne(x => x.OwnerFile).WithMany(x => x.AttachmentLinks).HasForeignKey(x => x.OwnerFileId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(x => x.AttachmentFile).WithMany(x => x.AttachedToFiles).HasForeignKey(x => x.AttachmentFileId).OnDelete(DeleteBehavior.Restrict);
            builder.HasIndex(x => new { x.OwnerFileId, x.AttachmentFileId, x.Role }).IsUnique();
            builder.HasIndex(x => new { x.OwnerFileId, x.SortOrder, x.Id });
        });
        modelBuilder.Entity<MediaItem>().Navigation(x => x.Versions).AutoInclude();
    }

    private static void ConfigureMediaRelations(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaRelation>(builder =>
        {
            builder.ToTable("MediaRelations", table =>
            {
                table.HasCheckConstraint("CK_MediaRelations_NotSelf", "\"SourceId\" <> \"TargetId\"");
                table.HasCheckConstraint("CK_MediaRelations_Order", "\"SortOrder\" >= 0");
                table.HasCheckConstraint("CK_MediaRelations_Kind", "\"Kind\" IN (0, 1)");
            });
            builder.HasKey(x => x.Id);
            builder.HasIndex(x => new { x.SourceId, x.TargetId, x.Kind }).IsUnique();
            builder.HasIndex(x => new { x.TargetId, x.Kind, x.SortOrder, x.Id });
            builder.HasOne(x => x.Source).WithMany(x => x.OutgoingRelations).HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(x => x.Target).WithMany(x => x.IncomingRelations).HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureApplicationState(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaLibrary>(builder =>
        {
            builder.ToTable("MediaLibraries");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Revision).IsConcurrencyToken();
            builder.Property(entity => entity.Disambiguation).HasMaxLength(1024);
            builder.Property(entity => entity.Name).HasMaxLength(512).IsRequired();
            builder.HasIndex(entity => entity.Name);
            builder.HasIndex(entity => entity.IsEnabled);
            builder.HasIndex(entity => entity.ItemKind);
            builder.HasIndex(entity => entity.ConfigurationStatus);
        });

        modelBuilder.Entity<LibraryMembership>(builder =>
        {
            builder.ToTable("LibraryMembership");
            builder.HasKey(entity => new { entity.LibraryId, entity.ItemId });
            builder.HasIndex(entity => new { entity.ItemId, entity.LibraryId });
            builder.HasOne(entity => entity.Library).WithMany(entity => entity.Memberships)
                .HasForeignKey(entity => entity.LibraryId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.Item).WithMany(entity => entity.LibraryMemberships)
                .HasForeignKey(entity => entity.ItemId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaLibraryRoot>(builder =>
        {
            builder.ToTable("MediaLibraryRoots");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Name).HasMaxLength(512).IsRequired();
            builder.Property(entity => entity.Path).HasMaxLength(2048).IsRequired();
            builder.Property(entity => entity.NormalizedPath).HasMaxLength(2048).IsRequired();
            builder.Property(entity => entity.LastError).HasMaxLength(4096);
            builder.HasIndex(entity => entity.NormalizedPath).IsUnique();
            builder.HasIndex(entity => entity.MediaLibraryId);
            builder.HasIndex(entity => entity.IsEnabled);
            builder.HasIndex(entity => entity.Status);
            builder.HasIndex(entity => entity.LastScanStatus);
            builder.HasOne(entity => entity.MediaLibrary)
                .WithMany(entity => entity.Roots)
                .HasForeignKey(entity => entity.MediaLibraryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaLibraryScanRun>(builder =>
        {
            builder.ToTable("MediaLibraryScanRuns");
            builder.HasKey(entity => entity.Id);
            builder.HasIndex(entity => new { entity.Status, entity.CompletedAt, entity.Id });
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => entity.MediaLibraryId);
            builder.HasIndex(entity => entity.CreatedAt);
            builder.HasIndex(entity => entity.Status);
            builder.HasOne(entity => entity.MediaLibrary)
                .WithMany(entity => entity.ScanRuns)
                .HasForeignKey(entity => entity.MediaLibraryId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaLibraryScan>(builder =>
        {
            builder.ToTable("MediaLibraryScans");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => entity.ScanRunId);
            builder.HasIndex(entity => entity.LibraryRootId);
            builder.HasIndex(entity => entity.StartedAt);
            builder.HasIndex(entity => entity.Status);
            builder.HasOne(entity => entity.LibraryRoot)
                .WithMany(entity => entity.Scans)
                .HasForeignKey(entity => entity.LibraryRootId)
                .OnDelete(DeleteBehavior.Restrict);
            builder.HasOne(entity => entity.ScanRun)
                .WithMany(entity => entity.RootScans)
                .HasForeignKey(entity => entity.ScanRunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaLibraryScanIssue>(builder =>
        {
            builder.ToTable("MediaLibraryScanIssues");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Path).HasMaxLength(2048);
            builder.Property(entity => entity.Message).HasMaxLength(4096).IsRequired();
            builder.HasIndex(entity => entity.MediaLibraryScanId);
            builder.HasIndex(entity => entity.Severity);
            builder.HasIndex(entity => entity.Kind);
            builder.HasOne(entity => entity.MediaLibraryScan)
                .WithMany(entity => entity.Issues)
                .HasForeignKey(entity => entity.MediaLibraryScanId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureMediaOrganization(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaOrganizationEvidence>(builder =>
        {
            builder.ToTable("MediaOrganizationEvidences");
            builder.HasKey(entity => entity.ItemId);
            builder.Property(entity => entity.Fingerprint).HasMaxLength(128).IsRequired();
            builder.Property(entity => entity.PayloadJson).HasMaxLength(65536).IsRequired();
            builder.HasIndex(entity => entity.Fingerprint);
            builder.HasOne(entity => entity.Item)
                .WithOne()
                .HasForeignKey<MediaOrganizationEvidence>(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaOrganizationSuggestion>(builder =>
        {
            builder.ToTable("MediaOrganizationSuggestions");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.EvidenceFingerprint).HasMaxLength(128).IsRequired();
            builder.Property(entity => entity.CollectionDraftKey).HasMaxLength(256);
            builder.Property(entity => entity.CollectionName).HasMaxLength(512);
            builder.Property(entity => entity.SeasonDraftKey).HasMaxLength(256);
            builder.Property(entity => entity.SeasonName).HasMaxLength(512);
            builder.Property(entity => entity.Reason).HasMaxLength(4096).IsRequired();
            builder.Property(entity => entity.ReasonCode).HasMaxLength(256).IsRequired();
            builder.Property(entity => entity.EvidenceJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.ProviderKey).HasMaxLength(128);
            builder.Property(entity => entity.ProviderExternalId).HasMaxLength(512);
            builder.Property(entity => entity.SeasonProviderKey).HasMaxLength(128);
            builder.Property(entity => entity.SeasonProviderExternalId).HasMaxLength(512);
            builder.HasIndex(entity => entity.ItemId);
            builder.HasIndex(entity => new { entity.ItemId, entity.SortOrder });
            builder.HasIndex(entity => entity.Confidence);
            builder.HasOne(entity => entity.Item)
                .WithMany()
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaOrganizationResolution>(builder =>
        {
            builder.ToTable("MediaOrganizationResolutions");
            builder.HasKey(entity => entity.ItemId);
            builder.Property(entity => entity.EvidenceFingerprint).HasMaxLength(128).IsRequired();
            builder.HasIndex(entity => entity.Kind);
            builder.HasIndex(entity => entity.Origin);
            builder.HasIndex(entity => entity.OperationId);
            builder.HasOne(entity => entity.Item)
                .WithOne()
                .HasForeignKey<MediaOrganizationResolution>(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaOrganizationOperation>(builder =>
        {
            builder.ToTable("MediaOrganizationOperations");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Description).HasMaxLength(4096);
            builder.HasIndex(entity => entity.DateCreated);
            builder.HasIndex(entity => entity.Kind);
            builder.HasIndex(entity => entity.RelatedOperationId);
        });

        modelBuilder.Entity<MediaOrganizationOperationItem>(builder =>
        {
            builder.ToTable("MediaOrganizationOperationItems");
            builder.HasKey(entity => new { entity.MediaOrganizationOperationId, entity.ItemId });
            builder.Property(entity => entity.BeforeSnapshotJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.AfterSnapshotJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.ExpectedAfterFingerprint).HasMaxLength(128).IsRequired();
            builder.HasIndex(entity => entity.ItemId);
            builder.HasOne(entity => entity.Operation)
                .WithMany(entity => entity.Items)
                .HasForeignKey(entity => entity.MediaOrganizationOperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaOrganizationOperationStructure>(builder =>
        {
            builder.ToTable("MediaOrganizationOperationStructures");
            builder.HasKey(entity => new { entity.MediaOrganizationOperationId, entity.CollectionId });
            builder.Property(entity => entity.SnapshotJson).HasMaxLength(65536).IsRequired();
            builder.Property(entity => entity.ExpectedFingerprint).HasMaxLength(128).IsRequired();
            builder.HasIndex(entity => entity.CollectionId);
            builder.HasOne(entity => entity.Operation)
                .WithMany(entity => entity.Structures)
                .HasForeignKey(entity => entity.MediaOrganizationOperationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MediaOrganizationSuggestionTask>(builder =>
        {
            builder.ToTable("MediaOrganizationSuggestionTasks");
            builder.HasKey(entity => entity.Id);
            builder.HasIndex(entity => new { entity.Status, entity.CompletedAt, entity.Id });
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => entity.DateCreated);
            builder.HasIndex(entity => entity.Status);
        });

        modelBuilder.Entity<MediaOrganizationSuggestionTaskItem>(builder =>
        {
            builder.ToTable("MediaOrganizationSuggestionTaskItems");
            builder.HasKey(entity => new { entity.MediaOrganizationSuggestionTaskId, entity.ItemId });
            builder.Property(entity => entity.ErrorMessage).HasMaxLength(4096);
            builder.HasIndex(entity => entity.ItemId);
            builder.HasIndex(entity => entity.Status);
            builder.HasOne(entity => entity.Task)
                .WithMany(entity => entity.Items)
                .HasForeignKey(entity => entity.MediaOrganizationSuggestionTaskId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.Item)
                .WithMany()
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigurePlaylists(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Playlist>(builder =>
        {
            builder.ToTable("Playlists");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Revision).IsConcurrencyToken();
            builder.Property(entity => entity.Disambiguation).HasMaxLength(1024);
            builder.Property(entity => entity.Name).HasMaxLength(512).IsRequired();
            builder.Property(entity => entity.SortName).HasMaxLength(512);
            builder.Property(entity => entity.Description).HasMaxLength(4096);
            builder.HasIndex(entity => entity.Name);
            builder.HasIndex(entity => entity.SortName);
        });

        modelBuilder.Entity<PlaylistItem>(builder =>
        {
            builder.ToTable("PlaylistItems");
            builder.HasKey(entity => entity.Id);
            builder.Property(entity => entity.Note).HasMaxLength(4096);
            builder.HasIndex(entity => entity.ItemId);
            builder.HasIndex(entity => new { entity.PlaylistId, entity.ItemId }).IsUnique();
            builder.HasIndex(entity => new { entity.PlaylistId, entity.SortOrder }).IsUnique();
            builder.HasOne(entity => entity.Playlist)
                .WithMany(entity => entity.Items)
                .HasForeignKey(entity => entity.PlaylistId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.Item)
                .WithMany()
                .HasForeignKey(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureUserMediaState(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserMediaState>(builder =>
        {
            builder.ToTable("UserMediaStates", table =>
            {
                table.HasCheckConstraint(
                    "CK_UserMediaStates_UserRating",
                    "\"UserRating\" IS NULL OR (\"UserRating\" >= 1 AND \"UserRating\" <= 5)");
                table.HasCheckConstraint(
                    "CK_UserMediaStates_PlayCount",
                    "\"PlayCount\" >= 0");
            });
            builder.HasKey(entity => entity.ItemId);
            builder.HasIndex(entity => entity.IsFavorite);
            builder.HasIndex(entity => entity.LastPlayedAt);
            builder.HasOne(entity => entity.Item)
                .WithOne()
                .HasForeignKey<UserMediaState>(entity => entity.ItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureRelatedVideos(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MediaRelatedVideo>(builder =>
        {
            builder.ToTable("MediaRelatedVideos", table =>
            {
                table.HasCheckConstraint(
                    "CK_MediaRelatedVideos_NoSelfReference",
                    "\"OwnerItemId\" <> \"VideoItemId\"");
                table.HasCheckConstraint(
                    "CK_MediaRelatedVideos_SortOrder",
                    "\"SortOrder\" >= 0");
            });
            builder.HasKey(entity => entity.VideoItemId);
            builder.HasIndex(entity => new { entity.OwnerItemId, entity.Kind, entity.SortOrder });
            builder.HasOne(entity => entity.OwnerItem)
                .WithMany(entity => entity.RelatedVideos)
                .HasForeignKey(entity => entity.OwnerItemId)
                .OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(entity => entity.VideoItem)
                .WithOne(entity => entity.RelatedVideoOwner)
                .HasForeignKey<MediaRelatedVideo>(entity => entity.VideoItemId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private static void ConfigureUserMediaFileState(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UserMediaVersionState>(builder =>
        {
            builder.ToTable("UserMediaVersionStates", table =>
            {
                table.HasCheckConstraint("CK_UserMediaVersionStates_PlayCount", "\"PlayCount\" >= 0");
                table.HasCheckConstraint("CK_UserMediaVersionStates_Position", "\"PlaybackPositionTicks\" IS NULL OR \"PlaybackPositionTicks\" >= 0");
            });
            builder.HasKey(state => state.VersionId);
            builder.HasIndex(state => state.LastPlayedAt);
            builder.HasOne(state => state.Version).WithOne(version => version.UserState)
                .HasForeignKey<UserMediaVersionState>(state => state.VersionId).OnDelete(DeleteBehavior.Cascade);
            builder.HasOne(state => state.Part).WithMany()
                .HasForeignKey(state => new { state.VersionId, state.PartId })
                .HasPrincipalKey(part => new { part.VersionId, part.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<MediaVersion>().Navigation(version => version.UserState).AutoInclude();
        modelBuilder.Entity<UserMediaFileState>(builder =>
        {
            builder.ToTable("UserMediaFileStates");
            builder.HasKey(entity => entity.MediaFileId);
            builder.HasOne(entity => entity.MediaFile)
                .WithOne(entity => entity.UserState)
                .HasForeignKey<UserMediaFileState>(entity => entity.MediaFileId)
                .OnDelete(DeleteBehavior.Cascade);
        });
    }

    private void ApplyAuditTimestamps()
    {
        var now = DateTimeOffset.UtcNow;

        foreach (var entry in ChangeTracker.Entries<ItemPerson>().Where(x => x.State is EntityState.Added or EntityState.Modified))
            entry.Entity.RoleNameKey = NormalizeRoleName(entry.Entity.RoleName);

        foreach (var entry in ChangeTracker.Entries<StorageRoot>().Where(x => x.State is EntityState.Added or EntityState.Modified))
        {
            entry.Entity.Path = FileLocationPreparation.RootPath(entry.Entity.Path);
            entry.Entity.NormalizedPath = OperatingSystem.IsWindows() ? entry.Entity.Path.ToUpperInvariant() : entry.Entity.Path;
        }

        foreach (var entry in ChangeTracker.Entries().Where(x => x.Entity is MediaItem or Playlist or MediaLibrary or StorageRoot))
        {
            var revision = entry.Property("Revision");
            if (entry.State == EntityState.Added) revision.CurrentValue = 1L;
            else if (entry.State == EntityState.Modified)
                revision.CurrentValue = checked((long)revision.OriginalValue! + 1);
        }

        foreach (var entry in ChangeTracker.Entries<MediaItem>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.DateCreated == default)
                {
                    entry.Entity.DateCreated = now;
                }

                entry.Entity.DateLastSaved ??= now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.DateLastSaved = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<MediaFile>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                if (entry.Entity.FileModifiedAt is { } modified)
                    entry.Entity.FileModifiedAt = Services.FileFactPrecision.Normalize(modified);
                if (entry.Entity.FileCreatedAt is { } created)
                    entry.Entity.FileCreatedAt = Services.FileFactPrecision.Normalize(created);
            }
            if (entry.State == EntityState.Added) entry.Entity.ContentRevision = 1;
            else if (entry.State == EntityState.Modified && new[]
                { nameof(MediaFile.FileSize), nameof(MediaFile.FileModifiedAt), nameof(MediaFile.FileCreatedAt), nameof(MediaFile.Hash), nameof(MediaFile.FileIdentity) }
                .Any(name => !Equals(entry.Property(name).OriginalValue, entry.Property(name).CurrentValue)))
                entry.Entity.ContentRevision = checked(entry.Property(x => x.ContentRevision).OriginalValue + 1);
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.FileName = Path.GetFileName(entry.Entity.Path);
                entry.Entity.Extension = string.IsNullOrWhiteSpace(entry.Entity.Extension)
                    ? Path.GetExtension(entry.Entity.Path)
                    : entry.Entity.Extension.Trim();

            }
        }

        foreach (var entry in ChangeTracker.Entries<LinkedImage>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.DateModified = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<ArtworkPlacement>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
                entry.Entity.ModifiedAt = now;
        }

        foreach (var entry in ChangeTracker.Entries<MediaLibraryRoot>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.NormalizedPath = PathNormalizer.Normalize(entry.Entity.Path);
                entry.Entity.DateLastSaved = now;

                if (entry.State == EntityState.Added && entry.Entity.DateCreated == default)
                {
                    entry.Entity.DateCreated = now;
                }
            }
        }

        foreach (var entry in ChangeTracker.Entries<MediaLibrary>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.DateCreated == default)
                {
                    entry.Entity.DateCreated = now;
                }

                entry.Entity.DateLastSaved ??= now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.DateLastSaved = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<Playlist>())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity.DateCreated == default)
                {
                    entry.Entity.DateCreated = now;
                }

                entry.Entity.DateLastSaved ??= now;
            }
            else if (entry.State == EntityState.Modified)
            {
                entry.Entity.DateLastSaved = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<PlaylistItem>())
        {
            if (entry.State == EntityState.Added && entry.Entity.DateAdded == default)
            {
                entry.Entity.DateAdded = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<UserMediaState>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.PlayCount = Math.Max(0, entry.Entity.PlayCount);
                entry.Entity.DateModified = now;
            }
        }

        foreach (var entry in ChangeTracker.Entries<UserMediaFileState>().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
            entry.Entity.DateModified = now;

        foreach (var entry in ChangeTracker.Entries<UserMediaVersionState>())
        {
            if (entry.State is EntityState.Added or EntityState.Modified)
            {
                entry.Entity.PlayCount = Math.Max(0, entry.Entity.PlayCount);
                entry.Entity.PlaybackPositionTicks = entry.Entity.PlaybackPositionTicks is { } ticks
                    ? Math.Max(0L, ticks)
                    : null;
                entry.Entity.DateModified = now;
            }
        }
    }

    private Guid[] FormerDefaultVersionIds() => ChangeTracker.Entries<MediaVersion>()
        .Where(x => x.Property(p => p.IsDefault).OriginalValue &&
            (x.State == EntityState.Deleted || (x.State == EntityState.Modified && !x.Entity.IsDefault)))
        .Select(x => x.Entity.Id).ToArray();

    private void ClearFormerDefaultVersions()
    {
        foreach (var id in FormerDefaultVersionIds())
            Database.ExecuteSqlInterpolated($"UPDATE MediaVersions SET IsDefault = 0 WHERE Id = {id}");
    }

    private async Task ClearFormerDefaultVersionsAsync(CancellationToken token)
    {
        foreach (var id in FormerDefaultVersionIds())
            await Database.ExecuteSqlInterpolatedAsync($"UPDATE MediaVersions SET IsDefault = 0 WHERE Id = {id}", token);
    }

    internal static string NormalizeRoleName(string? value) =>
        (value ?? string.Empty).Trim().Normalize().ToUpperInvariant();

}
