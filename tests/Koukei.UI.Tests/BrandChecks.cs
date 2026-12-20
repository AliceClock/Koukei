using System;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Storage.Streams;
using static Koukei.UI.WinUIRegression;

namespace Koukei.UI;

internal static partial class WinUIRegression
{
    internal static void CheckTimeAxis(TextBlock elapsed, TextBlock total, FrameworkElement track)
    {
        var saved = (elapsed.Text, total.Text);
        var container = (Grid)track.Parent;
        Check(elapsed.FontSize == 13 && total.FontSize == 13 && elapsed.FontWeight.Weight == FontWeights.Medium.Weight &&
              elapsed.FontFamily.Source.Contains("Inter-VF.ttf"), "main clock uses Inter Medium at 13 DIP");
        foreach (var (start, end, duration) in new[] { ("9:59", "10:00", "18:00"), ("59:59", "1:00:00", "1:20:00") })
        {
            total.Text = duration;
            elapsed.Text = start;
            container.UpdateLayout();
            var x = track.TransformToVisual(container).TransformPoint(new Point()).X;
            var width = track.ActualWidth;
            elapsed.Text = end;
            container.UpdateLayout();
            Check(width > 0 && Math.Abs(track.ActualWidth - width) < 1 &&
                  Math.Abs(track.TransformToVisual(container).TransformPoint(new Point()).X - x) < 1,
                $"time axis stays fixed from {start} to {end}");
        }
        (elapsed.Text, total.Text) = saved;
        container.UpdateLayout();
    }

    internal static bool IsBrandIcon(ImageSource? source, int size, bool dark)
    {
        var variant = size switch { <= 20 => "-micro", <= 32 => "-small", _ => "" };
        return source is SvgImageSource svg && svg.UriSource?.AbsolutePath ==
            $"/Assets/Koukei-icon{variant}{(dark ? "-dark" : "")}.svg";
    }

    internal static bool UsesColor(Brush? brush, ResourceDictionary palette, string key) =>
        brush is SolidColorBrush actual && palette[key] is SolidColorBrush expected && actual.Color == expected.Color;

    internal static void CheckSemanticColors(ResourceDictionary palette, string name)
    {
        static double Linear(byte channel)
        {
            var x = channel / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }

        double Luminance(string key)
        {
            var color = ((SolidColorBrush)palette[key]).Color;
            Check(color.A == 255, $"{name} {key} is opaque for contrast measurement");
            return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        }

        void CheckContrast(string first, string second)
        {
            var a = Luminance(first) + 0.05;
            var b = Luminance(second) + 0.05;
            var ratio = Math.Max(a, b) / Math.Min(a, b);
            Check(ratio >= 3, $"{name} {first} vs {second} contrast {ratio:F2}:1");
        }

        CheckContrast("KoukeiTimelineProgressBrush", "KoukeiTimelineTrackBrush");
        CheckContrast("KoukeiVideoProgressHoverBrush", "KoukeiVideoTrackHoverBrush");
        CheckContrast("KoukeiTimelineTrackBrush", "KoukeiSurfaceRaisedBrush");
        CheckContrast("KoukeiFocusBrush", "KoukeiSurfaceRaisedBrush");
        CheckContrast("KoukeiDangerBrush", "InfoBarErrorSeverityBackgroundBrush");
        CheckContrast("KoukeiWarningBrush", "InfoBarWarningSeverityBackgroundBrush");
        CheckContrast("KoukeiSuccessBrush", "InfoBarSuccessSeverityBackgroundBrush");
        var roles = new[] { "KoukeiAccentBrush", "KoukeiFocusBrush", "KoukeiTimelineProgressBrush", "KoukeiDangerBrush" };
        Check(roles.Select(key => ((SolidColorBrush)palette[key]).Color).Distinct().Count() == roles.Length,
            $"{name} separates accent, focus, progress and errors");
    }

