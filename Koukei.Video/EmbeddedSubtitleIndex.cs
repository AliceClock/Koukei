using Koukei.Mpv;

namespace Koukei.Video;

internal static class EmbeddedSubtitleIndex
{
    internal static Task<SubtitleCue[]?> ReadAsync(string path, VideoTrackInfo track, CancellationToken token) =>
        Task.Run(() =>
        {
            if (track.Type != VideoTrackType.Subtitle || !string.IsNullOrEmpty(track.ExternalPath) ||
                track.Codec?.ToLowerInvariant() is not ("ass" or "ssa" or "subrip" or "srt" or "webvtt" or "mov_text" or "text")) return null;
            var lines = MpvSourceBitDepth.ReadCaptions(path, track.SourceId, track.FfIndex, token);
            return lines?.Select(c => new SubtitleCue(c.Text, c.Start, c.End)).ToArray();
        }, token);
}
