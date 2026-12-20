using System.Linq;
using System.Runtime.InteropServices;
using Koukei.UI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Helpers;

internal static class ShortcutKeyboard
{
    // Read modifiers from the same thread as the routed event / WM_KEYDOWN.
    public static ShortcutGesture Read(int virtualKey)
    {
        if (Down(0x5B) || Down(0x5C)) return default;
        var flags = ShortcutModifiers.None;
        if (Down(0x11)) flags |= ShortcutModifiers.Ctrl;
        if (Down(0x12)) flags |= ShortcutModifiers.Alt;
        if (Down(0x10)) flags |= ShortcutModifiers.Shift;
        return new(virtualKey, flags);
    }

    public static void SetHint(DependencyObject target, string label, ShortcutGesture? key, ResourceLoader resources)
    {
        AutomationProperties.SetAcceleratorKey(target, key?.ToString() ?? string.Empty);
        ToolTipService.SetToolTip(target, key.HasValue ? string.Format(resources.GetString("ShortcutHint"), label, key) : label);
    }

    // Volume buttons open a panel. Describe its commands without assigning the
    // button itself an accelerator that would misleadingly imply it opens the panel.
    public static void SetVolumeHelp(ShortcutStore store, ResourceLoader resources, params FrameworkElement[] buttons)
    {
        ShortcutAction[] actions = [ShortcutAction.VolumeUp, ShortcutAction.VolumeDown, ShortcutAction.Mute];
        var help = string.Join("\n", actions.Where(a => store[a].HasValue)
            .Select(a => string.Format(resources.GetString("ShortcutHint"), resources.GetString("Shortcut" + a), store[a])));
        foreach (var button in buttons)
        {
            var label = AutomationProperties.GetName(button);
            AutomationProperties.SetHelpText(button, help);
            ToolTipService.SetToolTip(button, help.Length == 0 ? label : label + "\n" + help);
        }
    }

    private static bool Down(int key) => (GetKeyState(key) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int virtualKey);
}
