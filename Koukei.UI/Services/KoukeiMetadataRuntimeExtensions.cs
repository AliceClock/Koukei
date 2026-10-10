using System;
using System.IO;
using System.Net.Http;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Providers;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Koukei.UI.Services;

public static class KoukeiMetadataRuntimeExtensions
{
    public static IServiceCollection AddKoukeiMetadataRuntime(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<WindowsMetadataCredentialManager>();
        services.AddSingleton<IMetadataCredentialManager>(serviceProvider =>
            serviceProvider.GetRequiredService<WindowsMetadataCredentialManager>());
        services.AddSingleton<IMetadataCredentialProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<WindowsMetadataCredentialManager>());

        // AddKoukeiApplication registers the durable database-backed cache. Keep the
        // in-memory implementation only as a standalone-host fallback.
        services.TryAddSingleton<IMetadataHttpCache, MemoryMetadataHttpCache>();
        services.AddSingleton(serviceProvider => new ProviderJsonClient(
            CreateProviderClient(),
            serviceProvider.GetRequiredService<IMetadataHttpCache>()));
        services.AddSingleton(serviceProvider => new TmdbMetadataProvider(
            serviceProvider.GetRequiredService<ProviderJsonClient>(),
            serviceProvider.GetRequiredService<IMetadataCredentialProvider>()));
        services.AddSingleton(serviceProvider =>
        {
            var limiter = new FixedIntervalProviderRateLimiter(TimeSpan.FromSeconds(1));
            var client = new ProviderJsonClient(
                CreateProviderClient(),
                serviceProvider.GetRequiredService<IMetadataHttpCache>(),
                limiter);
            return new MusicBrainzMetadataProvider(
                client,
                new MusicBrainzProviderOptions(
                    "Koukei/1.0 (+https://github.com/DaSameVy/Koukei)"));
        });
        services.AddSingleton(serviceProvider => new CoverArtArchiveImageProvider(
            serviceProvider.GetRequiredService<ProviderJsonClient>()));
        services.AddSingleton(serviceProvider => new GoogleBooksMetadataProvider(
            serviceProvider.GetRequiredService<ProviderJsonClient>(),
            serviceProvider.GetRequiredService<IMetadataCredentialProvider>()));
        services.AddSingleton<NfoMetadataProvider>();

        services.AddSingleton<IMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<NfoMetadataProvider>());
        services.AddSingleton<IMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<TmdbMetadataProvider>());
        services.AddSingleton<IMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<MusicBrainzMetadataProvider>());
        services.AddSingleton<IMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<CoverArtArchiveImageProvider>());
        services.AddSingleton<IMetadataProvider>(serviceProvider =>
            serviceProvider.GetRequiredService<GoogleBooksMetadataProvider>());

        services.AddSingleton<MetadataProviderRegistry>();
        services.AddSingleton<ICreditMetadataProvider>(serviceProvider => serviceProvider.GetRequiredService<TmdbMetadataProvider>());
        services.AddSingleton<ICreditMetadataProvider>(serviceProvider => serviceProvider.GetRequiredService<MusicBrainzMetadataProvider>());
        services.AddSingleton<MetadataCandidateScorer>();
        services.AddSingleton<MetadataMergePlanner>();
        services.AddSingleton<LocalImageDiscovery>();
        services.AddSingleton<NfoMetadataWriter>();
        services.AddSingleton<IMetadataImageStore>(provider => new MetadataImageStore(
            CreateImageClient(),
            Path.Combine(provider.GetRequiredService<Koukei.Application.LibraryContext>().AssetsDirectory, "Images")));
        services.AddSingleton<MetadataRefreshCoordinator>();
        services.AddSingleton<IMetadataRefreshCoordinator>(serviceProvider =>
            serviceProvider.GetRequiredService<MetadataRefreshCoordinator>());
        services.AddSingleton<Koukei.Application.Services.IMetadataRefreshController>(serviceProvider =>
            serviceProvider.GetRequiredService<MetadataRefreshCoordinator>());

        return services;
    }

    private static HttpClient CreateProviderClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Koukei/1.0 (+https://github.com/DaSameVy/Koukei)");
        return client;
    }

    private static HttpClient CreateImageClient()
    {
        var handler = new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = System.Net.DecompressionMethods.GZip |
                                     System.Net.DecompressionMethods.Deflate |
                                     System.Net.DecompressionMethods.Brotli
        };
        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Koukei/1.0 (+https://github.com/DaSameVy/Koukei)");
        return client;
    }
}
