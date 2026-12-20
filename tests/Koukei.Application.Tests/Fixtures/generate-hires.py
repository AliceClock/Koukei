"""Author quiet stereo signals for opt-in WASAPI tests. No runtime dependencies."""
import argparse
import array
import math
import random
import struct
import subprocess
import wave
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument("--ffmpeg", required=True)
parser.add_argument("--output", type=Path, required=True)
args = parser.parse_args()
root = args.output.resolve()
root.mkdir(parents=True, exist_ok=True)


def ffmpeg(*params, data=None):
    return subprocess.run([args.ffmpeg, "-nostdin", "-loglevel", "error", "-y", *map(str, params)],
                          input=data, stdout=subprocess.PIPE, check=True).stdout


def pcm(rate):
    # Random signed 24-bit samples, below -54 dBFS. Exercise all eight bits
    # below 16-bit precision and place both cuts off the packet boundaries.
    rng = random.Random(rate)
    chunks = []
    for i, frames in enumerate([rate + 137, rate - 47, rate + 29]):
        raw = b"".join(rng.randint(-16000, 16000).to_bytes(3, "little", signed=True)
                       for _ in range(frames * 2))
        chunks.append(raw)
        for ext, codec in [("wav", "pcm_s24le"), ("flac", "flac"), ("m4a", "alac")]:
            path = root / f"{rate}-{i}.{ext}"
            ffmpeg("-f", "s24le", "-ar", rate, "-ac", 2, "-i", "-", "-c:a", codec, path, data=raw)
            if ffmpeg("-i", path, "-f", "s24le", "-") != raw:
                raise ValueError(f"24-bit round trip failed for {path}")
    (root / f"{rate}.s24").write_bytes(b"".join(chunks))


def dff_chunk(tag, data):
    return tag + struct.pack(">Q", len(data)) + data + bytes(len(data) % 2)


def dsd(multiple):
    rate = 44100 * multiple
    block = 4096
    size = (rate // 8 // block + 1) * block
    # Balanced idle pattern with quiet, channel-specific transitions.
    channels = []
    for k in [1259, 1877]:
        stream = bytearray(b"\x69" * size)
        for i in range(k, size - k, k):
            stream[i] = 0x96
        channels.append(stream)
    # DSF is LSB first. Bit reversal exchanges our only two byte values.
    reverse = bytes.maketrans(b"\x69\x96", b"\x96\x69")
    planar = b"".join(ch[i:i+block] for i in range(0, size, block) for ch in channels).translate(reverse)
    fmt = struct.pack("<4sQ6IQ2I", b"fmt ", 52, 1, 0, 2, 2, rate, 1, size * 8, block, 0)
    header = struct.pack("<4sQQQ", b"DSD ", 28, len(planar) + 92, 0)
    dsf = root / f"dsd{multiple}.dsf"
    dsf.write_bytes(header + fmt + struct.pack("<4sQ", b"data", 12 + len(planar)) + planar)
    prop = (b"SND " + dff_chunk(b"FS  ", struct.pack(">I", rate))
            + dff_chunk(b"CHNL", b"\x00\x02SLFTSRGT") + dff_chunk(b"CMPR", b"DSD \x03DSD"))
    interleaved = bytearray(size * 2)
    interleaved[::2], interleaved[1::2] = channels
    dff = root / f"dsd{multiple}.dff"
    header = b"DSD " + dff_chunk(b"FVER", b"\x01\x05\0\0") + dff_chunk(b"PROP", prop)
    dff.write_bytes(dff_chunk(b"FRM8", header + dff_chunk(b"DSD ", interleaved)))
    # The second track swaps channels and ends partway through a DSF block.
    # Its file padding must not leak into playback.
    second = size - 379
    tail = bytearray(second * 2)
    tail[::2], tail[1::2] = channels[1][:second], channels[0][:second]
    (root / f"dsd{multiple}-next.dff").write_bytes(
        dff_chunk(b"FRM8", header + dff_chunk(b"DSD ", tail)))
    (root / f"dsd{multiple}-whole.dff").write_bytes(
        dff_chunk(b"FRM8", header + dff_chunk(b"DSD ", interleaved + tail)))
    next_dsf = bytearray(dsf.read_bytes())
    struct.pack_into("<Q", next_dsf, 64, second * 8)
    for i in range(0, size, block):
        for index, channel in enumerate(reversed(channels)):
            offset = 92 + 2 * i + index * block
            next_dsf[offset:offset + block] = channel[i:min(i+block, second)].translate(reverse).ljust(block, b"\0")
    (root / f"dsd{multiple}-next.dsf").write_bytes(next_dsf)
    reference = ffmpeg("-i", dsf, "-f", "f32le", "-")
    if len(reference) != size * 8 or ffmpeg("-i", dff, "-f", "f32le", "-") != reference:
        raise ValueError(f"DSF and DFF disagree for DSD{multiple}")
    samples = array.array("f", reference)
    peak = max(map(abs, samples))
    rms = math.sqrt(sum(x*x for x in samples) / len(samples))
    print(f"DSD{multiple} frames={size} peak={peak:.6f} rms={rms:.6f}")
    if not (0 < rms < .003 and peak < .08):
        raise ValueError("Unexpected DSD decode level")


for frequency in [192000, 384000]:
    pcm(frequency)
for factor in [64, 128, 256, 512]:
    dsd(factor)

# Exercise the strict PCM policy at the decoder rates for DSD128 and DSD256.
for frequency in [705600, 1411200]:
    with wave.open(str(root / f"strict-{frequency}.wav"), "wb") as file:
        file.setparams((2, 3, frequency, 0, "NONE", ""))
        file.writeframes(bytes(frequency * 6))
