"""Rewrite the runtime archive only after Windows native validation succeeds."""
import hashlib
import json
from pathlib import Path
import re
import sys
import zipfile

output = Path(sys.argv[1])
tag = sys.argv[2] if len(sys.argv)>2 else ''
if tag and not re.fullmatch(r'libmpv-koukei-v\d+\.\d+\.\d+',tag): raise RuntimeError('Invalid versioned runtime tag')
manifest_path = output/'build-manifest.json'
manifest = json.loads(manifest_path.read_text())
with (output/'runtime/libmpv-2.dll').open('rb') as binary:
    dll_digest = hashlib.file_digest(binary,'sha256').hexdigest()
for mode in ('idle-output','d3d11-warp'):
    report = json.loads((output/('verification-'+mode+'.json')).read_text())
    if report.get('passed') is not True or report.get('mode') != mode or report.get('dll_sha256') != dll_digest or report.get('extension_abi') != 1:
        raise RuntimeError('Missing or mismatched Windows verification: '+mode)
manifest['validation']['windows_runtime'] = True
manifest['validation']['d3d11_owned_references'] = True
manifest_path.write_text(json.dumps(manifest,indent=2)+'\n')
archive = output/'koukei-libmpv-win-x64.zip'
with zipfile.ZipFile(archive,'w',zipfile.ZIP_DEFLATED) as package:
    for name in ('runtime','symbols','licenses'):
        for path in (output/name).rglob('*'):
            if path.is_file(): package.write(path,path.relative_to(output))
    for name in ('build-manifest.json','sources.lock.json','cargo-source-lock.json','koukei-abi-v1.patch'): package.write(output/name,name)
    for report in output.glob('verification-*.json'): package.write(report,report.name)
with archive.open('rb') as source:
    digest = hashlib.file_digest(source, 'sha256').hexdigest()
(output/(archive.name+'.sha256')).write_text(digest+'  '+archive.name+'\n')
if tag:
    base = 'https://github.com/AliceClock/Koukei/releases/download/'+tag+'/'
    release = {'schema':1,'status':'validated','extensionAbi':1,'mpvCommit':manifest['mpv_commit'],
        'url':base+archive.name,'sha256':digest,'sourceUrl':base+'corresponding-source.tar.gz',
        'manifestSha256':hashlib.sha256(manifest_path.read_bytes()).hexdigest(),'files':manifest['files']}
    (output/'runtime-release.json').write_text(json.dumps(release,indent=2)+'\n')
