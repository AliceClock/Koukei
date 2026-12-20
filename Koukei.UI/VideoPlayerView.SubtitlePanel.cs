using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Koukei.UI.Controls;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private Flyout? _subtitlePanel;
    private string SubLabel(string key) => _resourceLoader.GetString(key);
    private static Style SubtitleResource(string key) => (Style)Microsoft.UI.Xaml.Application.Current.Resources[key];

    private Button SubtitleButton(string key, bool primary = false)
    {
        var button = new Button
        {
            Content = SubLabel(key), HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = SubtitleResource(primary ? "KoukeiPrimaryButtonStyle" : "KoukeiSecondaryButtonStyle")
        };
        AutomationProperties.SetAutomationId(button, key);
        return button;
    }

    private TextBlock SubtitleNote(string text) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Style = SubtitleResource("KoukeiReadingTextStyle")
    };

    private Flyout ShowSubtitlePanel(string title, StackPanel content)
    {
        var close = new Button
        {
            Content = new FontIcon { Glyph = "\uE711", FontSize = 14 },
            Style = SubtitleResource("KoukeiIconButtonStyle")
        };
        AutomationProperties.SetName(close, SubLabel("SubClose"));
        ToolTipService.SetToolTip(close, SubLabel("SubClose"));
        var heading = new TextBlock { Text = SubLabel(title), VerticalAlignment = VerticalAlignment.Center,
            Style = SubtitleResource("KoukeiSectionTitleTextStyle"), TextWrapping = TextWrapping.Wrap };
        var grid = new Grid { RowSpacing = 8, RequestedTheme = ElementTheme.Dark };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var scroll = new ScrollViewer { Content = content, HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(0, 0, 10, 2) };
        Grid.SetColumn(close, 1);
        Grid.SetRow(scroll, 1);
        Grid.SetColumnSpan(scroll, 2);
        grid.Children.Add(heading);
        grid.Children.Add(close);
        grid.Children.Add(scroll);
        var flyout = new Flyout
        {
            Content = grid, Placement = FlyoutPlacementMode.BottomEdgeAlignedRight,
            FlyoutPresenterStyle = (Style)RootPanel.Resources["PlayerFlyoutStyle"]
        };
        void Resize()
        {
            grid.Width = Math.Clamp(RootPanel.ActualWidth - 80, 200, 324);
            grid.MaxHeight = Math.Clamp(RootPanel.ActualHeight - TitleBarRoot.ActualHeight - 60, 120, 630);
        }
        void Resized(object sender, SizeChangedEventArgs args) => Resize();
        Resize();
        close.Click += (_, _) => flyout.Hide();
        flyout.Opened += PlayerFlyout_Opened;
        flyout.Closed += (sender, args) =>
        {
            RootPanel.SizeChanged -= Resized;
            if (_subtitlePanel == flyout) _subtitlePanel = null;
            PlayerFlyout_Closed(sender, args);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, RestoreVideoOptionsFocus);
        };
        RootPanel.SizeChanged += Resized;
        _subtitlePanel = flyout;
        flyout.ShowAt(TitleBarRoot);
        return flyout;
    }

    private bool CanEditSubtitles(Guid session) =>
        !_isClosed && !_isClosing && !_isMiniMode && session == _player.SessionId && session != Guid.Empty;

    private void OpenSubtitleStyle(Guid session, ISubtitlePresentation video)
    {
        if (!CanEditSubtitles(session)) return;
        var editor = new SubtitleStyleEditor();
        editor.ForPlayback();
        editor.Refresh(video.CurrentDisplay);
        var restore = SubtitleButton("SubRestore");
        var save = SubtitleButton("SubMakeDefault", true);
        var status = SubtitleNote(SubLabel("SubSessionHint"));
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var content = new StackPanel { Spacing = 12, Children = { status, editor, restore, save } };
        editor.Apply = async display =>
        {
            save.IsEnabled = false;
            try
            {
                var previous = video.CurrentDisplay;
                await video.SetSubtitleStyleAsync(session, display);
                if (previous.Position != display.Position)
                {
                    try
                    {
                        _playbackCoordinator.RememberSubtitlePosition(session, false,
                            display.Position == Host._options.Current.SubtitlePosition ? null : display.Position);
                    }
                    catch
                    {
                        await video.SetSubtitleStyleAsync(session, previous);
                        throw;
                    }
                }
                status.Text = SubLabel("SubSessionHint");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                App.WriteStartupDiagnostic("Could not preview subtitles.", ex);
                status.Text = SubLabel("SubStyleFailure");
                ShowCommandFailure(status.Text);
            }
            finally { save.IsEnabled = true; }
            return video.CurrentDisplay;
        };
        restore.Click += (_, _) => editor.Change(Host._options.Current.DisplayOptions());
        save.Click += async (_, _) =>
        {
            if (!CanEditSubtitles(session)) return;
            try
            {
                var display = video.CurrentDisplay;
                await Host._options.UpdateAsync(o => o.WithSubtitles(display));
                status.Text = SubLabel("SubSaved");
            }
            catch (Exception ex)
            {
                App.WriteStartupDiagnostic("Could not save subtitles.", ex);
                ShowCommandFailure(SubLabel("PlayerSettings_ActionFailed"));
            }
        };
        ShowSubtitlePanel("SubSessionStyle", content);
    }

    private void OpenSubtitleEncoding(Guid session, ISubtitlePresentation video, string path, string title)
    {
        if (!CanEditSubtitles(session)) return;
        var codes = SubtitleEncodingPreview.Choices.Prepend(0).ToArray();
        var names = codes.Select(code => code switch
        {
            0 => SubLabel("SubCodeAuto"), 65001 => "UTF-8", 1200 => "UTF-16 LE", 1201 => "UTF-16 BE",
            54936 => "GB18030 / GBK", 950 => "Big5", 932 => "Shift-JIS", 1252 => "Windows-1252",
            _ => code.ToString()
        }).ToArray();
        var choices = new ComboBox { ItemsSource = names, HorizontalAlignment = HorizontalAlignment.Stretch,
            Style = SubtitleResource("KoukeiGlassComboBoxStyle") };
        AutomationProperties.SetName(choices, SubLabel(title));
        AutomationProperties.SetAutomationId(choices, "SubtitleEncoding");
        var status = SubtitleNote(SubLabel("TranscriptLoading"));
        var example = SubtitleNote("");
        example.IsTextSelectionEnabled = true;
        AutomationProperties.SetName(example, SubLabel("SubCodeSample"));
        AutomationProperties.SetLiveSetting(example, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var reset = SubtitleButton("SubCodeReset");
        var apply = SubtitleButton("SubApply", true);
        var cancel = SubtitleButton("PlayerSettings_Cancel");
        var content = new StackPanel { Spacing = 12, Children =
        {
            SubtitleNote(Path.GetFileName(path)), choices, status, SubtitleNote(SubLabel("SubCodeSample")),
            example, reset, apply, cancel
        }};
        var flyout = ShowSubtitlePanel(title, content);
        int revision = 0;
        bool refreshing = false;
        async Task Preview(int? selection)
        {
            var request = ++revision;
            apply.IsEnabled = false;
            example.Text = "";
            status.Text = SubLabel("TranscriptLoading");
            try
            {
                var preview = await video.PreviewEncodingAsync(session, path, selection);
                if (_subtitlePanel != flyout || revision != request) return;
                refreshing = true;
                choices.SelectedIndex = Array.IndexOf(codes, preview.Selection);
                refreshing = false;
                status.Text = preview.Selection == 0 ? string.Format(SubLabel(preview.Uncertain ? "SubCodeGuess" :
                    "SubCodeDetected"), names[Array.IndexOf(codes, preview.Detected)]) :
                    string.Format(SubLabel("SubCodeReady"), names[choices.SelectedIndex]);
                example.Text = preview.Sample.Length == 0 ? SubLabel("SubCodeEmpty") : preview.Sample;
                apply.IsEnabled = preview.Sample.Length > 0;
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (revision == request) status.Text = SubLabel("SubCodeInvalid"); }
        }
        choices.SelectionChanged += async (_, _) =>
        {
            if (!refreshing && choices.SelectedIndex >= 0) await Preview(codes[choices.SelectedIndex]);
        };
        reset.Click += (_, _) => choices.SelectedIndex = 0;
        cancel.Click += (_, _) => flyout.Hide();
        apply.Click += async (_, _) =>
        {
            if (!CanEditSubtitles(session) || choices.SelectedIndex < 0) return;
            apply.IsEnabled = choices.IsEnabled = cancel.IsEnabled = reset.IsEnabled = false;
            try
            {
                await video.SetEncodingAsync(session, path, codes[choices.SelectedIndex]);
                flyout.Hide();
            }
            catch (OperationCanceledException) { flyout.Hide(); }
            catch (Exception ex)
            {
                App.WriteStartupDiagnostic("Subtitle encoding change failed.", ex);
                status.Text = SubLabel("SubCodeError");
            }
            finally { apply.IsEnabled = choices.IsEnabled = cancel.IsEnabled = reset.IsEnabled = true; }
        };
        _ = Preview(null);
    }
}
