using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    /// <summary>
    /// The 文件 section's version card: another clip is merged in as a version after a confirmation, and the
    /// version is split back into media of its own from its menu. Files on disk are never touched.
    /// </summary>
    [Fact]
    public async Task Management_versions_merge_and_split()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("management-versions-ui");
        var databasePath = Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName);
        await using (var services = new ServiceCollection().AddKoukeiApplication(databasePath).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var import = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
            foreach (var name in new[] { "Clip", "Clip 4K" })
            {
                var path = Path.Combine(directory.Path, name + ".mkv");
                await File.WriteAllBytesAsync(path, [0], token);
                var result = await import.CommitPreparedAsync(new()
                {
                    DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.OtherVideo, Title = name,
                    File = new() { Path = path, Extension = ".mkv" }
                }, token);
                Assert.True(result.MediaItemId.HasValue, $"{name}: {result.ErrorCode} {result.ErrorMessage}");
            }
        }
        KoukeiDbContext ReadDatabase() => new(new DbContextOptionsBuilder<KoukeiDbContext>()
            .UseSqlite($"Data Source={databasePath};Mode=ReadOnly;Pooling=False").Options);

        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "management", "versions");
        Directory.CreateDirectory(diagnostics);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var app = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            NavigateToStandardCategory(main, "NavVideoOther", "PageVideoLibrary", process);
            WaitForId(main, "MediaLibraryManageMedia", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var manager = WaitFor(() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(window => window.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero &&
                    window.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value &&
                    window.FindFirstDescendant(c => c.ByAutomationId("PageMediaOrganization")) is not null),
                StartupTimeout, process, "management window");
            var scale = GetDpiForWindow(manager.Properties.NativeWindowHandle.Value) / 96d;
            manager.Patterns.Transform.Pattern.Move(0, 0);
            manager.Patterns.Transform.Pattern.Resize(1400 * scale, 760 * scale);

            var list = WaitForId(manager, "MediaOrganizationInbox", NavigationTimeout, process);
            WaitFor(() => list.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name == "Clip"),
                StartupTimeout, process, "clip row").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => WaitForId(manager, "MetadataWorkbenchName", NavigationTimeout, process).Patterns.Value.Pattern.Value.Value == "Clip" ? manager : null,
                NavigationTimeout, process, "clip in the editor");
            SelectMediaEditorSection(manager, "ManagementSection", 2, process);

            // Merge: pick the other clip, then confirm.
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementMergeVersions")) is { IsOffscreen: false, IsEnabled: true } merge ? merge : null,
                NavigationTimeout, process, "merge command").Patterns.Invoke.Pattern.Invoke();
            // The picker's own result list, not the page's list behind the dialog.
            var results = WaitFor(() => manager.FindFirstDescendant(c => c.ByControlType(ControlType.List).And(c.ByName("匹配的媒体"))),
                NavigationTimeout, process, "merge picker");
            var candidate = WaitFor(() => results.FindAllDescendants(c => c.ByControlType(ControlType.ListItem))
                    .FirstOrDefault(item => item.Name.Contains("Clip 4K") || item.FindFirstDescendant(c => c.ByName("Clip 4K")) is not null),
                StartupTimeout, process, "merge candidate");
            candidate.Patterns.SelectionItem.Pattern.Select();
            Thread.Sleep(300);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "merge-picker.png"));
            WaitFor(() => manager.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name == "合并" && b.IsEnabled),
                NavigationTimeout, process, "picker confirm").Patterns.Invoke.Pattern.Invoke();
            Thread.Sleep(500);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "merge-confirm.png"));
            WaitFor(() => manager.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name == "合并" && b.IsEnabled),
                NavigationTimeout, process, "merge confirm").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => { using var db = ReadDatabase(); return db.MediaItems.Count() == 1 ? manager : null; }, StartupTimeout, process, "merged into one item");
            using (var db = ReadDatabase())
                Assert.Equal(2, db.MediaItems.Include(item => item.Versions).Single().Versions.Count);
            Thread.Sleep(1500);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "after-merge.png"));
            var versions = WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementVersionList")) is { } shown &&
                    shown.FindAllChildren(c => c.ByControlType(ControlType.ListItem)).Length == 2 ? shown : null,
                NavigationTimeout, process, "two versions listed");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "merged.png"));

            // Split: the merged version's menu moves it back into media of its own.
            WaitFor(() => versions.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name == "更多操作：Clip 4K"),
                NavigationTimeout, process, "version menu").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => automation.GetDesktop().FindAllDescendants(c => c.ByControlType(ControlType.MenuItem)).FirstOrDefault(item => item.Name == "拆分为单独的媒体"),
                NavigationTimeout, process, "split command").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => { using var db = ReadDatabase(); return db.MediaItems.Count() == 2 ? manager : null; }, StartupTimeout, process, "split into two items");
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementFilesNotice")) is { IsOffscreen: false } notice ? notice : null,
                NavigationTimeout, process, "split notice with undo");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "split.png"));
            Assert.True(File.Exists(Path.Combine(directory.Path, "Clip 4K.mkv")));
            manager.Patterns.Window.Pattern.Close();
        }
        finally { StopProcess(process); }
    }
}
