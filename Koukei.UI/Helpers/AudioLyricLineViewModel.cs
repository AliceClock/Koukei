using Koukei.Audio;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using FontWeight = Windows.UI.Text.FontWeight;

namespace Koukei.UI.Helpers;

/// <param name="fullContrast">
/// Keeps every line at full opacity: unsynchronized lyrics have no current line, and high
/// contrast must not lower text contrast.
/// </param>
public sealed class AudioLyricLineViewModel(AudioLyricLine line, bool fullContrast = false, TextAlignment alignment = TextAlignment.Left) : INotifyPropertyChanged
{
    private bool _isActive;
    private bool _fullContrast = fullContrast;

    public event PropertyChangedEventHandler? PropertyChanged;

    public TimeSpan? Timestamp { get; } = line.Timestamp;

    public string Text { get; } = line.Text;
    public TextAlignment Alignment { get; } = alignment;

    public string TimestampLabel => Timestamp is { } timestamp
        ? timestamp.TotalHours >= 1
            ? $"{(int)timestamp.TotalHours}:{timestamp.Minutes:00}:{timestamp.Seconds:00}"
            : $"{(int)timestamp.TotalMinutes}:{timestamp.Seconds:00}"
        : string.Empty;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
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

    public double DisplayOpacity => IsActive || _fullContrast ? 1 : 0.80;

    public FontFamily DisplayFontFamily =>
        (FontFamily)Microsoft.UI.Xaml.Application.Current.Resources[IsActive ? "KoukeiSemiboldFontFamily" : "KoukeiFontFamily"];

    public FontWeight DisplayFontWeight => IsActive ? FontWeights.SemiBold : FontWeights.Normal;

    public Visibility ActiveIndicatorVisibility => IsActive
        ? Visibility.Visible
        : Visibility.Collapsed;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
