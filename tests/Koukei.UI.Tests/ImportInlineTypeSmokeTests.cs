using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.UI.Tests.Infrastructure;
using System.Text.Json;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Fact]
    public async Task Import_default_type_is_chosen_before_sources_and_used_by_the_analysis()
    {
        using var data = new TempDirectory("import-inline-type");
        await SeedDetailFixtureAsync(data.Path);
        // DPI awareness is thread-local; establish it after the asynchronous seed.
        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = data.Path;
        using var process = Process.Start(start)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "inline type main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(1);
            NavigateToStandardCategory(main, "NavVideoOther", "PageVideoLibrary", process);
            WaitForId(main, "MediaLibraryAddMedia", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            AutomationElement? FindImport() => automation.GetDesktop().FindAllChildren(c => c.ByProcessId(process.Id))
                .SelectMany(root => root.FindAllDescendants(c => c.ByControlType(ControlType.Window)).Prepend(root))
                .FirstOrDefault(window => window.Properties.NativeWindowHandle.ValueOrDefault != IntPtr.Zero && window.Properties.NativeWindowHandle.Value != main.Properties.NativeWindowHandle.Value && ImportWindowLookup.IsImportWindow(window));
            var import = WaitFor(FindImport, NavigationTimeout, process, "video import sources");
            // The type comes first: choosing sources starts the analysis right away.
            var type = WaitForId(import, "MediaImportTypeChoices", NavigationTimeout, process).AsComboBox();
            WaitFor(() => type.IsEnabled ? type : null, NavigationTimeout, process, "editable default type");
            Assert.Contains("混合视频", type.SelectedItem!.Name);
            type.Select("电影");
            Assert.Contains("电影", type.SelectedItem!.Name);
            var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "import-inline-type");
            Directory.CreateDirectory(diagnostics);
            var scale = GetDpiForWindow(import.Properties.NativeWindowHandle.Value) / 96d;
            foreach (var width in new[] { 1400, 1200, 800, 560 })
            {
                import.Focus();
                import.Patterns.Transform.Pattern.Resize(width * scale, (width == 560 ? 480 : 640) * scale);
                Thread.Sleep(700);
                Assert.False(type.IsOffscreen);
                var choose = WaitForId(import, "MediaImportEmptyStageFiles", NavigationTimeout, process);
                WaitFor(() => type.BoundingRectangle.Right <= import.BoundingRectangle.Right && choose.BoundingRectangle.Right <= import.BoundingRectangle.Right ? choose : null,
                    NavigationTimeout, process, "type and source pickers within resized window");
                File.WriteAllText(Path.Combine(diagnostics, $"bounds-{width}.txt"), $"Window {import.BoundingRectangle}; type {type.BoundingRectangle}; choose {choose.BoundingRectangle}");
                OwnedWindowCapture.Save(import, Path.Combine(diagnostics, $"sources-{width}.png"));
            }

            import.Patterns.Transform.Pattern.Resize(1200 * scale, 760 * scale);
            WaitForId(import, "MediaImportEmptyStageFiles", NavigationTimeout, process).Patterns.Invoke.Pattern.Invoke();
            var filename = WaitFor(() => automation.GetDesktop().FindFirstDescendant(c => c.ByAutomationId("1148").And(c.ByControlType(ControlType.ComboBox)))?
                .FindFirstDescendant(c => c.ByControlType(ControlType.Edit)), NavigationTimeout, process, "native picker");
            // A new file: the seeded sample is already in the library.
            filename.Patterns.Value.Pattern.SetValue(VideoPreviewFixture.Create(data.Path));
            filename.Focus();
            FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
            // No separate analysis step: the chosen file goes straight into the preview.
            WaitFor(() => import.FindFirstDescendant(c => c.ByAutomationId("PreviewCommit")) is { IsEnabled: true } commit ? commit : null,
                StartupTimeout, process, "analysed file in the preview");
            OwnedWindowCapture.Save(import, Path.Combine(diagnostics, "preview.png"));
            // The window's content changed to the preview; look the window up again before closing it.
            WaitFor(FindImport, NavigationTimeout, process, "import window with the preview").Patterns.Window.Pattern.Close();
            WaitFor(() => FindImport() is null ? main : null, NavigationTimeout, process, "saved inline type draft");
            var path = Assert.Single(Directory.GetFiles(Path.Combine(data.Path, "ImportDrafts"), "*.json"));
            var draft = JsonSerializer.Deserialize<MediaImportDraft>(File.ReadAllText(path))!;
            Assert.Equal(MediaLibraryCategory.Movie, draft.WizardCategory);
            Assert.Equal(MediaLibraryCategory.Movie, Assert.Single(draft.Groups).Category);
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
