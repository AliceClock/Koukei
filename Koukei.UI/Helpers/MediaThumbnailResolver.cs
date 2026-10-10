using Koukei.Audio;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Helpers;

internal static class MediaThumbnailResolver
{
    private static long _nextMaintenanceTicks;

    internal static string? RecordCacheUse(string? path)
    {
        if (path is null) return null;
        var maintenance = App.Services?.GetService<IDerivedCacheMaintenanceBus>();
        if (maintenance is null) return path;
        _ = Task.Run(async () =>
        {
            try
            {
                await maintenance.RecordAccessAsync(path);
                var now = DateTime.UtcNow.Ticks;
                var scheduled = Interlocked.Read(ref _nextMaintenanceTicks);
                if (now >= scheduled && Interlocked.CompareExchange(ref _nextMaintenanceTicks,
                        now + TimeSpan.FromMinutes(10).Ticks, scheduled) == scheduled)
                    await maintenance.TrimAsync();
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"Derived cache maintenance failed: {exception.Message}");
            }
        });
        return path;
    }

    internal static async Task<string> GetCacheStemAsync(string sourcePath, DerivedCacheRecipe recipe, CancellationToken token = default)
    {
        using var scope = App.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IDerivedCacheKeyBus>().GetFileStemAsync(sourcePath, recipe, token);
    }

    private static Task<string> GetAudioStemAsync(string sourcePath, CancellationToken token) =>
        GetCacheStemAsync(sourcePath, new("ffmpeg-embedded-art", 1, "embedded-audio", 0, 0), token);

    public static async Task<bool> IsCurrentAudioThumbnailAsync(string sourcePath, string? thumbnailPath, CancellationToken token = default) =>
        !string.IsNullOrWhiteSpace(thumbnailPath) && string.Equals(Path.ChangeExtension(thumbnailPath, null),
            await GetAudioStemAsync(sourcePath, token), StringComparison.OrdinalIgnoreCase);

    public static async Task<string> GetAudioMissingMarkerPathAsync(string sourcePath, CancellationToken token = default) =>
        (await GetAudioStemAsync(sourcePath, token)) + ".none";

    public static async Task<string?> ResolveOrCreateAsync(
        MediaLibraryItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrWhiteSpace(item.Path) || !File.Exists(item.Path))
        {
            return null;
        }

        if (item.Kind == MediaLibraryItemKind.Video)
        {
            var expectedPath = await VideoThumbnailCache.GetPathAsync(item.Path, cancellationToken);
            if (string.Equals(item.ThumbnailPath, expectedPath, StringComparison.OrdinalIgnoreCase) &&
                File.Exists(expectedPath))
            {
                return RecordCacheUse(expectedPath);
            }

            return await TryCreateVideoAsync(item.Path, cancellationToken);
        }

        if (item.Kind == MediaLibraryItemKind.Audio)
        {
            if (await IsCurrentAudioThumbnailAsync(item.Path, item.ThumbnailPath, cancellationToken) &&
                File.Exists(item.ThumbnailPath))
            {
                return RecordCacheUse(item.ThumbnailPath);
            }

            return await TryCreateAudioAsync(item.Path, metadata: null, cancellationToken);
        }

        return !string.IsNullOrWhiteSpace(item.ThumbnailPath) &&
            File.Exists(item.ThumbnailPath)
                ? item.ThumbnailPath
                : null;
    }

    public static async Task<string?> TryCreateVideoAsync(
        string? sourcePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) ||
            !File.Exists(sourcePath) ||
            App.Services is null)
        {
            return null;
        }

        var thumbnailService = App.Services.GetService<IVideoThumbnailService>();
        if (thumbnailService is null)
        {
            return null;
        }

        try
        {
            var outputPath = await VideoThumbnailCache.GetPathAsync(sourcePath, cancellationToken);
            return RecordCacheUse(await App.Services.GetRequiredService<IDerivedCacheMaintenanceBus>().GenerateAsync(
                outputPath, (stagedPath, token) => thumbnailService.CreateVideoThumbnailAsync(sourcePath, stagedPath, token),
                cancellationToken));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to create video thumbnail for '{sourcePath}': {ex.Message}");
            return null;
        }
    }

    public static async Task<string?> TryCreateAudioAsync(
        string? sourcePath,
        AudioFileMetadata? metadata,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) ||
            !File.Exists(sourcePath) ||
            App.Services is null)
        {
            return null;
        }

        try
        {
            var cacheStem = await GetAudioStemAsync(sourcePath, cancellationToken);
            var missingMarkerPath = cacheStem + ".none";
            if (metadata is null && File.Exists(missingMarkerPath) &&
                File.GetLastWriteTimeUtc(missingMarkerPath) > DateTime.UtcNow.AddHours(-24))
            {
                return null;
            }

            if (metadata is null)
            {
                foreach (var extension in new[] { ".png", ".jpg", ".gif", ".bmp", ".webp" })
                {
                    var cachedPath = cacheStem + extension;
                    if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 0) return RecordCacheUse(cachedPath);
                }
            }

            metadata ??= await App.Services
                .GetRequiredService<IAudioMetadataService>()
                .GetMetadataAsync(sourcePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var cache = App.Services.GetRequiredService<IDerivedCacheMaintenanceBus>();
            if (metadata.AlbumArt is not { Length: > 0 } albumArt)
            {
                await cache.PublishAsync(missingMarkerPath, ReadOnlyMemory<byte>.Empty, cancellationToken);
                return null;
            }

            var outputPath = cacheStem + GetAlbumArtFileExtension(albumArt);
            await cache.PublishAsync(outputPath, albumArt, cancellationToken);

            return RecordCacheUse(outputPath);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to create audio thumbnail for '{sourcePath}': {ex.Message}");
            return null;
        }
    }

    public static Task<string?> TryCreateAudioFromPlaybackMetadataAsync(
        string? sourcePath,
        AudioMediaMetadata metadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return TryCreateAudioAsync(
            sourcePath,
            new AudioFileMetadata(
                metadata.FilePath,
                metadata.Title,
                metadata.Artist,
                metadata.Album,
                Duration: null,
                FormatName: null,
                CodecName: null,
                ChannelCount: null,
                SampleRate: null,
                BitsPerSample: null,
                BitRate: null,
                AlbumArt: metadata.AlbumArt,
                Lyrics: metadata.Lyrics),
            cancellationToken);
    }

    private static string GetAlbumArtFileExtension(ReadOnlySpan<byte> albumArt)
    {
        if (albumArt.Length >= 8 &&
            albumArt[0] == 0x89 &&
            albumArt[1] == 0x50 &&
            albumArt[2] == 0x4E &&
            albumArt[3] == 0x47)
        {
            return ".png";
        }

        if (albumArt.Length >= 3 &&
            albumArt[0] == 0xFF &&
            albumArt[1] == 0xD8 &&
            albumArt[2] == 0xFF)
        {
            return ".jpg";
        }

        if (albumArt.Length >= 6 &&
            (albumArt[..6].SequenceEqual("GIF87a"u8) ||
             albumArt[..6].SequenceEqual("GIF89a"u8)))
        {
            return ".gif";
        }

        if (albumArt.Length >= 2 &&
            albumArt[0] == 0x42 &&
            albumArt[1] == 0x4D)
        {
            return ".bmp";
        }

        if (albumArt.Length >= 12 &&
            albumArt[..4].SequenceEqual("RIFF"u8) &&
            albumArt.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return ".webp";
        }

        return ".jpg";
    }
}
