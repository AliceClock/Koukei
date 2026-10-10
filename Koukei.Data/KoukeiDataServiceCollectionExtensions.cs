using Koukei.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.Data;

internal static class KoukeiDataServiceCollectionExtensions
{
    public static IServiceCollection AddKoukeiData(this IServiceCollection services, string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        return services.AddKoukeiData(options => options.DatabasePath = databasePath);
    }

    public static IServiceCollection AddKoukeiData(
        this IServiceCollection services,
        Action<KoukeiDataOptions> configureOptions)
    {
        ArgumentNullException.ThrowIfNull(configureOptions);

        var koukeiOptions = new KoukeiDataOptions();
        configureOptions(koukeiOptions);
        ArgumentException.ThrowIfNullOrWhiteSpace(koukeiOptions.DatabasePath);
        KoukeiDatabase.EnsureDatabaseDirectory(koukeiOptions.DatabasePath);

        services.AddSingleton(koukeiOptions);

        services.AddDbContext<KoukeiDbContext>(options =>
            options.UseSqlite(KoukeiDatabase.CreateSqliteConnectionString(koukeiOptions.DatabasePath)));

        services.AddScoped<KoukeiDatabaseInitializer>();
        services.AddScoped<DatabaseArchiveService>();
        services.AddScoped<MediaCollectionService>();
        services.AddScoped<MediaHierarchyStore>();
        services.AddScoped<MediaRelationStore>();
        services.AddScoped<LibraryMembershipStore>();
        services.AddScoped<MediaDeletionService>();
        services.AddScoped<MediaCreditsService>();
        services.AddScoped<MediaCreditAssociationStore>();
        services.AddScoped<CreditMetadataStore>();
        services.AddScoped<ArtworkAssetStore>();
        services.AddScoped<DerivedCacheSourceStore>();
        services.AddScoped<ArtworkMaintenanceService>();
        services.AddScoped<DataRetentionService>();
        services.AddScoped<MediaLibraryService>();
        services.AddScoped<MediaFileService>();
        services.AddScoped<StorageLocationStore>();
        services.AddScoped<FileAvailabilityStore>();
        services.AddScoped<FileAttachmentStore>();
        services.AddScoped<MediaImportService>();
        services.AddScoped<MediaRelatedVideoService>();
        services.AddScoped<MediaOrganizationService>();
        services.AddScoped<MediaOrganizationSuggestionTaskQueue>();
        services.AddScoped<MetadataStore>();
        services.AddScoped<MediaNfoExportStore>();
        services.AddScoped<PlaylistService>();
        services.AddScoped<UserMediaStateService>();
        services.AddScoped<AudioLyricsPreferenceStore>();
        return services;
    }
}
