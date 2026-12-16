"""Build optional process-loopback fixtures. The encoder is only needed for authoring."""
import argparse
import random
import subprocess
import wave
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('--ffmpeg', required=True)
parser.add_argument('--output', type=Path, required=True)
parser.add_argument('--lossless', action='store_true', help='Build the lossless and long queue sets only')
args = parser.parse_args()
root = args.output.resolve()
root.mkdir(parents=True, exist_ok=True)


def run(*arguments):
    return subprocess.run([args.ffmpeg, '-nostdin', '-loglevel', 'error', '-y', *map(str, arguments)],
                          stdout=subprocess.PIPE, check=True).stdout


def write_wav(path, rate, count, seed, width=2):
    rng = random.Random(seed)
    data = bytearray()
    a = b = 0
    peak = 40 << (8 * (width - 2))
    for _ in range(count):
        x, y = rng.randint(-peak, peak), rng.randint(-peak, peak)
        data.extend((x + a).to_bytes(width, 'little', signed=True))
        data.extend((y + b).to_bytes(width, 'little', signed=True))
        a, b = x, y
    with wave.open(str(path), 'wb') as stream:
        # Both stereo channels exercise the least significant source bits.
        stream.setparams((2, width, rate, 0, 'NONE', ''))
        stream.writeframes(data)
    return data


def lossless(name, codecs, rate, width, tracks=3, switch_at=None):
    """The reference is the authored PCM, independent of any decoder or playlist."""
    dest = root / ('lossless-' + name)
    dest.mkdir(exist_ok=True)
    rates = [rate] * tracks if isinstance(rate, int) else rate
    output_rate = rates[0] if len(set(rates)) == 1 else 48000
    formats = {
        'flac': ('flac', ['-c:a', 'flac']),
        'alac': ('m4a', ['-c:a', 'alac']),
        'wv': ('wv', ['-c:a', 'wavpack', '-bits_per_raw_sample', str(8 * width)]),
        'aiff': ('aiff', ['-c:a', f'pcm_s{8 * width}be']),
    }
    raw = dest / 'original.pcm'
    cuts = [0]
    with raw.open('wb') as original:
        for i, source_rate in enumerate(rates):
            codec = codecs[i % len(codecs)]
            if i == switch_at:
                width = 3
            ext, options = formats[codec]
            samples = source_rate if i == 0 or i == len(rates) - 1 or len(rates) <= 4 else source_rate // 4
            samples += (i * 47 + 139) % 271 - 90
            wav = dest / f'input-{i}.wav'
            pcm = write_wav(wav, source_rate, samples, 1987 + i, width)
            track = dest / f'track-{i:03d}.{ext}'
            run('-i', wav, *options, track)
            if run('-i', track, '-f', f's{width * 8}le', '-') != pcm:
                raise ValueError(f'Lossless round trip failed: {track}')
            # Only the rate-change set resamples each original separately.
            # All steady-rate sets go through one continuous resampler at playback.
            data = run('-i', wav, '-af', f'aresample={output_rate}:filter_size=16:cutoff=0.8:linear_interp=0',
                       '-f', 'f32le', '-')
            original.write(data)
            cuts.append(cuts[-1] + len(data) // 8)
            wav.unlink()
    run('-f', 'f32le', '-ar', output_rate, '-ac', '2', '-i', raw, '-c:a', 'pcm_f32le', dest / 'reference.wav')
    raw.unlink()
    (dest / 'frames.txt').write_text(' '.join(map(str, [output_rate, *cuts[1:]])), encoding='ascii')


if args.lossless:
    for codec in ('flac', 'alac'):
        lossless(codec + '16', [codec], 44100, 2)
        lossless(codec + '24', [codec], 96000, 3)
    for codec in ('wv', 'aiff'):
        lossless(codec + '24', [codec], 44100, 3)
    lossless('mixed', ['flac', 'alac', 'wv', 'aiff'], 44100, 3, 4)
    lossless('rates', ['flac', 'alac'], [44100, 48000, 96000, 44100], 3)
    lossless('boundary', ['flac'], 48000, 2, 9, switch_at=5)
    lossless('long-flac', ['flac'], 44100, 2, 131)
    lossless('long-alac', ['alac'], 48000, 3, 67)
    raise SystemExit(0)


def album(name, rates, lengths, output_rate, formats):
    dest = root / name
    dest.mkdir(exist_ok=True)
    pcm = bytearray()
    cuts = []
    assert len(rates) == len(lengths) == len(formats)
    for i, (rate, count, (ext, options)) in enumerate(zip(rates, lengths, formats)):
        wav = dest / f'input-{i}.wav'
        write_wav(wav, rate, count, 1743 + i)
        track = dest / f'track-{i}.{ext}'
        run('-i', wav, *options, track)
        # Compare with the same lossy files decoded separately, never a
        # second encode of the joined signal. Keep the authored sample count.
        if ext == 'm4a':
            # The native AAC encoder primes 1024 samples. Movie time scale
            # rounding can hide the last short packet when applying edts.
            data = run('-ignore_editlist', '1', '-i', track, '-af',
                       f'atrim=start_sample=1024:end_sample={count+1024},aresample={output_rate}:filter_size=16:cutoff=0.8:linear_interp=0',
                       '-f', 'f32le', '-')
        else:
            data = run('-i', track, '-af', f'aresample={output_rate}:filter_size=16:cutoff=0.8:linear_interp=0',
                       '-f', 'f32le', '-')
        # Raw ADTS has no edit list. Use every decoded sample, including
        # encoder padding. Resamplers may emit a fractional final block.
        if rate == output_rate and ext != 'aac':
            assert len(data) == count * 8
        pcm.extend(data)
        cuts.append(len(pcm) // 8)
        wav.unlink()
    raw = dest / 'decoded.f32'
    raw.write_bytes(pcm)
    run('-f', 'f32le', '-ar', output_rate, '-ac', '2', '-i', raw, '-c:a', 'pcm_f32le', dest / 'reference.wav')
    raw.unlink()
    (dest / 'frames.txt').write_text(' '.join(map(str, [output_rate, *cuts])), encoding='ascii')


mp3 = 'mp3', ['-c:a', 'libmp3lame', '-q:a', '2']
cbr = 'mp3', ['-c:a', 'libmp3lame', '-b:a', '192k']
aac = 'm4a', ['-c:a', 'aac', '-b:a', '192k']
adts = 'aac', aac[1]
wav = 'wav', ['-c:a', 'copy']

for rate in (44100, 48000):
    for codec, fmt in [('mp3', mp3), ('aac', aac), ('adts', adts)]:
        name = 'adts' if codec == 'adts' and rate == 48000 else f'{codec}-{rate}'
        album(name, [rate] * 3, [rate + 139, rate - 59, rate - 80], rate, [fmt] * 3)

album('mp3-cbr', [44100] * 3, [44239, 44041, 44020], 44100, [cbr] * 3)
for codec, fmt in [('mp3', mp3), ('aac', aac)]:
    album(f'{codec}-change', [44100, 48000, 44100], [44239, 47941, 44020], 48000, [fmt] * 3)
album('codec-change', [44100, 48000, 48000, 44100], [44239, 47941, 48031, 44020], 48000, [mp3, aac, aac, mp3])
album('fractional', [44100, 48000, 96000, 44100], [44239, 47941, 96031, 44020], 48000, [wav] * 4)
album('mixed', [44100, 48000, 96000, 44100], [44100, 48000, 96000, 44100], 48000, [wav] * 4)
