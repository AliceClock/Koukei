# Native media fixtures

These small fixtures contain only generated waveforms, geometric artwork and synthetic captions. They are checked in so normal integration tests do not require FFmpeg, network access, an audio device or a visible window.

Regenerate with `generate-media.py --ffmpeg <ffmpeg executable>`. The authoring executable is not a runtime/test dependency. The script uses only Python's standard library.

| Fixture | Expected behavior |
| --- | --- |
| `tagged-16.flac`, `tagged-24.flac` | Exact source precision, title/artist/album/lyrics and a 32 × 24 embedded cover |
| `tagged.mp3`, `tagged.m4a` | Lossy audio with the same text tags and embedded cover; decoder float precision is not source precision |
| `tagged-alac-24.m4a` | 24-bit ALAC, text tags and embedded cover |
| `pcm-16.wav`, `pcm-24.wav`, `pcm-24.aiff`, `tagged-24.wv` | Exact encoded source precision, including 24-bit formats that decode into 32-bit storage |
| `pcm-valid-20.wav` | WAVE extensible: 20 valid source bits in a 24-bit container |
| `padded-32.wv` | A file declared as 32-bit WavPack whose low bits are zero; compression's INT32 zero count must not be mistaken for declared source precision |
| `multitrack.mkv` | 96 × 64 video; English default and Japanese alternate audio; forced English subtitles; stream indexes 0–3 |
| `black-intro.mp4`, `white-intro.mp4` | One second of blank frames followed by a colorful pattern; posters should select a nonblank frame |
| `rotated.mp4` | The black-intro video with a +90° display matrix; mpv reports clockwise rotation 270°, producing a portrait poster |

`cover.png` and `captions.srt` are generation inputs. The generated waveform files are short and low amplitude; integration probes use null audio/video outputs regardless.