    internal static void CheckGlassPalette(ResourceDictionary palette, string name)
    {
        Check(palette["KoukeiLightGlassBrush"] is SolidColorBrush light &&
              palette["KoukeiFrostedGlassBrush"] is SolidColorBrush frosted &&
              light.Color.A > 0 && light.Color.A < frosted.Color.A && frosted.Color.A < 255 &&
              palette["KoukeiGlassAcrylicBrush"] is AcrylicBrush { FallbackColor.A: 255 },
            $"{name} separates light and frosted glass from native acrylic");
        var edge = (LinearGradientBrush)palette["KoukeiGlassEdgeBrush"];
        var rim = (LinearGradientBrush)palette["KoukeiOpticalRimBrush"];
        Check(edge.StartPoint.X < edge.EndPoint.X && edge.StartPoint.Y < edge.EndPoint.Y &&
              rim.StartPoint.Equals(edge.StartPoint) && rim.EndPoint.Equals(edge.EndPoint) &&
              edge.GradientStops.Select(s => s.Offset).SequenceEqual(rim.GradientStops.Select(s => s.Offset)) &&
              rim.GradientStops.First().Color.A > edge.GradientStops.First().Color.A,
            $"{name} shares upper-left light with a stronger optical rim");
    }

    internal static void CheckFloatingGlass(Brush background, Brush edge, string name)
    {
        var contrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        Check(contrast
            ? background is SolidColorBrush { Color.A: 255 } && edge is SolidColorBrush { Color.A: 255 }
            : background is AcrylicBrush { FallbackColor.A: 255 } && edge is LinearGradientBrush,
            $"{name} uses floating glass or system contrast colors");
    }

    internal static void CheckAccentButton(Button button, ResourceDictionary palette)
    {
        var face = FindChild<Border>(button, "Face")!;
        var glyph = FindChild<FontIcon>(button);
        var glass = palette["KoukeiOpticalRimBrush"] as LinearGradientBrush;
        var foreground = glass == null ? "KoukeiActionTextBrush" : "KoukeiAccentBrush";
        Check(UsesColor(glyph?.Foreground, palette, foreground) &&
              UsesColor(FindChild<ContentPresenter>(button, "ContentPresenter")?.Foreground, palette, foreground),
            $"{button.Name} uses {foreground} for the rendered symbol and label");
        Check(face.ActualWidth > 0 && face.BorderThickness == new Thickness(1) &&
              (glass == null ? UsesColor(face.BorderBrush, palette, "KoukeiOpticalRimBrush") :
               face.BorderBrush is LinearGradientBrush rim && rim.GradientStops.Count >= 2 &&
               rim.GradientStops.Any(s => s.Color != rim.GradientStops[0].Color) &&
               rim.GradientStops.Select(s => (s.Offset, s.Color)).SequenceEqual(
                   glass.GradientStops.Select(s => (s.Offset, s.Color)))),
            $"{button.Name} renders the shared 1 DIP action rim");
    }

    internal static bool IsSoftWarmLight(Brush? brush)
    {
        if (brush is not RadialGradientBrush { GradientStops.Count: > 0 } light) return false;
        var center = light.GradientStops[0].Color;
        return center.R > center.B && Math.Round(center.A * light.Opacity / 255, 2) is >= 0.08 and <= 0.10;
    }

    internal static void CheckArtworkPalette(ResourceDictionary light, ResourceDictionary dark)
    {
        static GradientStop[] Stops(ResourceDictionary theme, string part) =>
            theme[$"KoukeiArtworkPlaceholder{part}Brush"] switch
            {
                LinearGradientBrush line => line.GradientStops.ToArray(),
                RadialGradientBrush sun => sun.GradientStops.ToArray(),
                _ => throw new InvalidOperationException(part)
            };

        Check(new[] { "Sky", "Sun", "Hill", "Ground" }.All(part =>
        {
            var day = Stops(light, part);
            var night = Stops(dark, part);
            return day.Length >= 2 && day.Length == night.Length &&
                day.Zip(night).All(pair => pair.First.Color == pair.Second.Color && pair.First.Offset == pair.Second.Offset);
        }) && UsesColor((Brush)light["KoukeiArtworkPlaceholderGlyphBrush"], dark, "KoukeiArtworkPlaceholderGlyphBrush"),
            "the welcome sunset retains its colors when switching themes");
    }

