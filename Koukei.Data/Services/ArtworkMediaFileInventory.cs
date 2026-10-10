using Koukei.Data.Entities;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>
/// Creates or reuses unassigned artwork files. LinkedImage owns the semantic
/// placement; the physical file remains a shareable inventory fact.
/// </summary>
internal static class ArtworkMediaFileInventory
{
    public static MediaFile Create(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path.Trim());
        var file = new MediaFile
        {
            Path = fullPath,
            
            FileName = Path.GetFileName(fullPath),
            Extension = Path.GetExtension(fullPath),
            SourceType = SourceType.FileSystem,
            Availability = File.Exists(fullPath)
                ? MediaFileAvailability.Available
                : MediaFileAvailability.Unmanaged
        };
        RefreshFileFacts(file);
        return file;
    }

    internal static async Task<MediaFile> ResolvePreparedAsync(KoukeiDbContext context, ArtworkFileObservation observation,
        CancellationToken cancellationToken = default)
    {
        var candidate = observation.CreateFile();
        var file = context.ChangeTracker.Entries<MediaFile>()
            .Where(entry => entry.State != EntityState.Deleted)
            .Select(entry => entry.Entity)
            .FirstOrDefault(existing => existing.NormalizedPath == candidate.NormalizedPath)
            ?? await FileLocationLookup.Files(context, [candidate.NormalizedPath]).FirstOrDefaultAsync(cancellationToken);
        if (file is null)
        {
            context.MediaFiles.Add(candidate);
            return candidate;
        }

        file.Path = candidate.Path;
        
        file.FileName = candidate.FileName;
        file.Extension = candidate.Extension;
        if (file.Availability != MediaFileAvailability.Excluded)
        {
            file.Availability = candidate.Availability;
        }
        if (candidate.FileSize is not null) file.FileSize = candidate.FileSize;
        if (candidate.FileCreatedAt is not null) file.FileCreatedAt = candidate.FileCreatedAt;
        if (candidate.FileModifiedAt is not null) file.FileModifiedAt = candidate.FileModifiedAt;
        return file;
    }

    private static void RefreshFileFacts(MediaFile file)
    {
        try
        {
            var info = new FileInfo(file.Path);
            if (!info.Exists)
            {
                return;
            }

            file.FileSize = info.Length;
            file.FileCreatedAt = new DateTimeOffset(info.CreationTimeUtc);
            file.FileModifiedAt = new DateTimeOffset(info.LastWriteTimeUtc);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Inventory can retain an artwork path even when facts cannot be read yet.
        }
    }
}

/// <summary>Frozen physical facts; applying these values never touches the filesystem.</summary>
internal sealed record ArtworkFileObservation(string Path, MediaFileAvailability Availability, long? FileSize,
    DateTimeOffset? CreatedAt, DateTimeOffset? ModifiedAt)
{
    internal static ArtworkFileObservation WithoutFacts(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new(System.IO.Path.GetFullPath(path.Trim()), MediaFileAvailability.Unmanaged, null, null, null);
    }

    internal static ArtworkFileObservation FromFile(MediaFile file) =>
        new(file.Path, file.Availability, file.FileSize, file.FileCreatedAt, file.FileModifiedAt);

    internal static ArtworkFileObservation Capture(string path)
    {
        var file = ArtworkMediaFileInventory.Create(path);
        return new(file.Path, file.Availability, file.FileSize, file.FileCreatedAt, file.FileModifiedAt);
    }

    internal MediaFile CreateFile() => new()
    {
        Path = Path, FileName = System.IO.Path.GetFileName(Path), Extension = System.IO.Path.GetExtension(Path),
        SourceType = SourceType.FileSystem, Availability = Availability, FileSize = FileSize,
        FileCreatedAt = CreatedAt, FileModifiedAt = ModifiedAt
    };
}
