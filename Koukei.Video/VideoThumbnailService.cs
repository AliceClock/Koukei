using Koukei.Mpv;

namespace Koukei.Video;

public sealed class VideoThumbnailService(
    MpvThumbnailGenerator thumbnailGenerator) : IVideoThumbnailService, IDisposable
{
    private const int LibraryThumbnailMaximumDimension = 512;

    private readonly MpvThumbnailGenerator _thumbnailGenerator =
        thumbnailGenerator ?? throw new ArgumentNullException(nameof(thumbnailGenerator));
    private readonly MpvSeekPreviewThumbnailGenerator _seekPreviewGenerator = new();

    internal Task<string?> CreatePosterAsync(string file, string path, SdrMapping mapping, CancellationToken token) =>
        _thumbnailGenerator.CreateAsync(file, path, null, LibraryThumbnailMaximumDimension, mapping, token);

    public Task<string?> CreateVideoThumbnailAsync(
        string filePath,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        return _thumbnailGenerator.CreateAsync(
            filePath,
            outputPath,
            position: null,
            LibraryThumbnailMaximumDimension,
            cancellationToken);
    }

    public Task<string?> CreateVideoThumbnailAtAsync(
        string filePath,
        string outputPath,
        TimeSpan position,
        CancellationToken cancellationToken = default)
    {
        return _seekPreviewGenerator.CreateAsync(
            filePath,
            outputPath,
            position,
            cancellationToken);
    }

    public Task ReleaseSeekPreviewResourcesAsync(CancellationToken cancellationToken = default)
    {
        return _seekPreviewGenerator.ReleaseResourcesAsync(cancellationToken);
    }

    public void Dispose()
    {
        _seekPreviewGenerator.Dispose();
    }
}
