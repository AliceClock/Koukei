using System;
using System.IO;
using System.Threading;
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
    private void Transform_Click(object sender, RoutedEventArgs args)
    {
        if (_player is MpvVideoPlaybackService video) ShowTransform(video);
    }

    private Flyout ShowTransform(MpvVideoPlaybackService video)
    {
        var session = video.SessionId;
        var flyout = new Flyout
        {
            FlyoutPresenterStyle = (Style)RootPanel.Resources["PlayerFlyoutStyle"],
            Content = new ScrollViewer { Content = BuildTransformPanel(video, session), MaxHeight = Math.Max(100, ActualHeight - 104) },
            Placement = FlyoutPlacementMode.TopEdgeAlignedRight
        };
        flyout.Opened += PlayerFlyout_Opened;
        flyout.Closed += PlayerFlyout_Closed;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isClosed && !_isClosing && video.SessionId == session) flyout.ShowAt(PlayerMoreButton);
        });
        return flyout;
    }

    private StackPanel BuildTransformPanel(MpvVideoPlaybackService video, Guid session)
    {
        var panel = new StackPanel { Spacing = 10, Width = Math.Min(304, Math.Max(140, ActualWidth - 80)), RequestedTheme = ElementTheme.Dark };
        string Text(string key) => _resourceLoader.GetString("Transform" + key);
        var state = video.Transform;
        var updating = false;
        var changes = 0;
        var rotate = new Grid { ColumnSpacing = 8 };
        rotate.ColumnDefinitions.Add(new());
        rotate.ColumnDefinitions.Add(new());
        panel.Children.Add(rotate);
        var angle = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        panel.Children.Add(angle);
        Button Command(string name, string? icon = null)
        {
            var button = new Button { Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSecondaryButtonStyle"],
                Content = icon == null ? Text(name) : new FontIcon { Glyph = icon },
                HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetAutomationId(button, "Transform" + name);
            AutomationProperties.SetName(button, Text(name));
            ToolTipService.SetToolTip(button, Text(name));
            return button;
        }
        var left = Command("RotateLeft", "\uE7AD");
        var right = Command("RotateRight", "\uE7AD");
        ((FontIcon)left.Content).RenderTransform = new Microsoft.UI.Xaml.Media.ScaleTransform { ScaleX = -1 };
        ((FontIcon)left.Content).RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
        rotate.Children.Add(left);
        Grid.SetColumn(right, 1);
        rotate.Children.Add(right);

        CheckBox Flip(string key)
        {
            var box = new CheckBox { Content = Text(key), MinHeight = 40 };
            AutomationProperties.SetAutomationId(box, "Transform" + key);
            panel.Children.Add(box);
            return box;
        }
        var horizontal = Flip("MirrorX");
        var vertical = Flip("MirrorY");
        Slider Range(string key, int min, int max, int step)
        {
            var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step };
            AutomationProperties.SetName(slider, Text(key));
            AutomationProperties.SetAutomationId(slider, "Transform" + key);
            panel.Children.Add(slider);
            return slider;
        }
        var zoom = Range("Zoom", 25, 400, 1);
        var x = Range("Horizontal", -100, 100, 1);
        var y = Range("Vertical", -100, 100, 1);
        string[] crops = ["", "detect", "16:9", "185:100", "235:100", "239:100", "4:3"];
        var crop = new ComboBox { Header = Text("Crop"), ItemsSource = Text("CropValues").Split('|'),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiGlassComboBoxStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetAutomationId(crop, "TransformCrop");
        AutomationProperties.SetName(crop, Text("Crop"));
        panel.Children.Add(crop);
        var reset = Command("Reset");
        panel.Children.Add(reset);

        void Refresh()
        {
            updating = true;
            angle.Text = state.Rotation + "°";
            horizontal.IsChecked = state.MirrorX;
            vertical.IsChecked = state.MirrorY;
            zoom.Value = Math.Round(Math.Pow(2, state.Zoom) * 100);
            x.Value = Math.Round(state.PanX * 100);
            y.Value = Math.Round(state.PanY * 100);
            var index = Array.IndexOf(crops, state.Crop);
            crop.SelectedIndex = index < 0 ? 1 : index;
            zoom.Header = $"{Text("Zoom")}  {zoom.Value:0}%";
            x.Header = $"{Text("Horizontal")}  {x.Value:0}%";
            y.Header = $"{Text("Vertical")}  {y.Value:0}%";
            updating = false;
        }
        void Apply(VideoTransform next)
        {
            if (updating || video.SessionId != session) return;
            var version = ++changes;
            state = next;
            Refresh();
            _ = ExecutePlaybackCommandAsync(async () =>
            {
                try { await video.SetTransformAsync(session, next); }
                finally
                {
                    if (session == video.SessionId && version == changes)
                    {
                        state = video.Transform;
                        Refresh();
                    }
                }
            });
        }

        left.Click += (_, _) => Apply(state with { Rotation = (state.Rotation + 270) % 360 });
        right.Click += (_, _) => Apply(state with { Rotation = (state.Rotation + 90) % 360 });
        horizontal.Click += (_, _) => Apply(state with { MirrorX = horizontal.IsChecked == true });
        vertical.Click += (_, _) => Apply(state with { MirrorY = vertical.IsChecked == true });
        zoom.ValueChanged += (_, e) => Apply(state with { Zoom = Math.Log2(e.NewValue / 100) });
        x.ValueChanged += (_, e) => Apply(state with { PanX = e.NewValue / 100 });
        y.ValueChanged += (_, e) => Apply(state with { PanY = e.NewValue / 100 });
        crop.SelectionChanged += async (_, _) =>
        {
            var index = crop.SelectedIndex;
            if (updating || index < 0 || video.SessionId != session) return;
            if (index != 1) { Apply(state with { Crop = crops[index] }); return; }
            var version = ++changes;
            await ExecutePlaybackCommandAsync(async () =>
            {
                using var read = new CancellationTokenSource();
                void CancelRead(object sender, RoutedEventArgs args) => read.Cancel();
                panel.Unloaded += CancelRead;
                try
                {
                    var frame = await video.CaptureCropSourceAsync(session, read.Token);
                    var bounds = await Task.Run(() => MpvVideoPlaybackService.DetectBars(frame), read.Token);
                    if (version != changes || session != video.SessionId || read.IsCancellationRequested) return;
                    if (bounds.Length > 0) Apply(state with { Crop = bounds });
                    else ShowCommandFailure(Text("NoBars"));
                }
                catch (InvalidDataException) { ShowCommandFailure(Text("ReadFailed")); }
                finally { panel.Unloaded -= CancelRead; }
            });
            if (version == changes) Refresh();
        };
        reset.Click += (_, _) => Apply(new());
        Refresh();
        return panel;
    }
}