    internal static void CheckListArtwork(DependencyObject row, bool highContrast)
    {
        var placeholder = FindChild<Controls.ArtworkPlaceholder>(row);
        Check(placeholder != null && Math.Abs(placeholder.PlaceholderOpacity - (highContrast ? 1 : 0.72)) < 0.001 &&
              FindChild<Grid>(placeholder, "Fallback")?.Opacity == placeholder.PlaceholderOpacity &&
              FindChild<Image>(placeholder, "Photo") is { Opacity: 1 },
            highContrast ? "contrast restores full opacity on list artwork" : "only list placeholders are softened");
    }
}

public sealed partial class MainWindow
{
    private async Task CheckTitleBarIconAsync()
    {
        var dark = Root.ActualTheme == ElementTheme.Dark;
        Check(IsBrandIcon(TitleBarIcon.Source, size: 20, dark: dark) && TitleBarIcon.Width == 20 && TitleBarIcon.Height == 20,
            $"title bar uses the micro 20 DIP {Root.ActualTheme} icon");
        // A valid URI alone does not prove that WinUI can rasterize the exported SVG.
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(TitleBarIcon);
        using var pixels = DataReader.FromBuffer(await bitmap.GetPixelsAsync());
        var hasSun = false;
        var hasPlaySymbol = false;
        var hasUpperWave = false;
        var hasLowerWave = false;
        var hasGlass = false;
        for (var i = 0; pixels.UnconsumedBufferLength >= 4; i++)
        {
            var blue = pixels.ReadByte();
            var green = pixels.ReadByte();
            var red = pixels.ReadByte();
            var alpha = pixels.ReadByte();
            if (alpha < 32) continue;

            // Sample premultiplied BGRA inside each shape, away from the glass rims.
            var x = (i % bitmap.PixelWidth + 0.5) / bitmap.PixelWidth;
            var y = (i / bitmap.PixelWidth + 0.5) / bitmap.PixelHeight;
            var crimson = red - Math.Max(green, blue) > alpha * 0.3;

            hasGlass |= x is > 0.09 and < 0.15 && y is > 0.38 and < 0.51 &&
                alpha is > 195 and < 247 && Math.Abs(green - blue) < 25 &&
                (dark ? green < alpha * 0.38 : green > alpha * 0.72);
            hasSun |= x is > 0.26 and < 0.35 && y is > 0.27 and < 0.39 &&
                alpha >= 245 && Math.Abs(red - blue) < 25 && (dark ? green < 110 : green > 210);
            hasPlaySymbol |= x is > 0.45 and < 0.58 && y is > 0.34 and < 0.44 &&
                alpha >= 240 && crimson && (dark ? red > 225 && green > 85 : red > 130 && green < 65);
            hasUpperWave |= x is > 0.3 and < 0.4 && y is > 0.55 and < 0.63 && alpha > 175 && crimson && blue > green;
            hasLowerWave |= x is > 0.62 and < 0.72 && y is > 0.81 and < 0.88 && alpha > 145 && crimson && blue > green;
        }
        Check(hasGlass && hasSun && hasPlaySymbol && hasUpperWave && hasLowerWave,
            $"{Root.ActualTheme} icon rendered glass={hasGlass}, disc={hasSun}, play={hasPlaySymbol}, waves={hasUpperWave}/{hasLowerWave}");
    }

