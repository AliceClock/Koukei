using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Metadata.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koukei.Application;

public static class KoukeiApplicationServiceCollectionExtensions
{
    public static IServiceCollection AddKoukeiApplication(this IServiceCollection services, ApplicationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var context = options.CreateContext();
        Directory.CreateDirectory(context.AssetsDirectory);
        Directory.CreateDirectory(context.CacheDirectory);
        services.AddSingleton(options);
        services.AddSingleton(context);
        services.AddKoukeiApplication(context.DatabasePath);
        services.AddScoped(p => new KoukeiDbContext(p.GetRequiredService<Microsoft.EntityFrameworkCore.DbContextOptions<KoukeiDbContext>>()) { AssetsDirectory = context.AssetsDirectory });
        services.AddKoukeiDerivedCache(context.CacheDirectory);
        services.TryAddSingleton<Workspaces.MediaOrganizationSuggestionCoordinator>();
        services.TryAddSingleton<Workspaces.IMediaOrganizationSuggestionCoordinator>(p => p.GetRequiredService<Workspaces.MediaOrganizationSuggestionCoordinator>());
        services.TryAddSingleton<Workspaces.MetadataRefreshCoordinator>();
        services.TryAddSingleton<Workspaces.IMetadataRefreshCoordinator>(p => p.GetRequiredService<Workspaces.MetadataRefreshCoordinator>());
        services.TryAddSingleton<IMetadataRefreshController>(p => p.GetRequiredService<Workspaces.MetadataRefreshCoordinator>());
        services.TryAddSingleton<ILibraryRuntime, LibraryRuntime>();
        return services;
    }
    public static IServiceCollection AddKoukeiDerivedCache(this IServiceCollection services, string cacheDirectory)
    {
        services.AddSingleton(new Koukei.Data.Services.DerivedCacheMaintenanceService(cacheDirectory));
        services.AddSingleton<IDerivedCacheMaintenanceBus, DerivedCacheMaintenanceBus>();
        services.AddScoped<IDerivedCacheKeyBus, DerivedCacheKeyBus>();
        services.AddSingleton<IDataMaintenanceBus, DataMaintenanceBus>();
        return services;
    }

    public static IServiceCollection AddKoukeiApplication(this IServiceCollection services, string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        services.AddKoukeiData(databasePath);
        services.TryAddSingleton<Koukei.Metadata.Local.NfoMetadataWriter>();
        services.AddScoped<LocalMetadataExportBus>();
        services.AddScoped<ILocalMetadataExportBus>(provider => provider.GetRequiredService<LocalMetadataExportBus>());
        services.AddScoped<IKoukeiDataGateway, KoukeiDataGateway>();
        services.AddScoped<IDatabaseArchiveBus, DatabaseArchiveBus>();
        services.AddScoped<IMediaCollectionBus, MediaCollectionBus>();
        services.AddScoped<IMediaLifecycleBus, MediaLifecycleBus>();
        services.AddScoped<IAudioLyricsPreferencesBus, AudioLyricsPreferencesBus>();
        services.TryAddSingleton<MediaContentChangeNotifier>();
        services.AddScoped<IMediaCreditsBus, MediaCreditsBus>();
        services.AddScoped<IMediaCreditAssociationBus, MediaCreditAssociationBus>();
        services.AddScoped<IMediaRelationsBus, MediaRelationsBus>();
        services.AddScoped<ILibraryMembershipBus, LibraryMembershipBus>();
        services.AddScoped<ICreditMetadataBus, CreditMetadataBus>();
        services.AddScoped<IArtworkMaintenanceBus, ArtworkMaintenanceBus>();
        services.AddScoped<IDataRetentionBus, DataRetentionBus>();
        services.AddScoped<IMediaAttentionBus, MediaAttentionBus>();
        services.AddScoped<IMediaLibraryBus, MediaLibraryBus>();
        services.AddScoped<IMediaFileBus, MediaFileBus>();
        services.AddScoped<IFolderScanBus, FolderScanBus>();
        services.AddScoped<IStorageLocationBus, StorageLocationBus>();
        services.AddScoped<ProbeArtworkPreparation>();
        services.AddScoped<IMediaImportBus, MediaImportBus>();
        services.AddScoped<Workspaces.IMediaManagementService, Workspaces.MediaManagementService>();
        services.AddScoped<IMediaOrganizationBus, MediaOrganizationBus>();
        services.AddScoped<IMediaOrganizationSuggestionQueueBus, MediaOrganizationSuggestionQueueBus>();
        services.AddScoped<IMetadataScraperBus, MetadataScraperBus>();
        services.AddScoped<IMetadataRefreshWorkflowBus, MetadataRefreshWorkflowBus>();
        services.AddScoped<IPlaylistBus, PlaylistBus>();
        services.TryAddSingleton<IMetadataHttpCache, DataMetadataHttpCache>();
        services.TryAddSingleton<IMediaOrganizationSuggestionEngine, MediaOrganizationSuggestionEngine>();

        return services;
    }
}
