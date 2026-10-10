using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData("NavHome", "PageHome", 1, false)]
    [InlineData("NavHome", "PageHome", 2, false)]
    [InlineData("NavSettings", "PageSettings", 1, false)]
    [InlineData("NavSettings", "PageSettings", 2, false)]
    [InlineData("NavHome", "PageHome", 1, true)]
    [InlineData("NavHome", "PageHome", 2, true)]
    [InlineData("NavVideoLibrary", "LibraryCategoryTabs", 1, false)]
    [InlineData("NavVideoLibrary", "LibraryCategoryTabs", 2, false)]
    [InlineData("NavVideoOther", "LibrarySearchBox", 1, false)]
    [InlineData("NavVideoOther", "LibrarySearchBox", 2, false)]
    public async Task Main_window_closes_without_a_native_crash(string navigationId, string pageId, int themeIndex, bool openQueue)
    {
        using var dataDirectory = new TempDirectory("shutdown-ui");
        using var dpiScope = new PerMonitorDpiScope();
        await SeedDetailFixtureAsync(dataDirectory.Path);
        var executablePath = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "shutdown", $"{navigationId}-{themeIndex}-queue-{openQueue}.log");
        Directory.CreateDirectory(Path.GetDirectoryName(diagnostics)!);
        File.WriteAllText(diagnostics, string.Empty);
        var startInfo = new ProcessStartInfo(executablePath)
        {
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false
        };
        startInfo.Environment["KOUKEI_USER_DATA_HOME"] = dataDirectory.Path;
        startInfo.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = diagnostics;
        using var process = Process.Start(startInfo)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)),
                StartupTimeout, process, "shutdown test main window", diagnostics);
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            SelectNavigationItem(main, navigationId, process);
            WaitForId(main, pageId, NavigationTimeout, process);
            if (navigationId == "NavVideoOther")
            {
                var search = WaitForId(main, "LibrarySearchBox", NavigationTimeout, process);
                var input = search.FindFirstDescendant(c => c.ByControlType(ControlType.Edit)) ?? search;
                input.Focus();
                WaitFor(() => input.Properties.HasKeyboardFocus.ValueOrDefault ? input : null,
                    NavigationTimeout, process, "focused search input at shutdown");
            }
            if (openQueue)
            {
                WaitForId(main, "NavPlaybackQueue", NavigationTimeout, process).Focus();
                FlaUI.Core.Input.Keyboard.Type(FlaUI.Core.WindowsAPI.VirtualKeyShort.RETURN);
                WaitForId(main, "PlaybackQueueSidebarCloseButton", NavigationTimeout, process);
            }

            Assert.True(process.CloseMainWindow(), "The native close request was not delivered.");
            Assert.True(process.WaitForExit(15_000), "Shutdown did not complete." + ReadStartupDiagnostics(diagnostics));
            Assert.True(process.ExitCode == 0,
                $"Shutdown exited with 0x{process.ExitCode:X8}." + ReadStartupDiagnostics(diagnostics));
            var log = File.ReadAllText(diagnostics);
            Assert.Contains("Main window visual tree prepared for shutdown.", log);
            Assert.Contains("Main window closed.", log);
        }
        finally
        {
            StopProcess(process);
        }
    }
}