    private async Task CheckCrimsonHomeAsync(RecentFile recent)
    {
        var palette = ThemeHelper.Palette(Root.ActualTheme);
        var openFace = FindChild<Border>(OpenFilesButton, "Face")!;
        var openContent = FindChild<ContentPresenter>(OpenFilesButton, "ContentPresenter")!;
        foreach (var (state, fill, text) in new[]
        {
            ("PointerOver", "KoukeiActionHoverBrush", "KoukeiActionTextBrush"),
            ("Pressed", "KoukeiActionPressedBrush", "KoukeiActionTextBrush"),
            ("Normal", "KoukeiLightGlassBrush", "KoukeiTextPrimaryBrush")
        })
        {
            VisualStateManager.GoToState(OpenFilesButton, state, false);
            await Task.Delay(160);
            Check(UsesColor(openFace.Background, palette, fill) && UsesColor(openContent.Foreground, palette, text),
                $"home open action {state} uses its contrasting pair");
        }

        var face = FindChild<Border>(ContinueButton, "Face")!;
        Check(Math.Abs(face.ActualWidth - 48) < 1 && Math.Abs(face.ActualHeight - 48) < 1 &&
              ContinueButton.ActualWidth >= 78 && UsesColor(ContinueButton.Foreground, palette, "KoukeiPlaybackGlyphBrush"),
            "48 DIP home disc retains the wider hit area and playback foreground");
        var bounds = ViewBounds(ContinueButton);
        foreach (var (state, key) in new[] { ("PointerOver", "Hover"), ("Pressed", "Pressed"), ("Normal", "Fill") })
        {
            Check(VisualStateManager.GoToState(ContinueButton, state, false), $"home play button enters {state}");
            await Task.Delay(150);
            CheckAccentButton(ContinueButton, palette);
            Check(UsesColor(face.Background, palette, $"KoukeiPlayback{key}Brush") && ViewBounds(ContinueButton).Equals(bounds),
                $"playback {state} keeps position and palette");
            await CaptureShellAsync($"playback-{state}", ContinueButton);
        }

        var settingsFace = FindChild<Border>(SettingsButton, "Face")!;
        var edge = FindChild<Border>(SettingsButton, "GlassEdge")!;
        VisualStateManager.GoToState(SettingsButton, "PointerOver", false);
        await Task.Delay(150);
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        Check(Math.Abs(edge.Opacity - (double)resources["KoukeiLightEdgeOpacity"]) < 0.01 &&
              UsesColor(settingsFace.Background, palette, "KoukeiControlHoverBrush"),
            "hover reveals light glass on a clear toolbar");
        await CaptureShellAsync("toolbar-hover", SettingsButton);
        VisualStateManager.GoToState(SettingsButton, "Pressed", false);
        await Task.Delay(150);
        Check(Math.Abs(edge.Opacity - (double)resources["KoukeiPressedEdgeOpacity"]) < 0.01 &&
              UsesColor(settingsFace.Background, palette, "KoukeiControlPressedBrush"),
            "press dims the glass reflection");
        VisualStateManager.GoToState(SettingsButton, "Normal", false);
        await Task.Delay(150);
        Check(edge.Opacity == 0 && settingsFace.Background is SolidColorBrush { Color.A: 0 },
            "toolbar has no idle bubble");

        var replay = ContinueActionGlyph.Glyph;
        UpdateHero(recent with { PositionTicks = TimeSpan.FromSeconds(83).Ticks }, null);
        Check(ContinueDetail.Text.Contains("1:23") && AutomationProperties.GetName(ContinueButton).Contains("1:23") &&
              ToolTipService.GetToolTip(ContinueButton) is string hint && hint.Contains("1:23") &&
              ContinueActionGlyph.Glyph != replay, "resume time moves to the detail, tooltip and accessible name");
        UpdateHeroVisibility();
        await CaptureShellAsync("home-resume");
        SetHeroAction(T("Loading"), recent.Name, TransportState.Loading);
        await Task.Delay(160);
        Check(!ContinueButton.IsEnabled && UsesColor(face.Background, palette, "KoukeiDisabledActionBrush"),
            "loading disables the home action");
        await CaptureShellAsync("playback-loading", ContinueButton);
        SetHeroAction(T("Retry"), recent.Name, TransportState.Failed);
        Check(ContinueButton.IsEnabled && ContinueActionGlyph.Glyph != replay &&
              AutomationProperties.GetName(ContinueButton).Contains(T("Retry")), "retry has a distinct named glyph");
        await Task.Delay(160);
        await CaptureShellAsync("playback-retry", ContinueButton);
        UpdateHero(recent, null);
        UpdateHeroVisibility();

        var placeholder = FindChild<Grid>(ContinueImage, "Fallback")!;
        var badge = FindChild<Border>(ContinueImage, "BadgeHost")!;
        Check(!ContinueImage.IsVideo && placeholder.Visibility == Visibility.Visible && badge.Visibility == Visibility.Collapsed,
            "missing audio uses one note without a corner badge");
        ContinueImage.Source = new BitmapImage(new Uri("ms-appx:///Assets/StoreLogo.png"));
        await UntilAsync(() => badge.Visibility == Visibility.Visible && placeholder.Visibility == Visibility.Collapsed,
            "decoded art replaces the glyph and shows the badge");
        ContinueImage.Source = new BitmapImage(new Uri("ms-appx:///Assets/unavailable-cover.png"));
        await UntilAsync(() => ContinueImage.Source == null && placeholder.Visibility == Visibility.Visible &&
            badge.Visibility == Visibility.Collapsed, "failed image restores a single media symbol");
    }

