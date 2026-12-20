using Koukei.Audio;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FontWeight = Windows.UI.Text.FontWeight;

namespace Koukei.UI.Helpers;

// Shared by all virtualized rows, so browsing and calibration changes only notify realized templates.
public sealed class LyricReadingState : INotifyPropertyChanged
{
    private bool _browse;
    public event PropertyChangedEventHandler? PropertyChanged;
    public int ClockVersion { get; private set; }
    internal int Offset { get; private set; }
    internal double Rate { get; private set; } = 1;
    internal bool Smooth { get; set; }
    internal void SetClock(int offset, double rate)
    {
        if (Offset == offset && Rate == rate) return;
        Offset = offset;
        Rate = rate;
        ClockVersion++;
        PropertyChanged?.Invoke(this, new(nameof(ClockVersion)));
    }
    public bool Browsing => _browse;
    public Visibility TimestampVisibility => _browse ? Visibility.Visible : Visibility.Collapsed;
    internal void SetBrowsing(bool value)
    {
        if (_browse == value) return;
        _browse = value;
        PropertyChanged?.Invoke(this, new(nameof(Browsing)));
        PropertyChanged?.Invoke(this, new(nameof(TimestampVisibility)));
    }
}

public sealed class AudioLyricLineViewModel : INotifyPropertyChanged
{
    private bool _isActive, _fullContrast, _matched;
    private LyricProgress _progress;
    private readonly PlayerOptions _options;
    internal AudioLyricLine Line { get; }
    internal bool AllowMotion => Reading.Smooth && !_fullContrast && !Reading.Browsing;
    public LyricReadingState Reading { get; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal AudioLyricLineViewModel(AudioLyricLine line, PlayerOptions options, LyricReadingState reading, bool fullContrast)
    {
        Line = line;
        _options = options;
        Reading = reading;
        _fullContrast = fullContrast;
        Text = line.Original;
        Translation = line.Translation;
        Romanization = line.Romanization;
        Alignment = options.LyricAlignment switch { 1 => TextAlignment.Center, 2 => TextAlignment.Right, _ => TextAlignment.Left };
        Spacing = new Thickness(0, options.LyricSpacing / 2d, 0, options.LyricSpacing / 2d);
    }

    public TimeSpan? Timestamp => Line.Timestamp;
    public string Text { get; }
    public string Translation { get; }
    public string Romanization { get; }
    public TextAlignment Alignment { get; }
    public Thickness Spacing { get; }
    public Visibility TranslationVisibility => Translation.Length > 0 && (_options.ShowTranslation || _matched) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RomanizationVisibility => Romanization.Length > 0 && (_options.ShowRomanization || _matched) ? Visibility.Visible : Visibility.Collapsed;
    public string AccessibleName => Text + (RomanizationVisibility == Visibility.Visible ? "\n" + Romanization : "") +
        (TranslationVisibility == Visibility.Visible ? "\n" + Translation : "");

    public string TimestampLabel(int version)
    {
        if (Timestamp is not { } time) return string.Empty;
        var t = TimeSpan.FromSeconds(AudioLyricsTimeline.SeekPosition(time, Reading.Offset, Reading.Rate));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
    }

    public LyricFill? Fill { get; private set; }
    internal LyricProgress Progress
    {
        get => _progress;
        set
        {
            if (_progress == value) return;
            _progress = value;
            Fill = value.End == 0 ? null : new(value.Start, value.End, value.Fraction);
            OnPropertyChanged(nameof(Fill));
        }
    }
    public Visibility MatchVisibility => _matched ? Visibility.Visible : Visibility.Collapsed;
    internal bool Matched
    {
        set
        {
            if (_matched == value) return;
            _matched = value;
            OnPropertyChanged(nameof(MatchVisibility));
            OnPropertyChanged(nameof(DisplayOpacity));
            OnPropertyChanged(nameof(TranslationVisibility));
            OnPropertyChanged(nameof(RomanizationVisibility));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            if (!value) Progress = default;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayOpacity));
            OnPropertyChanged(nameof(DisplayFontWeight));
            OnPropertyChanged(nameof(DisplayFontFamily));
            OnPropertyChanged(nameof(ActiveIndicatorVisibility));
        }
    }
    internal bool FullContrast
    {
        set
        {
            if (_fullContrast == value) return;
            _fullContrast = value;
            OnPropertyChanged(nameof(DisplayOpacity));
        }
    }
    public double DisplayOpacity => IsActive || _fullContrast || _matched ? 1 : _options.LyricOpacity / 100d;
    public double FocusOpacity(bool browsing, double opacity) => browsing ? 1 : opacity;

    public FontFamily DisplayFontFamily => (FontFamily)Microsoft.UI.Xaml.Application.Current.Resources[
        IsActive || _options.LyricWeight == 2 ? "KoukeiSemiboldFontFamily" :
        _options.LyricWeight == 1 ? "KoukeiMediumFontFamily" : "KoukeiFontFamily"];

    public FontWeight DisplayFontWeight => IsActive ? (_options.LyricWeight == 2 ? FontWeights.Bold : FontWeights.SemiBold)
        : _options.LyricWeight switch { 1 => FontWeights.Medium, 2 => FontWeights.SemiBold, _ => FontWeights.Normal };
    public Visibility ActiveIndicatorVisibility => IsActive ? Visibility.Visible : Visibility.Collapsed;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
