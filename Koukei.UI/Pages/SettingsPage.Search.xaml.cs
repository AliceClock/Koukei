using System;
using System.Collections.Generic;
using System.Linq;
using Koukei.UI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    private sealed record Result(string Title, StackPanel Page, FrameworkElement Target,
        Expander? Section = null, string? Child = null);
    private readonly List<Result> _index = [];
    private readonly List<(StackPanel Page, Expander Section)> _expanders = [];
    private Result[] _matches = [];
    private bool _focusingResult;

    private void IndexCategory(StackPanel page, string title)
    {
        _index.Add(new(title, page, page));
        void Add(string? text, FrameworkElement element, Expander? section = null, string? child = null)
        {
            if (!string.IsNullOrWhiteSpace(text))
                _index.Add(new($"{text}  ·  {title}", page, element, section, child));
        }
        void Visit(UIElement? element, Expander? section = null)
        {
            switch (element)
            {
                case KoukeiSettingsRow row:
                    Add(row.Header, row == ThemeRow ? ThemeChoices : row, section);
                    if (row.Content is Button { Content: string label } button && label != row.Header)
                        Add(label, button, section);
                    break;
                case Expander group:
                    _expanders.Add((page, group));
                    Add(group.Header as string, group, group);
                    Visit(group.Content as UIElement, group);
                    break;
                case Panel panel:
                    foreach (var child in panel.Children) Visit(child, section);
                    break;
                case Border border:
                    Visit(border.Child, section);
                    break;
            }
        }
        Visit(page);
        // Index deferred controls from the same resources as their labels,
        // without enumerating devices or loading the font picker.
        if (page == GeneralPage)
        {
            Add(T("PlayerSettings_AppearanceSection/Text"), ThemeChoices);
            foreach (var choice in _themeChoices) Add(Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(choice), choice);
        }
        else if (page == VideoPage)
        {
            Add(T("VideoOptions_ColorDetails/Header"), VideoOptionsHost, child: "ColorDetails");
            Add(T("VideoOptions_Monitor/Header"), VideoOptionsHost, child: "UseDisplayProfile");
            Add(T("VideoOptions_Calibration/Header"), VideoOptionsHost, child: "Calibration");
            foreach (var (key, name) in new[] { ("Decoder", "Decoder"), ("Hdr", "HdrMode"),
                ("Tone", "TonePreset"), ("Dynamic", "DynamicPeak"), ("Peak", "HdrPeak"), ("SubWhite", "SubtitleWhite") })
                Add(T("VideoOptions_" + key + "Card/Header"), VideoOptionsHost, child: name);
        }
        else if (page == TracksPage)
        {
            foreach (var (key, name) in new[] { ("SubFonts/Header", "Fonts"), ("SubPreset/Header", "Preset"),
                ("SubTextColor/Text", "TextColorButton"), ("SubOutlineColor/Text", "OutlineColorButton"),
                ("SubSecondaryColor/Text", "SecondaryColorButton"), ("SubAss/Header", "AssPolicy"),
                ("OptSubtitleSize/Header", "PrefSubtitleSize"), ("OptSubtitleOutline/Header", "PrefSubtitleOutline"),
                ("OptSubtitleBackground/Header", "PrefSubtitleBackground"), ("OptSubtitlePosition/Header", "PrefSubtitlePosition") })
                Add(T(key), SubtitleStyleHost, SubtitleStyleSection, name);
        }
        else if (page == OutputPage)
        {
            Add(T("AudioOutput_Device/Header"), OutputHost, child: "DeviceSelector");
            Add(T("AudioOutput_Mode/Header"), OutputHost, child: "ModeSelector");
            Add(T("AudioOutput_Status/Header"), OutputHost, child: "OutputDetails");
        }
        else if (page == InputPage) Add(T("SettingsShortcutTitle/Text"), ShortcutSearch);
        else if (page == MusicPage)
        {
            Add(T("EqualizerOpen/Content"), EqualizerButton);
            Add(T("AudioPage_ResetDesktopLyricsPosition"), ResetDesktopLyricsPositionButton, DesktopLyricsSection);
        }
        else if (page == AboutPage) Add(T("PlayerSettings_NoticesLabel/Text"), NoticesButton);
    }

    private void Search_Changed(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        Suggest(sender.Text.Trim());
    }

    private void Suggest(string query)
    {
        _matches = query.Length == 0 ? [] : _index
            .Where(hit => hit.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(hit => hit.Title.StartsWith(query, StringComparison.CurrentCultureIgnoreCase))
            .ToArray();
        SettingsSearch.ItemsSource = query.Length > 0 && _matches.Length == 0
            ? new[] { T("SettingsNoMatch") } : _matches.Select(hit => hit.Title).ToArray();
    }

    private void Search_Submitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var hit = args.ChosenSuggestion is string suggestion
            ? _matches.FirstOrDefault(result => result.Title == suggestion) : _matches.FirstOrDefault();
        if (hit == null) return;
        sender.Text = "";
        sender.ItemsSource = null;
        _matches = [];
        Reveal(hit);
    }

    private void Reveal(Result hit)
    {
        SelectCategory(hit.Page.Name, restoreScroll: false);
        if (hit.Section != null) hit.Section.IsExpanded = true;
        // Resolve deferred editors after the expander has attached its content.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (_activePage == hit.Page && IsLoaded) FocusResult(hit);
        });
    }

    private void FocusResult(Result hit)
    {
        var target = hit.Target;
        if (hit.Child != null && target is ContentControl { Content: UserControl group })
        {
            if (group is VideoPlaybackOptionsControl && hit.Child is "ColorDetails" or "TonePreset" or "DynamicPeak" or "HdrPeak" or "SubtitleWhite" or "Calibration")
                ((Expander)group.FindName("ColorDetails")).IsExpanded = true;
            if (group.FindName(hit.Child) is FrameworkElement control) target = control;
        }
        SettingsScroll.UpdateLayout();
        var editor = target is KoukeiSettingsRow { Content: Control input } ? input : target;
        // The native focus scroll runs asynchronously and can use the moving
        // expander's bounds. Take over for this focus transfer only.
        _focusingResult = true;
        try
        {
            if (!editor.Focus(FocusState.Keyboard))
                (FocusManager.FindFirstFocusableElement(target) as Control)?.Focus(FocusState.Keyboard);
        }
        finally { _focusingResult = false; }
        // Expander translates its content while opening. Use arranged offsets,
        // independent of the current animation frame and the old scroll position.
        double top = 0;
        for (UIElement? node = target; node != null && node != ContentHost; node = VisualTreeHelper.GetParent(node) as UIElement)
            top += node.ActualOffset.Y;
        var offset = top - Math.Max(0, SettingsScroll.ViewportHeight - target.ActualHeight) * .35;
        SettingsScroll.ChangeView(null, Math.Clamp(offset, 0, SettingsScroll.ScrollableHeight), null, true);
    }

    private void Content_GettingFocus(UIElement sender, GettingFocusEventArgs args) =>
        SettingsScroll.BringIntoViewOnFocusChange = !_focusingResult;

    private void Content_BringIntoViewRequested(UIElement sender, BringIntoViewRequestedEventArgs args)
    {
        // The text box in AutoSuggestBox also requests scrolling for its caret.
        if (!SettingsScroll.BringIntoViewOnFocusChange && args.TargetElement is TextBox) args.Handled = true;
    }
}
