"""Package relocatable patched source snapshots, without build/cache duplicates.

Git-tracked files are never pruned by extension or by size. Non-Git archives
and vendored crates are retained in full, including licenses and test data.
"""
import argparse
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import tarfile
import tomllib

HERE = Path(__file__).resolve().parent


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def vendor_config(source):
    path = source/'.cargo/config.toml'
    original = path.read_text() if path.exists() else ''
    # A previous invocation may have already installed our replacement tables.
    original = original.split('\n# Koukei vendored source replacement\n')[0]
    if 'source' in tomllib.loads(original):
        raise RuntimeError('Unexpected existing Cargo source replacement')
    return original + '''
# Koukei vendored source replacement
[source.crates-io]
replace-with = "koukei-vendored"
[source.koukei-vendored]
directory = "../subrandr-vendor"
'''


def files(root):
    """Walk without following directory links; omit Git/Python metadata only."""
    for directory, dirs, names in os.walk(root, followlinks=False):
        dirs[:] = sorted(d for d in dirs if d not in ('.git', '__pycache__'))
        for name in sorted(names):
            if name != '.git' and not name.endswith(('.pyc', '.pyo')):
                yield Path(directory)/name
        for name in dirs[:]:
            path = Path(directory)/name
            if path.is_symlink():
                yield path
                dirs.remove(name)


def snapshot_files(root):
    if not (root/'.git').exists():
        yield from files(root)
        return
    # Working-tree bytes include applied patches. Keep tracked files even when
    # ignored; exclude only ignored/untracked outputs, not source categories.
    tracked = set(subprocess.check_output([
        'git', '-C', str(root), 'ls-files', '-z', '--cached']).decode().split('\0'))
    names = subprocess.check_output([
        'git', '-C', str(root), 'ls-files', '-z', '--cached', '--others',
        '--exclude-standard']).decode().split('\0')
    selected = set()
    for name in sorted(set(names) - {''}):
        path = root/name
        if path.is_symlink() or path.is_file():
            # compile_commands is a generated external build-tree link.
            if name == 'compile_commands.json' and path.is_symlink():
                continue
            if name.endswith('~') and name not in tracked:
                continue
            selected.add(path)
            yield path
        elif path.is_dir() and (path/'.git').exists():
            # Initialized Git submodules have independent tracked file lists.
            yield from snapshot_files(path)
    # Meson may need ignored downloaded subprojects even when tests are off
    # (Highway resolves gtest unconditionally). Keep expanded source snapshots,
    # but not their duplicate packagecache downloads.
    subprojects = root/'subprojects'
    if subprojects.is_dir():
        for directory in sorted(subprojects.iterdir()):
            if directory.is_dir() and directory.name not in ('packagecache', '.cache'):
                for path in files(directory):
                    if path not in selected:
                        yield path


def validate_vendor(work):
    lock = json.loads((work/'cargo-source-lock.json').read_text())
    if digest(work/'sources/subrandr/Cargo.lock') != lock['cargo_lock_sha256']:
        raise RuntimeError('Cargo.lock changed')
    vendor = work/'sources/subrandr-vendor'
    crates = {}
    for path in sorted(vendor.iterdir()):
        if not path.is_dir():
            continue
        checksum = json.loads((path/'.cargo-checksum.json').read_text())
        manifest = tomllib.loads((path/'Cargo.toml').read_text())['package']
        crates[(manifest['name'], manifest['version'])] = checksum['package']
        for name, expected in checksum['files'].items():
            if digest(path/name) != expected:
                raise RuntimeError('Vendor file checksum mismatch: '+str(path/name))
    for package in lock['packages']:
        if package.get('source', '').startswith('registry+'):
            if crates.get((package['name'], package['version'])) != package['checksum']:
                raise RuntimeError('Missing or mismatched vendored crate: '+package['name'])
        elif package.get('source', '').startswith('git+'):
            raise RuntimeError('Git Cargo dependencies need explicit snapshot support')
    return len(crates)


