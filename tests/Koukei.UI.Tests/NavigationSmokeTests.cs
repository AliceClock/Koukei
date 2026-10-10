using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Capturing;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Tests.Infrastructure;
using Koukei.UI.Services;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Sdk;

namespace Koukei.UI.Tests;

[Trait("Category", "UIAutomation")]
public sealed partial class NavigationSmokeTests
{
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan NavigationTimeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Import_wizard_analyzes_chosen_sources_and_restores_its_preview(int themeIndex)
    {
        using var dataDirectory = new TempDirectory("import-wizard-ui");
        using var dpiScope = new PerMonitorDpiScope();
        var executablePath = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "import-wizard", $"theme-{themeIndex}");
        Directory.CreateDirectory(diagnostics);
        var startInfo = new ProcessStartInfo(executablePath)
        { WorkingDirectory = Path.GetDirectoryName(executablePath)!, UseShellExecute = false };
        startInfo.Environment["KOUKEI_USER_DATA_HOME"] = dataDirectory.Path;
        startInfo.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(startInfo)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)),
                StartupTimeout, process, "wizard test main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            NavigateToStandardCategory(main, "NavVideoOther", "PageVideoLibrary", process);
            var launch = WaitForId(main, "MediaLibraryAddMedia", NavigationTimeout, process);
            launch.Patterns.Invoke.Pattern.Invoke();

            AutomationElement? FindWizard() => automation.GetDesktop()
                .FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(candidate => candidate.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero &&
                    candidate.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value &&
                    ImportWindowLookup.IsImportWindow(candidate));

            var wizard = WaitFor(FindWizard, NavigationTimeout, process, "import wizard");
            var step = WaitForId(wizard, "MediaImportCurrentStep", NavigationTimeout, process);
            // 添加视频 names its family; it is not locked to the open tab, so it can add to any video category.
            Assert.Equal("添加视频", step.Name);
            Assert.Null(wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportSteps")));
            Assert.Null(wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportPreviousStep")));
            var scale = GetDpiForWindow(wizard.Properties.NativeWindowHandle.Value) / 96d;
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                ResizeWindow(wizard, width * scale, (width == 560 ? 480 : 640) * scale);
                Thread.Sleep(250);
                // Choosing sources starts the analysis, so the empty window offers the pickers, not a start button.
                var choose = WaitForId(wizard, "MediaImportEmptyStageFiles", NavigationTimeout, process);
                Assert.False(choose.IsOffscreen);
                Assert.True(choose.BoundingRectangle.Right <= wizard.BoundingRectangle.Right);
                Assert.True(choose.BoundingRectangle.Bottom <= wizard.BoundingRectangle.Bottom);
                Assert.Null(wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportNextStep")) is { IsOffscreen: false } shown ? shown : null);
                OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, $"sources-{width}.png"));
            }

            var path = VideoPreviewFixture.Create(dataDirectory.Path);
            WaitForId(wizard, "MediaImportEmptyStageFiles", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var filename = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c =>
                c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)), NavigationTimeout, process, "file picker");
            filename.Patterns.Value.Pattern.SetValue(path);
            // Confirm with Enter, as the workspace test does; the dialog's Open button is not always exposed as "1".
            filename.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            wizard = WaitFor(FindWizard, NavigationTimeout, process, "wizard after native picker");
            Assert.Null(wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportCommit")));
            // Choosing the file starts the analysis; the window goes straight to the preview library,
            // media management over a database of its own.
            var commit = WaitFor(() => wizard.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } value ? value : null,
                StartupTimeout, process, "analyzed file in the preview");
            Assert.Contains("1", commit.Name);
            Assert.Equal("添加视频", WaitForId(wizard, "PageMediaOrganization", NavigationTimeout, process).Name);
            Assert.Equal(0, ReadLibraryItemCount(dataDirectory.Path));
            ResizeWindow(wizard, 560 * scale, 480 * scale);
            Thread.Sleep(400);
            Assert.True(commit.BoundingRectangle.Right <= wizard.BoundingRectangle.Right);
            Assert.True(commit.BoundingRectangle.Bottom <= wizard.BoundingRectangle.Bottom);
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "preview-minimum.png"));
            ResizeWindow(wizard, 1400 * scale, 640 * scale);
            if (wizard.Patterns.Transform.TryGetPattern(out var placement)) placement!.Move(0, 0);
            Thread.Sleep(800);
            var previewList = WaitForId(wizard, "MediaOrganizationInbox", NavigationTimeout, process);
            WaitFor(() => previewList.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name.Contains("preview", StringComparison.OrdinalIgnoreCase)),
                NavigationTimeout, process, "previewed item").Patterns.Invoke.Pattern.Invoke();
            var nameField = WaitForId(wizard, "MetadataWorkbenchName", NavigationTimeout, process);
            WaitFor(() => nameField.Patterns.Value.Pattern.Value.Value == "Import preview" ? nameField : null, NavigationTimeout, process, "loaded preview editor");
            nameField.Patterns.Value.Pattern.SetValue("Retained wizard edit");
            WaitFor(() => WaitForId(wizard, "MetadataWorkbenchSave", NavigationTimeout, process) is { IsEnabled: true } save ? save : null,
                NavigationTimeout, process, "preview edit ready to save").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => wizard.FindFirstDescendant(c => c.ByAutomationId("MetadataWorkbenchSave")) is not { IsEnabled: true, IsOffscreen: false } ? wizard : null,
                NavigationTimeout, process, "saved preview edit");
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "preview-editor.png"));
            wizard.Patterns.Window.Pattern.Close();
            WaitFor(() => FindWizard() is null ? main : null, NavigationTimeout, process, "saved preview draft");
            var draftPath = Assert.Single(Directory.GetFiles(Path.Combine(dataDirectory.Path, "ImportDrafts"), "*.json"));
            var saved = JsonSerializer.Deserialize<MediaImportDraft>(File.ReadAllText(draftPath))!;
            Assert.Equal(5, saved.Version);
            Assert.Single(saved.Groups);
            // Analysed files were written to the preview, not to the library.
            Assert.All(saved.Groups.SelectMany(group => group.Versions).SelectMany(version => version.Files), file => Assert.NotNull(file.CommittedId));
            Assert.Single(Directory.GetDirectories(Path.Combine(dataDirectory.Path, "ImportPreviews")));
            Assert.Equal(0, ReadLibraryItemCount(dataDirectory.Path));

            var supplement = Path.Combine(dataDirectory.Path, "supplement");
            Directory.CreateDirectory(Path.Combine(supplement, "nested"));
            File.Copy(path, Path.Combine(supplement, "nested", "additional.avi"));
            saved.WizardSources.Add(new MediaImportWizardSource { Path = supplement, IsFolder = true, HasStarted = true, State = MediaImportSourceState.Completed });
            saved.WizardStep = MediaImportWizardStep.Sources;
            File.WriteAllText(draftPath, JsonSerializer.Serialize(saved));
            launch.Patterns.Invoke.Pattern.Invoke();
            wizard = WaitFor(FindWizard, NavigationTimeout, process, "restored preview");
            Thread.Sleep(1500);
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "preview-restored.png"));
            // The preview reopens where it was left (here, the item editor) with the edit made in it.
            if (wizard.FindFirstDescendant(c => c.ByAutomationId("ManagementBack")) is { IsOffscreen: false } back)
                back.Patterns.Invoke.Pattern.Invoke();
            previewList = WaitForId(wizard, "MediaOrganizationInbox", NavigationTimeout, process);
            WaitFor(() => previewList.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name.Contains("Retained wizard edit")),
                StartupTimeout, process, "restored preview edit");
            // Sources are listed under 来源 in the preview; scanning a folder's subfolders analyses them straight away.
            var sources = WaitForId(wizard, "PreviewSources", NavigationTimeout, process);
            Assert.Contains("2", sources.Name);
            sources.Patterns.ExpandCollapse.Pattern.Expand();
            var supplementSource = WaitFor(() => automation.GetDesktop().FindAllDescendants(c => c.ByControlType(ControlType.MenuItem))
                .FirstOrDefault(item => item.Name.StartsWith("supplement", StringComparison.Ordinal)), NavigationTimeout, process, "supplement source");
            supplementSource.Patterns.ExpandCollapse.Pattern.Expand();
            WaitFor(() => automation.GetDesktop().FindAllDescendants(c => c.ByControlType(ControlType.MenuItem)).FirstOrDefault(item => item.Name == "补扫子文件夹"),
                NavigationTimeout, process, "scan subfolders").Patterns.Invoke.Pattern.Invoke();
            WaitFor(() => wizard.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } ready && ready.Name.Contains('2') ? ready : null,
                StartupTimeout, process, "recursive supplement in the preview");
            previewList = WaitForId(wizard, "MediaOrganizationInbox", NavigationTimeout, process);
            WaitFor(() => previewList.FindAllDescendants(c => c.ByControlType(ControlType.Button)).FirstOrDefault(b => b.Name.Contains("Retained wizard edit")),
                NavigationTimeout, process, "preview edit kept after adding sources");
            wizard.Patterns.Window.Pattern.Close();
            WaitFor(() => FindWizard() is null ? main : null, NavigationTimeout, process, "saved supplemented preview");
            saved = JsonSerializer.Deserialize<MediaImportDraft>(File.ReadAllText(draftPath))!;
            Assert.Equal(2, saved.Groups.Count);
            Assert.True(saved.WizardSources.Single(source => source.Path == supplement).IncludeSubdirectories);

            // Without a preview, a restored draft opens on its queue. Restore a real, isolated queue of
            // 1,000 files that were never written anywhere to exercise container recycling.
            Directory.Delete(Path.Combine(dataDirectory.Path, "ImportPreviews"), recursive: true);
            foreach (var file in saved.Groups.SelectMany(group => group.Versions).SelectMany(version => version.Files))
            { file.CommittedId = null; file.CommitStatus = null; file.State = MediaImportFileState.Ready; }
            foreach (var group in saved.Groups) { group.ResultId = null; group.IsNewMedia = false; group.MetadataState = MediaImportMetadataState.None; }

            // Restore a real, isolated queue of 1,000 files to exercise container recycling.
            var template = JsonSerializer.Serialize(saved.Groups[0]);
            for (var index = saved.Groups.Count; index < 1000; index++)
            {
                var group = JsonSerializer.Deserialize<MediaImportGroupDraft>(template)!;
                group.Id = Guid.NewGuid(); group.Title = $"Candidate {index:D4}";
                var version = Assert.Single(group.Versions); version.Id = Guid.NewGuid();
                var file = Assert.Single(version.Files);
                var targetPath = Path.Combine(dataDirectory.Path, $"candidate-{index:D4}.avi");
                File.Copy(path, targetPath);
                var info = new FileInfo(targetPath);
                file.Id = Guid.NewGuid(); file.Path = targetPath; file.Length = info.Length; file.ModifiedUtc = info.LastWriteTimeUtc;
                var probe = file.Probe!;
                file.Probe = new MediaFileProbeResult { Path = targetPath, Extension = probe.Extension, FileSize = info.Length,
                    LastModified = info.LastWriteTimeUtc, Duration = probe.Duration, Width = probe.Width, Height = probe.Height,
                    ContainerFormat = probe.ContainerFormat, Streams = probe.Streams };
                saved.Groups.Add(group);
            }
            saved.ShowEditor = false; saved.CurrentId = null; saved.QueueOffset = 0;
            File.WriteAllText(draftPath, JsonSerializer.Serialize(saved));
            launch.Patterns.Invoke.Pattern.Invoke();
            wizard = WaitFor(FindWizard, NavigationTimeout, process, "large restored queue");
            WaitFor(() => wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportCommit")) is { IsEnabled: true } button && button.Name.Contains("1000") ? button : null,
                StartupTimeout, process, "1,000 restored candidates");
            var feedback = wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportStatus"));
            feedback?.FindFirstDescendant(c => c.ByControlType(ControlType.Button))?.Patterns.Invoke.Pattern.Invoke();
            wizard.Patterns.Transform.Pattern.Move(0, 0);
            AutomationElement queue = null!;
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                wizard.Patterns.Transform.Pattern.Resize(width * scale, (width == 560 ? 480 : 640) * scale);
                Thread.Sleep(1000);
                queue = WaitForId(wizard, "MediaImportQueue", NavigationTimeout, process);
                var hint = WaitForId(wizard, "MediaImportViewCount", NavigationTimeout, process);
                var scope = WaitForId(wizard, "MediaImportCommitScope", NavigationTimeout, process);
                var primary = WaitForId(wizard, "MediaImportCommit", NavigationTimeout, process);
                Assert.InRange((queue.BoundingRectangle.Top - hint.BoundingRectangle.Bottom) / scale, 0, 24);
                Assert.InRange((scope.BoundingRectangle.Top - queue.BoundingRectangle.Bottom) / scale, 0, 32);
                Assert.False(primary.IsOffscreen);
                Assert.True(primary.BoundingRectangle.Bottom <= wizard.BoundingRectangle.Bottom);
                if (width >= 800)
                    Assert.True(scope.BoundingRectangle.Top < primary.BoundingRectangle.Bottom &&
                        scope.BoundingRectangle.Bottom > primary.BoundingRectangle.Top,
                        "The scope and primary command should share a row when there is enough room.");
                OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, $"queue-spacing-{width}.png"));
            }
            wizard.Patterns.Transform.Pattern.Resize(560 * scale, 480 * scale);
            Thread.Sleep(300);
            queue = WaitForId(wizard, "MediaImportQueue", NavigationTimeout, process);
            var rows = queue.FindAllDescendants(c => c.ByControlType(ControlType.ListItem));
            Assert.InRange(rows.Length, 2, 100);
            var viewport = queue.BoundingRectangle;
            Assert.True(rows.Count(row => !row.IsOffscreen && row.BoundingRectangle.Top >= viewport.Top && row.BoundingRectangle.Bottom <= viewport.Bottom) >= 2,
                "The minimum window must show two complete candidates.");
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "queue-1000-minimum.png"));
            var first = rows.First(row => !row.IsOffscreen);
            first.Patterns.SelectionItem.Pattern.AddToSelection();
            var searchBox = WaitForId(wizard, "MediaImportCandidateSearch", NavigationTimeout, process);
            var searchEdit = searchBox.Patterns.Value.IsSupported ? searchBox : searchBox.FindFirstDescendant(c => c.ByControlType(ControlType.Edit));
            searchEdit!.Patterns.Value.Pattern.SetValue("Candidate 0999");
            Thread.Sleep(300);
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "queue-hidden-selection.png"));
            File.WriteAllLines(Path.Combine(diagnostics, "queue-hidden-selection.txt"), wizard.FindAllDescendants()
                .Select(element => { try { return $"{element.Properties.ControlType.ValueOrDefault} {element.Properties.AutomationId.ValueOrDefault}: {element.Properties.Name.ValueOrDefault}"; } catch (System.Runtime.InteropServices.COMException) { return "Recycled automation element"; } }));
            WaitFor(() => wizard.FindFirstDescendant(c => c.ByAutomationId("MediaImportCommitScope"))?.Name.Contains("未在") == true ? wizard : null,
                NavigationTimeout, process, "hidden selected scope");
            searchEdit.Patterns.Value.Pattern.SetValue(string.Empty);
            WaitFor(() => queue.Patterns.Scroll.Pattern.VerticallyScrollable.Value ? queue : null,
                NavigationTimeout, process, "scrollable unfiltered queue after search refresh");
            queue.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
            WaitFor(() => queue.FindFirstDescendant(c => c.ByControlType(ControlType.Button).And(c.ByName("Candidate 0999"))),
                NavigationTimeout, process, "last virtualized candidate");
            OwnedWindowCapture.Save(wizard, Path.Combine(diagnostics, "queue-1000-end.png"));
            wizard.Patterns.Window.Pattern.Close();
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task Detail_card_pressed_background_reaches_the_artwork_edges(int artworkCase, int themeIndex)
    {
        using var dataDirectory = new TempDirectory("card-boundaries");
        await using (var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(dataDirectory.Path, KoukeiApplicationDefaults.DefaultDatabaseFileName))
            .BuildServiceProvider())
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync(TestContext.Current.CancellationToken);
            var path = Path.Combine(dataDirectory.Path, "card.mkv");
            await File.WriteAllBytesAsync(path, [0], TestContext.Current.CancellationToken);
            var imported = await scope.ServiceProvider.GetRequiredService<IMediaImportBus>().CommitPreparedAsync(new MediaImportCommitRequest
            {
                DetectedKind = MediaLibraryItemKind.Video,
                Category = MediaLibraryCategory.Movie,
                Title = artworkCase == 2 ? "A long cinematic title that should wrap gracefully without pushing playback commands outside the narrow window" : "Card boundary fixture",
                File = new MediaFileProbeResult { Path = path, Extension = ".mkv" }
            }, TestContext.Current.CancellationToken);
            if (artworkCase != 0)
            {
                var backgroundPath = Path.Combine(dataDirectory.Path, "backdrop.png");
                var logoPath = Path.Combine(dataDirectory.Path, "logo.png");
                using (var backdrop = new System.Drawing.Bitmap(1280, 720))
                using (var graphics = System.Drawing.Graphics.FromImage(backdrop))
                using (var brush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new System.Drawing.Rectangle(0, 0, 1280, 720), System.Drawing.Color.SteelBlue,
                    System.Drawing.Color.DarkSlateBlue, 30f))
                {
                    graphics.FillRectangle(brush, 0, 0, 1280, 720);
                    graphics.FillEllipse(System.Drawing.Brushes.Goldenrod, 820, 60, 220, 220);
                    backdrop.Save(backgroundPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                using (var logo = new System.Drawing.Bitmap(640, 240))
                using (var graphics = System.Drawing.Graphics.FromImage(logo))
                using (var font = new System.Drawing.Font("Segoe UI", 64, System.Drawing.FontStyle.Bold))
                {
                    graphics.Clear(System.Drawing.Color.Transparent);
                    graphics.DrawString("CINEMA", font, System.Drawing.Brushes.White, 80, 56);
                    logo.Save(logoPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                if (artworkCase == 2)
                {
                    await File.WriteAllTextAsync(backgroundPath, "invalid image", TestContext.Current.CancellationToken);
                    await File.WriteAllTextAsync(logoPath, "invalid image", TestContext.Current.CancellationToken);
                }
                var context = scope.ServiceProvider.GetRequiredService<Koukei.Data.KoukeiDbContext>();
                var movie = await context.Movies.FindAsync([imported.MediaItemId!.Value], TestContext.Current.CancellationToken);
                Assert.NotNull(movie);
                foreach (var artwork in new[]
                {
                    MediaArtworkTestData.Media(backgroundPath, Koukei.Data.Enums.LinkedImageType.Banner),
                    MediaArtworkTestData.Media(logoPath, Koukei.Data.Enums.LinkedImageType.Logo)
                })
                {
                    context.Add(artwork);
                    movie.Artwork.Add(artwork);
                    var sourcePath = artwork.ImageType == Koukei.Data.Enums.LinkedImageType.Banner ? backgroundPath : logoPath;
                    var destination = Path.Combine(dataDirectory.Path, "Assets", artwork.Asset.RelativePath);
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(sourcePath, destination);
                }
                await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
        }

        using var dpiScope = new PerMonitorDpiScope();
        var executablePath = RepositoryPaths.GetUiExecutablePath();
        var startInfo = new ProcessStartInfo(executablePath)
        {
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false
        };
        startInfo.Environment["KOUKEI_USER_DATA_HOME"] = dataDirectory.Path;
        var startupLog = Path.Combine(RepositoryPaths.Root, "TestResults", $"cinematic-{artworkCase}-{themeIndex}.log");
        startInfo.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = startupLog;
        using var process = Process.Start(startInfo)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        Window? window = null;
        try
        {
            window = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)),
                StartupTimeout, process, "the card boundary test window");
            window.Patterns.Window.Pattern.SetWindowVisualState(WindowVisualState.Normal);
            window.Focus();
            WaitForId(window, "PageHome", StartupTimeout, process);
            SelectNavigationItem(window, "NavSettings", process);
            WaitForId(window, "PageSettings", NavigationTimeout, process);
            WaitForId(window, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            NavigateToPosterCategory(window, "NavVideoMovie", process);
            var posterItem = WaitForId(window, "CinematicMediaPosterGrid", NavigationTimeout, process)
                .FindFirstDescendant(c => c.ByControlType(ControlType.ListItem));
            Assert.NotNull(posterItem);
            posterItem.Focus();
            FlaUI.Core.Input.Keyboard.Press(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            var card = WaitForId(window, "MemberCardRoot", NavigationTimeout, process);
            var originalBounds = window.BoundingRectangle;
            var bannerScale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            var bannerDiagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "banner-layout", $"cinematic-{artworkCase}-{themeIndex}");
            Directory.CreateDirectory(bannerDiagnostics);
            foreach (var width in new[] { 560, 800, 1280, 800, 560 })
            {
                window.Patterns.Transform.Pattern.Resize(width * bannerScale, (width == 560 ? 480 : 640) * bannerScale);
                Thread.Sleep(400);
                var play = WaitForId(window, "MediaDetailPlay", NavigationTimeout, process).BoundingRectangle;
                var favorite = WaitForId(window, "MediaDetailFavorite", NavigationTimeout, process).BoundingRectangle;
                Assert.InRange(Math.Abs(play.Top - favorite.Top), 0, bannerScale);
                Assert.True(play.Right <= favorite.Left && favorite.Right <= window.BoundingRectangle.Right,
                    "Banner commands must remain adjacent and inside the window.");
                Assert.True(play.Bottom <= window.BoundingRectangle.Bottom, "Playback must remain reachable in short windows.");
                Assert.True(play.Width <= 240 * bannerScale, "The primary action must not stretch across the banner.");
                var identity = WaitForId(window, artworkCase == 1 ? "MediaDetailLogo" : "MediaDetailTitle", NavigationTimeout, process).BoundingRectangle;
                // The header is left-aligned beside the cover: title and commands share a left edge.
                Assert.InRange(Math.Abs(identity.Left - play.Left), 0, 2 * bannerScale);
                Capture.Element(window).ToFile(Path.Combine(bannerDiagnostics, $"banner-{width}.png"));
                var scroller = WaitForId(window, "MediaDetailScrollViewer", NavigationTimeout, process);
                WaitForId(window, "MediaDetailVideoDetails", NavigationTimeout, process).Focus();
                Thread.Sleep(300);
                // Short windows cannot show both headings at once; scroll until each is visible.
                // Horizontal edges do not depend on the vertical scroll position.
                System.Drawing.Rectangle VisibleBounds(string automationId)
                {
                    for (var percent = 0; percent <= 100; percent += 10)
                    {
                        var bounds = WaitForId(window, automationId, NavigationTimeout, process).BoundingRectangle;
                        if (bounds.Width > 0 && bounds.Height > 0) return bounds;
                        scroller.Patterns.Scroll.Pattern.SetScrollPercent(-1, percent);
                        Thread.Sleep(150);
                    }
                    throw new XunitException($"{automationId} never scrolled into view.");
                }
                var version = VisibleBounds("MediaDetailVersionHeading");
                var facts = VisibleBounds("MediaDetailFactsHeading");
                // Version and playback stay in the main column; the information card sits beside it in wide
                // windows and moves below the main column (same left edge) in narrower ones.
                // The page's own width (window minus navigation) decides the breakpoint: Expanded starts at 960.
                if (scroller.BoundingRectangle.Width / bannerScale >= 960)
                    Assert.True(facts.Left > version.Right, "The information card must occupy the right column.");
                else
                    Assert.True(Math.Abs(version.Left - facts.Left) <= 2 * bannerScale,
                        $"The information card must share the main column when narrowing the window (facts {facts}, version {version}).");
                Capture.Element(window).ToFile(Path.Combine(bannerDiagnostics, $"information-{width}.png"));
                scroller.Patterns.Scroll.Pattern.SetScrollPercent(-1, 0);
                Thread.Sleep(200);
            }
            window.Patterns.Transform.Pattern.Resize(originalBounds.Width, originalBounds.Height);
            var item = WaitForId(window, "MediaDetailEpisodeList", NavigationTimeout, process)
                .FindFirstDescendant(c => c.ByControlType(ControlType.ListItem));
            Assert.NotNull(item);
            item.Patterns.ScrollItem.Pattern.ScrollIntoView();
            Thread.Sleep(400);
            card = WaitForId(window, "MemberCardRoot", NavigationTimeout, process);
            var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "card-boundaries");
            Directory.CreateDirectory(diagnostics);
            var bounds = card.BoundingRectangle;
            window.Focus();
            FlaUI.Core.Input.Mouse.MoveTo(new System.Drawing.Point((int)(bounds.Right + 20 * scale), (int)bounds.Top));
            Thread.Sleep(200);
            using var normal = new System.Drawing.Bitmap(Capture.Element(card).Bitmap);
            var y = normal.Height - (int)(8 * scale);
            var normalColor = normal.GetPixel(normal.Width / 2, y);
            FlaUI.Core.Input.Mouse.MoveTo(new System.Drawing.Point(
                (int)(bounds.Left + bounds.Width / 2), (int)(bounds.Bottom - 32 * scale)));
            FlaUI.Core.Input.Mouse.MoveBy(1, 1);
            FlaUI.Core.Input.Mouse.Down(FlaUI.Core.Input.MouseButton.Left);
            Thread.Sleep(250);
            Assert.True(bounds.Contains(FlaUI.Core.Input.Mouse.Position),
                $"Pointer {FlaUI.Core.Input.Mouse.Position} must be inside card {bounds}.");
            var capture = Capture.Element(card);
            capture.ToFile(Path.Combine(diagnostics, "detail-card-pressed.png"));
            using var bitmap = new System.Drawing.Bitmap(capture.Bitmap);
            var left = bitmap.GetPixel((int)(2 * scale), y);
            var center = bitmap.GetPixel(bitmap.Width / 2, y);
            var right = bitmap.GetPixel(bitmap.Width - (int)(2 * scale) - 1, y);
            var pointed = automation.FromPoint(FlaUI.Core.Input.Mouse.Position);
            Assert.True(normalColor.ToArgb() != center.ToArgb(),
                $"Press must change the background. Pointer hits {pointed.ControlType} '{pointed.Properties.Name.ValueOrDefault}' ({pointed.Properties.AutomationId.ValueOrDefault}); card {bounds}.");
            // Mica and rounded-edge antialiasing may differ by a channel level.
            // The stock inset leaves the unchanged page color at these samples.
            foreach (var edge in new[] { left, right })
            {
                Assert.InRange(Math.Abs(center.R - edge.R), 0, 2);
                Assert.InRange(Math.Abs(center.G - edge.G), 0, 2);
                Assert.InRange(Math.Abs(center.B - edge.B), 0, 2);
            }
            FlaUI.Core.Input.Mouse.MoveTo(window.BoundingRectangle.Right - 20, window.BoundingRectangle.Bottom - 20);
            FlaUI.Core.Input.Mouse.Up(FlaUI.Core.Input.MouseButton.Left);
            WaitForId(window, "MediaDetailVideoDetails", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "VideoDetailTitle", NavigationTimeout, process);
            foreach (var width in new[] { 560, 800, 1280 })
            {
                window.Patterns.Transform.Pattern.Resize(width * scale, 640 * scale);
                Thread.Sleep(400);
                var preview = WaitForId(window, "VideoDetailPreview", NavigationTimeout, process).BoundingRectangle;
                var titleBounds = WaitForId(window, "VideoDetailTitle", NavigationTimeout, process).BoundingRectangle;
                var play = WaitForId(window, "VideoDetailPlay", NavigationTimeout, process).BoundingRectangle;
                var favorite = WaitForId(window, "VideoDetailFavorite", NavigationTimeout, process).BoundingRectangle;
                Assert.InRange(Math.Abs(preview.Width * 9 / 16 - preview.Height), 0, scale);
                Assert.InRange(Math.Abs(preview.Left + preview.Width / 2 - titleBounds.Left - titleBounds.Width / 2), 0, scale);
                Assert.True(preview.Bottom <= titleBounds.Top && titleBounds.Bottom <= play.Top);
                Assert.True(favorite.Right <= window.BoundingRectangle.Right && play.Left >= window.BoundingRectangle.Left);
                Capture.Element(window).ToFile(Path.Combine(bannerDiagnostics, $"video-detail-{width}.png"));
                var detailScroller = WaitForId(window, "VideoDetailScrollViewer", NavigationTimeout, process);
                detailScroller.Patterns.Scroll.Pattern.SetScrollPercent(-1, 100);
                Thread.Sleep(250);
                var fileHeading = WaitForId(window, "VideoDetailFileHeading", NavigationTimeout, process).BoundingRectangle;
                var tracksHeading = WaitForId(window, "VideoDetailTracksHeading", NavigationTimeout, process).BoundingRectangle;
                Assert.False(fileHeading.IsEmpty || tracksHeading.IsEmpty, "Both information sections must remain visible after scrolling.");
                if (width >= 800)
                {
                    Assert.True(tracksHeading.Left > fileHeading.Right,
                        "Standard windows must place playback settings to the right of file information.");
                    Assert.InRange(Math.Abs(tracksHeading.Top - fileHeading.Top), 0, 120 * scale);
                }
                else
                {
                    Assert.InRange(Math.Abs(tracksHeading.Left - fileHeading.Left), 0, scale);
                    Assert.True(tracksHeading.Top > fileHeading.Bottom, "Narrow windows must stack the information sections.");
                }
                Capture.Element(window).ToFile(Path.Combine(bannerDiagnostics, $"video-information-{width}.png"));
                detailScroller.Patterns.Scroll.Pattern.SetScrollPercent(-1, 0);
                Thread.Sleep(200);
            }
        }
        catch
        {
            TryWriteFailureDiagnostics(window);
            throw;
        }
        finally
        {
            try
            {
                if (window is not null && !process.HasExited)
                {
                    try { FlaUI.Core.Input.Mouse.MoveTo(window.BoundingRectangle.Right - 20, window.BoundingRectangle.Bottom - 20); }
                    catch (Exception error) when (error is COMException or System.ComponentModel.Win32Exception)
                    { Trace.TraceWarning("Pointer cleanup failed: {0}", error); }
                }
                try { FlaUI.Core.Input.Mouse.Up(FlaUI.Core.Input.MouseButton.Left); }
                catch (Exception error) when (error is COMException or System.ComponentModel.Win32Exception)
                { Trace.TraceWarning("Button cleanup failed: {0}", error); }
            }
            finally { StopProcess(process); }
        }
    }

    [Fact]
    public async Task App_launches_and_navigates_through_primary_pages()
    {
        using var dataDirectory = new TempDirectory("navigation-smoke");
        await SeedDetailFixtureAsync(dataDirectory.Path);
        using var dpiScope = new PerMonitorDpiScope();
        var diagnosticsDirectory = Path.Combine(
            RepositoryPaths.Root,
            "TestResults",
            "ui-smoke");
        Directory.CreateDirectory(diagnosticsDirectory);
        var startupDiagnosticsPath = Path.Combine(diagnosticsDirectory, "startup.log");
        foreach (var fileName in new[] { "startup.log", "failure.png", "uia-tree.txt" })
        {
            File.Delete(Path.Combine(diagnosticsDirectory, fileName));
        }

        var executablePath = RepositoryPaths.GetUiExecutablePath();
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false
        };
        startInfo.Environment["KOUKEI_USER_DATA_HOME"] = dataDirectory.Path;
        startInfo.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = startupDiagnosticsPath;

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"Failed to launch '{executablePath}'.");
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        Window? window = null;

        try
        {
            window = WaitFor(
                () =>
                {
                    var candidate = application.GetMainWindow(
                        automation,
                        TimeSpan.FromMilliseconds(100));
                    return candidate is not null &&
                        candidate.Title.Contains("Koukei", StringComparison.OrdinalIgnoreCase)
                            ? candidate
                            : null;
                },
                StartupTimeout,
                process,
                "the initialized Koukei main window",
                startupDiagnosticsPath);

            Assert.Contains("Koukei", window.Title, StringComparison.OrdinalIgnoreCase);
            Assert.False(window.IsOffscreen, "The Koukei main window is not visible.");
            WaitForId(window, "PageHome", NavigationTimeout, process);
            WaitForId(window, "HomeOpenFiles", NavigationTimeout, process);
            AssertMainWindowMinimumSize(window);
            AssertCompactPageLayout(window, process, diagnosticsDirectory, "home", "HomeOpenFiles", "OpenFolderButton");

            // Navigation holds the families; their categories are tabs on the family page.
            AssertNavigationItemsAreInteractive(window, process, "NavHome", "NavVideoLibrary", "NavAudioLibrary", "NavPlaybackQueue");
            SelectNavigationItem(window, "NavVideoLibrary", process);
            AssertNavigationItemsAreInteractive(
                window,
                process,
                "NavVideoMovie",
                "NavVideoTvShow",
                "NavVideoMusicVideo",
                "NavVideoRecording",
                "NavVideoOther",
                "NavVideoPlaylists");
            SelectNavigationItem(window, "NavAudioLibrary", process);
            AssertNavigationItemsAreInteractive(
                window,
                process,
                "NavAudioMusic",
                "NavAudioBook",
                "NavAudioRadioEpisode",
                "NavAudioRecording",
                "NavAudioOther",
                "NavAudioPlaylists");

            NavigateToPosterCategory(window, "NavVideoMovie", process);
            AssertPosterHeaderMatchesCurrentLayout(window, process);
            AssertCompactPageLayout(window, process, diagnosticsDirectory, "movies", "MediaLibraryAddMedia", "CinematicMediaSearchBox", "CinematicMediaSortButton");
            AssertMediaSelectorsAreInteractive(window, process);
            AssertImportWorkspaceEmptyState(automation, window, process, dataDirectory.Path, diagnosticsDirectory);
            var poster = WaitForId(window, "PosterCardRoot", NavigationTimeout, process);
            var posterItem = WaitForId(window, "CinematicMediaPosterGrid", NavigationTimeout, process)
                .FindFirstDescendant(c => c.ByControlType(ControlType.ListItem));
            Assert.NotNull(posterItem);
            Assert.InRange(Math.Abs(posterItem.BoundingRectangle.Left - poster.BoundingRectangle.Left), 0, 1);
            Assert.InRange(Math.Abs(posterItem.BoundingRectangle.Width - poster.BoundingRectangle.Width), 0, 1);
            Assert.InRange(Math.Abs(posterItem.BoundingRectangle.Height - poster.BoundingRectangle.Height), 0, 1);
            var title = poster.FindFirstDescendant(c => c.ByControlType(ControlType.Text).And(c.ByName(poster.Name)));
            Assert.NotNull(title);
            var posterScale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
            // Border/Grid do not expose automation peers. Measure the rendered text
            // plus its declared internal padding against the card's shared width.
            var textInset = (4 + 8) * posterScale;
            Assert.InRange(Math.Abs(title.BoundingRectangle.Left - poster.BoundingRectangle.Left - textInset), 0, 1);
            Assert.InRange(Math.Abs(title.BoundingRectangle.Right + textInset - poster.BoundingRectangle.Right), 0, 1);
            Capture.Element(poster).ToFile(Path.Combine(diagnosticsDirectory, "poster-equal-regions.png"));

            NavigateToPosterCategory(window, "NavVideoTvShow", process);
            NavigateToStandardCategory(window, "NavVideoMusicVideo", "PageVideoLibrary", process);
            NavigateToStandardCategory(window, "NavVideoRecording", "PageVideoLibrary", process);
            NavigateToStandardCategory(window, "NavVideoOther", "PageVideoLibrary", process);

            NavigateToPosterCategory(window, "NavAudioMusic", process);
            AssertPosterHeaderMatchesCurrentLayout(window, process);
            AssertCompactPageLayout(window, process, diagnosticsDirectory, "music", "MediaLibraryAddMedia", "CinematicMediaSearchBox", "CinematicMediaSortButton");
            AssertMediaSelectorsAreInteractive(window, process);
            NavigateToStandardCategory(window, "NavAudioBook", "PageAudioLibrary", process);
            NavigateToStandardCategory(window, "NavAudioRadioEpisode", "PageAudioLibrary", process);
            NavigateToStandardCategory(window, "NavAudioRecording", "PageAudioLibrary", process);
            NavigateToStandardCategory(window, "NavAudioOther", "PageAudioLibrary", process);

            SelectNavigationItem(window, "NavVideoPlaylists", process);
            WaitForId(window, "CreatePlaylist", NavigationTimeout, process);
            AssertCompactPageLayout(window, process, diagnosticsDirectory, "playlists", "CreatePlaylist", "SearchBox", "SortButton", "PlaylistMore");
            AssertPlaylistDetailLayout(window, process, diagnosticsDirectory);
            AssertQueueShellLayout(window, process, diagnosticsDirectory);

            SelectNavigationItem(window, "NavSettings", process);
            WaitForId(window, "PageSettings", NavigationTimeout, process);
            WaitForId(window, "ThemeSelector", NavigationTimeout, process);
            AssertCompactPageLayout(window, process, diagnosticsDirectory, "settings", "ThemeSelector", "LanguageComboBox");
        }
        catch
        {
            TryWriteFailureDiagnostics(window);
            throw;
        }
        finally
        {
            StopProcess(process);
        }
    }

    private static async Task SeedDetailFixtureAsync(string directory)
    {
        await using var services = new ServiceCollection()
            .AddKoukeiApplication(Path.Combine(directory, KoukeiApplicationDefaults.DefaultDatabaseFileName))
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IKoukeiDataGateway>().EnsureReadyAsync();
        var playlist = await scope.ServiceProvider.GetRequiredService<IPlaylistBus>().CreateAsync(
            "Detail layout smoke", "A playlist for checking the banner, long descriptions and compact page layout.");
        await File.WriteAllBytesAsync(Path.Combine(directory, "sample.mkv"), [0]);
        var imported = await scope.ServiceProvider.GetRequiredService<IMediaImportBus>().CommitPreparedAsync(new MediaImportCommitRequest
        {
            DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.OtherVideo,
            Title = "Sample video card",
            File = new MediaFileProbeResult { Path = Path.Combine(directory, "sample.mkv"), Extension = ".mkv" }
        });
        Assert.NotNull(imported.MediaItemId);
        await scope.ServiceProvider.GetRequiredService<IPlaylistBus>().AddItemsAsync(playlist.Id, [imported.MediaItemId.Value], playlist.Revision);
    }

    private static void AssertCompactPageLayout(Window window, Process process, string diagnosticsDirectory,
        string page, params string[] controls)
    {
        var original = window.BoundingRectangle;
        var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
        var titleId = page switch
        {
            "home" => "PageHome",
            "movies" => "LibraryCategoryTabs",
            "music" => "LibraryCategoryTabs",
            _ => null
        };
        System.Drawing.PointF? titleOffset = null;
        try
        {
            foreach (var width in new[] { 1280, 800, 700, 680, 700, 480 })
            {
                window.Patterns.Transform.Pattern.Resize(width * scale, 640 * scale);
                Thread.Sleep(400);
                var wordmark = WaitForId(window, "AppTitleBarWordmark", NavigationTimeout, process).BoundingRectangle;
                Assert.InRange(wordmark.Width / scale, 95, 97);
                Assert.InRange(wordmark.Height / scale, 23, 25);
                Assert.True(wordmark.Left >= window.BoundingRectangle.Left && wordmark.Right <= window.BoundingRectangle.Right,
                    "The complete brand wordmark must fit at every supported toolbar width.");
                // Cross the page's 640 DIP command breakpoint while the shell's
                // navigation rail stays compact. Below 640 window DIPs the rail
                // itself hides, which legitimately moves the whole content host.
                if (titleId is not null && width is 680 or 700)
                {
                    var titleBounds = WaitForId(window, titleId, NavigationTimeout, process).BoundingRectangle;
                    var offset = new System.Drawing.PointF(
                        titleBounds.Left - window.BoundingRectangle.Left,
                        titleBounds.Top - window.BoundingRectangle.Top);
                    if (titleOffset is { } expected)
                    {
                        Assert.InRange(Math.Abs(offset.X - expected.X), 0, 1);
                        Assert.InRange(Math.Abs(offset.Y - expected.Y), 0, 1);
                    }
                    titleOffset = offset;
                }
                foreach (var id in controls)
                {
                    var element = WaitForId(window, id, NavigationTimeout, process);
                    var bounds = element.BoundingRectangle;
                    Assert.True(bounds.Width > 0 && bounds.Left >= window.BoundingRectangle.Left &&
                        bounds.Right <= window.BoundingRectangle.Right && bounds.Bottom <= window.BoundingRectangle.Bottom,
                        $"{page}: {id} must fit inside the {width} DIP window ({bounds}).");
                }
                if (page is "movies" or "music")
                {
                    var commands = controls.Select(id => WaitForId(window, id, NavigationTimeout, process)).ToArray();
                    // The add command lives in the family bar above the library toolbar.
                    AssertShareHeaderRow(commands[1], commands[2]);
                    if (width == 1280)
                        Assert.InRange(commands[1].BoundingRectangle.Width / scale, 439, 441);
                    Assert.True(commands[0].BoundingRectangle.Bottom <= commands[1].BoundingRectangle.Top + 1.5,
                        "The family bar's add command must sit above the library toolbar.");
                    Assert.True(commands[1].BoundingRectangle.Right <= commands[2].BoundingRectangle.Left,
                        "The single-row search field must not overlap the sort command.");
                }
                Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, $"compact-{page}-{width}.png"));
                if (page == "playlists")
                {
                    var title = WaitFor(() => window.FindFirstDescendant(c => c.ByName("Detail layout smoke").And(c.ByControlType(ControlType.Text))),
                        NavigationTimeout, process, "the compact playlist title");
                    // Playlists are stacked-cover cards; the More command sits beside the title without covering it.
                    var more = WaitForId(window, "PlaylistMore", NavigationTimeout, process).BoundingRectangle;
                    Assert.True(title.BoundingRectangle.Width > 0 && !title.IsOffscreen, "The playlist card title must be visible.");
                    Assert.True(more.Left >= title.BoundingRectangle.Left + 1 && !more.IntersectsWith(title.BoundingRectangle),
                        "Playlist card actions must not cover the title.");
                }
            }
        }
        finally
        {
            window.Patterns.Transform.Pattern.Resize(original.Width, original.Height);
            Thread.Sleep(300);
        }
    }

    private static void AssertPlaylistDetailLayout(Window window, Process process, string diagnosticsDirectory)
    {
        var playlist = WaitFor(() => window.FindFirstDescendant(condition => condition.ByName("Detail layout smoke")),
            NavigationTimeout, process, "the detail layout test playlist");
        WaitForId(playlist, "PlaylistMore", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
        WaitForId(window, "PlaylistOpen", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
        WaitForId(window, "BackButton", NavigationTimeout, process);
        var banner = WaitForId(window, "HeaderScrollViewer", NavigationTimeout, process);
        var body = WaitForId(window, "ItemList", NavigationTimeout, process);
        var back = WaitForId(window, "BackButton", NavigationTimeout, process);
        var artwork = WaitForId(window, "PlaylistArtwork", NavigationTimeout, process);
        var original = window.BoundingRectangle;
        try
        {
            foreach (var size in new[] { (Width: 2400, Height: 1400), (Width: 1440, Height: 1000), (Width: 800, Height: 700), (Width: 480, Height: 520) })
            {
                window.Patterns.Transform.Pattern.Resize(size.Width, size.Height);
                Thread.Sleep(300);
                Assert.True(banner.BoundingRectangle.Height > 0, "The detail banner must remain visible.");
                Assert.True(body.BoundingRectangle.Height >= 80, "The banner must leave a usable member-list viewport.");
                Assert.True(body.BoundingRectangle.Right <= window.BoundingRectangle.Right,
                    "The detail body must fit inside a narrow window.");
                var search = WaitForId(window, "SearchBox", NavigationTimeout, process);
                var sort = WaitForId(window, "SortButton", NavigationTimeout, process);
                Assert.True(search.BoundingRectangle.Right <= sort.BoundingRectangle.Left + 2 &&
                    sort.BoundingRectangle.Right <= window.BoundingRectangle.Right,
                    "Playlist search and sort must fit side by side without horizontal scrolling.");
                Assert.True(back.BoundingRectangle.Bottom <= banner.BoundingRectangle.Bottom,
                    "The banner identity must be visible without first scrolling the header.");
                var artworkBounds = artwork.BoundingRectangle;
                Assert.True(artworkBounds.Width > 0 && Math.Abs(artworkBounds.Width - artworkBounds.Height) <= 2,
                    "The layered artwork must retain its square aspect ratio when the banner shrinks.");
                Assert.True(artworkBounds.Bottom <= banner.BoundingRectangle.Bottom + 1 &&
                    artworkBounds.Top >= banner.BoundingRectangle.Top - 1,
                    "The complete layered artwork must fit in the banner viewport without cutting off its corners.");
                Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, $"detail-{size.Width}.png"));
            }
        }
        finally
        {
            window.Patterns.Transform.Pattern.Resize(original.Width, original.Height);
        }
    }

    private static void AssertQueueShellLayout(Window window, Process process, string diagnosticsDirectory)
    {
        var original = window.BoundingRectangle;
        var scale = GetDpiForWindow(window.Properties.NativeWindowHandle.Value) / 96d;
        try
        {
            window.Patterns.Transform.Pattern.Resize(1200 * scale, 740 * scale);
            Thread.Sleep(400);
            var banner = WaitForId(window, "HeaderScrollViewer", NavigationTimeout, process);
            var fullWidth = banner.BoundingRectangle.Width;
            WaitForId(window, "NavPlaybackQueue", NavigationTimeout, process).Click();
            var close = WaitForId(window, "PlaybackQueueSidebarCloseButton", NavigationTimeout, process);
            Thread.Sleep(400);
            Assert.True(Math.Abs(banner.BoundingRectangle.Width - fullWidth) <= 2, "Opening the queue must not shrink the current page.");
            Assert.True(close.BoundingRectangle.Left < banner.BoundingRectangle.Right, "The queue must float over the page even in wide windows.");
            Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, "queue-floating-empty.png"));
            close.Patterns.Invoke.Pattern.Invoke();
            Thread.Sleep(400);

            var items = WaitForId(window, "ItemList", NavigationTimeout, process);
            var sample = WaitFor(() => items.FindFirstDescendant(condition => condition.ByControlType(ControlType.ListItem)),
                NavigationTimeout, process, "the sample playlist item");
            sample.RightClick();
            WaitForId(window, "PlaylistQueueItem", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            WaitForId(window, "NavPlaybackQueue", NavigationTimeout, process).Click();
            var queue = WaitForId(window, "PlaybackQueueSidebarList", NavigationTimeout, process);
            void ReopenQueueAfterWindowResize()
            {
                if (!queue.IsOffscreen) return;
                var toggle = window.FindFirstDescendant(condition => condition.ByAutomationId("NavPlaybackQueue"));
                if (toggle is null || toggle.IsOffscreen)
                {
                    WaitForId(window, "PART_PaneToggleButton", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
                    Thread.Sleep(300);
                }
                WaitForId(window, "NavPlaybackQueue", NavigationTimeout, process).Click();
                Thread.Sleep(400);
                Assert.False(queue.IsOffscreen);
            }

            WaitFor(() => queue.FindFirstDescendant(condition => condition.ByControlType(ControlType.ListItem)),
                NavigationTimeout, process, "the queued sample item");
            Thread.Sleep(400);
            Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, "queue-floating.png"));

            var handle = WaitForId(window, "PlaybackQueueResizeHandle", NavigationTimeout, process);
            var clear = WaitForId(window, "PlaybackQueueSidebarClearButton", NavigationTimeout, process);
            var originalQueueWidth = queue.BoundingRectangle.Width;
            void SetQueueContentWidth(double targetWidth)
            {
                var bounds = handle.BoundingRectangle;
                var x = (int)(bounds.Left + bounds.Width / 2);
                var y = (int)(bounds.Top + bounds.Height / 2);
                var delta = targetWidth - queue.BoundingRectangle.Width;
                FlaUI.Core.Input.Mouse.MoveTo(x, y);
                Thread.Sleep(100);
                FlaUI.Core.Input.Mouse.Down(FlaUI.Core.Input.MouseButton.Left);
                try
                {
                    MovePointerWithInput(x - (int)Math.Round(delta), y);
                    Thread.Sleep(200);
                }
                finally
                {
                    FlaUI.Core.Input.Mouse.Up(FlaUI.Core.Input.MouseButton.Left);
                }
                Thread.Sleep(200);
            }
            clear.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB);
            Assert.False(handle.Properties.HasKeyboardFocus.Value, "Tab must be able to leave the persistent queue.");

            var queueWidth = queue.BoundingRectangle.Width;
            handle.Focus();
            var shrink = queueWidth / scale > 400;
            FlaUI.Core.Input.Keyboard.Type(shrink ? FlaUI.Core.WindowsAPI.VirtualKeyShort.RIGHT : FlaUI.Core.WindowsAPI.VirtualKeyShort.LEFT);
            Thread.Sleep(200);
            var changedWidth = queue.BoundingRectangle.Width;
            FlaUI.Core.Input.Keyboard.Type(shrink ? FlaUI.Core.WindowsAPI.VirtualKeyShort.LEFT : FlaUI.Core.WindowsAPI.VirtualKeyShort.RIGHT);
            Assert.True(Math.Abs(changedWidth - queueWidth) > 1, "Keyboard resizing must still adjust the floating queue.");

            window.Patterns.Transform.Pattern.Resize(1560 * scale, 740 * scale);
            Thread.Sleep(400);
            Assert.False(queue.IsOffscreen, "The persistent queue must stay open while resizing the window.");
            queueWidth = queue.BoundingRectangle.Width;
            var navigationItem = WaitForId(window, "NavHome", NavigationTimeout, process);
            var navigationWidth = navigationItem.BoundingRectangle.Width;
            var handleBounds = handle.BoundingRectangle;
            var handleX = (int)(handleBounds.Left + handleBounds.Width / 2);
            var handleY = (int)(handleBounds.Top + handleBounds.Height / 2);
            var closeRight = close.BoundingRectangle.Right;
            var pageWidthDuringResize = banner.BoundingRectangle.Width;
            FlaUI.Core.Input.Mouse.MoveTo(handleX, handleY);
            Thread.Sleep(150);
            FlaUI.Core.Input.Mouse.Down(FlaUI.Core.Input.MouseButton.Left);
            Thread.Sleep(150);
            try
            {
                foreach (var offset in new[] { -96, -280, 64, 0 })
                {
                    MovePointerWithInput(handleX + (int)(offset * scale), handleY);
                    Thread.Sleep(300);
                    Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, $"queue-resize-{offset}.png"));
                    if (offset != 0)
                        Assert.True(Math.Abs(queue.BoundingRectangle.Width - queueWidth) > 10,
                            $"Pointer resizing must actually change the queue width (offset {offset}, width {queue.BoundingRectangle.Width}, initial {queueWidth}, handle {handleBounds}).");
                    Assert.True(Math.Abs(banner.BoundingRectangle.Width - pageWidthDuringResize) <= 2,
                        "Dragging the floating queue edge must not change the page width.");
                    Assert.True(Math.Abs(close.BoundingRectangle.Right - closeRight) <= 2,
                        "Dragging the queue edge must keep its right-side actions anchored inside the window.");
                    Assert.True(Math.Abs(navigationItem.BoundingRectangle.Width - navigationWidth) <= 2,
                        "The left navigation must not repeatedly expand or collapse while dragging the queue edge.");
                }
            }
            finally
            {
                MovePointerWithInput(handleX, handleY);
                FlaUI.Core.Input.Mouse.Up(FlaUI.Core.Input.MouseButton.Left);
            }

            SetQueueContentWidth(300 * scale);
            var sharedQueueWidth = queue.BoundingRectangle.Width;
            foreach (var width in new[] { 800, 480 })
            {
                window.Patterns.Transform.Pattern.Resize(width * scale, 560 * scale);
                Thread.Sleep(400);
                ReopenQueueAfterWindowResize();
                Assert.True(Math.Abs(queue.BoundingRectangle.Width - sharedQueueWidth) <= 2,
                    "Wide and narrow layouts must retain the same panel width when space permits.");
                Assert.True(queue.BoundingRectangle.Left < banner.BoundingRectangle.Right, "Narrow queue must overlay instead of compressing the page.");
                Assert.True(queue.BoundingRectangle.Right <= window.BoundingRectangle.Right, "Queue must fit inside the window.");
                Assert.True(!close.IsOffscreen, "Drawer close action must remain visible.");
                Assert.False(clear.IsOffscreen, "Bottom queue actions must fit inside the floating panel.");
                clear.Focus();
                FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.TAB);
                Assert.True(handle.Properties.HasKeyboardFocus.Value, "Tab must cycle to the resize grip within the narrow queue.");
                FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RIGHT);
                Thread.Sleep(200);
                Assert.True(Math.Abs(queue.BoundingRectangle.Width - (sharedQueueWidth - 24 * scale)) <= 2,
                    "The narrow queue must support keyboard resizing.");
                FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.LEFT);
                Thread.Sleep(200);
                SetQueueContentWidth(sharedQueueWidth + 24 * scale);
                Assert.False(queue.IsOffscreen, "Dragging the narrow queue grip must not dismiss the popup.");
                Assert.True(Math.Abs(queue.BoundingRectangle.Width - (sharedQueueWidth + 24 * scale)) <= 2,
                    "The narrow queue must support pointer resizing.");
                Assert.True(handle.BoundingRectangle.Left - banner.BoundingRectangle.Left >= 48 * scale - 2,
                    "Resizing must leave the outside dismissal target available.");
                SetQueueContentWidth(sharedQueueWidth);
                Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, $"queue-overlay-{width}.png"));
            }

            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen, "Escape must dismiss the narrow queue.");

            // Crossing the breakpoint must enable light dismissal without compressing the page.
            window.Patterns.Transform.Pattern.Resize(1200 * scale, 740 * scale);
            Thread.Sleep(300);
            WaitForId(window, "NavPlaybackQueue", NavigationTimeout, process).Click();
            Thread.Sleep(300);
            SetQueueContentWidth(500 * scale);
            var preferredQueueWidth = queue.BoundingRectangle.Width;
            window.Patterns.Transform.Pattern.Resize(480 * scale, 560 * scale);
            Thread.Sleep(400);
            ReopenQueueAfterWindowResize();
            Assert.True(queue.BoundingRectangle.Width < preferredQueueWidth - 24 * scale,
                "A large preferred queue must shrink when the narrow viewport cannot accommodate it.");
            Assert.True(queue.BoundingRectangle.Left - banner.BoundingRectangle.Left >= 48 * scale,
                "The narrow queue must preserve an outside dismissal target.");
            Capture.Element(window).ToFile(Path.Combine(diagnosticsDirectory, "queue-width-constrained.png"));
            window.Patterns.Transform.Pattern.Resize(1200 * scale, 740 * scale);
            Thread.Sleep(400);
            ReopenQueueAfterWindowResize();
            Assert.True(Math.Abs(queue.BoundingRectangle.Width - preferredQueueWidth) <= 2,
                "Automatically constraining the queue must not overwrite its preferred width.");
            SetQueueContentWidth(originalQueueWidth);
            window.Patterns.Transform.Pattern.Resize(800 * scale, 560 * scale);
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen, "Entering narrow mode must dismiss the persistent queue.");
            ReopenQueueAfterWindowResize();
            FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(
                (int)banner.BoundingRectangle.Left + 8, (int)banner.BoundingRectangle.Top + 8));
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen, "Clicking outside must dismiss the narrow queue.");
            ReopenQueueAfterWindowResize();
            window.Patterns.Transform.Pattern.Resize(1200 * scale, 740 * scale);
            Thread.Sleep(300);
            ReopenQueueAfterWindowResize();
            var queueToggle = WaitForId(window, "NavPlaybackQueue", NavigationTimeout, process);
            Assert.False(queue.IsOffscreen);
            FlaUI.Core.Input.Mouse.Click(new System.Drawing.Point(
                (int)banner.BoundingRectangle.Left + 8, (int)banner.BoundingRectangle.Top + 8));
            Thread.Sleep(300);
            Assert.False(queue.IsOffscreen, "Clicking outside must not dismiss the wide persistent queue.");
            close.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.ESCAPE);
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen, "Escape must dismiss the queue and return focus to its toggle.");
            Assert.True(queueToggle.Properties.HasKeyboardFocus.Value, "Escape must restore focus to the queue toggle.");
            queueToggle.Click();
            Thread.Sleep(400);
            Assert.False(queue.IsOffscreen);
            close.Patterns.Invoke.Pattern.Invoke();
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen);
            Assert.True(queueToggle.Properties.HasKeyboardFocus.Value, "Closing must restore focus to the queue toggle.");

            // Page navigation must remain interactive while the queue stays visible.
            queueToggle.Click();
            Thread.Sleep(400);
            Assert.False(queue.IsOffscreen);
            SelectNavigationItem(window, "NavHome", process);
            WaitForSelectedNavigationItem(window, "NavHome", process);
            Assert.False(queue.IsOffscreen, "Navigating to another page must preserve the queue.");
            queueToggle.Click();
            Thread.Sleep(400);
            Assert.True(queue.IsOffscreen, "The queue toggle must explicitly close the persistent panel.");
        }
        finally
        {
            if (!process.HasExited)
                window.Patterns.Transform.Pattern.Resize(original.Width, original.Height);
        }
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    /// <summary>
    /// Resizes a top-level window in physical pixels. A maximized window, or one whose
    /// Transform pattern is not exposed yet, is restored or sized through Win32 instead.
    /// </summary>
    private static void ResizeWindow(AutomationElement window, double width, double height)
    {
        if (window.Patterns.Window.TryGetPattern(out var state) &&
            state!.WindowVisualState.ValueOrDefault != WindowVisualState.Normal)
        {
            state.SetWindowVisualState(WindowVisualState.Normal);
            Thread.Sleep(200);
        }
        if (window.Patterns.Transform.TryGetPattern(out var transform) && transform!.CanResize.ValueOrDefault)
        {
            transform.Resize(width, height);
            return;
        }
        const uint NoMove = 0x0002, NoZOrder = 0x0004, NoActivate = 0x0010;
        SetWindowPos(window.Properties.NativeWindowHandle.Value, IntPtr.Zero, 0, 0, (int)width, (int)height, NoMove | NoZOrder | NoActivate);
    }

    private static void MovePointerWithInput(int x, int y)
    {
        // SetCursorPos alone can leave WinUI PointerPoint coordinates stale during capture.
        var input = new NativeMouseInput
        {
            Mouse = new MouseInput
            {
                X = (int)Math.Round((x - GetSystemMetrics(76)) * 65535d / (GetSystemMetrics(78) - 1)),
                Y = (int)Math.Round((y - GetSystemMetrics(77)) * 65535d / (GetSystemMetrics(79) - 1)),
                Flags = 0x0001 | 0x4000 | 0x8000 // Move, virtual desktop, absolute.
            }
        };
        Assert.Equal(1u, SendInput(1, [input], Marshal.SizeOf<NativeMouseInput>()));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeMouseInput
    {
        public uint Type;
        public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, NativeMouseInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private sealed class PerMonitorDpiScope : IDisposable
    {
        private readonly IntPtr _previous = SetThreadDpiAwarenessContext(new IntPtr(-4));
        public void Dispose()
        {
            if (_previous != IntPtr.Zero) SetThreadDpiAwarenessContext(_previous);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);
    }

    private static void AssertNavigationItemsAreInteractive(
        Window window,
        Process process,
        params string[] automationIds)
    {
        foreach (var automationId in automationIds)
        {
            var navigationItem = WaitForId(
                window,
                automationId,
                NavigationTimeout,
                process);
            Assert.True(
                navigationItem.Patterns.SelectionItem.IsSupported ||
                navigationItem.Patterns.Invoke.IsSupported,
                $"Navigation item '{automationId}' must be clickable.");
        }
    }

    private static void AssertMainWindowMinimumSize(Window window)
    {
        Assert.True(window.Patterns.Transform.IsSupported, "The main window must support resizing.");
        var transform = window.Patterns.Transform.Pattern;
        Assert.True(transform.CanResize.Value, "The main window must remain resizable.");
        var originalBounds = window.BoundingRectangle;

        try
        {
            transform.Resize(240, 240);
            Thread.Sleep(300);
            var minimumBounds = window.BoundingRectangle;
            Assert.True(
                minimumBounds.Width >= 480 && minimumBounds.Height >= 520,
                $"The main window shrank below its 480 x 520 layout minimum: {minimumBounds.Width} x {minimumBounds.Height}.");
        }
        finally
        {
            transform.Resize(originalBounds.Width, originalBounds.Height);
            Thread.Sleep(300);
        }
    }

    private static void NavigateToPosterCategory(
        Window window,
        string navigationId,
        Process process)
    {
        SelectNavigationItem(window, navigationId, process);
        WaitForSelectedNavigationItem(window, navigationId, process);
        WaitForId(window, "CinematicMediaSearchBox", NavigationTimeout, process);
    }

    private static void NavigateToStandardCategory(
        Window window,
        string navigationId,
        string pageAutomationId,
        Process process)
    {
        _ = pageAutomationId;
        SelectNavigationItem(window, navigationId, process);
        WaitForSelectedNavigationItem(window, navigationId, process);
        WaitForId(window, "LibrarySearchBox", NavigationTimeout, process);
        WaitForId(window, "MediaLibraryFilterButton", NavigationTimeout, process);
    }

    private static void AssertPosterHeaderMatchesCurrentLayout(Window window, Process process)
    {
        var importButton = WaitForId(window, "MediaLibraryAddMedia", NavigationTimeout, process);
        var sortButton = WaitForId(window, "CinematicMediaSortButton", NavigationTimeout, process);
        var searchBox = WaitForId(window, "CinematicMediaSearchBox", NavigationTimeout, process);
        AssertMediaStatisticsAreVisible(window, process);
        Assert.True(
            importButton.BoundingRectangle.Bottom <= searchBox.BoundingRectangle.Top + 1.5,
            "The add button belongs to the family bar above the library toolbar.");
        AssertShareHeaderRow(sortButton, searchBox);
        Assert.True(
            searchBox.BoundingRectangle.Right <= sortButton.BoundingRectangle.Left + 1.5,
            "The poster search box must be to the left of the sort button in the shared toolbar row.");
    }

    private static void AssertStandardHeaderMatchesCurrentLayout(Window window, Process process)
    {
        var importButton = WaitForId(window, "MediaLibraryAddMedia", NavigationTimeout, process);
        var sortButton = WaitForId(window, "MediaLibrarySortButton", NavigationTimeout, process);
        var searchBox = WaitForId(window, "LibrarySearchBox", NavigationTimeout, process);
        AssertMediaStatisticsAreVisible(window, process);
        Assert.True(
            importButton.BoundingRectangle.Bottom <= searchBox.BoundingRectangle.Top + 1.5,
            "The add button belongs to the family bar above the library toolbar.");
        AssertShareHeaderRow(sortButton, searchBox);
        Assert.True(
            searchBox.BoundingRectangle.Right <= sortButton.BoundingRectangle.Left + 1.5,
            "The standard media search box must be to the left of the sort button in the shared toolbar row.");
    }

    private static void AssertMediaStatisticsAreVisible(Window window, Process process)
    {
        var statistics = WaitForId(window, "MediaLibraryStatistics", NavigationTimeout, process);
        Assert.True(
            statistics.BoundingRectangle.Width > 0 && statistics.BoundingRectangle.Height > 0,
            "The shared media statistics must remain visible for every media presentation.");
    }

    private static void AssertMediaSelectorsAreInteractive(Window window, Process process)
    {
        foreach (var automationId in new[]
        {
            "CinematicFavoritesView",
            "CinematicStylesView",
            "CinematicTagsView",
            "CinematicAllView"
        })
        {
            var filter = WaitForId(window, "MediaLibraryFilterButton", NavigationTimeout, process);
            var opened = DateTime.UtcNow;
            filter.Patterns.Invoke.Pattern.Invoke();
            // The previous menu can still be closing; reopen if the item does not appear.
            var selector = WaitFor(
                () =>
                {
                    var item = window.Automation.GetDesktop().FindFirstDescendant(condition => condition.ByAutomationId(automationId));
                    if (item is null && DateTime.UtcNow - opened > TimeSpan.FromSeconds(2))
                    {
                        filter.Patterns.Invoke.Pattern.Invoke();
                        opened = DateTime.UtcNow;
                    }
                    return item;
                },
                NavigationTimeout,
                process,
                $"filter menu item '{automationId}'");
            // Radio menu items expose selection rather than invoke.
            if (selector.Patterns.Invoke.IsSupported) selector.Patterns.Invoke.Pattern.Invoke();
            else if (selector.Patterns.SelectionItem.IsSupported) selector.Patterns.SelectionItem.Pattern.Select();
            else selector.Patterns.Toggle.Pattern.Toggle();
            Thread.Sleep(300);
        }
    }

    private static void AssertImportWorkspaceEmptyState(
        UIA3Automation automation,
        Window mainWindow,
        Process process,
        string dataDirectory,
        string diagnosticsDirectory)
    {
        var importButton = WaitForId(mainWindow, "MediaLibraryAddMedia", NavigationTimeout, process);
        Assert.True(importButton.Patterns.Invoke.IsSupported, "The import entry point must support Invoke.");
        importButton.Patterns.Invoke.Pattern.Invoke();

        var desktop = automation.GetDesktop();
        // Owned WinUI windows can appear below their owner in the UI Automation tree.
        // Exclude the owner itself even when it contains the import controls as descendants.
        AutomationElement[] FindImportWorkspaces() => desktop
            .FindAllChildren(condition => condition.ByProcessId(process.Id))
            .SelectMany(root => root
                .FindAllDescendants(condition => condition.ByControlType(ControlType.Window))
                .Prepend(root))
            .Where(candidate => candidate.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero &&
                candidate.Properties.NativeWindowHandle.Value != mainWindow.Properties.NativeWindowHandle.Value &&
                ImportWindowLookup.IsImportWindow(candidate))
            .DistinctBy(candidate => candidate.Properties.NativeWindowHandle.Value)
            .ToArray();

        var workspace = WaitFor(
            () => FindImportWorkspaces().SingleOrDefault(),
            NavigationTimeout,
            process,
            "the modeless media import workspace");

        var addFiles = WaitForId(workspace, "MediaImportEmptyStageFiles", NavigationTimeout, process);
        var addFolder = WaitForId(workspace, "MediaImportEmptyStageFolder", NavigationTimeout, process);
        Assert.True(addFiles.Patterns.Invoke.IsSupported, "The empty-state file entry point must support Invoke.");
        // Opening the workspace must not enqueue a modal picker after the empty state appears.
        for (var sample = 0; sample < 6; sample++)
        {
            Thread.Sleep(150);
            Assert.True(mainWindow.IsEnabled, "The main window must remain usable while importing.");
            Assert.True(addFiles.IsEnabled && addFolder.IsEnabled,
                "Add media must leave both source choices usable, without automatically opening a picker.");
        }

        importButton.Patterns.Invoke.Pattern.Invoke();
        Thread.Sleep(300);
        Assert.Single(FindImportWorkspaces());
        Assert.True(addFiles.IsEnabled && addFolder.IsEnabled,
            "Reopening the workspace must activate it without opening a picker.");
        Assert.True(workspace.Patterns.Window.IsSupported, "The import workspace must expose native window controls.");
        Assert.NotEqual(mainWindow.Properties.NativeWindowHandle.Value, workspace.Properties.NativeWindowHandle.Value);

        var videoPath = VideoPreviewFixture.Create(dataDirectory);
        var secondVideoPath = Path.Combine(dataDirectory, "Second preview.avi");
        File.Copy(videoPath, secondVideoPath);
        var sourcePaths = new List<string> { videoPath, secondVideoPath };
        for (var item = 1; item <= 8; item++)
        {
            var extraPath = Path.Combine(dataDirectory, $"Queue item {item:00}.avi");
            File.Copy(videoPath, extraPath);
            sourcePaths.Add(extraPath);
        }
        // 添加视频 is not tied to the open tab: the default type is chosen first, then choosing files starts the analysis.
        WaitForId(workspace, "MediaImportTypeChoices", NavigationTimeout, process).AsComboBox().Select("电影");
        addFiles.Patterns.Invoke.Pattern.Invoke();
        var fileName = WaitFor(() => desktop.FindFirstDescendant(c =>
                c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                    .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)),
            NavigationTimeout, process, "the native file picker's filename input");
        fileName.Patterns.Value.Pattern.SetValue(string.Join(" ", sourcePaths.Select(path => $"\"{path}\"")));
        fileName.Focus();
        FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
        var existing = ReadLibraryItemCount(dataDirectory);
        // Choosing the files starts the analysis and opens the preview library. Media management there
        // replaces the old review queue, and nothing reaches the library until items are added from it.
        var addAll = WaitFor(() => workspace.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } button && button.Name.Contains("10") ? button : null,
            StartupTimeout, process, "ten analysed files in the preview");
        Assert.Equal(existing, ReadLibraryItemCount(dataDirectory));
        var list = WaitForId(workspace, "MediaOrganizationInbox", NavigationTimeout, process);
        WaitFor(() => list.FindAllDescendants(c => c.ByControlType(ControlType.ListItem)).Length >= 2 ? list : null,
            NavigationTimeout, process, "previewed rows");
        var scale = GetDpiForWindow(workspace.Properties.NativeWindowHandle.Value) / 96d;
        foreach (var width in new[] { 1400, 1200, 800, 560 })
        {
            workspace.Patterns.Transform.Pattern.Resize(width * scale, (width == 560 ? 480 : 640) * scale);
            Thread.Sleep(600);
            Assert.False(addAll.IsOffscreen);
            Assert.True(addAll.BoundingRectangle.Right <= workspace.BoundingRectangle.Right &&
                addAll.BoundingRectangle.Bottom <= workspace.BoundingRectangle.Bottom);
            // Discarding is left out of the banner on a narrow window, as in the design.
            if (width >= 800)
            {
                var discard = WaitForId(workspace, "PreviewDiscard", NavigationTimeout, process);
                Assert.True(discard.BoundingRectangle.Right <= workspace.BoundingRectangle.Right);
            }
            Capture.Element(workspace).ToFile(Path.Combine(diagnosticsDirectory, $"import-preview-{width}.png"));
        }
        workspace.Patterns.Transform.Pattern.Resize(1200 * scale, 640 * scale);
        Thread.Sleep(600);

        // A checked item is added on its own; the rest stay in the preview.
        list = WaitForId(workspace, "MediaOrganizationInbox", NavigationTimeout, process);
        var firstRow = WaitFor(() => list.FindFirstDescendant(c => c.ByControlType(ControlType.ListItem)), NavigationTimeout, process, "first preview row");
        firstRow.Patterns.SelectionItem.Pattern.AddToSelection();
        var addSelected = WaitFor(() => workspace.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } button &&
                button.Name.Contains('1') && !button.Name.Contains("10") ? button : null,
            NavigationTimeout, process, "add the checked item");
        addSelected.Patterns.Invoke.Pattern.Invoke();
        WaitFor(() => ReadLibraryItemCount(dataDirectory) == existing + 1 ? workspace : null, StartupTimeout, process, "one item added from the preview");
        var remaining = WaitFor(() => workspace.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } button && button.Name.Contains('9') ? button : null,
            StartupTimeout, process, "nine items left in the preview");
        Capture.Element(workspace).ToFile(Path.Combine(diagnosticsDirectory, "import-preview-partial.png"));
        remaining.Patterns.Invoke.Pattern.Invoke();
        WaitFor(() => ReadLibraryItemCount(dataDirectory) == existing + 10 ? workspace : null, StartupTimeout, process, "all items added from the preview");
        var finish = WaitFor(() => workspace.FindFirstDescendant(c => c.ByAutomationId("PreviewFinish")) is { IsOffscreen: false } shown ? shown : null,
            StartupTimeout, process, "finish after adding everything");
        Capture.Element(workspace).ToFile(Path.Combine(diagnosticsDirectory, "import-statistics-completed.png"));
        finish.Patterns.Invoke.Pattern.Invoke();
        WaitFor(() => FindImportWorkspaces().Length == 0 ? mainWindow : null, NavigationTimeout, process, "closed after adding everything");
        // An emptied preview is deleted with its draft.
        WaitFor(() => !Directory.Exists(Path.Combine(dataDirectory, "ImportPreviews")) ||
                Directory.GetDirectories(Path.Combine(dataDirectory, "ImportPreviews")).Length == 0 ? mainWindow : null,
            NavigationTimeout, process, "deleted preview");
        Assert.Empty(Directory.Exists(Path.Combine(dataDirectory, "ImportDrafts"))
            ? Directory.GetFiles(Path.Combine(dataDirectory, "ImportDrafts"), "*.json") : []);
    }

    /// <summary>Media items in the library database the app under test uses.</summary>
    private static int ReadLibraryItemCount(string dataDirectory)
    {
        using var context = new Koukei.Data.KoukeiDbContext(new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<Koukei.Data.KoukeiDbContext>()
            .UseSqlite($"Data Source={Path.Combine(dataDirectory, KoukeiApplicationDefaults.DefaultDatabaseFileName)};Mode=ReadOnly;Pooling=False").Options);
        return context.MediaItems.Count();
    }

    private static AutomationElement WaitForId(
        AutomationElement window,
        string automationId,
        TimeSpan timeout,
        Process process) => WaitFor(
            () => window.FindFirstDescendant(
                condition => condition.ByAutomationId(automationId)),
            timeout,
            process,
            $"AutomationId '{automationId}'");

    private static AutomationElement WaitForSelectedNavigationItem(
        Window window,
        string automationId,
        Process process) => WaitFor(
            () =>
            {
                var element = window.FindFirstDescendant(
                    condition => condition.ByAutomationId(automationId));
                return element is not null &&
                    element.Patterns.SelectionItem.IsSupported &&
                    element.Patterns.SelectionItem.Pattern.IsSelected.Value
                        ? element
                        : null;
            },
            NavigationTimeout,
            process,
            $"selected navigation item '{automationId}'");

    private static void AssertAlignedLeftEdges(params AutomationElement[] elements)
    {
        var expected = elements[0].BoundingRectangle.Left;
        Assert.All(
            elements.Skip(1),
            element => Assert.InRange(
                Math.Abs(element.BoundingRectangle.Left - expected),
                0,
                1.5));
    }

    private static void AssertShareHeaderRow(params AutomationElement[] elements)
    {
        var minimumHeight = elements.Min(element => element.BoundingRectangle.Height);
        var overlapTop = elements.Max(element => element.BoundingRectangle.Top);
        var overlapBottom = elements.Min(element => element.BoundingRectangle.Bottom);
        var overlap = Math.Max(0, overlapBottom - overlapTop);

        Assert.True(
            overlap >= minimumHeight * 0.75,
            $"Header controls must share a row; vertical overlap was {overlap:F1}px " +
            $"for a minimum control height of {minimumHeight:F1}px.");
    }

    private static void SelectNavigationItem(Window window, string automationId, Process process)
    {
        if (FamilyOfTab(automationId) is { } family &&
            window.FindFirstDescendant(condition => condition.ByAutomationId(automationId)) is null)
        {
            SelectNavigationItem(window, family, process);
            WaitForSelectedNavigationItem(window, family, process);
        }

        var element = WaitForId(window, automationId, NavigationTimeout, process);
        if (element.Patterns.SelectionItem.IsSupported)
        {
            element.Patterns.SelectionItem.Pattern.Select();
            return;
        }

        if (element.Patterns.Invoke.IsSupported)
        {
            element.Patterns.Invoke.Pattern.Invoke();
            return;
        }

        throw new XunitException(
            $"Navigation element '{automationId}' supports neither SelectionItem nor Invoke.");
    }

    /// <summary>The family navigation item whose page hosts a category or playlists tab.</summary>
    private static string? FamilyOfTab(string automationId) => automationId switch
    {
        "NavVideoLibrary" or "NavAudioLibrary" => null,
        _ when automationId.StartsWith("NavVideo", StringComparison.Ordinal) => "NavVideoLibrary",
        _ when automationId.StartsWith("NavAudio", StringComparison.Ordinal) => "NavAudioLibrary",
        _ => null
    };

    private static void SelectMediaEditorSection(AutomationElement window, string selectorAutomationId, int index, Process process)
    {
        var compactSelector = window.FindFirstDescendant(c => c.ByAutomationId(selectorAutomationId));
        if (compactSelector is { IsOffscreen: false })
        {
            compactSelector.AsComboBox().Select(index);
            return;
        }

        var sectionId = selectorAutomationId == "ManagementSection"
            ? new[] { "MetadataWorkbenchBasicTab", "ManagementImagesTab", "ManagementFilesTab", "MetadataWorkbenchExternalIdsTab" }[index]
            : selectorAutomationId + "Section" + index;
        var section = WaitForId(window, sectionId, NavigationTimeout, process);
        Assert.False(section.IsOffscreen);
        Assert.True(section.Patterns.SelectionItem.IsSupported);
        section.Patterns.SelectionItem.Pattern.Select();
        WaitFor(() => section.Patterns.SelectionItem.Pattern.IsSelected.Value ? section : null,
            NavigationTimeout, process, "selected editor section " + index);
    }

    private static T WaitFor<T>(
        Func<T?> probe,
        TimeSpan timeout,
        Process process,
        string description,
        string? startupDiagnosticsPath = null)
        where T : class
    {
        var stopwatch = Stopwatch.StartNew();
        Exception? lastError = null;

        while (stopwatch.Elapsed < timeout)
        {
            if (process.HasExited)
            {
                var startupDiagnostics = ReadStartupDiagnostics(startupDiagnosticsPath);
                throw new XunitException(
                    $"Koukei exited with code {process.ExitCode} while waiting for {description}." +
                    startupDiagnostics);
            }

            try
            {
                var result = probe();
                if (result is not null)
                {
                    return result;
                }
            }
            catch (Exception ex)
            {
                lastError = ex;
            }

            Thread.Sleep(100);
        }

        throw new XunitException(
            $"Timed out after {timeout.TotalSeconds:0} seconds waiting for {description}." +
            (lastError is null ? string.Empty : $" Last UI Automation error: {lastError.Message}"));
    }

    private static string ReadStartupDiagnostics(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            return Environment.NewLine + "Startup diagnostics:" + Environment.NewLine +
                File.ReadAllText(path);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void TryWriteFailureDiagnostics(Window? window)
    {
        if (window is null)
        {
            return;
        }

        var outputDirectory = Path.Combine(
            RepositoryPaths.Root,
            "TestResults",
            "ui-smoke");
        Directory.CreateDirectory(outputDirectory);

        try
        {
            Capture.Element(window).ToFile(Path.Combine(outputDirectory, "failure.png"));
        }
        catch
        {
            // Continue so the UI Automation tree can still be captured.
        }

        try
        {
            var tree = window.FindAllDescendants()
                .Select(element =>
                    $"{ReadAutomationValue(() => element.ControlType.ToString())} | " +
                    $"Name={ReadAutomationValue(() => element.Name)} | " +
                    $"AutomationId={ReadAutomationValue(() => element.AutomationId)} | " +
                    $"Bounds={ReadAutomationValue(() => element.BoundingRectangle.ToString())}")
                .ToArray();
            File.WriteAllLines(Path.Combine(outputDirectory, "uia-tree.txt"), tree);
        }
        catch
        {
            // Keep the original test failure when UI tree capture is unavailable.
        }
    }

    private static string ReadAutomationValue(Func<string?> read)
    {
        try
        {
            return read() ?? "<null>";
        }
        catch (Exception ex)
        {
            return $"<unsupported: {ex.GetType().Name}>";
        }
    }

    private static void StopProcess(Process process)
    {
        if (process.HasExited)
        {
            return;
        }

        process.CloseMainWindow();
        if (!process.WaitForExit(5_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit(5_000);
        }
    }
}
