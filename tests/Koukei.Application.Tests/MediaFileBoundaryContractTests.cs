using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Application.Tests;

public sealed class MediaFileBoundaryContractTests
{
    private static readonly string[] FileOperationNames =
    [
        nameof(IMediaFileBus.GetPlaybackItemsByPathsAsync),
        nameof(IMediaFileBus.GetByPathAsync),
        nameof(IMediaFileBus.SearchFilesAsync),
        nameof(IMediaFileBus.RegisterDiscoveredFileAsync),
        nameof(IMediaFileBus.SetFileProbeStatusAsync),
        nameof(IMediaFileBus.CompleteDiscoveredFileAsync),
        nameof(IMediaFileBus.ImportFileAsync),
        nameof(IMediaFileBus.ImportFilesAsync),
        nameof(IMediaFileBus.AttachFileAsync),
        nameof(IMediaFileBus.DetachFileAsync),
        nameof(IMediaFileBus.SetDefaultVersionAsync),
        nameof(IMediaFileBus.RegisterFileAsync),
        nameof(IMediaFileBus.SetThumbnailFileAsync),
        nameof(IMediaFileBus.GetImportedPathsAsync),
        nameof(IMediaFileBus.RefreshFileFactsAsync)
    ];

    [Fact]
    public void Semantic_media_bus_does_not_expose_file_inventory_operations()
    {
        var semanticOperations = typeof(IMediaLibraryBus).GetMethods()
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);
        var fileOperations = typeof(IMediaFileBus).GetMethods()
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain(FileOperationNames, semanticOperations.Contains);
        Assert.All(FileOperationNames, operation => Assert.Contains(operation, fileOperations));
        Assert.DoesNotContain("PathExistsAsync", fileOperations);
        Assert.DoesNotContain("ClearThumbnailPathsUnderAsync", semanticOperations);
        Assert.DoesNotContain("SetThumbnailAsync", semanticOperations);
        Assert.DoesNotContain("ImportOneAsync", semanticOperations);
        Assert.DoesNotContain("ImportAsync", semanticOperations);
        Assert.Equal([typeof(IMediaLibraryBus)], typeof(MediaLibraryBus).GetInterfaces());
        Assert.Equal([typeof(IMediaFileBus)], typeof(MediaFileBus).GetInterfaces());
    }

    [Fact]
    public void Import_contract_separates_media_draft_from_file_probe_facts()
    {
        Assert.Equal(
            [
                nameof(MediaImportRequest.ArtworkFiles),
                nameof(MediaImportRequest.ExistingAlbumId),
                nameof(MediaImportRequest.File),
                nameof(MediaImportRequest.Media),
                nameof(MediaImportRequest.NewAlbumDraftId),
                nameof(MediaImportRequest.NewAlbumName)
            ],
            typeof(MediaImportRequest).GetProperties().Select(property => property.Name).Order().ToArray());

        var mediaProperties = typeof(MediaItemDraft).GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        var fileProperties = typeof(MediaFileProbeResult).GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        var artworkProperties = typeof(MediaArtworkFileProbeResult).GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);
        var attachmentProperties = typeof(MediaAttachmentFileProbeResult).GetProperties()
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain("Path", mediaProperties);
        Assert.DoesNotContain("ThumbnailPath", mediaProperties);
        Assert.DoesNotContain("FileSize", mediaProperties);
        Assert.DoesNotContain("LastModified", mediaProperties);
        Assert.DoesNotContain("Name", fileProperties);
        Assert.DoesNotContain("Category", fileProperties);
        Assert.DoesNotContain("Artist", fileProperties);
        Assert.DoesNotContain("Album", fileProperties);
        Assert.DoesNotContain("ThumbnailPath", fileProperties);
        Assert.DoesNotContain("LinkedFilePath", fileProperties);
        Assert.Contains("Attachments", fileProperties);
        Assert.Equal(
            ["Index", "IsDerived", "Kind", "Path"],
            artworkProperties.Order().ToArray());
        Assert.Equal(
            ["FileCreatedAt", "FileSize", "Hash", "LastModified", "Path", "Role"],
            attachmentProperties.Order().ToArray());
        Assert.DoesNotContain(
            "LinkedFilePath",
            typeof(MediaItemDetail).GetProperties().Select(property => property.Name));

        foreach (var readModel in new[]
                 {
                     typeof(MediaLibraryPlaybackItem),
                     typeof(MediaLibraryItem),
                     typeof(PlaylistMediaItem)
                 })
        {
            var properties = readModel.GetProperties()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);
            Assert.DoesNotContain("LinkedFilePath", properties);
            Assert.Contains("Attachments", properties);
        }

        Assert.Equal(
            ["AttachmentLinkId", "Availability", "FileSize", "Id", "LastModified", "OwnerFileId", "Path", "Role"],
            typeof(MediaFileAttachment).GetProperties()
                .Select(property => property.Name)
                .Order()
                .ToArray());
    }

    [Fact]
    public void Bus_implementations_are_not_part_of_the_public_application_contract()
    {
        var exportedNames = typeof(IMediaLibraryBus).Assembly
            .GetExportedTypes()
            .Select(type => type.Name)
            .ToHashSet(StringComparer.Ordinal);
        var implementationNames = new[]
        {
            "KoukeiDataGateway",
            "MediaAttentionBus",
            "MediaCollectionBus",
            "MediaFileBus",
            "MediaLibraryBus",
            "MediaOrganizationBus",
            "MediaOrganizationSuggestionQueueBus",
            "MetadataRefreshWorkflowBus",
            "MetadataScraperBus",
            "PlaylistBus",
            "DataMetadataHttpCache"
        };

        Assert.DoesNotContain(implementationNames, exportedNames.Contains);
        Assert.Contains(nameof(IMediaLibraryBus), exportedNames);
        Assert.Contains(nameof(IMediaFileBus), exportedNames);
        Assert.Contains(nameof(IMetadataRefreshWorkflowBus), exportedNames);
    }
}
