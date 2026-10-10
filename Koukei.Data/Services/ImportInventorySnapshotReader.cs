using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Read inside the caller's snapshot transaction; owns no transaction or file-system IO.</summary>
internal static class ImportInventorySnapshotReader
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static string Fingerprint<T>(T value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions))));

    public static async Task<string> ReadAsync(KoukeiDbContext context, IEnumerable<string> paths,
        IEnumerable<Guid> discoveryRoots, IEnumerable<Guid> discoveryLibraries, CancellationToken token)
    {
        var requestedPaths = paths.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        var fingerprints = new SortedDictionary<Guid, string>();
        var rootIds = discoveryRoots.ToHashSet();
        var libraryIds = discoveryLibraries.ToHashSet();
        foreach (var batch in requestedPaths.Chunk(400))
        {
            var rows = await FileLocationLookup.Files(context, batch).AsNoTracking().AsSplitQuery()
                .TagWith("Koukei import: preview inventory")
                .Select(file => new
                {
                    file.Id, file.ContentRevision, file.StorageRootId, file.RelativePath, file.NormalizedRelativePath,
                    StorageRevision = file.StorageRoot.Revision, StoragePath = file.StorageRoot.NormalizedPath,
                    file.Availability, file.MissingSince, file.FileSize, file.FileModifiedAt,
                    file.FileCreatedAt, file.FileIdentity, file.Hash, file.Container, file.MimeType,
                    file.ProbeStatus, file.ProbeErrorCode,
                    ProbeSnapshot = file.MetadataSnapshot == null ? null : file.MetadataSnapshot.PayloadJson,
                    ProbeSnapshotVersion = file.MetadataSnapshot == null ? (int?)null : file.MetadataSnapshot.SchemaVersion,
                    DiscoveryRoot = file.Discovery == null ? (Guid?)null : file.Discovery.RootId,
                    DiscoveryLibrary = file.Discovery == null ? (Guid?)null : file.Discovery.LibraryId,
                    Owners = file.VersionParts.OrderBy(x => x.Id).Select(x => new { x.Id, x.VersionId, x.Version.ItemId, x.SortOrder }).ToList(),
                    IncomingAttachments = file.AttachedToFiles.OrderBy(x => x.Id).Select(x => new
                    {
                        x.Id, x.OwnerFileId, x.Role, x.SortOrder, x.OwnerFile.ContentRevision,
                        x.OwnerFile.StorageRootId, x.OwnerFile.NormalizedRelativePath, x.OwnerFile.Availability,
                        RootRevision = x.OwnerFile.StorageRoot.Revision, RootPath = x.OwnerFile.StorageRoot.NormalizedPath
                    }).ToList(),
                    Documents = file.MetadataDocuments.OrderBy(x => x.ItemId).Select(x => new { x.ItemId, x.FileId }).ToList(),
                    Images = file.LinkedImages.OrderBy(x => x.Id).Select(x => new
                        { x.Id, x.ItemId, x.PersonId, x.StudioId, x.ImageType, x.ImageIndex }).ToList(),
                    Attachments = file.AttachmentLinks.OrderBy(x => x.Id).Select(x => new
                    {
                        x.Id, x.AttachmentFileId, x.Role, x.SortOrder,
                        x.AttachmentFile.ContentRevision, x.AttachmentFile.StorageRootId,
                        x.AttachmentFile.NormalizedRelativePath, x.AttachmentFile.Availability,
                        RootRevision = x.AttachmentFile.StorageRoot.Revision,
                        RootPath = x.AttachmentFile.StorageRoot.NormalizedPath
                    }).ToList()
                }).ToListAsync(token);
            foreach (var row in rows)
            {
                fingerprints.Add(row.Id, Fingerprint(row));
                if (row.DiscoveryRoot is { } root) rootIds.Add(root);
                if (row.DiscoveryLibrary is { } library) libraryIds.Add(library);
            }
        }
        var roots = new SortedDictionary<Guid, string>();
        foreach (var batch in rootIds.Chunk(400))
        {
            var rows = await context.MediaLibraryRoots.AsNoTracking().Where(x => batch.Contains(x.Id))
                .Select(x => new { x.Id, x.MediaLibraryId, x.NormalizedPath, x.SourceType, x.IsEnabled, x.IncludeSubdirectories }).ToListAsync(token);
            foreach (var row in rows) { roots.Add(row.Id, Fingerprint(row)); libraryIds.Add(row.MediaLibraryId); }
        }
        var libraries = new SortedDictionary<Guid, string>();
        foreach (var batch in libraryIds.Chunk(400))
        {
            var rows = await context.MediaLibraries.AsNoTracking().Where(x => batch.Contains(x.Id))
                .Select(x => new { x.Id, x.Revision, x.ItemKind }).ToListAsync(token);
            foreach (var row in rows) libraries.Add(row.Id, Fingerprint(row));
        }
        return Fingerprint(new { RequestedPaths = requestedPaths, Files = fingerprints, Roots = roots, Libraries = libraries });
    }
}
