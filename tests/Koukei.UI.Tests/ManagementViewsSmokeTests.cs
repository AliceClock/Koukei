using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    /// <summary>
    /// The 集合 and 文件 views: a series opens with its seasons as members, a season with its episodes,
    /// renumbering is recorded, and a missing file offers to be located.
    /// </summary>
    [Fact]
    public async Task Management_views_cover_collections_and_files()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new TempDirectory("management-views");
        await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(token);
            var import = scope.ServiceProvider.GetRequiredService<IMediaImportBus>();
            var context = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
            Guid? seriesId = null;
            // Episode 2 is imported first so renumbering has an order to fix.
            foreach (var (name, category, episode) in new[] { ("繁花 第 2 集", MediaLibraryCategory.TvEpisode, 2), ("繁花 第 1 集", MediaLibraryCategory.TvEpisode, 1), ("Lost", MediaLibraryCategory.OtherVideo, 0) })
            {
                var path = Path.Combine(directory.Path, name + ".mkv");
                await File.WriteAllBytesAsync(path, [0], token);
                var episodeOf = category == MediaLibraryCategory.TvEpisode;
                var result = await import.CommitPreparedAsync(new()
                {
                    DetectedKind = MediaLibraryItemKind.Video, Category = category, Title = name,
                    File = new() { Path = path, Extension = ".mkv" },
                    CollectionName = episodeOf ? "繁花" : null,
                    ExistingCollectionId = episodeOf ? seriesId : null,
                    NewCollectionDraftId = episodeOf && seriesId is null ? Guid.NewGuid() : null,
                    SeasonName = episodeOf ? "第 1 季" : null,
                    ParentIndexNumber = episodeOf ? 1 : null, IndexNumber = episodeOf ? episode + 10 : null
                }, token);
                Assert.True(result.MediaItemId.HasValue, $"{name}: {result.Status} {result.ErrorCode} {result.ErrorMessage}");
                if (episodeOf && seriesId is null)
                    seriesId = await context.MediaItems.Where(item => item.Name == "繁花").Select(item => (Guid?)item.Id).SingleAsync(token);
            }
            var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            await collections.CreateAsync(MediaCollectionKind.TvSeries, "空剧集", cancellationToken: token);
            await context.MediaFiles.Where(file => file.FileName == "Lost.mkv")
                .ExecuteUpdateAsync(update => update.SetProperty(file => file.Availability, Koukei.Data.Enums.MediaFileAvailability.Missing), token);
            File.Delete(Path.Combine(directory.Path, "Lost.mkv"));
        }

        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "management", "views");
        Directory.CreateDirectory(diagnostics);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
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
            manager.Patterns.Transform.Pattern.Resize(1400 * scale, 720 * scale);

            // 集合: the empty series is called out, the series lists its season.
            WaitForId(manager, "ManagementViewCollections", NavigationTimeout, process).Patterns.SelectionItem.Pattern.Select();
            var collectionList = WaitForId(manager, "ManagementCollectionList", NavigationTimeout, process);
            var series = WaitFor(() => collectionList.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("繁花; 剧集 · 1 季 · 2 集"))),
                NavigationTimeout, process, "series row");
            WaitFor(() => WaitForId(manager, "ManagementCollectionsAttention", NavigationTimeout, process).Name.Contains('1') ? manager : null,
                NavigationTimeout, process, "empty collection counted");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "collections-1400.png"));
            series.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => WaitForId(manager, "MetadataWorkbenchName", NavigationTimeout, process).Patterns.Value.Pattern.Value.Value == "繁花" ? manager : null,
                NavigationTimeout, process, "series in the shared editor");
            Assert.Null(manager.FindFirstDescendant(c => c.ByAutomationId("MetadataWorkbenchOrganizationTab")) is { IsOffscreen: false } ? manager : null);
            SelectMediaEditorSection(manager, "ManagementSection", 2, process);
            var members = WaitForId(manager, "ManagementMemberList", NavigationTimeout, process);
            var season = WaitFor(() => members.FindFirstDescendant(c => c.ByName("编辑第 1 季")), NavigationTimeout, process, "season member");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "series-members-1400.png"));

            // A season lists its episodes; renumbering is a recorded grouping change that offers undo.
            season.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => WaitForId(manager, "ManagementMemberList", NavigationTimeout, process).FindFirstDescendant(c => c.ByName("编辑繁花 第 1 集")),
                NavigationTimeout, process, "season episodes");
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementBreadcrumb")) is not null || manager.FindFirstDescendant(c => c.ByName("转到繁花")) is not null ? manager : null,
                NavigationTimeout, process, "path to the series");
            WaitForId(manager, "ManagementRenumber", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementFilesNotice")) is { IsOffscreen: false } notice ? notice : null,
                NavigationTimeout, process, "renumber recorded");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "season-members-1400.png"));

            // 文件: the missing file needs attention and can be located.
            WaitForId(manager, "ManagementViewFiles", NavigationTimeout, process).Patterns.SelectionItem.Pattern.Select();
            var fileList = WaitForId(manager, "ManagementFileList", NavigationTimeout, process);
            var lost = WaitFor(() => fileList.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Lost.mkv; 文件缺失; 媒体文件 · 属于 Lost; 上次位于 " + directory.Path))),
                NavigationTimeout, process, "missing file row");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "files-1400.png"));
            lost.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementFileRelocate")) is { IsOffscreen: false } relocate ? relocate : null,
                NavigationTimeout, process, "locate action for the missing file");
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "file-missing-1400.png"));
            manager.Patterns.Transform.Pattern.Resize(800 * scale, 720 * scale);
            Thread.Sleep(1000);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "file-missing-800.png"));
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementFileList")) is { IsOffscreen: false } list ? list : null,
                NavigationTimeout, process, "file list after closing the file");
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "files-800.png"));
            manager.Patterns.Window.Pattern.Close();
        }
        catch
        {
            foreach (var window in automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id)))
            {
                OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "failure-" + window.Properties.NativeWindowHandle.ValueOrDefault + ".png"));
                File.WriteAllLines(Path.Combine(diagnostics, "failure-" + window.Properties.NativeWindowHandle.ValueOrDefault + ".txt"),
                    window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} {element.Properties.AutomationId.ValueOrDefault}: {element.Properties.Name.ValueOrDefault}"));
            }
            throw;
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
