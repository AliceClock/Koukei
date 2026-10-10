using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Video.Movie;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Storage_root_edit_cancel_save_and_play_relocated_real_files(int themeIndex)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("storage-relocation-desktop");
        var original = Path.Combine(directory.Path, "original");
        var moved = Path.Combine(directory.Path, "moved");
        Directory.CreateDirectory(original);
        var path = VideoPreviewFixture.Create(original, 300);
        var subtitlePath = Path.ChangeExtension(path, ".srt");
        await File.WriteAllTextAsync(subtitlePath, "1\n00:00:00,000 --> 00:00:10,000\nRelocated subtitle\n", token);
        var file = new MediaFile { Path = path, FileSize = new FileInfo(path).Length,
            MediaStreams = [new VideoStreamInfo { StreamIndex = 0, Width = 96, Height = 64, Duration = 30, Codec = "rawvideo" }] };
        file.AttachmentLinks.Add(new() { Role = Koukei.Data.Enums.MediaFileRole.Subtitle,
            AttachmentFile = new() { Path = subtitlePath } });
        var version = MediaVersion.ForFile(file.Id);
        var movie = new Movie { Name = "Relocated movie", Versions = [version] };
        await using var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider();
        StorageLocation root;
        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            root = await scope.ServiceProvider.GetRequiredService<IStorageLocationBus>().RegisterAsync(original, token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
            db.Add(file); db.Add(movie); await db.SaveChangesAsync(token);
        }
        Assert.Equal(Path.GetFullPath(directory.Path), Path.GetDirectoryName(Path.GetFullPath(original)));
        Assert.Equal(Path.GetFullPath(directory.Path), Path.GetDirectoryName(Path.GetFullPath(moved)));
        Directory.Move(original, moved);
        using var dpi = new PerMonitorDpiScope();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "storage-relocation", "theme-" + themeIndex);
        Directory.CreateDirectory(diagnostics);
        var executable = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var app = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        Window? main = null;
        try
        {
            main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "storage settings window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            void EditRoot()
            {
                WaitFor(() => main.FindFirstDescendant(c => c.ByAutomationId("StorageLocationsButton")) is
                    { IsEnabled: true } button ? button : null, NavigationTimeout, process, "storage settings command ready")
                    .Patterns.Invoke.Pattern.Invoke();
                var list = WaitForId(main, "RootsList", NavigationTimeout, process);
                var row = WaitFor(() => list.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "registered root");
                row.Patterns.SelectionItem.Pattern.Select();
                var field = WaitForId(main, "PathBox", NavigationTimeout, process);
                WaitFor(() => field.IsEnabled ? field : null, NavigationTimeout, process, "root path editable");
                field.Patterns.Value.Pattern.SetValue(moved);
                field.Focus();
            }
            void DialogAction(string name)
            {
                WaitFor(() => main.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName(name))),
                    NavigationTimeout, process, name).Patterns.Invoke.Pattern.Invoke();
                WaitFor(() => main.FindFirstDescendant(c => c.ByAutomationId("PathBox")) is null ? main : null,
                    NavigationTimeout, process, "storage dialog closed");
            }
            EditRoot();
            var scale = GetDpiForWindow(main.Properties.NativeWindowHandle.Value) / 96d;
            main.Patterns.Transform.Pattern.Resize(480 * scale, 800 * scale);
            Thread.Sleep(300);
            var saveButton = WaitFor(() => main.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("保存"))) is
                { IsOffscreen: false } button && button.BoundingRectangle.Width > 0 ? button : null,
                NavigationTimeout, process, "save remains visible at 480");
            Assert.True(saveButton.BoundingRectangle.Bottom <= main.BoundingRectangle.Bottom);
            OwnedWindowCapture.Save(main, Path.Combine(diagnostics, "edit-480.png"));
            DialogAction("取消");
            await using (var scope = services.CreateAsyncScope())
            {
                var stored = await scope.ServiceProvider.GetRequiredService<KoukeiDbContext>().StorageRoots.AsNoTracking().SingleAsync(value => value.Id == root.Id, token);
                Assert.Equal(root.Path, stored.Path); Assert.Equal(root.Revision, stored.Revision);
            }
            EditRoot(); DialogAction("保存");
            await using (var scope = services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>();
                var stored = await db.StorageRoots.AsNoTracking().SingleAsync(value => value.Id == root.Id, token);
                Assert.Equal(moved, Path.TrimEndingDirectorySeparator(stored.Path)); Assert.Equal(root.Revision + 1, stored.Revision);
                var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                Assert.Null(await files.GetByPathAsync(path, token));
                Assert.Equal(movie.Id, (await files.GetByPathAsync(Path.Combine(moved, Path.GetFileName(path)), token))!.Id);
                var playback = Assert.Single(await files.GetVersionPlaybackAsync(movie.Id, version.Id, token));
                Assert.Equal(file.Id, playback.MediaFileId);
                Assert.Equal(version.Parts.Single().Id, playback.VersionPartId);
                var subtitle = Assert.Single(playback.Attachments);
                Assert.Equal(file.AttachmentLinks.Single().Id, subtitle.AttachmentLinkId);
                Assert.Equal(Path.Combine(moved, Path.GetFileName(subtitlePath)), subtitle.Path);
            }
            main.Patterns.Transform.Pattern.Resize(1280 * scale, 800 * scale);
            NavigateToPosterCategory(main, "NavVideoMovie", process);
            var posters = WaitForId(main, "CinematicMediaPosterGrid", NavigationTimeout, process);
            WaitFor(() => posters.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "relocated movie card")
                .Patterns.Invoke.Pattern.Invoke();
            Assert.Equal(movie.Name, WaitForId(main, "MediaDetailTitle", NavigationTimeout, process).Name);
            WaitForId(main, "MediaDetailPlay", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var player = WaitFor(() => app.GetAllTopLevelWindows(automation)
                .SelectMany(parent => parent.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(parent))
                .FirstOrDefault(window => window.Properties.Name.ValueOrDefault == movie.Name &&
                    window.FindFirstDescendant(c => c.ByAutomationId("RootPanel")) is not null), StartupTimeout, process, "relocated video player");
            WaitFor(() => player.FindFirstDescendant(c => c.ByAutomationId("PlaybackSeekBar")) is { } seek &&
                seek.Patterns.RangeValue.Pattern.Value.Value >= 2 ? seek : null, NavigationTimeout, process, "relocated file decodes and plays");
            player.Patterns.Window.Pattern.Close();
        }
        catch
        {
            try { if (main is not null) File.WriteAllLines(Path.Combine(diagnostics, "failure-tree.txt"), main.FindAllDescendants()
                .Select(element => $"{element.Properties.AutomationId.ValueOrDefault} | {element.Properties.Name.ValueOrDefault}")); }
            catch { }
            throw;
        }
        finally { StopProcess(process); }
    }
}
