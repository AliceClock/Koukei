using System.Diagnostics;
using FlaUI.UIA3;
using FlaUI.Core.AutomationElements;
using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Eight_workspaces_are_navigable_and_wrap_commands_at_narrow_widths(int themeIndex)
    {
        using var dataDirectory = new TempDirectory("primary-workspaces-ui");
        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "primary-workspaces", "theme-" + themeIndex);
        Directory.CreateDirectory(diagnostics);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = dataDirectory.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!;
        using var application = FlaUI.Core.Application.Attach(process.Id);
        using var automation = new UIA3Automation();
        try
        {
            var main = WaitFor(() => application.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "workspace main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            foreach (var key in new[] { "film_tv", "sports", "performances", "music", "radio_podcasts", "voice_sound", "learning", "general" })
            {
                var navigationScale = GetDpiForWindow(main.Properties.NativeWindowHandle.Value) / 96d;
                ResizeWindow(main, 1400 * navigationScale, 800 * navigationScale);
                Thread.Sleep(300);
                SelectNavigationItem(main, "NavMedia_" + key, process);
                WaitForId(main, "WorkspaceTabs_" + key, NavigationTimeout, process);
                foreach (var width in new[] { 1400, 1000, 560 })
                {
                    var scale = GetDpiForWindow(main.Properties.NativeWindowHandle.Value) / 96d;
                    ResizeWindow(main, width * scale, 800 * scale);
                    Thread.Sleep(300);
                    var add = WaitForId(main, "Workspace_add", NavigationTimeout, process);
                    Assert.False(add.IsOffscreen);
                    Assert.True(add.BoundingRectangle.Right <= main.BoundingRectangle.Right);
                    OwnedWindowCapture.Save(main, Path.Combine(diagnostics, key + "-" + width + ".png"));
                }
            }
        }
        finally
        {
            if (!process.HasExited) { process.CloseMainWindow(); if (!process.WaitForExit(10000)) process.Kill(true); }
        }
    }
}
