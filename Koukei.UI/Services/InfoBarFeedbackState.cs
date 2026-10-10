using System;
using System.Collections.Generic;

namespace Koukei.UI.Services;

internal readonly record struct FeedbackOperation(string Key, long Version, long Epoch);
internal sealed record FeedbackMessage(FeedbackOperation Operation, string Id, string Title, string Message, int Priority, bool Persistent);

/// <summary>Window-independent policy; the view owns focus, actions and rendering.</summary>
internal sealed class InfoBarFeedbackState
{
    private readonly Dictionary<string, long> _versions = [];
    private readonly Dictionary<string, FeedbackMessage> _lastMessages = [];
    private long _epoch;
    public FeedbackMessage? Current { get; private set; }
    public bool IsOpen { get; private set; }
    public long DisplayVersion { get; private set; }
    public TimeSpan Remaining { get; private set; }

    public FeedbackOperation Begin(string key)
    {
        _versions.TryGetValue(key, out var version);
        _versions[key] = ++version;
        return new(key, version, _epoch);
    }

    public FeedbackOperation Observe(string key) => new(key, _versions.GetValueOrDefault(key), _epoch);
    public bool IsCurrent(FeedbackOperation operation) => operation.Epoch == _epoch && operation.Version == _versions.GetValueOrDefault(operation.Key);

    public bool Show(FeedbackMessage message)
    {
        if (!IsCurrent(message.Operation)) return false;
        if (_lastMessages.TryGetValue(message.Operation.Key, out var previous) && previous == message) return false;
        if (IsOpen && Current is { } active && active.Operation.Key != message.Operation.Key && active.Priority > message.Priority) return false;
        _lastMessages[message.Operation.Key] = message;
        Current = message;
        IsOpen = true;
        DisplayVersion++;
        Remaining = TimeSpan.FromSeconds(5);
        return true;
    }

    public bool Advance(TimeSpan elapsed, bool paused, long displayVersion)
    {
        if (!IsOpen || Current is null || Current.Persistent || Current.Priority > 0 || paused || displayVersion != DisplayVersion) return false;
        Remaining -= elapsed;
        if (Remaining > TimeSpan.Zero) return false;
        Dismiss();
        return true;
    }

    public void Dismiss() { IsOpen = false; DisplayVersion++; }
    public void Clear(string? operation = null)
    {
        if (operation is null || Current?.Operation.Key == operation) Dismiss();
    }
    public void Unload()
    {
        Dismiss(); Current = null; _epoch++; _versions.Clear(); _lastMessages.Clear();
    }
}
