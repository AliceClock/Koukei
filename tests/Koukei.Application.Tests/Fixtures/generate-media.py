"""Regenerate the small, synthetic media integration fixtures.

Usage: python generate-media.py --ffmpeg /path/to/ffmpeg.exe
FFmpeg is a fixture-authoring tool only; tests consume the checked-in files.
All images, samples and captions are generated here without external media.
"""
import argparse
import math
import struct
import subprocess
import wave
import zlib
from pathlib import Path
from tempfile import TemporaryDirectory

parser = argparse.ArgumentParser()
parser.add_argument('--ffmpeg', required=True)
args = parser.parse_args()
root = Path(__file__).resolve().parent
ffmpeg = str(Path(args.ffmpeg).resolve())

def run(*arguments):
    subprocess.run([ffmpeg, '-hide_banner', '-loglevel', 'error', '-y', *map(str, arguments)], check=True)

def chunk(kind, data):
    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)

# Asymmetric red/green/blue artwork makes rotation and blank-frame mistakes visible.
pixels = b''.join(b'\0' + b''.join(bytes((x * 8, y * 10, (x + y) * 4)) for x in range(32)) for y in range(24))
(root / 'cover.png').write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 32, 24, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(pixels)) + chunk(b'IEND', b''))

for bits in (16, 24):
    with wave.open(str(root / f'pcm-{bits}.wav'), 'wb') as output:
        output.setparams((1, bits // 8, 16000, 0, 'NONE', 'not compressed'))
        maximum = (1 << (bits - 1)) - 1
        frames = b''.join(int(math.sin(i * math.tau * 440 / 16000) * maximum * .1).to_bytes(bits // 8, 'little', signed=True) for i in range(16000))
        output.writeframes(frames)

# A 24-bit storage container with only 20 valid source bits (WAVE_FORMAT_EXTENSIBLE).
precision_frames = b''.join((int(math.sin(i * math.tau * 440 / 16000) * ((1 << 19) - 1) * .1) << 4).to_bytes(3, 'little', signed=True) for i in range(8000))
precision_format = struct.pack('<HHIIHHHHI16s', 0xfffe, 1, 16000, 48000, 3, 24, 22, 20, 4, bytes.fromhex('0100000000001000800000aa00389b71'))
(root / 'pcm-valid-20.wav').write_bytes(b'RIFF' + struct.pack('<I', 60 + len(precision_frames)) + b'WAVEfmt ' + struct.pack('<I', len(precision_format)) + precision_format + b'data' + struct.pack('<I', len(precision_frames)) + precision_frames)

tags = ['-metadata', 'title=Koukei fixture title', '-metadata', 'artist=Koukei fixture artist', '-metadata', 'album=Koukei fixture album', '-metadata', 'lyrics=[00:00.00]Synthetic lyric line']
for bits in (16, 24):
    run('-i', root / f'pcm-{bits}.wav', '-i', root / 'cover.png', '-map', '0:a', '-map', '1:v', '-c:a', 'flac', '-c:v', 'copy', '-disposition:v:0', 'attached_pic', *tags, root / f'tagged-{bits}.flac')
for extension, codec in [('mp3', 'libmp3lame'), ('m4a', 'aac')]:
    run('-i', root / 'pcm-16.wav', '-i', root / 'cover.png', '-map', '0:a', '-map', '1:v', '-c:a', codec, '-b:a', '48k', '-c:v', 'copy', '-disposition:v:0', 'attached_pic', *tags, root / f'tagged.{extension}')
run('-i', root / 'pcm-24.wav', '-i', root / 'cover.png', '-map', '0:a', '-map', '1:v', '-c:a', 'alac', '-c:v', 'copy', '-disposition:v:0', 'attached_pic', *tags, root / 'tagged-alac-24.m4a')
run('-i', root / 'pcm-24.wav', '-c:a', 'pcm_s24be', root / 'pcm-24.aiff')
# WavPack's encoder input is s32p. Explicit source precision avoids promotion to
# a declared 32-bit file during the packed-to-planar conversion.
run('-i', root / 'pcm-24.wav', '-c:a', 'wavpack', '-bits_per_raw_sample', '24', *tags, root / 'tagged-24.wv')
run('-i', root / 'pcm-24.wav', '-c:a', 'wavpack', '-bits_per_raw_sample', '32', *tags, root / 'padded-32.wv')

(root / 'captions.srt').write_text('1\n00:00:00,000 --> 00:00:01,500\nSynthetic caption\n', encoding='utf-8')
run('-f', 'lavfi', '-i', 'testsrc2=size=96x64:rate=5:duration=2', '-i', root / 'pcm-16.wav', '-i', root / 'pcm-24.wav', '-i', root / 'captions.srt', '-map', '0:v', '-map', '1:a', '-map', '2:a', '-map', '3:s', '-c:v', 'ffv1', '-c:a', 'flac', '-c:s', 'srt', '-metadata', 'title=Koukei multitrack fixture', '-metadata:s:a:0', 'language=eng', '-metadata:s:a:1', 'language=jpn', '-metadata:s:a:0', 'title=English main', '-metadata:s:a:1', 'title=Japanese alternate', '-metadata:s:s:0', 'language=eng', '-disposition:a:0', 'default', '-disposition:a:1', '0', '-disposition:s:0', 'forced', root / 'multitrack.mkv')

for background in ('black', 'white'):
    run('-f', 'lavfi', '-i', f'color={background}:size=96x64:rate=5:duration=1', '-f', 'lavfi', '-i', 'testsrc2=size=96x64:rate=5:duration=1', '-filter_complex', '[0:v][1:v]concat=n=2:v=1:a=0[v]', '-map', '[v]', '-c:v', 'mpeg4', '-q:v', '4', root / f'{background}-intro.mp4')
run('-display_rotation:v:0', '90', '-i', root / 'black-intro.mp4', '-c', 'copy', root / 'rotated.mp4')

# 45 s at 30 fps. The resume targets are half-way between 3 s keyframes.
# Mux the captions from a temporary directory so sidecar matching cannot hide a failure.
with TemporaryDirectory() as tmp:
    captions = Path(tmp) / 'embedded.srt'
    captions.write_text(''.join(f'{i+1}\n00:00:{3*i:02},000 --> 00:00:{3*i+2:02},900\nCue {i+1}\n\n'
                                for i in range(15)), encoding='utf-8')
    run('-f', 'lavfi', '-i', 'testsrc=size=256x144:rate=30:duration=45',
        '-f', 'lavfi', '-i', 'anullsrc=r=48000:cl=mono:d=45', '-i', captions,
        '-map', '0:v', '-map', '1:a', '-map', '1:a', '-map', '2:s', '-c:v', 'libx264', '-g', '90',
        '-sc_threshold', '0', '-bf', '0', '-pix_fmt', 'yuv420p', '-crf', '27',
        '-c:a', 'aac', '-metadata:s:a:0', 'language=eng', '-metadata:s:a:1', 'language=jpn',
        '-disposition:a:0', 'default', '-disposition:a:1', '0',
        '-c:s', 'srt', '-disposition:s:0', '0', '-metadata:s:s:0', 'language=eng',
        root / 'seek-resume.mkv')

# Ten high-contrast cells across the top encode the 30 Hz source frame number,
# LSB first. Keep every third frame for the first two seconds to exercise VFR.
run('-f', 'lavfi', '-i', 'testsrc2=size=320x180:rate=30:duration=8',
    '-vf', "geq=lum='if(lt(Y,45),32+192*mod(floor(N/pow(2,floor(X/32))),2),lum(X,Y))':cb='cb(X,Y)':cr='cr(X,Y)',select='if(lt(n,60),not(mod(n,3)),1)'",
    '-fps_mode', 'passthrough', '-c:v', 'libx264', '-g', '60', '-sc_threshold', '0',
    '-pix_fmt', 'yuv420p', '-crf', '27', root / 'preview-frames.mkv')
