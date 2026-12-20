using System;
using System.Threading;
using System.Threading.Tasks;
using Koukei.UI.Helpers;
using Koukei.Video;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Command = Koukei.UI.Services.ShortcutAction;

namespace Koukei.UI;

public sealed partial class VideoPlayerView
{
    private readonly SemaphoreSlim _placementGate = new(1, 1);
    private bool _positionMode;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _placementTimer;
    private bool _checkedSubtitleHit;
    private int _primaryPercent, _secondaryPercent;
    private int _primaryX, _secondaryX;
    private SubtitleDrag? _subtitleDrag;

    private void AddPlacementCommands(MenuFlyout menu, VideoTrackInfo? primary, VideoTrackInfo? secondary, Guid session)
    {
        if (_player is not MpvVideoPlaybackService native) return;
        var group = new MenuFlyoutSubItem { Text = SubLabel("SubPlacement"), IsEnabled = primary != null };
        if (!_isMiniMode)
        {
            var drag = new MenuFlyoutItem { Text = SubLabel("SubPlacementDrag") };
            AutomationProperties.SetAutomationId(drag, "DragSubtitlePosition");
            AutomationProperties.SetHelpText(drag, SubLabel("SubPlacementHelp"));
            drag.Click += (_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (CanEditSubtitles(session)) BeginPlacement(native, primary, secondary);
            });
            group.Items.Add(drag);
            group.Items.Add(new MenuFlyoutSeparator());
        }
        void Add(Command action)
        {
            var key = _shortcuts[action].ToString();
            var item = new MenuFlyoutItem { Text = SubLabel("Shortcut" + action), KeyboardAcceleratorTextOverride = key };
            AutomationProperties.SetAcceleratorKey(item, key);
            item.Click += async (_, _) =>
            {
                if (_player.SessionId == session) await ExecuteShortcutAsync(action);
            };
            group.Items.Add(item);
        }
        Add(Command.SubtitleUp);
        Add(Command.SubtitleDown);
        Add(Command.SubtitleLeft);
        Add(Command.SubtitleRight);
        Add(Command.SubtitleReset);
        if (secondary != null)
        {
            group.Items.Add(new MenuFlyoutSeparator());
            Add(Command.SecondarySubtitleUp);
            Add(Command.SecondarySubtitleDown);
            Add(Command.SecondarySubtitleLeft);
            Add(Command.SecondarySubtitleRight);
            Add(Command.SecondarySubtitleReset);
        }
        menu.Items.Add(group);
    }

    private static string? PlacementRestriction(VideoTrackInfo? track, bool second, VideoDisplayOptions display) =>
        track == null ? second ? "SubPlacementMissingSecond" : "SubPlacementMissing" :
        MpvVideoPlaybackService.MovableCaption(track.Codec, display.Appearance.UniformAss) ? null :
        track.Codec?.ToLowerInvariant() is "ass" or "ssa" ? "SubPlacementAss" : "SubPlacementBitmap";

    private void BeginPlacement(MpvVideoPlaybackService native, VideoTrackInfo? primary, VideoTrackInfo? secondary)
    {
        var display = native.CurrentDisplay;
        var blocked = PlacementRestriction(primary, false, display);
        var blockedSecond = PlacementRestriction(secondary, true, display);
        if (blocked != null && blockedSecond != null)
        {
            ShowPlacementMessage(SubLabel(blocked));
            return;
        }
        FocusPlayerSurface();
        _positionMode = true;
        SetPlayerChromeVisible(false);
        UpdatePlaybackCursor();
        PrimaryHandle.Visibility = blocked == null ? Visibility.Visible : Visibility.Collapsed;
        SecondaryHandle.Visibility = blockedSecond == null ? Visibility.Visible : Visibility.Collapsed;
        _primaryPercent = display.Position;
        _primaryX = display.PrimaryHorizontal;
        _secondaryX = display.SecondaryHorizontal;
        _secondaryPercent = secondary?.SubtitlePosition ?? 0;
        FinishPlacement.Content = SubLabel("SubPlacementFinish");
        SubtitlePlacementLayer.Visibility = Visibility.Visible;
        UpdatePlacementHandles();
        ShowPlacementMessage(SubLabel("SubPlacementHelp"));
    }

    private void PlacementLayerResized(object sender, SizeChangedEventArgs e)
    {
        if (_positionMode) UpdatePlacementHandles();
    }

    private void UpdatePlacementHandles()
    {
        void Place(Grid handle, TextBlock label, string key, int value, int x)
        {
            label.Text = $"{SubLabel(key)}\n↔ {x}%   ↕ {value}%";
            ((TranslateTransform)handle.RenderTransform).Y =
                Math.Max(0, SubtitlePlacementLayer.ActualHeight - Math.Max(handle.MinHeight, handle.ActualHeight)) * value / 100;
        }
        Place(PrimaryHandle, PrimaryHandleText, "SubPlacementPrimary", _primaryPercent, _primaryX);
        Place(SecondaryHandle, SecondaryHandleText, "SubPlacementSecondary", _secondaryPercent, _secondaryX);
        FinishPlacement.VerticalAlignment = _secondaryPercent > 50 ? VerticalAlignment.Top : VerticalAlignment.Bottom;
    }

    private void FinishPlacementClicked(object sender, RoutedEventArgs args)
    {
        EndPlacement();
        FocusPlayerSurface();
        NotifyPlayerInteraction();
    }

    private void EndPlacement()
    {
        if (_subtitleDrag is { Released: false } drag)
        {
            drag.Canceled = true;
            drag.Move(drag.X, drag.Y);
        }
        SubtitleCenterGuide.Visibility = Visibility.Collapsed;
        _positionMode = false;
        SubtitlePlacementLayer.Visibility = Visibility.Collapsed;
        UpdatePlaybackCursor();
        PlacementBadge.Visibility = Visibility.Collapsed;
        _placementTimer?.Stop();
    }

    private void ShowPlacementMessage(string message)
    {
        if (_placementTimer == null)
        {
            _placementTimer = DispatcherQueue.CreateTimer();
            _placementTimer.IsRepeating = false;
            _placementTimer.Tick += (_, _) => PlacementBadge.Visibility = Visibility.Collapsed;
        }
        PlacementMessage.Text = message;
        PlacementBadge.Visibility = Visibility.Visible;
        _placementTimer.Stop();
        _placementTimer.Interval = TimeSpan.FromMilliseconds(message.Length > 22 ? 2800 : 1250);
        _placementTimer.Start();
    }

    private void ReportPosition(bool second, int value, int x)
    {
        if (_positionMode)
        {
            PlacementBadge.Visibility = Visibility.Collapsed;
            if (second) (_secondaryPercent, _secondaryX) = (value, x);
            else (_primaryPercent, _primaryX) = (value, x);
            UpdatePlacementHandles();
        }
        else
        {
            if (!_isMiniMode) SetPlayerChromeVisible(false);
            ShowPlacementMessage(SubLabel(second ? "SubPlacementSecondary" : "SubPlacementPrimary") + $"   ↔ {x}%   ↕ {value}%");
        }
    }

    private async Task NudgeSubtitleAsync(Command action)
    {
        if (_player is not MpvVideoPlaybackService native || _subtitleDrag is { Released: false }) return;
        var session = native.SessionId;
        var second = action is Command.SecondarySubtitleUp or Command.SecondarySubtitleDown or
            Command.SecondarySubtitleLeft or Command.SecondarySubtitleRight or Command.SecondarySubtitleReset;
        await _placementGate.WaitAsync();
        try
        {
            var state = await native.ReadSubtitlePlacementAsync(session);
            var track = second ? state.Secondary : state.Primary;
            if (PlacementRestriction(track, second, native.CurrentDisplay) is { } message)
            {
                ShowPlacementMessage(SubLabel(message));
                return;
            }
            var previous = track!.SubtitlePosition;
            var reset = action is Command.SubtitleReset or Command.SecondarySubtitleReset;
            var (dx, dy) = action switch
            {
                Command.SubtitleUp or Command.SecondarySubtitleUp => (0, -1),
                Command.SubtitleDown or Command.SecondarySubtitleDown => (0, 1),
                Command.SubtitleLeft or Command.SecondarySubtitleLeft => (-1, 0),
                Command.SubtitleRight or Command.SecondarySubtitleRight => (1, 0),
                _ => (0, 0)
            };
            var value = reset ? second ? 0 : Host._options.Current.SubtitlePosition : Math.Clamp(previous + dy, 0, 100);
            var x = reset ? 50 : Math.Clamp(track.SubtitleHorizontal + dx, 0, 100);
            if (reset || value != previous || x != track.SubtitleHorizontal)
            {
                await native.SetSubtitlePositionAsync(session, track, value, x);
                await CommitPlacementAsync(native, session, track, reset ? null : value, x);
            }
            if (session == native.SessionId) ReportPosition(second, value, x);
        }
        finally { _placementGate.Release(); }
    }

    private async Task CommitPlacementAsync(MpvVideoPlaybackService native, Guid session, VideoTrackInfo track, int? value, int x)
    {
        try
        {
            _playbackCoordinator.RememberSubtitlePosition(session, track.IsSecondary, value, x,
                keepVertical: value == track.SubtitlePosition);
        }
        catch (Exception ex)
        {
            await native.SetSubtitlePositionAsync(session, track, track.SubtitlePosition);
            ReportPosition(track.IsSecondary, track.SubtitlePosition, track.SubtitleHorizontal);
            throw new InvalidOperationException(SubLabel("SubPlacementFailure"), ex);
        }
    }

    // Keep only the latest pointer position while the previous mpv write is in flight.
    private sealed class SubtitleDrag(int x, int y)
    {
        internal int X = x, Y = y;
        internal bool Released, Canceled;
        internal VideoTrackInfo? Track;
        internal TaskCompletionSource Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Move(int x, int y)
        {
            X = x;
            Y = y;
            Changed.TrySetResult();
        }
    }

    private bool MoveSubtitlePointer(NativeMpvMouseInput input)
    {
        if (_isMiniMode || _buttonDown is not { Kind: NativeMpvMouseInputKind.LeftDown } down ||
            _player is not MpvVideoPlaybackService native) return false;
        if (_subtitleDrag != null)
        {
            if (!_subtitleDrag.Released) _subtitleDrag.Move(input.X, input.Y);
            return true;
        }
        if (_checkedSubtitleHit || (Math.Abs(down.Y - input.Y) < 4 * GetVideoCompositionScaleY() &&
            Math.Abs(down.X - input.X) < 4 * GetVideoCompositionScaleX())) return false;
        _checkedSubtitleHit = true;
        var drag = _subtitleDrag = new(input.X, input.Y);
        _ = DragSubtitleAsync(native, native.SessionId, down, drag);
        return true;
    }

    private async Task DragSubtitleAsync(MpvVideoPlaybackService native, Guid session,
        NativeMpvMouseInput down, SubtitleDrag drag)
    {
        await _placementGate.WaitAsync();
        try
        {
            var state = await native.ReadSubtitlePlacementAsync(session);
            if (drag.Canceled || !CanEditSubtitles(session)) return;
            var height = VideoPanel.ActualHeight * GetVideoCompositionScaleY();
            var width = VideoPanel.ActualWidth * GetVideoCompositionScaleX();
            if (height <= 0 || width <= 0) return;
            var display = native.CurrentDisplay;
            var first = SubtitleHit(down, state.Primary, state.Text, display, height);
            var second = SubtitleHit(down, state.Secondary, state.SecondText, display, height);
            if (double.IsInfinity(Math.Min(first, second))) return;
            var track = first <= second ? state.Primary! : state.Secondary!;
            if (PlacementRestriction(track, track.IsSecondary, display) is { } reason)
            {
                ShowPlacementMessage(SubLabel(reason));
                return;
            }
            var handle = track.IsSecondary ? SecondaryHandle : PrimaryHandle;
            var travel = _positionMode && handle.ActualHeight > 0
                ? Math.Max(1, SubtitlePlacementLayer.ActualHeight - handle.ActualHeight) * GetVideoCompositionScaleY()
                : height * MpvVideoPlaybackService.SubtitleTravel(display.Size);
            drag.Track = track;
            _singleClick?.Cancel();
            _singleClick = null;
            SetPlayerChromeVisible(false);
            UpdatePlaybackCursor();
            var applied = (track.SubtitlePosition, track.SubtitleHorizontal);
            var snapDistance = Math.Clamp(VideoPanel.ActualWidth * .015, 6, 14) * GetVideoCompositionScaleX();
            var snapped = false;
            while (true)
            {
                var released = drag.Released;
                var cancel = drag.Canceled;
                var dy = drag.Y - down.Y;
                var value = cancel || Math.Abs(dy) < 3 * GetVideoCompositionScaleY() ? track.SubtitlePosition :
                    Math.Clamp(track.SubtitlePosition + (int)Math.Round(dy * 100 / travel), 0, 100);
                var dx = drag.X - down.X;
                var x = track.SubtitleHorizontal;
                if (!cancel && Math.Abs(dx) >= 3 * GetVideoCompositionScaleX())
                {
                    var startX = !_positionMode && track.CaptionBounds is { } box ? box.AnchorX * 100 : x;
                    var raw = startX + dx * 100d / width;
                    snapped = Math.Abs(raw - 50) * width / 100 <= snapDistance * (snapped ? 1.5 : 1);
                    x = snapped ? 50 : Math.Clamp((int)Math.Round(raw), 0, 100);
                }
                else snapped = false;
                SubtitleCenterGuide.Visibility = snapped ? Visibility.Visible : Visibility.Collapsed;
                if (applied != (value, x))
                {
                    await native.SetSubtitlePositionAsync(session, track, value, x);
                    applied = (value, x);
                    if (!drag.Canceled && session == native.SessionId) ReportPosition(track.IsSecondary, value, x);
                }
                if (cancel) break;
                if (released)
                {
                    if (value != track.SubtitlePosition || x != track.SubtitleHorizontal)
                        await CommitPlacementAsync(native, session, track, value, x);
                    break;
                }
                await drag.Changed.Task;
                drag.Changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (CanEditSubtitles(session)) ShowCommandFailure(ex.Message);
        }
        finally
        {
            SubtitleCenterGuide.Visibility = Visibility.Collapsed;
            _subtitleDrag = null;
            _placementGate.Release();
            UpdatePlaybackCursor();
        }
    }

    private double SubtitleHit(NativeMpvMouseInput down, VideoTrackInfo? track, string? text,
        VideoDisplayOptions display, double height)
    {
        if (track == null) return double.PositiveInfinity;
        var width = VideoPanel.ActualWidth * GetVideoCompositionScaleX();
        if (_positionMode)
        {
            var handle = track.IsSecondary ? SecondaryHandle : PrimaryHandle;
            if (handle.Visibility != Visibility.Visible) return double.PositiveInfinity;
            var x = down.X / GetVideoCompositionScaleX();
            var y = down.Y / GetVideoCompositionScaleY();
            var bounds = handle.TransformToVisual(VideoPanel).TransformBounds(new(0, 0, handle.ActualWidth, handle.ActualHeight));
            if (bounds.Contains(new(x, y))) return -1;
        }

        if (track.CaptionBounds is { } measured)
        {
            var pad = 10 * GetVideoCompositionScaleY();
            if (down.X >= measured.Left * width - pad && down.X <= measured.Right * width + pad &&
                down.Y >= measured.Top * height - pad && down.Y <= measured.Bottom * height + pad)
                return Math.Abs(down.Y - (measured.Top + measured.Bottom) * height / 2);
            if (!_positionMode) return double.PositiveInfinity;
        }

        // Centered native tracks expose text but no glyph bounds. In placement
        // mode the nearest track is also reachable between cues.
        var fallback = _positionMode ? height + Math.Abs(down.Y - height * track.SubtitlePosition / 100)
                                      : double.PositiveInfinity;
        if (string.IsNullOrWhiteSpace(text) || track.CaptionBounds != null) return fallback;
        var font = display.Size * height / 720;
        var lines = text.Split('\n');
        var longest = 0;
        foreach (var line in lines) longest = Math.Max(longest, line.Length);
        if (Math.Abs(down.X - width * track.SubtitleHorizontal / 100) > font * (longest * .5 + 1)) return fallback;
        var half = Math.Min(height / 2, font * lines.Length * .5);
        var center = Math.Clamp(font - half +
            height * MpvVideoPlaybackService.SubtitleTravel(display.Size) * track.SubtitlePosition / 100, half, height - half);
        var distance = Math.Abs(down.Y - center);
        return distance <= half + Math.Max(font * .6, 12 * GetVideoCompositionScaleY()) ? distance : fallback;
    }
}
