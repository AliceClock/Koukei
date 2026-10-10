using Koukei.Data.Enums;

namespace Koukei.Data.Entities.Audio;

public class AudioRecording : Audio
{
    public override MediaItemKind Kind => MediaItemKind.AudioRecording;

    public DateTime? RecordingDate { get; set; }
}
