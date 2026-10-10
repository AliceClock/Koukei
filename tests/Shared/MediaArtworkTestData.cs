using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Enums;

namespace Koukei.Tests.Shared;

internal static class MediaArtworkTestData
{
    public static Koukei.Data.Entities.MediaArtwork Media(string path, LinkedImageType type) => new()
    {
        ImageType = type, Asset = new ArtworkAsset
        {
            RelativePath = "Images/" + Path.GetFileName(path), ContentType = "image/png", FileSize = 12,
            ContentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path))).ToLowerInvariant()
        }
    };
    public static PersonArtwork Person(string path, LinkedImageType type = LinkedImageType.Primary) => new()
    {
        ImageType = type, Asset = new ArtworkAsset
        {
            RelativePath = "Images/" + Path.GetFileName(path), ContentType = "image/png", FileSize = 12,
            ContentHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path))).ToLowerInvariant()
        }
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
        return Link(file, imageType, imageIndex);
    }

    public static LinkedImage Link(
        MediaFile file,
        LinkedImageType imageType = LinkedImageType.Thumb,
        int imageIndex = 0) => new()
        {
            ImageType = imageType,
            ImageIndex = imageIndex,
            MediaFile = file,
            MediaFileId = file.Id,
            SourceKind = MetadataImageSourceKind.LocalFile
        };

    public static LinkedImage Link(
        Guid mediaFileId,
        LinkedImageType imageType = LinkedImageType.Thumb,
        int imageIndex = 0) => new()
        {
            ImageType = imageType,
            ImageIndex = imageIndex,
            MediaFileId = mediaFileId,
            SourceKind = MetadataImageSourceKind.LocalFile
        };
}
