using System.Buffers.Binary;
using System.IO.Compression;
using Koukei.Audio;
using Koukei.Mpv;
using Koukei.Video;

namespace Koukei.Application.Tests;

[Trait("Category", "NativeIntegration")]
public sealed class MpvMediaServicesTests
{
    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    [Theory]
    [InlineData("tagged-16.flac", 16)]
    [InlineData("tagged-24.flac", 24)]
    [InlineData("tagged-alac-24.m4a", 24)]
    [InlineData("tagged.mp3", null)]
    [InlineData("tagged.m4a", null)]
    public async Task AudioMetadataPreservesTagsLyricsAndEmbeddedCover(string name, int? precision)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var service = new MpvAudioMetadataService(probe);
        var metadata = await service.GetMetadataAsync(Fixture(name), testToken).WaitAsync(TimeSpan.FromSeconds(15), testToken);

        Assert.Equal("Koukei fixture title", metadata.Title);
        Assert.Equal("Koukei fixture artist", metadata.Artist);
        Assert.Equal("Koukei fixture album", metadata.Album);
        Assert.Equal("[00:00.00]Synthetic lyric line", metadata.Lyrics);
        Assert.Equal(precision, metadata.BitsPerSample);
        Assert.Equal(16000, metadata.SampleRate);
        Assert.Equal(1, metadata.ChannelCount);
        Assert.InRange(metadata.Duration!.Value.TotalSeconds, .9, 1.2);
        Assert.NotNull(metadata.AlbumArt);
        var cover = ReadPng(metadata.AlbumArt);
        Assert.Equal(32, cover.Width);
        Assert.Equal(24, cover.Height);
        Assert.True(cover.Range > 100, "Embedded artwork must contain the fixture's colored pattern.");
    }

    [Theory]
    [InlineData("pcm-16.wav", 16)]
    [InlineData("pcm-24.wav", 24)]
    [InlineData("pcm-24.aiff", 24)]
    [InlineData("pcm-valid-20.wav", 20)]
    [InlineData("tagged-24.wv", 24)]
    [InlineData("padded-32.wv", 32)]
    public async Task SourcePrecisionIsNotTheDecoderStorageWidth(string name, int precision)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var service = new MpvAudioMetadataService(probe, includeAttachedPictures: false);
        var metadata = await service.GetMetadataAsync(Fixture(name), testToken).WaitAsync(TimeSpan.FromSeconds(15), testToken);
        Assert.Equal(precision, metadata.BitsPerSample);
        Assert.Null(metadata.AlbumArt);
    }

    [Fact]
    public async Task VideoMetadataPreservesFileTrackIndexesAndDispositions()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var service = new MpvVideoMediaInfoService(probe);
        var info = await service.GetMediaInfoAsync(Fixture("multitrack.mkv"), testToken).WaitAsync(TimeSpan.FromSeconds(15), testToken);

        Assert.Equal("Koukei multitrack fixture", info.Title);
        Assert.Equal(1, info.VideoTrackCount);
        Assert.Equal(2, info.AudioTrackCount);
        Assert.Equal(1, info.SubtitleTrackCount);
        Assert.Equal(new[] { 0, 1, 2, 3 }, info.Tracks.Select(track => track.FfIndex));
        Assert.Equal(96, info.Video!.Width);
        Assert.Equal(64, info.Video.Height);
        var main = Assert.Single(info.Tracks, track => track.Kind == VideoMediaTrackKind.Audio && track.IsDefault);
        Assert.Equal(1, main.FfIndex);
        Assert.Equal("eng", main.Language);
        var alternate = Assert.Single(info.Tracks, track => track.FfIndex == 2);
        Assert.False(alternate.IsDefault);
        Assert.Equal("jpn", alternate.Language);
        Assert.Equal(16, main.BitDepth);
        Assert.Equal(24, alternate.BitDepth);
        Assert.True(Assert.Single(info.Tracks, track => track.Kind == VideoMediaTrackKind.Subtitle).IsForced);
    }

    [Fact]
    public async Task VideoRotationKeepsEncodedDimensionsAndClockwiseConvention()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var service = new MpvVideoMediaInfoService(probe);
        var info = await service.GetMediaInfoAsync(Fixture("rotated.mp4"), testToken).WaitAsync(TimeSpan.FromSeconds(15), testToken);
        Assert.Equal(96, info.Video!.Width);
        Assert.Equal(64, info.Video.Height);
        Assert.Equal(270, info.Video.Rotation);
    }

    [Theory]
    [InlineData("black-intro.mp4")]
    [InlineData("white-intro.mp4")]
    public async Task PosterSelectionSkipsBlankIntroFrames(string name)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("mpv-poster");
        using var pictures = new MpvThumbnailGenerator();
        var output = Path.Combine(temp.Path, "poster.png");
        Assert.Equal(output, await pictures.CreateAsync(Fixture(name), output, maximumDimension: 48, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(25), cancellationToken: testToken));
        var image = ReadPng(await File.ReadAllBytesAsync(output, testToken));
        Assert.InRange(image.Width, 1, 48);
        Assert.InRange(image.Height, 1, 48);
        Assert.InRange(image.Mean, 20, 235);
        Assert.True(image.Range > 100, "The generated poster must contain the pattern, not the blank intro.");
    }

    [Fact]
    public async Task PosterUsesEmbeddedCoverAndAppliesVideoRotation()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("mpv-artwork");
        using var pictures = new MpvThumbnailGenerator();
        var coverPath = Path.Combine(temp.Path, "cover.png");
        await pictures.CreateAsync(Fixture("tagged-24.flac"), coverPath, maximumDimension: 128, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(25), cancellationToken: testToken);
        var cover = ReadPng(await File.ReadAllBytesAsync(coverPath, testToken));
        Assert.Equal(32, cover.Width);
        Assert.Equal(24, cover.Height);

        var posterPath = Path.Combine(temp.Path, "portrait.png");
        await pictures.CreateAsync(Fixture("rotated.mp4"), posterPath, maximumDimension: 48, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(25), cancellationToken: testToken);
        var poster = ReadPng(await File.ReadAllBytesAsync(posterPath, testToken));
        Assert.Equal(32, poster.Width);
        Assert.Equal(48, poster.Height);
    }

    [Theory]
    [InlineData("black-intro.mp4", false)]
    [InlineData("tagged-24.flac", true)]
    public async Task ArtworkRequestsReleaseSourceFilesBeforeReturning(string name, bool embeddedCover)
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("mpv-artwork-file-release");
        using var pictures = new MpvThumbnailGenerator();
        var source = Path.Combine(temp.Path, name);
        var output = Path.Combine(temp.Path, "poster.png");
        File.Copy(Fixture(name), source);

        async Task<bool> Request(CancellationToken token = default) => embeddedCover
            ? await pictures.ReadAttachedPictureAsync(source, cancellationToken: token) is not null
            : await pictures.CreateAsync(source, output, cancellationToken: token) is not null;

        Assert.True(await Request(testToken).WaitAsync(TimeSpan.FromSeconds(25), testToken));
        AssertSourceReleased(source);

        using var cancellation = new CancellationTokenSource();
        var pending = Request(cancellation.Token);
        await Task.Delay(1, testToken);
        cancellation.Cancel();
        // Native work can win this race. Either outcome must have released the source
        // before the request completes, without requiring disposal of the generator.
        await pending.WaitAsync(TimeSpan.FromSeconds(25), testToken);
        AssertSourceReleased(source);

        Assert.True(await Request(testToken).WaitAsync(TimeSpan.FromSeconds(25), testToken));
        AssertSourceReleased(source);
    }

    [Fact]
    public async Task ProbeInvalidatesCachedMetadataWhenFileIdentityChanges()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("mpv-probe-cache");
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var path = Path.Combine(temp.Path, "changing.flac");
        File.Copy(Fixture("tagged-16.flac"), path);
        var first = await probe.ProbeAsync(path, includeAttachedPictures: false, cancellationToken: testToken);
        Assert.Equal(16, first.PrimaryAudio!.BitsPerSample);
        File.Copy(Fixture("tagged-24.flac"), path, overwrite: true);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        var second = await probe.ProbeAsync(path, includeAttachedPictures: false, cancellationToken: testToken);
        Assert.Equal(24, second.PrimaryAudio!.BitsPerSample);
        Assert.NotEqual(first.FileSize, second.FileSize);

        var withPicture = await probe.ProbeAsync(path, includeAttachedPictures: true, cancellationToken: testToken);
        Assert.NotNull(Assert.Single(withPicture.Streams, stream => stream.IsAttachedPicture).AttachedPicture);
    }

    [Fact]
    public async Task CanceledAndInvalidRequestsDoNotPoisonSubsequentNativeWork()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("mpv-probe-recovery");
        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => probe.ProbeAsync(Fixture("tagged-16.flac"), canceled.Token));
        Assert.Null(await pictures.CreateAsync(Fixture("black-intro.mp4"), Path.Combine(temp.Path, "canceled.png"), cancellationToken: canceled.Token));
        Assert.False(File.Exists(Path.Combine(temp.Path, "canceled.png")));

        var broken = Path.Combine(temp.Path, "broken.flac");
        await File.WriteAllBytesAsync(broken, "not an audio file"u8.ToArray(), testToken);
        var error = await Record.ExceptionAsync(() => probe.ProbeAsync(broken, testToken).WaitAsync(TimeSpan.FromSeconds(15), testToken));
        Assert.NotNull(error);
        Assert.True(error is MpvException or InvalidDataException, $"Unexpected invalid-media failure: {error}");
        Assert.Null(await pictures.CreateAsync(broken, Path.Combine(temp.Path, "invalid.png"), cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(25), testToken));
        Assert.False(File.Exists(Path.Combine(temp.Path, "invalid.png")));

        Assert.NotNull((await probe.ProbeAsync(Fixture("tagged-16.flac"), testToken)).PrimaryAudio);
        Assert.NotNull(await pictures.CreateAsync(Fixture("black-intro.mp4"), Path.Combine(temp.Path, "valid.png"), cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(25), testToken));
    }

    [Fact]
    public async Task DisposingProbeDuringNativeWorkCompletesWithoutLeakingTheWorker()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var pictures = new MpvThumbnailGenerator();
        var probe = new MpvMediaProbe(pictures);
        var pending = probe.ProbeAsync(Fixture("tagged-24.flac"), testToken);
        await probe.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(15), testToken);
        var outcome = await Record.ExceptionAsync(() => pending.WaitAsync(TimeSpan.FromSeconds(15), testToken));
        Assert.True(outcome is null or OperationCanceledException, $"Unexpected disposal outcome: {outcome}");
        await Assert.ThrowsAsync<ObjectDisposedException>(() => probe.ProbeAsync(Fixture("tagged-16.flac"), testToken));
    }

    [Fact]
    public void SourcePrecisionReaderRejectsTruncatedAndUnknownHeaders()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("source-precision");
        var path = Path.Combine(temp.Path, "broken.bin");
        File.WriteAllBytes(path, "fLaC\0\0\0\x22"u8.ToArray());
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 0, null, testToken));
        File.WriteAllBytes(path, new byte[64]);
        Assert.Null(MpvSourceBitDepth.Read(path, "unknown", 0, null, testToken));
        Assert.Null(MpvSourceBitDepth.Read(Fixture("tagged.mp3"), "mp3", 0, null, testToken));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => MpvSourceBitDepth.Read(path, "flac", 0, null, canceled.Token));
    }

    [Fact]
    public void MatroskaPrecisionBindsExplicitTrackNumbersBeforeSourceIndexes()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("matroska-track-binding");
        var path = Path.Combine(temp.Path, "numbered.mkv");
        var media = File.ReadAllBytes(Fixture("multitrack.mkv"));
        // Make track numbers deliberately unlike ff-index + 1. These header-only
        // cases do not decode packets, whose original track numbers are unchanged.
        ReplaceFixtureHeaderElement(media, "D78102", "D7812A");
        ReplaceFixtureHeaderElement(media, "D78103", "D7812B");
        File.WriteAllBytes(path, media);

        Assert.Equal(16, MpvSourceBitDepth.Read(path, "flac", 2, 42, testToken));
        Assert.Equal(24, MpvSourceBitDepth.Read(path, "flac", 1, 43, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 1, 2, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 2, 99, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 1, 1, testToken)); // Video track.

        // lavf may expose no source ID. Only that case may bind through the file's
        // actual source-stream order; a supplied nonmatching ID must remain unknown.
        Assert.Equal(16, MpvSourceBitDepth.Read(path, "flac", 1, null, testToken));
        Assert.Equal(24, MpvSourceBitDepth.Read(path, "flac", 2, null, testToken));
        Assert.Equal(16, MpvSourceBitDepth.Read(path, "flac", 1, 0, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 0, null, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", -1, null, testToken));
        Assert.Null(MpvSourceBitDepth.Read(path, "flac", 99, null, testToken));
    }

    [Fact]
    public async Task MatroskaFlacPrecisionFallsBackToCodecPrivateWithoutBitDepthElements()
    {
        var testToken = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("matroska-codec-private");
        var path = Path.Combine(temp.Path, "without-bit-depth.mkv");
        var media = File.ReadAllBytes(Fixture("multitrack.mkv"));
        // Replace each four-byte Audio/BitDepth element with a same-sized EBML
        // Void, preserving all packet offsets and leaving only FLAC STREAMINFO.
        ReplaceFixtureHeaderElement(media, "62648110", "EC820000");
        ReplaceFixtureHeaderElement(media, "62648118", "EC820000");
        File.WriteAllBytes(path, media);

        Assert.Equal(16, MpvSourceBitDepth.Read(path, "flac", 1, 2, testToken));
        Assert.Equal(24, MpvSourceBitDepth.Read(path, "flac", 2, 3, testToken));
        Assert.Equal(16, MpvSourceBitDepth.Read(path, "flac", 1, null, testToken));
        Assert.Equal(24, MpvSourceBitDepth.Read(path, "flac", 2, null, testToken));

        using var pictures = new MpvThumbnailGenerator();
        using var probe = new MpvMediaProbe(pictures);
        var info = await probe.ProbeAsync(path, includeAttachedPictures: false, cancellationToken: testToken).WaitAsync(TimeSpan.FromSeconds(15), cancellationToken: testToken);
        var audio = info.Streams.Where(stream => stream.Kind == MpvMediaStreamKind.Audio).ToArray();
        Assert.Equal(new[] { 1, 2 }, audio.Select(stream => stream.Index));
        Assert.Equal(new int?[] { 16, 24 }, audio.Select(stream => stream.BitsPerSample));
    }

    private static void ReplaceFixtureHeaderElement(byte[] media, string beforeHex, string afterHex)
    {
        var before = Convert.FromHexString(beforeHex);
        var after = Convert.FromHexString(afterHex);
        Assert.Equal(before.Length, after.Length);
        var cluster = media.AsSpan().IndexOf(Convert.FromHexString("1F43B675"));
        Assert.True(cluster > 0, "The synthetic fixture must contain a Cluster after its track headers.");
        var header = media.AsSpan(0, cluster);
        var index = header.IndexOf(before);
        Assert.True(index >= 0, $"Missing expected fixture header element {beforeHex}.");
        Assert.Equal(-1, header[(index + before.Length)..].IndexOf(before));
        after.CopyTo(media, index);
    }

    // Decode PNG pixels independently of the production thumbnail analysis. This verifies the
    // persisted image, including rotation/scaling and black/white-intro avoidance.
    private static (int Width, int Height, double Mean, int Range) ReadPng(byte[] png)
    {
        Assert.True(png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        var width = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4));
        Assert.Equal(8, png[24]);
        var channels = png[25] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new InvalidDataException("Unexpected PNG color type.") };
        using var compressed = new MemoryStream();
        for (var at = 8; at < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at, 4));
            if (png.AsSpan(at + 4, 4).SequenceEqual("IDAT"u8)) compressed.Write(png, at + 8, length);
            at += length + 12;
        }
        compressed.Position = 0;
        using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
        var stride = width * channels;
        var previous = new byte[stride];
        var current = new byte[stride];
        long total = 0;
        var minimum = 255;
        var maximum = 0;
        for (var y = 0; y < height; y++)
        {
            var filter = zlib.ReadByte();
            zlib.ReadExactly(current);
            for (var x = 0; x < stride; x++)
            {
                var left = x >= channels ? current[x - channels] : 0;
                var above = previous[x];
                var upperLeft = x >= channels ? previous[x - channels] : 0;
                var predictor = filter switch
                {
                    0 => 0, 1 => left, 2 => above, 3 => (left + above) / 2,
                    4 => Paeth(left, above, upperLeft), _ => throw new InvalidDataException("Unexpected PNG filter.")
                };
                current[x] = unchecked((byte)(current[x] + predictor));
            }
            for (var x = 0; x < stride; x += channels)
            {
                var luminance = channels < 3 ? current[x] : (current[x] * 299 + current[x + 1] * 587 + current[x + 2] * 114) / 1000;
                total += luminance;
                minimum = Math.Min(minimum, luminance);
                maximum = Math.Max(maximum, luminance);
            }
            (previous, current) = (current, previous);
        }
        return (width, height, total / (double)(width * height), maximum - minimum);
    }

    private static int Paeth(int left, int above, int upperLeft)
    {
        var predictor = left + above - upperLeft;
        var a = Math.Abs(predictor - left);
        var b = Math.Abs(predictor - above);
        var c = Math.Abs(predictor - upperLeft);
        return a <= b && a <= c ? left : b <= c ? above : upperLeft;
    }

    private static void AssertSourceReleased(string path)
    {
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }
}
