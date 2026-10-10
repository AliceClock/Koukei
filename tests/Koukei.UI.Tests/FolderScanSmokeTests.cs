using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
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
    public async Task Saved_folder_scan_previews_new_files_and_preserves_existing_media(int theme)
    {
        var token = TestContext.Current.CancellationToken;
        using var data = new TempDirectory("folder-scan-desktop");
        var root = Path.Combine(data.Path, "media"); Directory.CreateDirectory(root);
        var knownPath = VideoPreviewFixture.Create(root);
        var file = new MediaFile { Path = knownPath };
        var item = new Movie { Name = "Existing curated media", Overview = "Keep manual metadata", Versions = [MediaVersion.ForFile(file.Id)] };
        var newPaths = new List<string>();
        foreach (var name in new[] { "a", "b" })
        {
            var folder = Path.Combine(root, name); Directory.CreateDirectory(folder);
            newPaths.Add(VideoPreviewFixture.Create(folder));
        }
        long revision;
        await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(data.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            await scope.ServiceProvider.GetRequiredService<IStorageLocationBus>().RegisterAsync(root, token);
            var db = scope.ServiceProvider.GetRequiredService<KoukeiDbContext>(); db.Add(file); db.Add(item); await db.SaveChangesAsync(token);
            revision = item.Revision;
        }
        using var dpi = new PerMonitorDpiScope();
        var exe = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = data.Path;
        using var process = Process.Start(start)!; using var app = FlaUI.Core.Application.Attach(process.Id); using var automation = new UIA3Automation();
        KoukeiDbContext ReadDatabase() => new(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite($"Data Source={Path.Combine(data.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)};Mode=ReadOnly").Options);
        try
        {
            var main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "scan main");
            WaitForId(main, "PageHome", StartupTimeout, process); SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(theme);
            WaitForId(main, "StorageLocationsButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var list = WaitForId(main, "RootsList", NavigationTimeout, process);
            var row = WaitFor(() => list.FindAllDescendants(c => c.ByControlType(ControlType.ListItem)).FirstOrDefault(candidate =>
                candidate.FindAllDescendants(c => c.ByControlType(ControlType.Text)).Any(text => text.Name.TrimEnd('\\') == root)), NavigationTimeout, process, "saved root");
            // Generated thumbnails are app cache files; their implicit drive-root location is not a user location.
            var driveRoot = Path.GetPathRoot(root)!;
            // The list can re-render while it is read, so retry a torn snapshot instead of failing on it.
            var rowTexts = WaitFor(() =>
            {
                try { return list.FindAllDescendants(c => c.ByControlType(ControlType.Text)).Select(text => text.Name).ToArray(); }
                catch (Exception error) when (error is IndexOutOfRangeException or InvalidOperationException or System.Runtime.InteropServices.COMException) { return null; }
            }, NavigationTimeout, process, "saved location names");
            Assert.DoesNotContain(driveRoot, rowTexts);
            row.Patterns.SelectionItem.Pattern.Select();
            var scale = GetDpiForWindow(main.Properties.NativeWindowHandle.Value) / 96d;
            main.Patterns.Transform.Pattern.Resize(480 * scale, 800 * scale);
            var scan = WaitFor(() => main.FindFirstDescendant(c => c.ByAutomationId("StorageLocationsScan")) is { IsEnabled: true } button ? button : null,
                NavigationTimeout, process, "scan enabled");
            Assert.False(string.IsNullOrWhiteSpace(scan.Name));
            WaitFor(() => !scan.IsOffscreen && scan.BoundingRectangle.Width > 0 && scan.BoundingRectangle.Right <= main.BoundingRectangle.Right ? scan : null,
                NavigationTimeout, process, "scan command visible at 480");
            scan.Focus(); FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            AutomationElement? FindImport() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(rootWindow => rootWindow.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(rootWindow))
                .FirstOrDefault(window => window.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero &&
                    window.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value &&
                    ImportWindowLookup.IsImportWindow(window));
            var import = WaitFor(FindImport, NavigationTimeout, process, "scan import workspace");
            // The scan starts its analysis right away, in the preview library; the already imported file is not part of it.
            AutomationElement commit;
            try
            {
                commit = WaitFor(() => import.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } button && button.Name.Contains('2') ? button : null,
                    StartupTimeout, process, "two new files in the preview");
            }
            catch
            {
                // Keep what the preview showed for diagnosis.
                var failureDirectory = Path.Combine(RepositoryPaths.Root, "TestResults", "folder-scan");
                Directory.CreateDirectory(failureDirectory);
                OwnedWindowCapture.Save(import, Path.Combine(failureDirectory, $"preview-timeout-{theme}.png"));
                throw;
            }
            using (var db = ReadDatabase()) Assert.Equal(1, db.MediaItems.Count());
            commit.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => { using var db = ReadDatabase(); return db.MediaItems.Count() == 3 ? main : null; }, StartupTimeout, process, "confirmed scan import");
            using (var db = ReadDatabase())
            {
                var old = db.MediaItems.Single(m => m.Id == item.Id); Assert.Equal(revision, old.Revision);
                Assert.Equal("Existing curated media", old.Name); Assert.Equal("Keep manual metadata", old.Overview);
                var owners = db.VersionParts.Where(p => p.FileId != file.Id).Select(p => p.Version.ItemId).Distinct().ToArray();
                Assert.Equal(2, owners.Length);
            }
        }
        finally { StopProcess(process); }
    }
}

