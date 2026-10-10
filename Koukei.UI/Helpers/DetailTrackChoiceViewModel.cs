using Koukei.Application.Models;
using System;
using System.Globalization;
using System.Linq;

namespace Koukei.UI.Helpers;

public enum DetailTrackChoiceKind
{
    DefaultAudio,
    Audio,
    SubtitlesOff,
    DefaultSubtitles,
    Subtitle,
    ExternalSubtitle
}

public sealed class DetailTrackChoiceViewModel
{
    private DetailTrackChoiceViewModel(
        DetailTrackChoiceKind kind,
        string label,
        int? streamIndex = null,
        string? externalPath = null)
    {
        Kind = kind;
        Label = label;
        StreamIndex = streamIndex;
        ExternalPath = externalPath;
    }

    public DetailTrackChoiceKind Kind { get; }

    public string Label { get; }

    public int? StreamIndex { get; }

    public string? ExternalPath { get; }

    public static DetailTrackChoiceViewModel DefaultAudio(Func<string, string, string> text) =>
        new(DetailTrackChoiceKind.DefaultAudio, text("MediaTrack_DefaultAudio", "Default audio"));

    public static DetailTrackChoiceViewModel Audio(MediaStreamProbeResult track, Func<string, string, string> text) =>
        new(DetailTrackChoiceKind.Audio, Describe(text("MediaTrack_AudioFallback", "Audio"), track), track.StreamIndex);

    public static DetailTrackChoiceViewModel SubtitlesOff(Func<string, string, string> text) =>
        new(DetailTrackChoiceKind.SubtitlesOff, text("MediaTrack_SubtitlesOff", "Subtitles off"));

    public static DetailTrackChoiceViewModel DefaultSubtitles(Func<string, string, string> text) =>
        new(DetailTrackChoiceKind.DefaultSubtitles, text("MediaTrack_DefaultSubtitles", "Default subtitles"));

    public static DetailTrackChoiceViewModel Subtitle(MediaStreamProbeResult track, Func<string, string, string> text) =>
        new(DetailTrackChoiceKind.Subtitle, Describe(text("MediaTrack_SubtitleFallback", "Subtitle"), track), track.StreamIndex);

    public static DetailTrackChoiceViewModel ExternalSubtitle(MediaFileSummary file, Func<string, string, string> text) =>
        new(
            DetailTrackChoiceKind.ExternalSubtitle,
            string.Format(
                CultureInfo.CurrentCulture,
                text("MediaTrack_ExternalSubtitleFormat", "External · {0}"),
                file.FileName),
            externalPath: file.Path);

    private static string Describe(string fallback, MediaStreamProbeResult track)
    {
        var description = string.Join(
            " · ",
            new[] { track.Title, track.Language, track.Codec }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
        return string.IsNullOrWhiteSpace(description) ? fallback : description;
    }
}
