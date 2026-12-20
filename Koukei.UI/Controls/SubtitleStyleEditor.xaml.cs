using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;
using Windows.UI;

namespace Koukei.UI.Controls;

public sealed partial class SubtitleStyleEditor : UserControl
{
    internal static readonly Lazy<Task<string[]>> Families = new(() => Task.Run(EnumerateFonts));
    private readonly ResourceLoader _resources = new();
    private VideoDisplayOptions _value = new();
    private bool _refreshing, _applying;
    private long _revision;
    private string[] _fonts = [];
    private string T(string key) => _resources.GetString(key);
    internal Func<VideoDisplayOptions, Task<VideoDisplayOptions>>? Apply { get; set; }
    internal VideoDisplayOptions Value => _value;

    public SubtitleStyleEditor()
    {
        InitializeComponent();
        Preset.ItemsSource = T("SubPresets").Split('|');
        AssPolicy.ItemsSource = T("SubAssModes").Split('|');
        Preset.SelectionChanged += (_, _) =>
        {
            if (_refreshing || Preset.SelectedIndex is < 0 or > 2) return;
            var index = Preset.SelectedIndex;
            Change(_value with
            {
                Appearance = _value.Appearance with { Color = index == 1 ? "#FFE080" : "#FFFFFF", OutlineColor = "#000000" },
                Outline = index == 2 ? 4 : 3, Background = index == 2 ? 80 : 0
            });
        };
        AssPolicy.SelectionChanged += (_, _) =>
        {
            if (!_refreshing && AssPolicy.SelectedIndex >= 0)
                Change(_value with { Appearance = _value.Appearance with { UniformAss = AssPolicy.SelectedIndex == 1 } });
        };
        Wire(PrefSubtitleSize, SizeLabel, "Size", v => _value with { Size = v });
        Wire(PrefSubtitleOutline, OutlineLabel, "Outline", v => _value with { Outline = v });
        Wire(PrefSubtitlePosition, PositionLabel, "Position", v => _value with { Position = v });
        Wire(PrefSubtitleBackground, BackgroundLabel, "Background", v => _value with { Background = v });
        Loaded += async (_, _) =>
        {
            _fonts = await Families.Value;
            if (IsLoaded) Render();
        };
        Render();
    }

    private void Wire(Slider slider, TextBlock label, string key, Func<int, VideoDisplayOptions> update)
    {
        label.Text = T("OptSubtitle" + key + "/Header");
        AutomationProperties.SetName(slider, label.Text);
        slider.ValueChanged += (_, args) =>
        {
            if (!_refreshing) Change(update((int)args.NewValue));
        };
    }

    internal void ForPlayback()
    {
        Examples.Visibility = Visibility.Collapsed;
        Render();
    }

    internal void Refresh(VideoDisplayOptions options)
    {
        if (_applying || _value == options) return;
        _value = options;
        Render();
    }

    // Sliders can generate many changes while a native write is in flight.
    // Keep the newest value, and never undo a newer edit with a stale result.
    internal async void Change(VideoDisplayOptions options)
    {
        if (_value == options) return;
        _value = options;
        _revision++;
        Render();
        if (_applying || Apply == null) return;
        _applying = true;
        try
        {
            while (true)
            {
                var revision = _revision;
                var actual = await Apply(_value);
                if (revision != _revision) continue;
                if (actual != _value) { _value = actual; Render(); }
                break;
            }
        }
        finally { _applying = false; }
    }

    private void Render()
    {
        _refreshing = true;
        try
        {
            var style = _value.Appearance;
            PrefSubtitleSize.Value = _value.Size;
            SizeValue.Text = _value.Size.ToString();
            PrefSubtitleOutline.Value = _value.Outline;
            OutlineValue.Text = _value.Outline.ToString();
            PrefSubtitlePosition.Value = _value.Position;
            PositionValue.Text = _value.Position + "%";
            PrefSubtitleBackground.Value = _value.Background;
            BackgroundValue.Text = _value.Background + "%";
            var missing = style.Font != "sans-serif" && _fonts.Length > 0 && !_fonts.Contains(style.Font);
            Fonts.Text = style.Font == "sans-serif" ? T("SubDefaultFont") : style.Font;
            FontWarning.Message = T("SubMissingFont");
            FontWarning.IsOpen = missing;
            Preset.SelectedIndex = (style.Color, style.OutlineColor, _value.Outline, _value.Background) switch
            {
                ("#FFFFFF", "#000000", 3, 0) => 0,
                ("#FFE080", "#000000", 3, 0) => 1,
                ("#FFFFFF", "#000000", 4, 80) => 2,
                _ => 3
            };
            AssPolicy.SelectedIndex = style.UniformAss ? 1 : 0;
            AssTip.Text = T(style.UniformAss ? "SubUniformHint" : "SubOriginalHint");
            ShowColor(TextColorButton, TextColorSample, TextColorText, "SubTextColor", style.Color);
            ShowColor(OutlineColorButton, OutlineColorSample, OutlineColorText, "SubOutlineColor", style.OutlineColor);
            ShowColor(SecondaryColorButton, SecondaryColorSample, SecondaryColorText, "SubSecondaryColor", style.SecondaryColor);
            if (IsLoaded && Examples.Visibility == Visibility.Visible)
            {
                DrawExample(BrightScene, missing);
                DrawExample(DarkScene, missing);
            }
        }
        finally { _refreshing = false; }
    }

