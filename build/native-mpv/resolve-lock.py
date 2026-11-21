"""Maintainer-only lock refresh; ordinary builds never resolve moving refs."""
import concurrent.futures
import hashlib
import json
from pathlib import Path
import re
import subprocess
import urllib.request

ROOT = Path(__file__).resolve().parent
RECIPE = Path('.benchmark/mpv-winbuild')
MPV = '3f1b23abd07464b95f2260880f85a57ea02e641e'
EXCLUDED = {'avisynth-headers', 'x264', 'x265', 'xvidcore', 'libdvdcss', 'libdvdread', 'libdvdnav', 'rubberband', 'davs2', 'lzo'}

def resolve(path):
    text = path.read_text()
    name = path.stem
    if name in EXCLUDED or name == 'mpv-release': return None
    git = re.search(r'GIT_REPOSITORY\s+([^\s)]+)', text)
    if git:
        url = git[1].strip('"')
        tag = re.search(r'GIT_TAG\s+([^\s)]+)', text)
        ref = tag[1].strip('"') if tag else 'HEAD'
        reset = re.search(r'GIT_RESET\s+([0-9a-fA-F]{40})\b',text)
        if name == 'mpv': sha = MPV
        elif reset: sha = reset[1].lower()
        else:
            output = subprocess.check_output(['git', 'ls-remote', url, ref, f'{ref}^{{}}'], text=True, timeout=90)
            rows = [line.split() for line in output.splitlines()]
            peeled = [row for row in rows if row[1].endswith('^{}')]
            if not rows: raise RuntimeError(f'{name}: ref {ref} not found')
            sha = (peeled or rows)[0][0]
        return {'recipe': path.relative_to(RECIPE).as_posix(), 'name': name, 'git': url, 'commit': sha}
    url = re.search(r'^\s+URL\s+([^\s)]+)', text, re.M)
    if url:
        url = url[1].strip('"')
        existing = re.search(r'URL_HASH\s+(SHA256|SHA512)=([0-9a-fA-F]+)', text)
        if existing: algorithm, digest = existing[1].lower(), existing[2].lower()
        else:
            algorithm = 'sha256'
            with urllib.request.urlopen(url, timeout=90) as response: digest = hashlib.sha256(response.read()).hexdigest()
        return {'recipe': path.relative_to(RECIPE).as_posix(), 'name': name, 'url': url, algorithm: digest}
    return None

if __name__ == '__main__':
    sources, errors = [], []
    paths = list((RECIPE/'packages').glob('*.cmake')) + list((RECIPE/'toolchain').rglob('*.cmake'))
    with concurrent.futures.ThreadPoolExecutor(max_workers=8) as pool:
        futures = {pool.submit(resolve, p): p for p in paths}
        for future in concurrent.futures.as_completed(futures):
            try:
                item = future.result()
                if item: sources.append(item)
            except Exception as error: errors.append(f'{futures[future]}: {error}')
    result = {'schema': 1, 'mpv': MPV, 'recipe': subprocess.check_output(['git','-C',str(RECIPE),'rev-parse','HEAD'], text=True).strip(),
        'excluded_gpl_dependencies': sorted(EXCLUDED), 'sources': sorted(sources, key=lambda x:x['recipe']), 'unresolved': errors}
    # Verified upstream build log, 2026-10-11; never resolve :latest in a build.
    result['container'] = 'ghcr.io/shinchiro/archlinux@sha256:c7dffe77b57d98b10e327dde12d3977faf4cb90aa7cb4f5eeac4e9d68d724239'
    result['container_provenance'] = 'https://gist.github.com/shinchiro/90308c6632c9010d03b325c9ca6a4b6f'
    import tomllib
    manifest = urllib.request.urlopen('https://static.rust-lang.org/dist/channel-rust-nightly.toml').read()
    rust = tomllib.loads(manifest.decode())
    result['rust'] = {'toolchain': 'nightly-'+rust['date'], 'manifest_sha256': hashlib.sha256(manifest).hexdigest()}
    url = 'https://static.rust-lang.org/rustup/archive/1.28.2/x86_64-unknown-linux-gnu/rustup-init'
    result['rustup'] = {'url': url, 'sha256': hashlib.sha256(urllib.request.urlopen(url).read()).hexdigest()}
    result['cmake_helper'] = {'url': 'https://raw.githubusercontent.com/Kitware/CMake/v3.31.6/Modules/ExternalProject.cmake'}
    result['cmake_helper']['sha256'] = hashlib.sha256(urllib.request.urlopen(result['cmake_helper']['url']).read()).hexdigest()
    (ROOT/'sources.lock.json').write_text(json.dumps(result, indent=2)+'\n')
    print(f'Locked {len(sources)} sources; unresolved {len(errors)}')
    for error in errors: print(error)
    if errors: raise SystemExit(1)
