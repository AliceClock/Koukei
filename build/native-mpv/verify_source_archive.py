"""Verify the exact delivered tar, rejecting omissions, duplicates and bad links."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import posixpath
import tarfile


def verify(output):
    archive = output/'corresponding-source.tar.gz'
    checksum = (output/'corresponding-source.tar.gz.sha256').read_text().split()[0]
    with archive.open('rb') as stream:
        if hashlib.file_digest(stream, 'sha256').hexdigest() != checksum:
            raise RuntimeError('Source archive SHA-256 mismatch')
    manifest = json.loads((output/'source-manifest.json').read_text())
    expected = manifest['files']
    seen = set()
    with tarfile.open(archive, 'r|gz') as stream:
        for member in stream:
            name = member.name
            if name in seen or PurePosixPath(name).is_absolute() or '..' in PurePosixPath(name).parts:
                raise RuntimeError('Duplicate or unsafe source entry: '+name)
            seen.add(name)
            if name == 'source-manifest.json':
                if not member.isfile() or json.load(stream.extractfile(member)) != manifest:
                    raise RuntimeError('Embedded source manifest differs')
                continue
            if name not in expected:
                raise RuntimeError('Unmanifested source entry: '+name)
            entry = expected[name]
            if 'link' in entry:
                if not member.issym() or member.linkname != entry['link'] or member.linkname.startswith('/'):
                    raise RuntimeError('Invalid source link: '+name)
                target = posixpath.normpath(posixpath.dirname(name)+'/'+member.linkname)
                if target not in expected and not any(k.startswith(target+'/') for k in expected):
                    raise RuntimeError('Missing source link target: '+name)
            else:
                if not member.isfile() or member.size != entry['bytes']:
                    raise RuntimeError('Invalid source file: '+name)
                if hashlib.file_digest(stream.extractfile(member), 'sha256').hexdigest() != entry['sha256']:
                    raise RuntimeError('Source file SHA-256 mismatch: '+name)
    if seen != set(expected) | {'source-manifest.json'}:
        raise RuntimeError('Source archive is missing manifested files')
    prohibited = ('rust/.cargo/registry/', 'sources/subrandr/target/')
    if any(name.startswith(prohibited) for name in seen):
        raise RuntimeError('Duplicate registry or Rust build outputs included')
    result = {'passed': True, 'archive_sha256': checksum,
              'entries': len(seen), 'archive_bytes': archive.stat().st_size}
    (output/'verification-source-archive.json').write_text(json.dumps(result, indent=2)+'\n')
    print(json.dumps(result, indent=2))


if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    verify(args.output.resolve())
