using FlaUI.Core.AutomationElements;

namespace Koukei.UI.Tests.Infrastructure;

/// <summary>
/// Recognizes the add window in either of its states: the sources and queue, or media management over its
/// preview library (where the queue's controls are collapsed and absent from the automation tree).
/// </summary>
internal static class ImportWindowLookup
{
    private static readonly string[] Markers = ["MediaImportCurrentStep", "MediaImportTitleBar", "PreviewCommit", "PreviewFinish"];

    public static bool IsImportWindow(AutomationElement window) =>
        Markers.Any(id => window.FindFirstDescendant(c => c.ByAutomationId(id)) is not null);
}
