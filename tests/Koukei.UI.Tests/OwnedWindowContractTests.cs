using Koukei.UI.Tests.Infrastructure;

namespace Koukei.UI.Tests;

public sealed class OwnedWindowContractTests
{
    [Fact]
    public void Secondary_windows_are_owned_by_the_main_window_without_becoming_embedded_controls()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var ownership = File.ReadAllText(Path.Combine(ui, "Helpers", "WindowOwnership.cs"));
        var nativeEffects = File.ReadAllText(Path.Combine(ui, "Helpers", "NativeWindowEffects.cs"));

        Assert.Contains("App.MainWindow", ownership, StringComparison.Ordinal);
        Assert.Contains("WindowNative.GetWindowHandle(window)", ownership, StringComparison.Ordinal);
        Assert.Contains("WindowNative.GetWindowHandle(mainWindow)", ownership, StringComparison.Ordinal);
        Assert.Contains("NativeWindowEffects.BringToFront", ownership, StringComparison.Ordinal);
        Assert.Contains("NativeWindowEffects.IsForegroundWindow", ownership, StringComparison.Ordinal);
        Assert.Contains("GwlHwndParent = -8", nativeEffects, StringComparison.Ordinal);
        Assert.Contains("SetWindowLongPtr(hwnd, GwlHwndParent, ownerHwnd)", nativeEffects, StringComparison.Ordinal);
        Assert.DoesNotContain("SetParent(", nativeEffects, StringComparison.Ordinal);

        // 添加媒体 and 媒体管理 take ownership through their shared window frame; the player attaches itself.
        var workspaceFrame = File.ReadAllText(Path.Combine(ui, "Helpers", "MediaWorkspaceWindowFrame.cs"));
        Assert.Contains("WindowOwnership.AttachToMainWindow(window);", workspaceFrame, StringComparison.Ordinal);
        foreach (var file in new[] { "MediaImportWindow.xaml.cs", "MediaOrganizationWindow.xaml.cs", "PlayerWindow.xaml.cs" })
        {
            var source = File.ReadAllText(Path.Combine(ui, file));
            Assert.Contains(file == "PlayerWindow.xaml.cs" ? "WindowOwnership.AttachToMainWindow(this);" : "MediaWorkspaceWindowFrame.Apply(this,", source, StringComparison.Ordinal);
            Assert.Contains(": Window", source, StringComparison.Ordinal);
        }

        var importWindow = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.xaml.cs"));
        Assert.Contains("WindowOwnership.ReturnFocusToMainWindow();", importWindow, StringComparison.Ordinal);
        var importWorkflow = File.ReadAllText(Path.Combine(ui, "MediaImportWindow.Workflow.cs"));
        Assert.Contains("SaveAndCloseAsync(returnFocusToMainWindow: false)", importWorkflow, StringComparison.Ordinal);
        Assert.Contains("CloseImmediately(returnFocusToMainWindow);", importWorkflow, StringComparison.Ordinal);

        foreach (var file in new[] { "MediaOrganizationWindow.xaml.cs", "PlayerWindow.xaml.cs" })
        {
            var source = File.ReadAllText(Path.Combine(ui, file));
            Assert.Contains("WindowOwnership.ShouldReturnFocusToMainWindow(this)", source, StringComparison.Ordinal);
            Assert.Contains("WindowOwnership.ReturnFocusToMainWindow();", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Secondary_windows_open_centered_on_the_main_windows_display()
    {
        var ui = RepositoryPaths.UiProjectDirectory;
        var ownership = File.ReadAllText(Path.Combine(ui, "Helpers", "WindowOwnership.cs"));
        Assert.Contains("App.MainWindow?.AppWindow", ownership, StringComparison.Ordinal);
        Assert.Contains("DisplayArea.GetFromWindowId(anchor.Id, DisplayAreaFallback.Nearest)", ownership, StringComparison.Ordinal);
        Assert.Contains("window.AppWindow.MoveAndResize", ownership, StringComparison.Ordinal);

        var workspaceFrame = File.ReadAllText(Path.Combine(ui, "Helpers", "MediaWorkspaceWindowFrame.cs"));
        Assert.Contains("WindowOwnership.MoveAndResizeOnMainWindowDisplay(window", workspaceFrame, StringComparison.Ordinal);
        foreach (var file in new[] { "MediaImportWindow.xaml.cs", "MediaOrganizationWindow.xaml.cs" })
        {
            var source = File.ReadAllText(Path.Combine(ui, file));
            Assert.Contains("MediaWorkspaceWindowFrame.Apply(this,", source, StringComparison.Ordinal);
        }
        Assert.Contains("WindowOwnership.MoveAndResizeOnMainWindowDisplay(this", File.ReadAllText(Path.Combine(ui, "PlayerWindow.xaml.cs")), StringComparison.Ordinal);
    }
}
