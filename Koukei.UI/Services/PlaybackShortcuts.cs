using System;
using System.Collections.Generic;
using static Koukei.UI.Services.ShortcutAction;
using static Koukei.UI.Services.ShortcutModifiers;

namespace Koukei.UI.Services;

// Action names are stable keys in both shortcut files. Never persist translated labels.
internal enum ShortcutAction
{
    PlayPause, Mute, VolumeUp, VolumeDown,
    Rewind, Forward, UndoSeek, JumpToTime, PreviousFrame, NextFrame,
    LoopStart, LoopEnd, LoopCancel, Subtitles, AudioTracks, Transcript,
    SaveFrame, SaveSubtitledFrame, CopyFrame, FullScreen, ExpandMini, CloseVideo,
    PreviousItem, NextItem, PreviousChapter, NextChapter, EditMusicLoop, SaveMusicPoint,
    PreviousTrack, NextTrack, Shuffle, RepeatMode, ShowQueue, ShowLyrics, LyricsEarlier, LyricsLater, LyricsReset,
    SpeedDown, SpeedUp, SpeedReset, SearchLyrics,
    SubtitleUp, SubtitleDown, SubtitleReset, SecondarySubtitleUp, SecondarySubtitleDown, SecondarySubtitleReset,
    SubtitleLeft, SubtitleRight, SecondarySubtitleLeft, SecondarySubtitleRight
}

[Flags]
internal enum ShortcutModifiers { None = 0, Ctrl = 1, Alt = 2, Shift = 4 }

internal readonly record struct ShortcutGesture(int Key, ShortcutModifiers Modifiers = None)
{
    public bool IsAllowed()
    {
        if ((Modifiers & ~(Ctrl | Shift | Alt)) != 0 || KeyName() is null) return false;
        if ((Modifiers & Alt) != 0 && Key is 0x73 or 0x20 or 0x25 or 0x1B) return false; // Alt+F4/Space/Left/Esc
        if ((Modifiers & Ctrl) != 0 && Key is 0x2E or 0x1B) return false;
        if (Modifiers == Ctrl && Key is 'O' or 'U') return false;
        if (Key == 0x20 && (Modifiers & Ctrl) != 0) return false; // Input method switching
        return true;
    }

    private string? KeyName() => Key switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)Key).ToString(),
        >= 0x60 and <= 0x69 => $"Num{Key - 0x60}",
        >= 0x70 and <= 0x7A => $"F{Key - 0x6F}", // F12 is reserved for the debugger.
        0x08 => "Backspace", 0x0D => "Enter", 0x20 => "Space",
        0x21 => "Page Up", 0x22 => "Page Down", 0x23 => "End", 0x24 => "Home",
        0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓", 0x2D => "Insert", 0x2E => "Delete",
        0x6A => "Num*", 0x6B => "Num+", 0x6D => "Num-", 0x6E => "Num.", 0x6F => "Num/",
        0xBA => ";", 0xBB => "=", 0xBC => ",", 0xBD => "-", 0xBE => ".", 0xBF => "/",
        0xC0 => "`", 0xDB => "[", 0xDC => "\\", 0xDD => "]", 0xDE => "'",
        _ => null
    };

    public override string ToString() =>
        ((Modifiers & Ctrl) != 0 ? "Ctrl+" : "") + ((Modifiers & Alt) != 0 ? "Alt+" : "") +
        ((Modifiers & Shift) != 0 ? "Shift+" : "") + KeyName();
}

internal enum ShortcutScope { Both, Main, Mini, Music, Home }
internal enum ShortcutProfile { Video, Music }
internal enum ShortcutGroup { Playback, Navigation, Loop, Tracks, Capture, Window, Queue, Lyrics }

internal sealed record PlaybackShortcut(ShortcutAction Action, ShortcutGroup Group,
    ShortcutGesture Default, ShortcutScope Scope = ShortcutScope.Both, bool Repeat = false);

internal static class ShortcutCatalog
{
    // Only immutable defaults are shared between profiles.
    private static readonly PlaybackShortcut[] Common =
    [
        new(PlayPause, ShortcutGroup.Playback, new(0x20)),
        new(Mute, ShortcutGroup.Playback, new('M')),
        new(VolumeUp, ShortcutGroup.Playback, new(0x26), Repeat: true),
        new(VolumeDown, ShortcutGroup.Playback, new(0x28), Repeat: true),
        new(Rewind, ShortcutGroup.Navigation, new(0x25), Repeat: true),
        new(Forward, ShortcutGroup.Navigation, new(0x27), Repeat: true),
        new(SpeedDown, ShortcutGroup.Playback, new(0xBD, Ctrl), Repeat: true),
        new(SpeedUp, ShortcutGroup.Playback, new(0xBB, Ctrl), Repeat: true),
        new(SpeedReset, ShortcutGroup.Playback, new('0', Ctrl)),
    ];

