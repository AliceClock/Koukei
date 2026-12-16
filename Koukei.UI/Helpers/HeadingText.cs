using System.Text.RegularExpressions;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Koukei.UI.Helpers;

internal static class HeadingText
{
    // A WinUI font fallback inherits the Latin weight. Keep CJK semibold even in
    // mixed media titles. Latin runs inherit the current (adaptive) heading style.
    public static void Set(TextBlock heading, string title)
    {
        var parts = Regex.Split(title, @"([\u2E80-\u9FFF\uF900-\uFAFF\uFF01-\uFF60]+)");
        if (parts.Length == 1)
        {
            heading.Text = title;
            return;
        }

        heading.Inlines.Clear();
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            var run = new Run { Text = parts[i] };
            if (i % 2 != 0) run.FontWeight = FontWeights.SemiBold;
            heading.Inlines.Add(run);
        }
    }
}
