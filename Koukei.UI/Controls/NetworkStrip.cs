using System;
using Koukei.Mpv;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public sealed class NetworkStrip : UserControl
{
    private readonly ResourceLoader _resources = new();
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _live = new();
    private NetworkStatus? _last;
    private bool _seekable;
    internal event Action? GoLive;

    public NetworkStrip()
    {
        Visibility = Visibility.Collapsed;
        IsTabStop = false;
        _live.Content = T("GoLive");
        _live.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSecondaryButtonStyle"];
        _live.Click += (_, _) => GoLive?.Invoke();
        _status.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiReadingTextStyle"];
        Grid.SetColumn(_live, 1);
        Content = new Grid
        {
            ColumnSpacing = 8,
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = GridLength.Auto } },
            Children = { _status, _live }
        };
    }

    private string T(string key) => _resources.GetString("PlayerHome_Network" + key);

    internal void Update(NetworkStatus? state, bool seekable)
    {
        if (_last == state && _seekable == seekable) return;
        _last = state;
        _seekable = seekable;
        Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
        if (state == null) return;
        _live.Visibility = state.Live && !state.Connecting ? Visibility.Visible : Visibility.Collapsed;
        if (state.Connecting)
        {
            _status.Text = T("Connecting");
            return;
        }
        var mode = state.Live ? T("Live") : T(seekable ? "Connected" : "NoSeek");
        var speed = state.BytesPerSecond switch
        {
            null => "",
            >= 1048576 => $" · {state.BytesPerSecond / 1048576d:0.0} MiB/s",
            _ => $" · {state.BytesPerSecond / 1024d:0} KiB/s"
        };
        var status = state.Buffering ? $"{T("Buffering")} {state.Percent}%" : mode;
        _status.Text = $"{status}{speed} · {string.Format(T("Buffered"), state.Seconds)}";
    }
}