    public static readonly IReadOnlyList<PlaybackShortcut> Video = Array.AsReadOnly<PlaybackShortcut>(
    [
        .. Common,
        new(UndoSeek, ShortcutGroup.Navigation, new(0x08, Shift)),
        new(JumpToTime, ShortcutGroup.Navigation, new('G', Ctrl)),
        new(PreviousFrame, ShortcutGroup.Navigation, new(0xBC), Repeat: true),
        new(NextFrame, ShortcutGroup.Navigation, new(0xBE), Repeat: true),
        new(PreviousItem, ShortcutGroup.Queue, new(0x25, Ctrl)),
        new(NextItem, ShortcutGroup.Queue, new(0x27, Ctrl)),
        new(PreviousChapter, ShortcutGroup.Navigation, new(0x21, Ctrl)),
        new(NextChapter, ShortcutGroup.Navigation, new(0x22, Ctrl)),
        new(LoopStart, ShortcutGroup.Loop, new(0xDB, Ctrl)),
        new(LoopEnd, ShortcutGroup.Loop, new(0xDD, Ctrl)),
        new(LoopCancel, ShortcutGroup.Loop, new('L', Ctrl)),
        new(Subtitles, ShortcutGroup.Tracks, new('V')),
        new(SubtitleUp, ShortcutGroup.Tracks, new(0x26, Ctrl), Repeat: true),
        new(SubtitleDown, ShortcutGroup.Tracks, new(0x28, Ctrl), Repeat: true),
        new(SubtitleLeft, ShortcutGroup.Tracks, new(0xBC, Ctrl), Repeat: true),
        new(SubtitleRight, ShortcutGroup.Tracks, new(0xBE, Ctrl), Repeat: true),
        new(SubtitleReset, ShortcutGroup.Tracks, new(0x08, Ctrl)),
        new(SecondarySubtitleUp, ShortcutGroup.Tracks, new(0x26, Ctrl | Shift), Repeat: true),
        new(SecondarySubtitleDown, ShortcutGroup.Tracks, new(0x28, Ctrl | Shift), Repeat: true),
        new(SecondarySubtitleLeft, ShortcutGroup.Tracks, new(0xBC, Ctrl | Shift), Repeat: true),
        new(SecondarySubtitleRight, ShortcutGroup.Tracks, new(0xBE, Ctrl | Shift), Repeat: true),
        new(SecondarySubtitleReset, ShortcutGroup.Tracks, new(0x08, Ctrl | Shift)),
        new(AudioTracks, ShortcutGroup.Tracks, new('A')),
        new(Transcript, ShortcutGroup.Tracks, new('T', Ctrl), ShortcutScope.Main),
        new(SaveFrame, ShortcutGroup.Capture, new('S')),
        new(SaveSubtitledFrame, ShortcutGroup.Capture, new('S', Shift)),
        new(CopyFrame, ShortcutGroup.Capture, new('C', Ctrl | Shift)),
        new(FullScreen, ShortcutGroup.Window, new('F'), ShortcutScope.Main),
        new(ExpandMini, ShortcutGroup.Window, new(0x0D), ShortcutScope.Mini),
        new(CloseVideo, ShortcutGroup.Window, new('Q'))
    ]);

    public static readonly IReadOnlyList<PlaybackShortcut> Music = Array.AsReadOnly<PlaybackShortcut>(
    [
        .. Common,
        new(JumpToTime, ShortcutGroup.Navigation, new('G', Ctrl), ShortcutScope.Music),
        new(EditMusicLoop, ShortcutGroup.Loop, new('G', Ctrl | Shift), ShortcutScope.Music),
        new(LoopCancel, ShortcutGroup.Loop, new('L', Ctrl | Shift), ShortcutScope.Music),
        new(SaveMusicPoint, ShortcutGroup.Navigation, new('B', Ctrl), ShortcutScope.Music),
        new(PreviousTrack, ShortcutGroup.Queue, new(0x25, Ctrl)),
        new(NextTrack, ShortcutGroup.Queue, new(0x27, Ctrl)),
        new(Shuffle, ShortcutGroup.Queue, new('S')),
        new(RepeatMode, ShortcutGroup.Queue, new('R')),
        new(ShowQueue, ShortcutGroup.Queue, new('Q', Ctrl)),
        new(ShowLyrics, ShortcutGroup.Lyrics, new('L', Ctrl)),
        new(SearchLyrics, ShortcutGroup.Lyrics, new('F', Ctrl), ShortcutScope.Music),
        new(LyricsEarlier, ShortcutGroup.Lyrics, new(0xDB, Ctrl), ShortcutScope.Music),
        new(LyricsLater, ShortcutGroup.Lyrics, new(0xDD, Ctrl), ShortcutScope.Music),
        new(LyricsReset, ShortcutGroup.Lyrics, new(0x08, Ctrl), ShortcutScope.Music)
    ]);
}

internal static class PlaybackSpeed
{
    internal static readonly double[] Presets = [.25, .5, .75, 1, 1.25, 1.5, 1.75, 2, 2.5, 3, 4];

    internal static double Adjust(double value, ShortcutAction action) => action switch
    {
        SpeedReset => 1,
        SpeedUp or SpeedDown => Math.Clamp(Math.Round(value + (action == SpeedUp ? .05 : -.05), 2), .25, 4),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}

internal sealed class ShortcutDispatcher(ShortcutStore store)
{
    public ShortcutAction? Resolve(ShortcutGesture gesture, ShortcutScope scope, bool repeat)
    {
        if (store.Profile == ShortcutProfile.Music
            ? scope is not (ShortcutScope.Music or ShortcutScope.Home)
            : scope is not (ShortcutScope.Main or ShortcutScope.Mini)) return null;
        var shortcut = store.Find(gesture);
        if (shortcut is null || (repeat && !shortcut.Repeat) ||
            (shortcut.Scope != ShortcutScope.Both && shortcut.Scope != scope)) return null;
        return shortcut.Action;
    }
}
