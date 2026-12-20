"""Build tiny local compatibility probes. DV is a configuration record, not an authored RPU."""
import argparse
from pathlib import Path
import re
import struct
import subprocess
import tempfile

parser = argparse.ArgumentParser()
parser.add_argument("--ffmpeg", default="ffmpeg")
args = parser.parse_args()
fixtures = Path(__file__).resolve().parent


def mux(*params):
    subprocess.run([args.ffmpeg, "-loglevel", "error", "-y", *params], check=True)


mux("-f", "lavfi", "-i", "color=black:size=640x384:rate=12:duration=3,format=yuv420p10le",
    "-c:v", "libx265", "-preset", "ultrafast", "-x265-params",
    "log-level=error:info=0:colorprim=9:colormatrix=9:transfer=16:max-cll=1000,400", fixtures / "hdr-dark.mkv")


def scene_info(index):
    # ST 2094-40 registered T.35 SEI, one window. MaxSCL varies per picture.
    fields = [(1, 8), (1, 2), (10000000, 27), (0, 1), (9000 + index * 20, 17),
              (8000, 17), (7600, 17), (1200, 17), (0, 4), (0, 10), (0, 1), (0, 1), (0, 1)]
    bits = ''.join(f'{v:0{n}b}' for v, n in fields)
    bits += '0' * (-len(bits) % 8)
    payload = bytes.fromhex('b5 00 3c 00 01 04') + int(bits, 2).to_bytes(len(bits) // 8, 'big')
    rbsp = bytes([4, len(payload)]) + payload + b'\x80'
    escaped = bytearray()
    for byte in rbsp:
        if byte < 4 and escaped[-2:] == b'\0\0':
            escaped.append(3)
        escaped.append(byte)
    return bytes.fromhex('00 00 00 01 4e 01') + escaped


with tempfile.TemporaryDirectory() as tmp:
    original = fixtures / "hdr-pq.mkv"
    hevc = Path(tmp) / "probe.hevc"
    mux("-i", original, "-an", "-c:v", "copy", "-bsf:v", "hevc_mp4toannexb", hevc)
    units = re.split(b'\x00\x00\x00?\x01', hevc.read_bytes())
    with hevc.open('wb') as stream:
        for i, nal in enumerate(units):
            if not nal:
                continue
            if nal[0] >> 1 < 32 and nal[2] & 128:
                stream.write(scene_info(i))
            stream.write(bytes.fromhex('00 00 00 01') + nal)
    mux("-fflags", "+genpts", "-r", "24", "-i", hevc, "-c", "copy", "-tag:v", "hvc1", fixtures / "hdr-plus.mp4")
    mp4 = Path(tmp) / "config.mp4"
    mux("-i", original, "-an", "-c:v", "copy", "-tag:v", "hvc1", mp4)
    data = bytearray(mp4.read_bytes())
    offset = data.index(b'moov')
    assert offset > data.index(b'mdat')
    # Single HEVC track. Profile 8, level 6, HDR10 compatible base layer.
    config = bytes([1, 0, 8 << 1, (6 << 3) | 5, 0x10]) + bytes(19)
    box = struct.pack(">I4s", len(config) + 8, b'dvvC') + config
    for kind in (b'moov', b'trak', b'mdia', b'minf', b'stbl', b'stsd', b'hvc1'):
        offset = data.index(kind, offset)
        length, = struct.unpack_from('>I', data, offset - 4)
        struct.pack_into('>I', data, offset - 4, length + len(box))
    data[offset-4+length:offset-4+length] = box
    (fixtures / "hdr-dv-config.mp4").write_bytes(data)

# A white PGS bitmap near the bottom on a 640 by 384 canvas.
def segment(kind, data):
    return struct.pack('>2sIIBH', b'PG', 0, 0, kind, len(data)) + data


rect = struct.pack('>HH', 220, 320)
size = struct.pack('>HH', 200, 32)
bitmap = (bytes([1]) * 200 + b'\0\0') * 32
pgs = segment(0x16, struct.pack('>HHBH', 640, 384, 0x10, 0) + bytes.fromhex('80 00 00 01 00 00 00 00') + rect)
pgs += segment(0x17, b'\1\0' + rect + size)
pgs += segment(0x14, bytes.fromhex('00 00 01 eb 80 80 ff'))
pgs += segment(0x15, b'\0\0\0\xc0' + (len(bitmap)+4).to_bytes(3, 'big') + size + bitmap)
pgs += segment(0x80, b'')
(fixtures / 'hdr-bitmap.sup').write_bytes(pgs)