def package_source(work, output, build_manifest=None):
    lock = json.loads((HERE/'sources.lock.json').read_text())
    vendor_count = validate_vendor(work)
    output.mkdir(parents=True, exist_ok=True)
    final_path = output/'corresponding-source.tar.gz'
    archive_path = output/'corresponding-source.tar.gz.tmp'
    entries = {}
    components = {}
    rewrites = []
    model_copies = {}
    model_item = next(item for item in lock['sources'] if item['name'] == 'opus-dnn')
    model_archive = next((work/'sources/opus-dnn').glob('*.tar.gz'))
    if digest(model_archive) != model_item['sha256']:
        raise RuntimeError('Opus model input hash mismatch')
    with tarfile.open(model_archive, 'r|gz') as models:
        for member in models:
            if member.isfile() and Path(member.name).parent.as_posix() in ('.', 'dnn') and member.name.endswith(('.c', '.h')):
                model_copies[Path(member.name).name] = hashlib.file_digest(models.extractfile(member), 'sha256').hexdigest()
    reconstructed = []
    with tarfile.open(archive_path, 'w:gz', compresslevel=9) as archive:
        def add(path, name):
            info = archive.gettarinfo(str(path), arcname=name)
            info.uid = info.gid = 0
            info.uname = info.gname = ''
            if info.issym():
                target = path.resolve()
                # Convert build-machine absolute links to archive-local links.
                relative = target.relative_to(work)
                if not relative.parts or relative.parts[0] != 'sources':
                    raise RuntimeError('External source link: '+str(path))
                info.linkname = os.path.relpath(target, path.parent)
                entries[name] = {'link': info.linkname}
                rewrites.append(name)
                archive.addfile(info)
            else:
                entries[name] = {'sha256': digest(path), 'bytes': info.size}
                with path.open('rb') as stream:
                    archive.addfile(info, stream)

        def generated(name, value, mode=0o644):
            data = value.encode()
            info = tarfile.TarInfo(name)
            info.size = len(data)
            info.mode = mode
            archive.addfile(info, io.BytesIO(data))
            entries[name] = {'sha256': hashlib.sha256(data).hexdigest(), 'bytes': len(data)}

        for path in files(HERE):
            if path.name != 'runtime-release.json':
                add(path, 'koukei-build/'+path.relative_to(HERE).as_posix())
        for path in files(work/'recipe'):
            add(path, 'recipe/'+path.relative_to(work/'recipe').as_posix())
        for item in lock['sources']:
            root = work/'sources'/item['name']
            if item['name'] in lock['excluded_gpl_dependencies'] or not root.exists():
                continue
            selected = list(snapshot_files(root))
            # The opus recipe copies generated, licensed model source into dnn.
            # Its original input tarball is kept in opus-dnn for reconstruction.
            if selected:
                components[item['name']] = len(selected)
            for path in selected:
                # These exact untracked copies are recreated by opus.cmake
                # from the separately retained, hash-verified model archive.
                if item['name'] == 'opus' and path.parent.name == 'dnn' and path.name in model_copies:
                    tracked = subprocess.check_output(['git', '-C', str(root), 'ls-files', '--',
                                                       path.relative_to(root).as_posix()]).strip()
                    if not tracked:
                        if digest(path) != model_copies[path.name]:
                            raise RuntimeError('Modified Opus model copy must be retained: '+str(path))
                        reconstructed.append(path.relative_to(work).as_posix())
                        continue
                if path == work/'sources/subrandr/.cargo/config.toml':
                    continue
                add(path, path.relative_to(work).as_posix())
        for path in files(work/'sources/subrandr-vendor'):
            add(path, path.relative_to(work).as_posix())
        # Preserve notices from ignored auxiliary/generated trees as well. These
        # are documentation, not incomplete build dependency snapshots.
        for name in components:
            root = work/'sources'/name
            for path in files(root):
                original = path.relative_to(work).as_posix()
                if original not in entries and path.is_file() and path.name.upper().startswith(
                        ('COPYING', 'LICENSE', 'LICENCE', 'COPYRIGHT', 'NOTICE')):
                    add(path, 'supplemental-notices/'+path.relative_to(work/'sources').as_posix())
        generated('sources/subrandr/.cargo/config.toml', vendor_config(work/'sources/subrandr'))
        # Upstream Opus explicitly requires this source-distribution version
        # file when .git is absent. Export the actual built checkout's value.
        opus_version = subprocess.check_output(['git', '-C', str(work/'sources/opus'),
                                                'describe', 'HEAD'], text=True).strip()
        generated('sources/opus/package_version', 'PACKAGE_VERSION="'+opus_version+'"\n')
        ffmpeg_version = subprocess.check_output(['bash', str(work/'sources/ffmpeg/ffbuild/version.sh'),
                                                 str(work/'sources/ffmpeg')], text=True).strip()
        if not ffmpeg_version:
            raise RuntimeError('Cannot export original FFmpeg version')
        generated('sources/ffmpeg/FF_VERSION', ffmpeg_version+'\n')
        mujs_version = subprocess.check_output(['git', '-C', str(work/'sources/mujs'),
                                                'describe', '--tags', '--always'], text=True).strip()
        generated('sources/mujs/KOUKEI_SOURCE_VERSION', mujs_version+'\n')
        # Tool bootstrap bytes are small, fixed-hash and required by the recipe.
        for name in ('rustup-init', 'channel-rust-nightly.toml'):
            add(work/'build/downloads'/name, 'bootstrap/'+name)
        for name in ('cargo-source-lock.json',):
            add(work/name, name)
        provenance = build_manifest or output/'build-manifest.json'
        if provenance.exists():
            add(provenance, 'original-build-manifest.json')
        manifest = {'schema': 1, 'container': lock['container'],
                    'components': components, 'vendor_crates': vendor_count,
                    'policy': 'Complete patched source trees; omit Git metadata, '
                              'ignored build outputs, Cargo registry duplicates, exact reconstructable '
                              'Opus model copies and empty placeholders',
                    'relocated_links': rewrites, 'files': entries}
        manifest['recreated_opus_model_copies'] = reconstructed
        text = json.dumps(manifest, indent=2)+'\n'
        generated('source-manifest.json', text)
    # Fail if a retained symlink points to a tree that was omitted.
    from posixpath import normpath, dirname
    for name, entry in entries.items():
        if 'link' in entry:
            target = normpath(dirname(name)+'/'+entry['link'])
            if target not in entries and not any(p.startswith(target+'/') for p in entries):
                raise RuntimeError('Archive link target omitted: '+name)
    archive_path.replace(final_path)
    (output/'source-manifest.json').write_text(text)
    (output/'corresponding-source.tar.gz.sha256').write_text(
        digest(final_path)+'  corresponding-source.tar.gz\n')
    print(json.dumps({'archive_bytes': final_path.stat().st_size,
                      'source_bytes': sum(e.get('bytes', 0) for e in entries.values()),
                      'files': len(entries), 'vendor_crates': vendor_count,
                      'components': len(components)}, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('work', type=Path)
    parser.add_argument('output', type=Path)
    parser.add_argument('--build-manifest', type=Path)
    args = parser.parse_args()
    package_source(args.work.resolve(), args.output.resolve(), args.build_manifest)
