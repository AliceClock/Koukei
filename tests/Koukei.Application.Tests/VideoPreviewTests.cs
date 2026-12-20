using Koukei.Video;
using Koukei.Mpv;
using System.Runtime.InteropServices;

namespace Koukei.Application.Tests;

[Trait("Category", "NativeIntegration")]
public sealed class VideoPreviewTests
{
    private static string PathOf(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static int FrameNumber(VideoPreviewFrame frame)
    {
        int id = 0;
        for (int bit = 0; bit < 10; bit++)
        {
            var x = (2 * bit + 1) * frame.Width / 20;
            if (frame.Pixels.Span[(frame.Height / 8 * frame.Width + x) * 4 + 1] > 128)
                id |= 1 << bit;
        }
        return id;
    }

    [Fact]
    public async Task FastThenExactUsesRealFrameIncludingVfrAndEof()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new VideoPreviewSession(PathOf("preview-frames.mkv"), 320);
        var fast = await session.CaptureAsync(3.155, false, token);
        Assert.NotNull(fast);
        Assert.False(fast.IsExact);
        Assert.Null(session.Find(3.155));
        Assert.InRange(Math.Abs(FrameNumber(fast) / 30d - fast.Position), 0, .002);
        foreach (var (target, id) in new[] { (3.155, 95), (3.189, 96), (0d, 0), (.012, 3), (1.65, 51),
            (2.51, 76), (7.999, 239), (8d, 239), (3.41, 103) })
        {
            var frame = await session.CaptureAsync(target, true, token);
            Assert.True(frame != null, $"No preview for {target:F3}");
            Assert.True(frame.Matches(target));
            Assert.Equal(id, FrameNumber(frame));
            Assert.InRange(Math.Abs(frame.Position - id / 30d), 0, .002);
            Assert.Same(frame, session.Find(target));
        }
    }

    [Fact]
    public async Task KeepsBlackFramesAndRotatedAspectWithPaddedRows()
    {
        var token = TestContext.Current.CancellationToken;
        await using var video = new VideoPreviewSession(PathOf("rotated.mp4"), 384);
        var intro = await video.CaptureAsync(.1, true, token);
        Assert.NotNull(intro);
        Assert.True(intro.Width < intro.Height);
        Assert.Equal(intro.Width * intro.Height * 4, intro.Pixels.Length);
        Assert.False(intro.Pixels.Span[0] > 8);
        var next = await video.CaptureAsync(1.4, true, token);
        Assert.NotNull(next);
        Assert.False(intro.Pixels.Span.SequenceEqual(next.Pixels.Span));
    }

    [Fact]
    public async Task CacheEvictsOldFramesAndRemainsUsableAfterCancellation()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = new VideoPreviewSession(PathOf("preview-frames.mkv"), 384);
        var first = await session.CaptureAsync(2, true, token);
        Assert.NotNull(first);
        Assert.Null(await session.CaptureAsync(4.5, true, new CancellationToken(true)));
        for (int i = 1; i <= 125; ++i)
        {
            Assert.NotNull(await session.CaptureAsync(2 + i / 30d, true, token));
            Assert.Same(first, session.Find(2));
        }
        Assert.Null(session.Find(2 + 1 / 30d));
        Assert.NotNull(session.Find(6.167, .01));
        Assert.Null(session.Find(6.159));
    }

    [Fact]
    public async Task ReplacingFileInvalidatesCachedFramesAndReleasesTheOldSource()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("preview");
        var source = Path.Combine(temp.Path, "test.mp4");
        File.Copy(PathOf("black-intro.mp4"), source);
        await using (var session = new VideoPreviewSession(source, 192))
        {
            var first = await session.CaptureAsync(0, true, token);
            Assert.NotNull(first);
            File.Move(source, source + ".old");
            File.Copy(PathOf("white-intro.mp4"), source);
            Assert.True(await session.ValidateAsync());
            Assert.Null(session.Find(0));
            var next = await session.CaptureAsync(0, true, token);
            Assert.NotNull(next);
            Assert.True(next.Pixels.Span[0] > 240);
        }
        using var exclusive = File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.jpg"));
    }

    [Fact]
    public async Task ClosingDuringCaptureCannotRepopulateTheCacheOrHoldTheSource()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("closing-preview");
        var source = Path.Combine(temp.Path, "preview.mkv");
        File.Copy(PathOf("preview-frames.mkv"), source);
        var session = new VideoPreviewSession(source, 2048);
        Assert.Equal(384, session.MaximumDimension);
        Assert.NotNull(await session.CaptureAsync(2, true, token));
        var pending = session.CaptureAsync(5.9, true, token);
        await session.DisposeAsync();
        await pending;
        Assert.Null(session.Find(2, 10));
        Assert.Null(await session.CaptureAsync(2, true, token));
        using var exclusive = File.Open(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task MissingSourceFailsQuietlyAndCanReopenAtTheRequestedFrame()
    {
        var token = TestContext.Current.CancellationToken;
        using var temp = new TempDirectory("unavailable-preview");
        var source = Path.Combine(temp.Path, "preview.mkv");
        await using var session = new VideoPreviewSession(source, 192);
        Assert.Null(await session.CaptureAsync(1.2, true, token));
        File.Copy(PathOf("preview-frames.mkv"), source);
        Assert.Null(await session.CaptureAsync(double.NaN, true, token));
        var exact = await session.CaptureAsync(1.2, true, token);
        Assert.NotNull(exact);
        Assert.Equal(36, FrameNumber(exact));
        Assert.Null(session.Find(1.21));
        Assert.Same(exact, session.Find(1.21, .1));
        Assert.Null(session.Find(6, .1));
    }

    [Fact]
    public void RawRowsSupportPaddingAndBottomUpImages()
    {
        var ptr = Marshal.AllocHGlobal(16);
        try
        {
            Marshal.Copy(new byte[] {1,2,3,4,0,0,0,0,5,6,7,8,0,0,0,0}, 0, ptr, 16);
            Assert.Equal(new byte[] {1,2,3,4,5,6,7,8}, MpvRawFrame.CopyRows(ptr, 1, 2, 8));
            Assert.Equal(new byte[] {5,6,7,8,1,2,3,4}, MpvRawFrame.CopyRows(ptr + 8, 1, 2, -8));
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}
