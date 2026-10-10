using System.Diagnostics;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;
using Koukei.UI.Tests.Infrastructure;
namespace Koukei.UI.Tests;
public sealed partial class NavigationSmokeTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AudioOutputSettingsRemainOperableInBothThemesAndNarrowWindows(int themeIndex)
    {
        using var data = new TempDirectory("audio-output-ui");
        using var dpi = new PerMonitorDpiScope();
        var executable = RepositoryPaths.GetUiExecutablePath();
        var diagnostics = Path.Combine(RepositoryPaths.Root, "TestResults", "audio-output", $"theme-{themeIndex}"); Directory.CreateDirectory(diagnostics);
        var start = new ProcessStartInfo(executable) { WorkingDirectory = Path.GetDirectoryName(executable)!, UseShellExecute = false };
        start.Environment["KOUKEI_USER_DATA_HOME"] = data.Path;
        start.Environment["KOUKEI_UI_STARTUP_DIAGNOSTICS"] = Path.Combine(diagnostics, "startup.log");
        using var process = Process.Start(start)!; using var app = FlaUI.Core.Application.Attach(process.Id); using var automation = new UIA3Automation();
        try {
            var main = WaitFor(() => app.GetMainWindow(automation, TimeSpan.FromMilliseconds(100)), StartupTimeout, process, "audio settings main window");
            WaitForId(main, "PageHome", StartupTimeout, process);
            SelectNavigationItem(main, "NavSettings", process);
            WaitForId(main, "ThemeSelector", NavigationTimeout, process).AsComboBox().Select(themeIndex);
            var mode = WaitForId(main, "AudioOutputModeSelector", NavigationTimeout, process);
            foreach (var width in new[] { 1400, 1000, 800 }) {
                var scale = GetDpiForWindow(main.Properties.NativeWindowHandle.Value) / 96d;
                main.Patterns.Transform.Pattern.Resize(width * scale, 900 * scale);
                if (mode.Patterns.ScrollItem.IsSupported) mode.Patterns.ScrollItem.Pattern.ScrollIntoView();
                Thread.Sleep(250);
                Assert.True(mode.IsEnabled); Assert.False(mode.IsOffscreen);
                Assert.True(mode.BoundingRectangle.Right <= main.BoundingRectangle.Right);
                mode.Focus(); Assert.True(mode.Properties.HasKeyboardFocus.Value);
                FlaUI.Core.Capturing.Capture.Element(main).ToFile(Path.Combine(diagnostics, $"settings-{width}-screen.png"));
            }
            mode.AsComboBox().Select(1);
            Assert.NotNull(mode.AsComboBox().SelectedItem);
            mode.AsComboBox().Select(0);
            Assert.NotNull(mode.AsComboBox().SelectedItem);
        } finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
