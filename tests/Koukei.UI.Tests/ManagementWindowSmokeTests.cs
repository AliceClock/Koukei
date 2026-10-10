using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Fact]
    public async Task Management_keeps_selection_across_filters_and_virtualizes_a_thousand_items()
    {
        using var directory = new TempDirectory("management-thousand");
        await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(TestContext.Current.CancellationToken);
            var context = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
            for (var index = 0; index < 1000; index++)
            {
                var item = new Koukei.Data.Entities.Video.Video { Name = $"Manage {index:0000}", DateCreated = DateTimeOffset.UtcNow.AddSeconds(index) };
                var path = Path.Combine(directory.Path, item.Name + ".mkv");
                var file = new Koukei.Data.Entities.MediaFile { Path = path
                    , FileName = Path.GetFileName(path), Extension = ".mkv",
                    Availability = Koukei.Data.Enums.MediaFileAvailability.Unmanaged };
                item.SetDefaultFileId(file.Id);
        item.Versions.SelectMany(version => version.Parts).Single(part => part.FileId == file.Id).File = file;  item.SetDefaultFileId(file.Id);
                context.Add(item);
            }
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "management", "thousand"); Directory.CreateDirectory(diagnostics);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = directory.Path;
        using var process = Process.Start(start)!; using var app = FlaUI.Core.Application.Attach(process.Id); using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            NavigateToStandardCategory(main, "NavVideoOther", "PageVideoLibrary", process);
            WaitForId(main, "MediaLibraryManageMedia", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var manager = WaitFor(() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(window => window.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero && window.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value && window.FindFirstDescendant(c => c.ByAutomationId("PageMediaOrganization")) is not null),
                StartupTimeout, process, "management window");
            manager.Patterns.Transform.Pattern.Move(0, 0);
            var scale = GetDpiForWindow(manager.Properties.NativeWindowHandle.Value) / 96d;
            manager.Patterns.Transform.Pattern.Resize(800 * scale, 640 * scale);
            var all = WaitForId(manager, "MediaOrganizationSelectAllMatching", NavigationTimeout, process);
            all.Patterns.Toggle.Pattern.Toggle();
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementScope")) is { } status && status.Name.Contains("已选 1000") ? status : null,
                StartupTimeout, process, "all matching IDs collected across pages");
            var list = WaitForId(manager, "MediaOrganizationInbox", NavigationTimeout, process);
            for (var page = 2; page <= 10; page++)
            {
                var more = WaitForId(manager, "MediaOrganizationLoadMore", NavigationTimeout, process);
                WaitFor(() => more.IsEnabled ? more : null, NavigationTimeout, process, "next page ready").Patterns.Invoke.Pattern.Invoke();
                var text = $"{page * 100} / 1000";
                WaitFor(() => manager.FindFirstDescendant(c => c.ByControlType(ControlType.Text).And(c.ByName("已显示 " + text))) is { } count ? count : null,
                    NavigationTimeout, process, "page " + page);
            }
            list.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            WaitFor(() => list.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Manage 0000"))), NavigationTimeout, process, "last item after scrolling 1000 items");
            Assert.True(list.FindAllChildren(c => c.ByControlType(ControlType.ListItem)).Length < 100, "The native list must only realize a viewport of containers.");
            Thread.Sleep(350); OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "1000-items-end.png"));
            var search = WaitForId(manager, "MediaOrganizationSearch", NavigationTimeout, process).FindFirstDescendant(c => c.ByControlType(ControlType.Edit));
            Assert.NotNull(search);
            search.Patterns.Value.Pattern.SetValue("Manage 0999");
            // Checked items outside the current view are counted in the selection bar.
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementSelectionCount")) is { } status && status.Name.Contains("另有 999") ? status : null,
                NavigationTimeout, process, "hidden checked items survive search");
            WaitForId(manager, "ManagementBatch", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            // The header states the batch size; the editor's own title gives way to the form in short windows.
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationSummary")) is { } status && status.Name.Contains("1000") ? status : null,
                StartupTimeout, process, "batch target snapshot includes hidden IDs");
            manager.Patterns.Window.Pattern.Close();
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task Management_preserves_independent_selection_and_unsaved_edits(int themeIndex) =>
        RunManagementWorkspaceAsync(themeIndex);

    private async Task RunManagementWorkspaceAsync(int themeIndex)
    {
        using var directory = new TempDirectory("management-ui");
        await using (var services = new ServiceCollection().AddKoukeiApplication(Path.Combine(directory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName)).BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(TestContext.Current.CancellationToken);
            for (var index = 0; index < 3; index++)
            {
                var path = Path.Combine(directory.Path, $"Manage {index:0000}.mkv");
                await File.WriteAllBytesAsync(path, [0], TestContext.Current.CancellationToken);
                await scope.ServiceProvider.GetRequiredService<IMediaImportBus>().CommitPreparedAsync(new()
                {
                    DetectedKind = MediaLibraryItemKind.Video, Category = MediaLibraryCategory.OtherVideo, Title = $"Manage {index:0000}",
                    File = new() { Path = path, Extension = ".mkv" }
                }, TestContext.Current.CancellationToken);
            }
        }
        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "management", $"theme-{themeIndex}");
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
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            NavigateToStandardCategory(main, "NavVideoOther", "PageVideoLibrary", process);
            var launch = WaitForId(main, "MediaLibraryManageMedia", NavigationTimeout, process);
            WaitForId(main, "MediaLibraryManageMedia", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            AutomationElement? FindManager() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(window => window.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero &&
                    window.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value &&
                    window.FindFirstDescendant(c => c.ByAutomationId("PageMediaOrganization")) is not null);
            var manager = WaitFor(FindManager, StartupTimeout, process, "management window");
            var scale = GetDpiForWindow(manager.Properties.NativeWindowHandle.Value) / 96d;
            manager.Patterns.Transform.Pattern.Move(0, 0);
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                manager.Patterns.Transform.Pattern.Resize(width * scale, 520 * scale);
                manager.Patterns.Transform.Pattern.Move(0, 0);
                var visibleList = WaitForId(manager, "MediaOrganizationInbox", NavigationTimeout, process);
                WaitFor(() => visibleList.BoundingRectangle.Height >= 168 * scale ? visibleList : null,
                    NavigationTimeout, process, "two complete rows at " + width);
                Thread.Sleep(1000); // Allow the compositor to finish resizing before visual evidence is captured.
                var summary = WaitForId(manager, "MediaOrganizationSummary", NavigationTimeout, process);
                var search = WaitForId(manager, "MediaOrganizationSearch", NavigationTimeout, process);
                // The header ends with the status line or, beside it, the view switcher, whichever is lower.
                var views = WaitForId(manager, "ManagementViews", NavigationTimeout, process);
                var headerBottom = Math.Max(summary.BoundingRectangle.Bottom, views.BoundingRectangle.Bottom);
                Assert.InRange((search.BoundingRectangle.Top - headerBottom) / scale, 0, 36);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"list-{width}.png"));
            }
            var list = WaitForId(manager, "MediaOrganizationInbox", NavigationTimeout, process);
            var rowButton = WaitFor(() => list.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Manage 0000"))), StartupTimeout, process, "management media");
            var row = rowButton.Parent;
            while (row.ControlType != ControlType.ListItem) row = row.Parent;
            row.Patterns.SelectionItem.Pattern.AddToSelection();
            Assert.Null(manager.FindFirstDescendant(c => c.ByAutomationId("MetadataWorkbenchName")));
            rowButton.Patterns.Invoke.Pattern.Invoke();
            var name = WaitForId(manager, "MetadataWorkbenchName", NavigationTimeout, process);
            WaitFor(() => name.Patterns.Value.Pattern.Value.Value == "Manage 0000" ? name : null, NavigationTimeout, process, "loaded editor");
            name.Patterns.Value.Pattern.SetValue("Section navigation edit");
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                manager.Patterns.Transform.Pattern.Resize(width * scale, 520 * scale);
                manager.Patterns.Transform.Pattern.Move(0, 0);
                Thread.Sleep(1000);
                var body = WaitForId(manager, "ManagementInformationViewport", NavigationTimeout, process);
                var scopeText = WaitForId(manager, "ManagementScope", NavigationTimeout, process);
                // UIA reports a scroll viewer as the union of its partly visible children, so the check is on
                // the end of the form instead: scrolled to the end, its lowest element sits above the footer.
                Assert.True(body.Patterns.Scroll.IsSupported);
                body.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
                Thread.Sleep(500);
                var formEnd = body.FindAllDescendants()
                    .Where(element => !element.IsOffscreen && element.BoundingRectangle.Height > 0 && element.ControlType != ControlType.ScrollBar)
                    .Max(element => element.BoundingRectangle.Bottom);
                Assert.InRange((scopeText.BoundingRectangle.Top - formEnd) / scale, 0, 48);
                SelectMediaEditorSection(manager, "ManagementSection", 1, process);
                // Images and files apply right away, so their sections offer undo instead of a save button.
                WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MetadataWorkbenchSave")) is not { IsOffscreen: false } ? manager : null,
                    NavigationTimeout, process, "no save button for images");
                Assert.Null(manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationPreviewApply")) is { IsOffscreen: false } ? manager : null);
                Thread.Sleep(350);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"editor-images-{width}.png"));
                SelectMediaEditorSection(manager, "ManagementSection", 2, process);
                Thread.Sleep(350);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"editor-files-{width}.png"));
                SelectMediaEditorSection(manager, "ManagementSection", 3, process);
                Thread.Sleep(350);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"editor-advanced-{width}.png"));
                SelectMediaEditorSection(manager, "ManagementSection", 0, process);
                WaitFor(() => body.Patterns.Scroll.Pattern.VerticalScrollPercent.Value > 95 ? body : null,
                    NavigationTimeout, process, "editor region keeps its scroll position");
                body.Patterns.Scroll.Pattern.SetScrollPercent(-1, 0);
                name = WaitForId(manager, "MetadataWorkbenchName", NavigationTimeout, process);
                Assert.Equal("Section navigation edit", name.Patterns.Value.Pattern.Value.Value);
                Assert.False(WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process).IsOffscreen);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"editor-spacing-{width}.png"));
            }
            name.Patterns.Value.Pattern.SetValue(string.Empty);
            name.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            // Edits are not kept as drafts: leaving an edited item asks to save, not save, or stay.
            var leaveDiscard = WaitFor(() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .Select(root => root.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("不保存")))).FirstOrDefault(button => button is not null),
                NavigationTimeout, process, "leave confirmation");
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "leave-confirmation.png"));
            leaveDiscard.Patterns.Invoke.Pattern.Invoke();
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "after-escape.png"));
            File.WriteAllLines(Path.Combine(diagnostics, "after-escape.txt"), manager.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} {element.Properties.AutomationId.ValueOrDefault}: {element.Properties.Name.ValueOrDefault}"));
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("ManagementScope"))?.Properties.Name.ValueOrDefault?.Contains("已选 1") == true ? manager : null,
                NavigationTimeout, process, "selection independent from edited item");
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "first-round.png"));
            WaitForId(manager, "ManagementBatch", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                manager.Patterns.Transform.Pattern.Resize(width * scale, 520 * scale);
                manager.Patterns.Transform.Pattern.Move(0, 0);
                Thread.Sleep(1000);
                var body = WaitForId(manager, "ManagementInformationViewport", NavigationTimeout, process);
                var scopeText = WaitForId(manager, "ManagementScope", NavigationTimeout, process);
                body.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
                WaitFor(() => body.Patterns.Scroll.Pattern.VerticalScrollPercent.Value > 95 ? body : null,
                    NavigationTimeout, process, "last grouping fields are reachable");
                var lastStatus = WaitForId(manager, "MediaOrganizationParentIndexNumber", NavigationTimeout, process);
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"batch-bottom-{width}.png"));
                Assert.False(lastStatus.IsOffscreen);
                Assert.True(lastStatus.BoundingRectangle.Bottom <= scopeText.BoundingRectangle.Top,
                    $"Last grouping field {lastStatus.BoundingRectangle} must be fully above footer {scopeText.BoundingRectangle}.");
                body.Patterns.Scroll.Pattern.SetScrollPercent(-1, 0);
                WaitFor(() => body.Patterns.Scroll.Pattern.VerticalScrollPercent.Value < 1 ? body : null,
                    NavigationTimeout, process, "grouping form returns to its start");
                var previewAction = WaitForId(manager, "MediaOrganizationPreviewApply", NavigationTimeout, process);
                Assert.False(previewAction.IsOffscreen, $"Width {width}: window {manager.BoundingRectangle}, action {previewAction.BoundingRectangle}, body {body.BoundingRectangle}");
                OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, $"batch-spacing-{width}.png"));
            }
            WaitForId(manager, "ManagementBack", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationInbox")) is { IsOffscreen: false } visible ? visible : null,
                NavigationTimeout, process, "back navigation completes before closing");
            manager.Patterns.Window.Pattern.Close();
            WaitFor(() => FindManager() is null ? main : null, NavigationTimeout, process, "view state saved on close");
            var savedPath = Assert.Single(Directory.GetFiles(Path.Combine(directory.Path, "ManagementDrafts"), "*.json"));
            using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(savedPath)))
            {
                // Selection and view survive a restart; discarded edits do not come back as drafts.
                Assert.Equal(1, json.RootElement.GetProperty("CheckedIds").GetArrayLength());
                Assert.False(json.RootElement.TryGetProperty("MetadataDrafts", out _));
            }
            WaitForId(main, "MediaLibraryManageMedia", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            manager = WaitFor(FindManager, NavigationTimeout, process, "restored management");
            // Reopening uses the default placement, which can put the notice outside the desktop.
            manager.Patterns.Transform.Pattern.Move(0, 0);
            manager.Patterns.Transform.Pattern.Resize(800 * scale, 520 * scale);
            rowButton = WaitFor(() => manager.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Manage 0000"))), NavigationTimeout, process, "restored row");
            rowButton.Patterns.Invoke.Pattern.Invoke();
            name = WaitForId(manager, "MetadataWorkbenchName", NavigationTimeout, process);
            WaitFor(() => name.Patterns.Value.Pattern.Value.Value == "Manage 0000" ? name : null, NavigationTimeout, process, "library value, not a draft");
            name.Patterns.Value.Pattern.SetValue("Retained management edit");
            WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => !WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process).IsEnabled ? manager : null,
                NavigationTimeout, process, "explicit single-item save");
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "saved.png"));
            var notice = WaitForId(manager, "MediaOrganizationStatus", NavigationTimeout, process);
            // The position row is always shown; the title gives way to the form in short windows.
            var heading = WaitForId(manager, "ManagementPrevious", NavigationTimeout, process);
            var headingWithNotice = heading.BoundingRectangle.Top;
            // UIA Invoke does not activate the window; foreground and focus are timer prerequisites.
            ActivateFeedbackTestWindow(manager, process);
            name.Focus();
            var noticeBounds = notice.BoundingRectangle;
            MovePointerWithInput(noticeBounds.Left + noticeBounds.Width / 2, noticeBounds.Top + noticeBounds.Height / 2);
            File.WriteAllText(Path.Combine(diagnostics, "notice-hover.txt"), $"Notice: {noticeBounds}; mouse: {FlaUI.Core.Input.Mouse.Position}; manager: {manager.BoundingRectangle}");
            WaitFor(() => noticeBounds.Contains(FlaUI.Core.Input.Mouse.Position) ? manager : null,
                NavigationTimeout, process, "pointer is inside the success notice");
            Thread.Sleep(500);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "notice-hover.png"));
            Thread.Sleep(5500);
            Assert.False(notice.IsOffscreen); // Hover pauses the five-second lifetime.
            MovePointerWithInput(manager.BoundingRectangle.Left + 10, manager.BoundingRectangle.Top + 10);
            name.Focus();
            WaitFor(() => name.Properties.HasKeyboardFocus.ValueOrDefault && FeedbackTestForegroundWindow() == new IntPtr(manager.Properties.NativeWindowHandle.Value) ? name : null,
                NavigationTimeout, process, "editor focus outside notice in foreground window");
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationStatus")) is not { IsOffscreen: false } ? manager : null,
                NavigationTimeout, process, "success feedback auto-collapses after hover ends");
            WaitFor(() => heading.BoundingRectangle.Top < headingWithNotice - 8 ? heading : null,
                NavigationTimeout, process, "closed notice releases its layout space");
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "notice-closed.png"));
            name.Patterns.Value.Pattern.SetValue("Retained management edit reviewed");
            WaitFor(() => WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process) is { IsEnabled: true } save ? save : null,
                NavigationTimeout, process, "next save ready").Patterns.Invoke.Pattern.Invoke();
            notice = WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationStatus")) is { IsOffscreen: false } visible ? visible : null,
                NavigationTimeout, process, "new operation reopens feedback");
            ActivateFeedbackTestWindow(main, process);
            Thread.Sleep(5500);
            Assert.False(notice.IsOffscreen); // A background window must not consume reading time.
            ActivateFeedbackTestWindow(manager, process);
            var closeNotice = notice.FindFirstDescendant(c => c.ByControlType(ControlType.Button));
            Assert.NotNull(closeNotice);
            closeNotice.Focus();
            WaitFor(() => closeNotice.Properties.HasKeyboardFocus.ValueOrDefault ? closeNotice : null,
                NavigationTimeout, process, "notice close button has keyboard focus");
            Thread.Sleep(5500);
            Assert.False(notice.IsOffscreen); // Keyboard focus also pauses the timer.
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            WaitFor(() => manager.FindFirstDescendant(c => c.ByAutomationId("MediaOrganizationStatus")) is not { IsOffscreen: false } ? manager : null,
                NavigationTimeout, process, "keyboard closes the notice");
            WaitFor(() => manager.FindAllDescendants().FirstOrDefault(element => element.Properties.HasKeyboardFocus.ValueOrDefault &&
                    !element.Properties.IsOffscreen.ValueOrDefault && element.Properties.BoundingRectangle.ValueOrDefault.Height > 0),
                NavigationTimeout, process, "focus returns to visible page content");
            SelectMediaEditorSection(manager, "ManagementSection", 0, process);
            WaitForId(manager, "MediaOrganizationKeepCurrent", NavigationTimeout, process).Patterns.SelectionItem.Pattern.Select();
            // A single item saves its grouping with the same button as its information, without a preview page.
            WaitFor(() => WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process) is { IsEnabled: true } save ? save : null,
                NavigationTimeout, process, "grouping change ready to save").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => !WaitForId(manager, "MetadataWorkbenchSave", NavigationTimeout, process).IsEnabled ? manager : null,
                NavigationTimeout, process, "grouping saved with the item");
            Assert.Null(manager.FindFirstDescendant(c => c.ByAutomationId("ManagementReviewApply")) is { IsOffscreen: false } ? manager : null);
            Thread.Sleep(350);
            OwnedWindowCapture.Save(manager, Path.Combine(diagnostics, "grouping-saved.png"));
            // History and undo is a header button now, not an overflow menu item.
            WaitForId(manager, "MediaOrganizationHistory", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var historyList = WaitForId(manager, "ManagementReviewList", NavigationTimeout, process);
            WaitFor(() => historyList.FindFirstDescendant(c => c.ByControlType(ControlType.Button)), NavigationTimeout, process, "history operation").Patterns.Invoke.Pattern.Invoke();
            var restore = WaitForId(manager, "ManagementReviewApply", NavigationTimeout, process);
            WaitFor(() => restore.IsEnabled && restore.Name.Contains("恢复 1") ? restore : null, NavigationTimeout, process, "undo preview");
            restore.Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => manager.FindFirstDescendant(c => c.ByName("成功 1 项 · 未完成 0 项")), NavigationTimeout, process, "undo result");
            manager.Patterns.Window.Pattern.Close();
        }
        catch
        {
            foreach (var window in automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id)))
            {
                OwnedWindowCapture.Save(window, Path.Combine(diagnostics, "failure-" + window.Properties.NativeWindowHandle.ValueOrDefault + ".png"));
                File.WriteAllLines(Path.Combine(diagnostics, "failure-" + window.Properties.NativeWindowHandle.ValueOrDefault + ".txt"), window.FindAllDescendants().Select(element => $"{element.Properties.ControlType.ValueOrDefault} {element.Properties.AutomationId.ValueOrDefault}: {element.Properties.Name.ValueOrDefault}"));
            }
            throw;
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
    private static void ActivateFeedbackTestWindow(AutomationElement window, Process process)
    {
        var handle = new IntPtr(window.Properties.NativeWindowHandle.Value);
        window.Focus();
        FeedbackTestSetForegroundWindow(handle);
        if (FeedbackTestForegroundWindow() == handle) return;
        var title = window.FindFirstDescendant(c => c.ByControlType(ControlType.TitleBar));
        Assert.NotNull(title);
        title.Click();
        FeedbackTestSetForegroundWindow(handle);
        WaitFor(() => FeedbackTestForegroundWindow() == handle ? window : null,
            NavigationTimeout, process, "feedback test window is foreground");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr FeedbackTestForegroundWindow();

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetForegroundWindow")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool FeedbackTestSetForegroundWindow(IntPtr handle);

}