    private void ShowColor(Button button, Border sample, TextBlock label, string key, string? color)
    {
        sample.Background = new SolidColorBrush(Parse(color ?? _value.Appearance.Color));
        label.Text = color ?? T("SubFollow");
        AutomationProperties.SetName(button, T(key + "/Text") + " " + label.Text);
    }

    internal static Color Parse(string rgb) => uint.TryParse(rgb.AsSpan().TrimStart('#'), NumberStyles.HexNumber,
        CultureInfo.InvariantCulture, out var value)
        ? Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value) : Microsoft.UI.Colors.White;

    private void ScenesChanged(object sender, SizeChangedEventArgs args)
    {
        var narrow = args.NewSize.Width < 340;
        Scenes.ColumnSpacing = narrow ? 0 : 8;
        Grid.SetColumn((FrameworkElement)Scenes.Children[1], narrow ? 0 : 1);
        Grid.SetRow((FrameworkElement)Scenes.Children[1], narrow ? 1 : 0);
        Scenes.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
    }

    private void DrawExample(Grid scene, bool missing)
    {
        var style = _value.Appearance;
        if (scene.Children.Count == 0)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 1, 4, 1),
                RenderTransform = new TranslateTransform() };
            foreach (var text in new[] { T("SubSampleSecondary"), T("SubSamplePrimary") })
            {
                var row = new Grid();
                for (int i = 0; i <= 8; i++)
                {
                    var line = new TextBlock { Text = text, IsTextScaleFactorEnabled = false,
                        HorizontalAlignment = HorizontalAlignment.Center };
                    if (i != 8)
                    {
                        line.RenderTransform = new TranslateTransform();
                        AutomationProperties.SetAccessibilityView(line, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
                    }
                    row.Children.Add(line);
                }
                stack.Children.Add(row);
            }
            scene.Children.Add(new Viewbox { Child = stack, StretchDirection = StretchDirection.DownOnly });
        }

        // Update the sample in place during a drag. Only the actual video uses libass.
        var lines = (StackPanel)((Viewbox)scene.Children[0]).Child;
        lines.Background = new SolidColorBrush(Color.FromArgb((byte)(_value.Background * 255 / 100), 0, 0, 0));
        var size = Math.Clamp(_value.Size * .35, 11, 33);
        var travel = Math.Max(0, 50 - size * 1.35);
        ((TranslateTransform)lines.RenderTransform).Y = travel * (_value.Position - 50) / 50;
        var family = style.Font == "sans-serif" || missing ? new FontFamily("Segoe UI") : new FontFamily(style.Font);
        var outline = new SolidColorBrush(Parse(style.OutlineColor));
        for (var row = 0; row < 2; row++)
        {
            var grid = (Grid)lines.Children[row];
            var color = row == 0 ? style.SecondaryColor ?? style.Color : style.Color;
            var edge = _value.Outline * .35;
            for (var i = 0; i <= 8; i++)
            {
                var line = (TextBlock)grid.Children[i];
                line.FontFamily = family;
                line.FontSize = size;
                line.Foreground = i == 8 ? new SolidColorBrush(Parse(color)) : outline;
                if (i == 8) continue;
                line.Visibility = edge > 0 ? Visibility.Visible : Visibility.Collapsed;
                var move = (TranslateTransform)line.RenderTransform;
                move.X = edge * Math.Cos(Math.PI * i / 4);
                move.Y = edge * Math.Sin(Math.PI * i / 4);
            }
        }
    }

    private void ChooseColor(object sender, RoutedEventArgs args)
    {
        var button = (Button)sender;
        var current = _value.Appearance;
        var selected = button == TextColorButton ? current.Color :
            button == OutlineColorButton ? current.OutlineColor : current.SecondaryColor ?? current.Color;
        ShowColorPicker(button, selected, T("SubApply"), "SubtitleColorApply", value =>
        {
            var style = _value.Appearance;
            Change(_value with { Appearance = button == TextColorButton ? style with { Color = value! } :
                button == OutlineColorButton ? style with { OutlineColor = value! } : style with { SecondaryColor = value } });
        }, button == SecondaryColorButton ? T("SubFollow") : null);
    }

    internal static void ShowColorPicker(Button button, string selected, string applyLabel, string applyId,
        Action<string?> onSelected, string? followLabel = null)
    {
        var flyout = new Flyout();
        var panel = new StackPanel { Spacing = 8, Width = 328 };
        flyout.Content = new ScrollViewer { Content = panel, MaxHeight = Math.Max(120, button.XamlRoot.Size.Height - 120) };
        void Pick(string? value)
        {
            flyout.Hide();
            onSelected(value);
        }
        if (followLabel is not null)
        {
            var follow = new Button { Content = followLabel, MinHeight = 40, HorizontalAlignment = HorizontalAlignment.Stretch };
            follow.Click += (_, _) => Pick(null);
            panel.Children.Add(follow);
        }
        var palette = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var hex in new[] { "#FFFFFF", "#FFE080", "#FFFF00", "#8DEAFF", "#FFB7C2", "#000000" })
        {
            var swatch = new Button { Width = 40, Height = 40, Padding = new Thickness(4),
                Content = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                    Background = new SolidColorBrush(Parse(hex)) } };
            AutomationProperties.SetName(swatch, hex);
            ToolTipService.SetToolTip(swatch, hex);
            swatch.Click += (_, _) => Pick(hex);
            palette.Children.Add(swatch);
        }
        panel.Children.Add(palette);
        var picker = new ColorPicker { Color = Parse(selected), IsAlphaEnabled = false, IsAlphaSliderVisible = false,
            IsColorSliderVisible = true, IsColorChannelTextInputVisible = false, IsHexInputVisible = true };
        panel.Children.Add(picker);
        var apply = new Button { Content = applyLabel, HorizontalAlignment = HorizontalAlignment.Stretch,
            MinHeight = 40, Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiPrimaryButtonStyle"] };
        apply.Click += (_, _) => Pick($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
        AutomationProperties.SetAutomationId(apply, applyId);
        panel.Children.Add(apply);
        flyout.ShowAt(button);
    }

    private void FontFieldLeft(object sender, RoutedEventArgs args)
    {
        if (!Fonts.IsSuggestionListOpen)
            Fonts.Text = _value.Appearance.Font == "sans-serif" ? T("SubDefaultFont") : _value.Appearance.Font;
    }

    private void SuggestFonts(object sender, RoutedEventArgs args) => Search(Fonts.Text);
    private void SearchFonts(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Search(sender.Text);
    }

    private void Search(string value)
    {
        var all = value == T("SubDefaultFont") || value == _value.Appearance.Font;
        Fonts.ItemsSource = _fonts.Where(f => all || f.Contains(value.Trim(), StringComparison.CurrentCultureIgnoreCase))
            .Prepend(T("SubDefaultFont")).ToArray();
        Fonts.IsSuggestionListOpen = true;
    }

    private void FontChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args) => SelectFamily((string)args.SelectedItem);
    private void UseFont(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        SelectFamily(args.ChosenSuggestion as string ?? args.QueryText);

    private void SelectFamily(string family)
    {
        var font = family == T("SubDefaultFont") ? "sans-serif" :
            _fonts.FirstOrDefault(f => f.Equals(family, StringComparison.CurrentCultureIgnoreCase));
        if (font != null) Change(_value with { Appearance = _value.Appearance with { Font = font } });
        Render();
    }

    private static string[] EnumerateFonts()
    {
        var names = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var dc = GetDC(0);
        if (dc == 0) return [];
        try
        {
            EnumFontFamiliesW(dc, 0, (font, _, _, _) =>
            {
                // LOGFONTW.lfFaceName follows five LONG and eight BYTE fields.
                var name = Marshal.PtrToStringUni(font + 28);
                if (!string.IsNullOrEmpty(name) && name[0] != '@') names.Add(name);
                return 1;
            }, 0);
        }
        finally { ReleaseDC(0, dc); }
        return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private delegate int FamilyCallback(nint font, nint metrics, uint kind, nint data);
    [DllImport("gdi32.dll")] private static extern int EnumFontFamiliesW(nint dc, nint family, FamilyCallback callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
}
