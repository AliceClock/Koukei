using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Core.Tests.Infrastructure;

internal static class MediaArtworkTestData
{
    public static PersonArtwork Person(string path, LinkedImageType type = LinkedImageType.Primary) =>
        new() { Asset = Asset(path), ImageType = type };
    public static StudioArtwork Studio(string path, LinkedImageType type = LinkedImageType.Logo) =>
        new() { Asset = Asset(path), ImageType = type };
    private static ArtworkAsset Asset(string path) => new()
    {
        RelativePath = "Images/" + Path.GetFileName(path), ContentType = "image/png", FileSize = 12,
        ContentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path))).ToLowerInvariant()
    };
    public static LinkedImage Create(
        string path,
        LinkedImageType imageType = LinkedImageType.Thumb,
        int imageIndex = 0)
    {
        var file = new MediaFile
        {
            
            Path = Path.GetFullPath(path),
            
            FileName = Path.GetFileName(path),
            Extension = Path.GetExtension(path),
            Availability = MediaFileAvailability.Unmanaged
        };
        return new LinkedImage
        {
            ImageType = imageType,
            ImageIndex = imageIndex,
            MediaFile = file,
            MediaFileId = file.Id,
            SourceKind = MetadataImageSourceKind.LocalFile
        };
    }
}
