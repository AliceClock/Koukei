using System;
using System.Threading.Tasks;
using System.Threading;
using System.Linq;
using Koukei.UI.Helpers;
using Koukei.Application.Playback;
using Koukei.Application.Models;
using Koukei.Mpv;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private bool _networkDialogOpen;
    private readonly CancellationTokenSource _networkLifetime = new();

    private void Network_Click(object sender, RoutedEventArgs args) => OpenNetwork();

    private void Network_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsFrame.Content is not Pages.SettingsPage { EditingShortcut: true }) OpenNetwork();
    }

    internal void OpenNetwork() => _ = ShowNetworkAsync();

    private async Task ShowNetworkAsync(string? initialAddress = null)
    {
        if (_networkDialogOpen || _closing) return;
        _networkDialogOpen = true;
        try
        {
            var address = new TextBox { Header = T("NetworkUrl"), PlaceholderText = "https://", MaxLength = 16384 };
            AutomationProperties.SetAutomationId(address, "NetworkAddress");
            var type = new ComboBox
            {
                Header = T("NetworkType"), HorizontalAlignment = HorizontalAlignment.Stretch,
                ItemsSource = new[] { T("NetworkAuto"), T("NetworkVideo"), T("NetworkAudio"), T("NetworkLive"), T("NetworkRadio") },
                SelectedIndex = 0
            };
            var subtitle = new TextBox { Header = T("NetworkSubtitleUrl"), PlaceholderText = "https://", MaxLength = 16384 };
            AutomationProperties.SetAutomationId(subtitle, "NetworkSubtitleUrl");
            var agent = new TextBox { Header = "User-Agent", MaxLength = 512 };
            var referer = new TextBox { Header = "Referer", PlaceholderText = "https://" };
            var fields = new TextBox { Header = T("NetworkFields"), AcceptsReturn = true, MinHeight = 80,
                MaxHeight = 160, MaxLength = 8192, TextWrapping = TextWrapping.Wrap };
            var advanced = new Expander
            {
                Header = T("NetworkHttp"), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = new StackPanel { Spacing = 8, Children = {
                    new TextBlock { Text = T("NetworkCaution"), TextWrapping = TextWrapping.Wrap },
                    subtitle, agent, referer, fields } }
            };
            var error = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
            var dialog = new ContentDialog
            {
                XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = T("NetworkTitle"),
                PrimaryButtonText = T("NetworkPlay"), SecondaryButtonText = T("QueueAdd"),
                CloseButtonText = _resources.GetString("PlayerSettings_Cancel"),
                Content = new ScrollViewer { MaxHeight = Math.Max(160, Root.ActualHeight - 224),
                    Content = new StackPanel { Spacing = 12, Children = { address, type, advanced, error } } }
            };
            NetworkMedia? source = null;
            void Validate(ContentDialog sender, ContentDialogButtonClickEventArgs args)
            {
                try
                {
                    source = new NetworkMedia(address.Text, agent.Text, referer.Text, fields.Text, live: type.SelectedIndex == 3, radio: type.SelectedIndex == 4, subtitle: subtitle.Text);
                }
                catch (FormatException ex)
                {
                    error.Message = T(ex.Message == "URL" ? "NetworkBadUrl" : "NetworkBadHttp");
                    error.IsOpen = true;
                    args.Cancel = true;
                }
            }
            dialog.PrimaryButtonClick += Validate;
            dialog.SecondaryButtonClick += Validate;
            // Read the clipboard only in response to an explicit open-address action.
            try
            {
                if (initialAddress == null)
                {
                    var clipboard = Clipboard.GetContent();
                    if (clipboard.Contains(StandardDataFormats.Text)) initialAddress = await clipboard.GetTextAsync();
                }
                if (NetworkMedia.TryAddress(initialAddress, out var uri)) address.Text = uri.AbsoluteUri;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
            {
                // Clipboard temporarily locked. Manual entry remains available.
            }
            dialog.Opened += (_, _) => { address.Focus(FocusState.Programmatic); address.SelectAll(); };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None || source == null || _closing) return;
            var audio = await source.ResolveAudioAsync(type.SelectedIndex == 0 ? null : type.SelectedIndex is 2 or 4, _networkLifetime.Token);
            if (_closing) return;
            await OpenStreamAsync(source, audio, result == ContentDialogResult.Secondary);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is MpvException or TimeoutException) { ReportError(new InvalidOperationException(T("NetworkRetry"))); }
        catch (Exception ex) { ReportError(ex); }
        finally { _networkDialogOpen = false; }
    }

    private async Task AcceptStreamAsync(LocalLaunch.StreamLaunch command)
    {
        if (command.Replace)
        {
            await ReplaceStreamAsync(command.Entry!.Value, null, command.Source);
            return;
        }
        var audio = await command.Source.ResolveAudioAsync(null, _networkLifetime.Token);
        if (command.Entry is { } id && _player.Snapshot.Queue.Any(item => item.QueueEntryId == id))
            throw new StreamException(StreamFailure.Stale);
        await OpenStreamAsync(command.Source, audio, command.Append, command.Entry);
    }

    private async Task ReplaceStreamAsync(Guid id, Guid? request, NetworkMedia source)
    {
        var current = _player.StreamEntry;
        if (current == null || current.QueueEntryId != id || current.RequestId != request)
            throw new StreamException(StreamFailure.Stale);
        var session = _player.Snapshot.SessionId;
        bool audio = current.Kind == MediaLibraryItemKind.Audio;
        if (await source.ResolveAudioAsync(audio, _networkLifetime.Token) != audio ||
            !await _player.RefreshStreamAsync(current, session, source, _networkLifetime.Token))
            throw new StreamException(StreamFailure.Stale);
    }

    private Task OpenStreamAsync(NetworkMedia source, bool audio, bool append, Guid? entryId = null)
    {
        var entry = new PlaybackQueueEntry(null, source.Title, source.Key,
            audio ? MediaLibraryItemKind.Audio : MediaLibraryItemKind.Video,
            PlaybackPosition: source.Start ?? _history.NetworkPosition(source)) { Network = source, QueueEntryId = entryId ?? Guid.NewGuid() };
        return append ? _player.EnqueueItemAsync(entry) : _player.PlayPlaylistAsync(new[] { entry });
    }

    internal void ReturnToLive()
    {
        var playback = _player.Snapshot;
        if (playback.QueueEntryId is { } id && (playback.Video?.Network?.Live == true || playback.Audio?.Network?.Live == true))
            _ = RunAsync(() => _player.PlayQueueItemAsync(id));
    }
}
