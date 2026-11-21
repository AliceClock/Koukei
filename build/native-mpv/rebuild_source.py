"""Prepare a clean build from the packaged, already-patched source snapshot.

No Git checkout/reset/patch operation is appropriate for this source form.
This changes acquisition only; compiler/configure/build/install options remain.
"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import tarfile
from urllib.parse import urlparse


def verify(root):
    manifest = json.loads((root/'source-manifest.json').read_text())
    for name, entry in manifest['files'].items():
        path = root/name
        if Path(name).is_absolute() or '..' in Path(name).parts or not path.resolve().is_relative_to(root):
            raise RuntimeError('Source manifest path escaped: '+name)
        if 'link' in entry:
            if not path.is_symlink() or path.readlink().as_posix() != entry['link']:
                raise RuntimeError('Source link changed: '+name)
            if not path.resolve().is_relative_to(root) or not path.exists():
                raise RuntimeError('Source link escaped or is broken: '+name)
        else:
            with path.open('rb') as stream:
                actual = hashlib.file_digest(stream, 'sha256').hexdigest()
            if actual != entry['sha256']:
                raise RuntimeError('Source checksum mismatch: '+name)
    print('Verified', len(manifest['files']), 'source files/links')


def prepare(root):
    verify(root)
    recipe = root/'recipe'
    lock = json.loads((root/'koukei-build/sources.lock.json').read_text())
    source_names = {p['name'] for p in lock['sources']}
    present = {name for name in source_names
               if (root/'sources'/name).is_dir() and any((root/'sources'/name).iterdir())}
    source_paths = {name: root/'sources'/name for name in present}
    for item in lock['sources']:
        if item['name'] not in present or 'url' not in item:
            continue
        # URL recipes store the verified original archive in DOWNLOAD_DIR,
        # while ExternalProject originally extracted into its build prefix.
        # Preserve the archive as the complete preferred source; unpack here.
        archive = root/'sources'/item['name']/Path(urlparse(item['url']).path).name
        algorithm = 'sha256' if 'sha256' in item else 'sha512'
        with archive.open('rb') as stream:
            actual = hashlib.file_digest(stream, algorithm).hexdigest()
        if actual != item[algorithm]:
            raise RuntimeError('Source download checksum mismatch: '+str(archive))
        target = root/'unpacked'/item['name']
        target.mkdir(parents=True, exist_ok=False)
        with tarfile.open(archive) as stream:
            stream.extractall(target, filter='data')
        children = list(target.iterdir())
        source_paths[item['name']] = children[0] if len(children) == 1 and children[0].is_dir() else target
    acquisitions = {'DOWNLOAD_COMMAND', 'UPDATE_COMMAND', 'PATCH_COMMAND',
                    'DOWNLOAD_DIR', 'DOWNLOAD_NAME', 'DOWNLOAD_NO_EXTRACT',
                    'DOWNLOAD_EXTRACT_TIMESTAMP', 'TLS_VERIFY', 'TLS_VERSION',
                    'HTTP_HEADER', 'URL', 'URL_HASH', 'URL_MD5', 'TIMEOUT'}
    # Each ExternalProject option starts on its own line in this pinned recipe.
    # COMMAND belongs to its preceding *_COMMAND and must stay in that group.
    option_line = re.compile(r'^    ([A-Z][A-Z0-9_]+)\b')
    changed = []
    for path in sorted(recipe.rglob('*.cmake')):
        original = path.read_text()

        def project(match):
            name, body = match.group(1), match.group(2)
            groups = []
            for line in body.splitlines(keepends=True):
                option = option_line.match(line)
                if option and option[1] != 'COMMAND':
                    groups.append([option[1], line])
                elif groups:
                    groups[-1][1] += line
                else:
                    groups.append(['', line])
            if name not in source_names:
                # Compiler runtime aliases share the already-patched LLVM tree.
                # Keep their SOURCE_DIR and no-op acquisition, drop patch replay.
                kept = ''.join(value for key, value in groups if key != 'PATCH_COMMAND')
                return 'ExternalProject_Add('+name+'\n'+kept+')'
            kept = ''.join(value for key, value in groups
                           if key not in acquisitions and not key.startswith('GIT_')
                           and key != 'SOURCE_DIR')
            if name not in present:
                # Unused placeholders must fail clearly if someone requests one.
                download = '    DOWNLOAD_COMMAND ${CMAKE_COMMAND} -E false\n'
            else:
                download = '    DOWNLOAD_COMMAND ""\n'
            return ('ExternalProject_Add('+name+'\n'+download+
                    '    UPDATE_COMMAND ""\n    PATCH_COMMAND ""\n'+
                    '    SOURCE_DIR "'+str(source_paths.get(name, root/'sources'/name))+'"\n'+kept+')')

        text = re.sub(r'ExternalProject_Add\(([^\s()]+)\n(.*?)^\)',
                      project, original, flags=re.M | re.S)
        # libzimg's install step cleans its dependency with Git; no Git in snapshots.
        text = re.sub(r'^\s+COMMAND bash -c "git -C .* clean -dfx"\n', '\n', text, flags=re.M)
        if text != original:
            path.write_text(text)
            changed.append(str(path.relative_to(root)))
    custom = recipe/'cmake/custom_steps.cmake'
    text = custom.read_text()
    for function in ('cleanup', 'force_rebuild_git', 'force_rebuild_svn', 'force_rebuild_hg'):
        text, count = re.subn(r'function\('+function+r'\b.*?^endfunction\(\)',
                             'function('+function+' _name)\nendfunction()',
                             text, flags=re.M | re.S)
        if count != 1:
            raise RuntimeError('Unexpected recipe function: '+function)
    custom.write_text(text)
    # MuJS's no-Git fallback uses the directory name as a version. Preserve the
    # original checkout's exported version without changing its source Makefile.
    mujs_version = (root/'sources/mujs/KOUKEI_SOURCE_VERSION').read_text().strip()
    if not re.fullmatch(r'[0-9][A-Za-z0-9_.+-]*', mujs_version):
        raise RuntimeError('Invalid exported MuJS version')
    mujs_recipe = recipe/'packages/mujs.cmake'
    mujs_recipe.write_text(mujs_recipe.read_text().replace('CFLAGS=\'', 'VERSION='+mujs_version+'\nCFLAGS=\'', 1))
    installer = root/'bootstrap/rustup-init'
    if hashlib.sha256(installer.read_bytes()).hexdigest() != lock['rustup']['sha256']:
        raise RuntimeError('rustup bootstrap hash changed')
    rust_manifest = root/'bootstrap/channel-rust-nightly.toml'
    if hashlib.sha256(rust_manifest.read_bytes()).hexdigest() != lock['rust']['manifest_sha256']:
        raise RuntimeError('Rust channel manifest hash changed')
    (recipe/'toolchain/rustup.cmake').write_text('''ExternalProject_Add(rustup
    DOWNLOAD_COMMAND "" UPDATE_COMMAND ""
    CONFIGURE_COMMAND ${EXEC} CONF=1 '''+str(installer)+''' -y --default-toolchain '''+lock['rust']['toolchain']+''' --target x86_64-pc-windows-gnullvm --no-modify-path --profile minimal
    BUILD_COMMAND "" INSTALL_COMMAND ""
    LOG_CONFIGURE 1)
''')
    # Source patches and upstream recipe changes are already applied in this package.
    # Future updates must create a new package; do not run prepare.py here.
    (root/'snapshot-prepared.json').write_text(json.dumps({'files': changed}, indent=2)+'\n')
    print('Prepared relocatable recipe from', len(present), 'source components')


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('root', type=Path)
    parser.add_argument('--verify-only', action='store_true')
    args = parser.parse_args()
    root = args.root.resolve()
    if args.verify_only:
        verify(root)
    else:
        prepare(root)
