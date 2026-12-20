"""Regenerate the packaged PQ calibration chart, optionally a local moving 4K60 clip."""
import argparse
from pathlib import Path
import struct
import subprocess


def pq(nits):
    y = (nits / 10000) ** (2610 / 16384)
    return ((3424 / 4096 + (2413 / 128) * y) / (1 + (2392 / 128) * y)) ** (2523 / 32)


def yuv(rgb):
    r, g, b = map(pq, rgb)
    y = .2627 * r + .6780 * g + .0593 * b
    return round(64 + 876 * y), round(512 + 448 * (b - y) / .9407), round(512 + 448 * (r - y) / .7373)


def encode(output, source, options, frame=None):
    settings = ("pools=4:log-level=error:info=0:colorprim=9:colormatrix=9:transfer=16:max-cll=4000,600:"
                "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(40000000,1)")
    subprocess.run([args.ffmpeg, "-hide_banner", "-loglevel", "error", "-y", *source,
                    "-c:v", "libx265", "-preset", "ultrafast", "-color_range", "tv",
                    "-colorspace", "bt2020nc", "-color_primaries", "bt2020", "-color_trc", "smpte2084",
                    "-x265-params", settings + options, str(output)], input=frame, check=True)


parser = argparse.ArgumentParser()
parser.add_argument("--ffmpeg", default="ffmpeg")
parser.add_argument("--stress", action="store_true")
args = parser.parse_args()
root = Path(__file__).resolve().parents[3]
chart = root / "Koukei.UI/Assets/HdrCalibration.mkv"
rows = [[(n,) * 3 for n in levels] for levels in (
    (0, .005, .01, .02, .05, .1, .2, .5, 1, 2),
    (3, 5, 10, 20, 40, 60, 80, 100, 150, 203),
    (250, 300, 400, 500, 600, 700, 1000, 1500, 2000, 4000))]
rows.append([(180, 0, 0), (0, 180, 0), (0, 0, 180), (160, 160, 0), (0, 160, 160),
             (160, 0, 160), (180, 70, 4), (120, 72, 48), (65, 31, 19), (25, 12, 8)])
data = b"".join(b"".join(struct.pack("<H", yuv(patch)[p]) * width for patch in row) * height
                for p, width, height in [(0, 64, 80), (1, 32, 40), (2, 32, 40)] for row in rows)
encode(chart, ["-f", "rawvideo", "-pixel_format", "yuv420p10le", "-video_size", "640x320",
               "-framerate", "4", "-i", "pipe:0"], ":lossless=1:keyint=8", data * 8)
if args.stress:
    dest = root / "artifacts/hdr-quality"
    dest.mkdir(parents=True, exist_ok=True)
    encode(dest / "hdr-4k60.mkv", ["-stream_loop", "-1", "-i", str(chart),
           "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "16", "-vf",
           "fps=60,scale=4352:2304:flags=bicubic,crop=3840:2160:x='256+256*sin(2*t)':y='72+72*cos(t)'",
           "-c:a", "aac", "-crf", "14"], ":keyint=60")
    # A high bitrate decode/load test only. The synthetic motion pattern is not a luminance reference.
    encode(dest / "hdr-4k60-detail.mkv", ["-f", "lavfi", "-i",
           "testsrc2=size=1920x1080:rate=60,noise=alls=4:allf=t",
           "-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-t", "16", "-vf",
           "scale=3840:2160:flags=lanczos,format=yuv420p10le", "-b:v", "55M", "-maxrate", "70M",
           "-bufsize", "100M", "-c:a", "aac"], ":keyint=60")
