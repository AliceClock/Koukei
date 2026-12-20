using Koukei.UI.Services;

namespace Koukei.Application.Tests;

public sealed class DesktopLyricPlacementTests
{
    private static readonly LyricMonitor Primary = new("Main", 0, 0, 1920, 1040, 96);
    private static readonly LyricMonitor Left = new("Left", -2560, -320, 2560, 1380, 144);
    private const string FileName = "desktop-lyrics-placement.json";

    [Fact]
    public void DefaultsCentreOnTheRequestedWorkAreaWithADeviceIndependentBottomMargin()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var positions = new DesktopLyricPlacement(temp.Path);
        Assert.Equal(Left, positions.Select([Primary, Left], Left));
        Assert.Equal(new LyricBounds(540, 860, 840, 100), positions.Resolve(Primary, 840, 100));
        Assert.Equal(new LyricBounds(-1910, 790, 1260, 150), positions.Resolve(Left, 840, 100));
        Assert.Empty(Directory.EnumerateFiles(temp.Path));
    }

    [Fact]
    public void EachDisplayKeepsItsOwnAnchorAndReconnectionRestoresTheLastManualChoice()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var positions = new DesktopLyricPlacement(temp.Path);
        var first = new LyricBounds(120, 75, 840, 100);
        var second = new LyricBounds(-2280, 100, 1260, 150);
        positions.Remember(Primary, first);
        positions.Remember(Left, second);

        var restored = new DesktopLyricPlacement(temp.Path);
        Assert.Equal(Primary, restored.Select([Primary], Primary));
        Assert.Equal(first, restored.Resolve(Primary, 840, 100));
        var reconnected = Left with { Id = "LEFT" };
        Assert.Equal(reconnected, restored.Select([Primary, reconnected], Primary));
        Assert.Equal(second, restored.Resolve(reconnected, 840, 100));

        restored.Remember(Primary, first);
        Assert.Equal(Primary, new DesktopLyricPlacement(temp.Path).Select([Left, Primary], Left));
    }

    [Fact]
    public void MovingTheMonitorChangingDpiAndResizingKeepTheRelativeCentre()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var positions = new DesktopLyricPlacement(temp.Path);
        positions.Remember(Primary, new(180, 730, 600, 100));
        var moved = new LyricMonitor("Main", 200, -1600, 2560, 1440, 144);
        Assert.Equal(new LyricBounds(390, -595, 900, 150), positions.Resolve(moved, 600, 100));
        Assert.Equal(new LyricBounds(240, -610, 1200, 180), positions.Resolve(moved, 800, 120));
        Assert.Equal(new LyricBounds(180, 730, 600, 100), positions.Resolve(Primary, 600, 100));
    }

    [Fact]
    public void AClippedDragAndAnOversizedOverlayRemainInsideTheWorkArea()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var positions = new DesktopLyricPlacement(temp.Path);
        positions.Remember(Left, new(-2800, 960, 1260, 150));
        Assert.Equal(new LyricBounds(-2560, 910, 1260, 150), positions.Resolve(Left, 840, 100));
        var tiny = Left with { Width = 720, Height = 120 };
        Assert.Equal(new LyricBounds(-2560, -320, 720, 120), positions.Resolve(tiny, 840, 100));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""[null,{"Id":"Left","X":-1,"Y":0.75}]""")]
    [InlineData("""[{"Id":"Left","Y":0.75}]""")]
    public void BrokenStateFallsBackAndAReplacementCanBeReset(string corrupt)
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var file = Path.Combine(temp.Path, FileName);
        File.WriteAllText(file, corrupt);
        var positions = new DesktopLyricPlacement(temp.Path);
        Assert.Equal(Primary, positions.Select([Primary, Left], Primary));
        Assert.Equal(new LyricBounds(-1910, 790, 1260, 150), positions.Resolve(Left, 840, 100));
        positions.Remember(Left, new(-2280, 100, 1260, 150));
        Assert.Equal(Left, new DesktopLyricPlacement(temp.Path).Select([Primary, Left], Primary));
        positions.Reset();
        Assert.Equal(Primary, positions.Select([Primary, Left], Primary));
        Assert.False(File.Exists(file));
        Assert.Equal(Primary, new DesktopLyricPlacement(temp.Path).Select([Primary, Left], Primary));
    }

    [Fact]
    public void FailedReplacementCannotChangeTheActiveMonitorOrLeaveStagingFiles()
    {
        using var temp = new TempDirectory("desktop-lyrics");
        var positions = new DesktopLyricPlacement(temp.Path);
        Directory.CreateDirectory(Path.Combine(temp.Path, FileName));
        var error = Record.Exception(() => positions.Remember(Left, new(-2280, 100, 1260, 150)));
        Assert.True(error is IOException or UnauthorizedAccessException);
        Assert.Equal(Primary, positions.Select([Primary, Left], Primary));
        Assert.Empty(Directory.EnumerateFiles(temp.Path));
    }
}
