using System;
using System.Linq;
using Koukei.UI.Controls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Koukei.UI.Pages;

public sealed partial class SettingsPage
{
    private DesktopLyricsOptions? _shownDesktopLyrics;

    private void InitializeDesktopLyricsOptions()
    {
        Toggle(PrefDesktopLyrics, "DesktopLyrics", o => o.DesktopLyrics.Enabled,
            (o, v) => o with { DesktopLyrics = o.DesktopLyrics with { Enabled = v } });
        Toggle(PrefDesktopLyricsLocked, "DesktopLyricsLocked", o => o.DesktopLyrics.Locked,
            (o, v) => o with { DesktopLyrics = o.DesktopLyrics with { Locked = v } });
        Toggle(PrefDesktopLyricsTopmost, "DesktopLyricsTopmost", o => o.DesktopLyrics.Topmost,
            (o, v) => o with { DesktopLyrics = o.DesktopLyrics with { Topmost = v } });
        Toggle(PrefDesktopLyricsOutline, "DesktopLyricsOutline", o => o.DesktopLyrics.Outline,
            (o, v) => o with { DesktopLyrics = o.DesktopLyrics with { Outline = v } });
        Choice(PrefDesktopLyricsMode, "DesktopLyricsMode", new[] { 0, 1, 2 }, o => o.DesktopLyrics.Mode,
            (o, v) => o with { DesktopLyrics = o.DesktopLyrics with { Mode = v } });
        AutomationProperties.SetHelpText(PrefDesktopLyricsLocked, T("OptDesktopLyricsLocked/Description"));
        AutomationProperties.SetName(PrefDesktopLyricsFont, T("OptDesktopLyricsFont/Header"));
        AutomationProperties.SetName(PrefDesktopLyricsFontSize, T("OptDesktopLyricsFontSize/Header"));
        AutomationProperties.SetName(PrefDesktopLyricsWidth, T("OptDesktopLyricsWidth/Header"));
        ResetDesktopLyricsPositionButton.Content = T("AudioPage_ResetDesktopLyricsPosition");
        RefreshControls += o =>
        {
            var lyrics = _shownDesktopLyrics = o.DesktopLyrics;
            PrefDesktopLyricsFontSize.Value = lyrics.FontSize;
            PrefDesktopLyricsWidth.Value = lyrics.Width;
            if (PrefDesktopLyricsFont.ItemsSource != null)
                PrefDesktopLyricsFont.SelectedItem = lyrics.FontFamily;
            if (DesktopLyricsColorText.Text == lyrics.Color) return;
            DesktopLyricsColorText.Text = lyrics.Color;
            DesktopLyricsColorSample.Background = new SolidColorBrush(SubtitleStyleEditor.Parse(lyrics.Color));
            AutomationProperties.SetName(PrefDesktopLyricsColor, T("OptDesktopLyricsColor/Header") + " " + lyrics.Color);
        };
        PrefDesktopLyricsFont.SelectionChanged += async (_, _) =>
        {
            if (!_refreshing && PrefDesktopLyricsFont.SelectedItem is string family)
                await SaveOptionAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { FontFamily = family } });
        };
        PrefDesktopLyricsFontSize.ValueChanged += DesktopLyricsNumberChanged;
        PrefDesktopLyricsWidth.ValueChanged += DesktopLyricsNumberChanged;
    }

    private async void DesktopLyricsNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_refreshing) return;
        if (!double.IsFinite(args.NewValue))
        {
            RefreshOptions();
            return;
        }
        var value = (int)Math.Round(args.NewValue);
        await SaveOptionAsync(o => o with
        {
            DesktopLyrics = sender == PrefDesktopLyricsFontSize
                ? o.DesktopLyrics with { FontSize = value }
                : o.DesktopLyrics with { Width = value }
        });
    }

    private async void DesktopLyrics_Expanding(Expander sender, ExpanderExpandingEventArgs args)
    {
        if (PrefDesktopLyricsFont.ItemsSource != null) return;
        var families = await SubtitleStyleEditor.Families.Value;
        if (_lifetime == null) return;
        PrefDesktopLyricsFont.ItemsSource = families.Prepend(new DesktopLyricsOptions().FontFamily)
            .Prepend(_store.Current.DesktopLyrics.FontFamily).Distinct(StringComparer.Ordinal).ToArray();
        RefreshOptions();
    }

    private void ChooseDesktopLyricsColor(object sender, RoutedEventArgs args) =>
        SubtitleStyleEditor.ShowColorPicker(PrefDesktopLyricsColor, _store.Current.DesktopLyrics.Color,
            T("SubApply"), "DesktopLyricsColorApply", async color =>
            {
                if (color != null) await SaveOptionAsync(o => o with { DesktopLyrics = o.DesktopLyrics with { Color = color } });
            });

    private void ResetDesktopLyricsPosition_Click(object sender, RoutedEventArgs args) => Shell?.ResetDesktopLyricsPosition();

    // A command in the floating window can update these preferences while Settings is open.
    private void DesktopLyricsOptionsChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (_lifetime != null && _shownDesktopLyrics != _store.Current.DesktopLyrics) RefreshOptions();
    });
}
