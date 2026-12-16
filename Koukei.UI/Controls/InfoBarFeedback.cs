using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public enum InfoBarDisplayKind { Feedback, Condition, Progress, Confirmation, Suggestion, TimedAction }

/// <summary>Shared native InfoBar presentation. Business actions remain on the page.</summary>
public static class InfoBarFeedback
{
    private static readonly ConditionalWeakTable<InfoBar, Presentation> Presentations = new();
    private static readonly AsyncLocal<OperationScope?> CurrentOperation = new();
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(InfoBarFeedback), new PropertyMetadata(false, OnEnabled));
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
        "Kind", typeof(InfoBarDisplayKind), typeof(InfoBarFeedback), new PropertyMetadata(InfoBarDisplayKind.Feedback));
    public static bool GetIsEnabled(DependencyObject item) => (bool)item.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject item, bool value) => item.SetValue(IsEnabledProperty, value);
    public static InfoBarDisplayKind GetKind(DependencyObject item) => (InfoBarDisplayKind)item.GetValue(KindProperty);
    public static void SetKind(DependencyObject item, InfoBarDisplayKind value) => item.SetValue(KindProperty, value);
    private static Presentation For(InfoBar bar) => Presentations.GetValue(bar, static value => new(value));
    private static void OnEnabled(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not InfoBar bar) return;
        if ((bool)args.NewValue) For(bar).Enable(); else if (Presentations.TryGetValue(bar, out var state)) state.Disable();
    }

    public static IDisposable Begin(InfoBar bar, [CallerMemberName] string operation = "")
    {
        var scope = new OperationScope(bar, For(bar).Policy.Begin(operation), CurrentOperation.Value);
        CurrentOperation.Value = scope;
        return scope;
    }

    public static IDisposable Observe(InfoBar bar, [CallerMemberName] string operation = "")
    {
        var scope = new OperationScope(bar, For(bar).Policy.Observe(operation), CurrentOperation.Value);
        CurrentOperation.Value = scope;
        return scope;
    }

    public static void Show(InfoBar bar, string? title, string? message, InfoBarSeverity severity,
        [CallerMemberName] string operation = "", string? messageId = null)
    {
        var state = For(bar);
        var current = CurrentOperation.Value;
        while (current is not null && !ReferenceEquals(current.Bar, bar)) current = current.Previous;
        var token = current?.Token ?? state.Policy.Observe(operation);
        var priority = severity == InfoBarSeverity.Error ? 2 : severity == InfoBarSeverity.Warning ? 1 : 0;
        title = string.IsNullOrWhiteSpace(title) ? DefaultTitle(severity) : title;
        // Only optional actions such as revealing a saved file can expire with the notice.
        var persistent = GetKind(bar) switch
        {
            InfoBarDisplayKind.TimedAction => false,
            InfoBarDisplayKind.Feedback => bar.ActionButton is not null || bar.Content is not null,
            _ => true
        };
        var feedback = new FeedbackMessage(token, messageId ?? operation, title, message ?? string.Empty, priority, persistent);
        if (!state.Policy.Show(feedback)) return;
        state.Render(feedback, severity);
    }

    public static void Clear(InfoBar bar, [CallerMemberName] string operation = "")
    {
        var scope = CurrentOperation.Value;
        while (scope is not null && !ReferenceEquals(scope.Bar, bar)) scope = scope.Previous;
        var state = For(bar);
        if (scope is not null && !state.Policy.IsCurrent(scope.Token)) return;
        state.Policy.Clear(scope?.Token.Key ?? operation);
        if (!state.Policy.IsOpen) bar.IsOpen = false;
    }

    public static void Resolve(InfoBar bar, string operation)
    {
        var state = For(bar);
        state.Policy.Clear(operation);
        if (!state.Policy.IsOpen) bar.IsOpen = false;
    }

    public static void SetConditionOpen(InfoBar bar, bool value) => For(bar).SetConditionOpen(value);

    private static string DefaultTitle(InfoBarSeverity severity)
    {
        var key = severity switch { InfoBarSeverity.Error => "Feedback_Error", InfoBarSeverity.Warning => "Feedback_Warning", InfoBarSeverity.Success => "Feedback_Success", _ => "Feedback_Information" };
        var value = new ResourceLoader().GetString(key);
        return string.IsNullOrEmpty(value) ? severity.ToString() : value;
    }

    private sealed class OperationScope(InfoBar bar, FeedbackOperation token, OperationScope? previous) : IDisposable
    {
        public InfoBar Bar { get; } = bar;
        public FeedbackOperation Token { get; } = token;
        public OperationScope? Previous { get; } = previous;
        public void Dispose() { if (ReferenceEquals(CurrentOperation.Value, this)) CurrentOperation.Value = Previous; }
    }

    private sealed class Presentation(InfoBar bar)
    {
        public InfoBarFeedbackState Policy { get; } = new();
        private bool _enabled, _attached, _rendering;
        private long _openCallback, _timestamp;
        private DispatcherQueueTimer? _timer;
        private WeakReference<Control>? _returnFocus;
        private string? _dismissedCondition;
        private string ConditionSignature => $"{bar.Severity}\u001f{bar.Title}\u001f{bar.Message}";
        public void SetConditionOpen(bool value)
        {
            if (!value) _dismissedCondition = null;
            bar.IsOpen = value && _dismissedCondition != ConditionSignature;
            SyncVisibility();
        }
        public void Enable()
        {
            if (_enabled) return;
            _enabled = true;
            bar.Loaded += Loaded; bar.Unloaded += Unloaded;
            SyncVisibility();
            if (bar.IsLoaded) Attach();
        }
        public void Disable()
        {
            if (!_enabled) return;
            _enabled = false; bar.Loaded -= Loaded; bar.Unloaded -= Unloaded; Detach();
        }
        private void Loaded(object sender, RoutedEventArgs args) => Attach();
        private void Unloaded(object sender, RoutedEventArgs args) => Detach();
        private void Attach()
        {
            if (_attached) return;
            _attached = true;
            _openCallback = bar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, OpenChanged);
            bar.Closing += Closing;
            SyncVisibility();
            if (Policy.IsOpen) StartTimer();
        }
        private void Detach()
        {
            if (!_attached) return;
            _attached = false;
            bar.UnregisterPropertyChangedCallback(InfoBar.IsOpenProperty, _openCallback);
            bar.Closing -= Closing;
            if (_timer is not null) { _timer.Stop(); _timer.Tick -= Tick; _timer = null; }
            Policy.Unload(); _returnFocus = null;
            if (GetKind(bar) is InfoBarDisplayKind.Feedback or InfoBarDisplayKind.TimedAction) bar.IsOpen = false;
            SyncVisibility();
        }
        public void Render(FeedbackMessage message, InfoBarSeverity severity)
        {
            if (bar.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is Control focus && !Inside(focus, bar)) _returnFocus = new(focus);
            _rendering = true;
            bar.Title = message.Title; bar.Message = message.Message; bar.Severity = severity;
            bar.IsOpen = true;
            _rendering = false;
            SyncVisibility(); StartTimer();
        }
        private void OpenChanged(DependencyObject sender, DependencyProperty property)
        {
            if (!_rendering && !bar.IsOpen) { Policy.Dismiss(); _timer?.Stop(); }
            SyncVisibility();
        }
        private void SyncVisibility() => bar.Visibility = bar.IsOpen ? Visibility.Visible : Visibility.Collapsed;
        private void Closing(InfoBar sender, InfoBarClosingEventArgs args)
        {
            if (args.Reason == InfoBarCloseReason.CloseButton && GetKind(bar) is not (InfoBarDisplayKind.Feedback or InfoBarDisplayKind.TimedAction))
                _dismissedCondition = ConditionSignature;
            if (bar.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused || !Inside(focused, bar)) return;
            bar.DispatcherQueue.TryEnqueue(() =>
            {
                if (bar.IsOpen || !bar.IsLoaded) return;
                if (_returnFocus?.TryGetTarget(out var target) == true && target.IsLoaded && target.IsEnabled && target.Visibility == Visibility.Visible && target.Focus(FocusState.Keyboard)) return;
                FocusManager.TryMoveFocus(FocusNavigationDirection.Next, new FindNextElementOptions { SearchRoot = root.Content });
            });
        }
        private void StartTimer()
        {
            _timer?.Stop();
            if (!_attached || Policy.Current is not { Persistent: false, Priority: 0 }) return;
            if (_timer is null) { _timer = bar.DispatcherQueue.CreateTimer(); _timer.Interval = TimeSpan.FromMilliseconds(100); _timer.Tick += Tick; }
            _timestamp = Stopwatch.GetTimestamp(); _timer.Start();
        }
        private void Tick(DispatcherQueueTimer timer, object args)
        {
            // A tick can land while the window is being torn down; its content island must not be touched then.
            if (!_attached || !bar.IsLoaded || bar.XamlRoot is not { Content: not null } || bar.XamlRoot.ContentIslandEnvironment is null)
            {
                timer.Stop();
                return;
            }
            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(_timestamp, now); _timestamp = now;
            var root = bar.XamlRoot;
            var focused = root is not null && FocusManager.GetFocusedElement(root) is DependencyObject item && Inside(item, bar);
            var hwnd = root is null ? IntPtr.Zero : Microsoft.UI.Win32Interop.GetWindowFromWindowId(root.ContentIslandEnvironment.AppWindowId);
            var active = NativeWindowEffects.IsForegroundWindow(hwnd);
            if (Policy.Advance(elapsed, IsPointerOver(root, hwnd) || focused || !active, Policy.DisplayVersion)) bar.IsOpen = false;
        }
        private bool IsPointerOver(XamlRoot? root, IntPtr hwnd)
        {
            // Sampling also handles a notice appearing beneath a stationary pointer,
            // and controls that were disabled while the pointer entered them.
            if (root is null || hwnd == IntPtr.Zero || !GetCursorPos(out var point) || !ScreenToClient(hwnd, ref point)) return false;
            var bounds = bar.TransformToVisual(root.Content).TransformBounds(new Windows.Foundation.Rect(0, 0, bar.ActualWidth, bar.ActualHeight));
            var scale = root.RasterizationScale;
            return bounds.Contains(new Windows.Foundation.Point(point.X / scale, point.Y / scale));
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint { public int X; public int Y; }
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out CursorPoint point);
        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ScreenToClient(IntPtr hwnd, ref CursorPoint point);
        private static bool Inside(DependencyObject item, DependencyObject ancestor)
        {
            for (DependencyObject? current = item; current is not null; current = VisualTreeHelper.GetParent(current)) if (ReferenceEquals(current, ancestor)) return true;
            return false;
        }
    }
}