    private void CheckWordmark(bool highContrast)
    {
        if (highContrast)
        {
            Check(TitleBarWordmark.Visibility == Visibility.Collapsed && TitleBarBrandText.Visibility == Visibility.Visible &&
                  TitleBarBrandText.Text == "Koukei", "high contrast uses readable title bar text");
            return;
        }

        var name = Root.ActualTheme == ElementTheme.Dark ? "Koukei-wordmark-dark.svg" : "Koukei-wordmark.svg";
        Check(TitleBarWordmark is { Visibility: Visibility.Visible, ActualWidth: > 0, Source: SvgImageSource svg } &&
              svg.UriSource.AbsolutePath.EndsWith(name, StringComparison.Ordinal) &&
              AutomationProperties.GetName(TitleBarWordmark) == "Koukei" && TitleBarBrandText.Visibility == Visibility.Collapsed,
              $"title bar uses one accessible {name}");
    }

    private static void CheckFonts()
    {
        var resources = Microsoft.UI.Xaml.Application.Current.Resources;
        var heading = new TextBlock { Style = (Style)resources["KoukeiDisplayTextStyle"] };
        const string title = "Koukei 光景 24";
        HeadingText.Set(heading, title);
        Check(heading.Text == title && heading.FontFamily.Source.Contains("Nunito-VF.ttf#Nunito") &&
              heading.FontFamily.Source.Contains("HarmonyOS_SansSC_Semibold.ttf") &&
              heading.Inlines.OfType<Run>().Single(r => r.Text == "光景").FontWeight.Weight == FontWeights.SemiBold.Weight &&
              heading.FontWeight.Weight == FontWeights.Bold.Weight, "mixed title keeps Latin bold and CJK semibold");
        HeadingText.Set(heading, "Sunset");
        Check(heading.Text == "Sunset", "Latin title replaces mixed runs without leftover text");

        static double Measure(TextBlock block, string text)
        {
            block.Text = text;
            block.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return block.DesiredSize.Width;
        }

        // Exercise WinUI's actual font resolution, including the missing-file fallback.
        string Metrics(FontFamily family)
        {
            var sample = new TextBlock { FontFamily = family, FontWeight = heading.FontWeight, FontSize = heading.FontSize };
            return string.Join("/", new[] { "Koukei Wavemill 2026", "oooooo", "WWiiiWWW", "111111", "aegRytqj" }
                .Select(text => Measure(sample, text)));
        }

        var nunito = Metrics(heading.FontFamily);
        var inter = Metrics((FontFamily)resources["KoukeiFontFamily"]);
        var fallback = Metrics(new FontFamily("ms-appx:///Assets/Fonts/missing.ttf#Unavailable"));
        Check(nunito != inter && nunito != fallback && inter != fallback,
              $"bundled fonts have distinct metrics (Nunito {nunito}, Inter {inter}, system {fallback})");

        foreach (var (role, size, face) in new[] {
            ("Body", 14, "Regular"), ("Reading", 13, "Regular"), ("Caption", 12, "Regular"),
            ("ListTitle", 15, "Medium"), ("CurrentTitle", 15, "Semibold"), ("PageTitle", 28, "Semibold"),
            ("SectionTitle", 18, "Semibold"), ("TimeCode", 12, "Regular"), ("TransportTime", 13, "Medium") })
        {
            var text = new TextBlock { Style = (Style)resources[$"Koukei{role}TextStyle"] };
            Check(text.FontSize == size && text.FontFamily.Source.Contains("Inter-VF.ttf") &&
                  text.FontFamily.Source.Contains($"HarmonyOS_SansSC_{face}.ttf"), $"{role} uses Inter and HarmonyOS Sans SC {face}");
        }
        var clock = new TextBlock { Style = (Style)resources["KoukeiTransportTimeTextStyle"] };
        var ones = Measure(clock, "11:11:11");
        var eights = Measure(clock, "88:88:88");
        Check(clock.FontFamily.Source.Contains("Inter-VF.ttf") && ones > 0 && Math.Abs(ones - eights) < 0.1,
              $"tabular timecodes have the same width ({ones}, {eights})");
    }
}
