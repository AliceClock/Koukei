"""Author synthetic BT.2020 PQ and HLG charts with a local FFmpeg/libx265 build."""
import argparse
from pathlib import Path
import struct
import subprocess


def pq(nits):
    y = (nits / 10000) ** (2610 / 16384)
    return ((3424 / 4096 + (2413 / 128) * y) / (1 + (2392 / 128) * y)) ** (2523 / 32)


def generate(exe, name, transfer, values):
    # Five neutral patches, 32px wide. 10-bit legal range, Cb/Cr exactly neutral.
    line = b"".join(struct.pack("<H", round(64 + 876 * v)) * 32 for v in values)
    # The bottom third is black so rendered subtitle luminance can be sampled independently.
    frame = line * 64 + struct.pack("<H", 64) * (160 * 32) + struct.pack("<H", 512) * (160 * 96 // 2)
    settings = "lossless=1:pools=1:log-level=error:info=0:keyint=24:colorprim=9:colormatrix=9"
    settings += ":transfer=16" if transfer == "smpte2084" else ":transfer=18"
    if transfer == "smpte2084":
        settings += ":max-cll=1000,400:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1)"
    subprocess.run([exe, "-loglevel", "error", "-y", "-f", "rawvideo", "-pixel_format", "yuv420p10le",
                    "-video_size", "160x96", "-framerate", "24", "-i", "pipe:0", "-c:v", "libx265",
                    "-color_range", "tv", "-colorspace", "bt2020nc", "-color_primaries", "bt2020",
                    "-color_trc", transfer, "-x265-params", settings,
                    str(Path(__file__).with_name(name))], input=frame * 48, check=True)


parser = argparse.ArgumentParser()
parser.add_argument("--ffmpeg", default="ffmpeg")
args = parser.parse_args()
generate(args.ffmpeg, "hdr-pq.mkv", "smpte2084", [pq(n) for n in (0, 100, 203, 400, 1000)])
generate(args.ffmpeg, "hdr-hlg.mkv", "arib-std-b67", [0, 0.25, 0.5, 0.75, 1])

# Use a conventional frame size for the hardware-decoding and WinUI checks.
folder = Path(__file__).parent
subprocess.run([args.ffmpeg, "-loglevel", "error", "-y", "-stream_loop", "2",
                "-i", str(folder / "hdr-pq.mkv"), "-vf", "scale=1920:1080:flags=neighbor,format=yuv420p10le",
                "-an", "-c:v", "libx265", "-preset", "ultrafast", "-crf", "14", "-x265-params",
                "pools=3:log-level=error:info=0:keyint=24:colorprim=9:colormatrix=9:transfer=16:max-cll=1000,400:"
                "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1)",
                str(folder / "hdr-pq-1080p.mkv")], check=True)

# Long enough for the power trace, with a non-default audio stream and selectable subtitles.
subprocess.run([args.ffmpeg, "-loglevel", "error", "-y", "-stream_loop", "11",
                "-i", str(folder / "hdr-pq-1080p.mkv"), "-f", "lavfi", "-i", "anullsrc=r=48000:cl=mono",
                "-i", str(folder / "seek-resume.mkv"), "-map", "0:v:0", "-map", "1:a:0", "-map", "1:a:0",
                "-map", "2:s:0", "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=jpn",
                "-disposition:a:0", "default", "-disposition:a:1", "0", "-c:v", "copy", "-c:a", "aac",
                "-b:a", "32k", "-c:s", "copy", "-t", "72", str(folder / "hdr-recovery.mkv")], check=True)
