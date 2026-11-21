"""Package DLL closure, source, licenses, symbols and a machine-readable manifest."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import shutil
import subprocess
import tarfile
import zipfile
from source_archive import package_source

HERE = Path(__file__).resolve().parent
SYSTEM = set('advapi32 avrt bcrypt bcryptprimitives cfgmgr32 comctl32 comdlg32 crypt32 cryptbase d2d1 d3d11 d3d12 dcomp dwrite dwmapi dxcore dxgi dxva2 gdi32 hid imm32 kernel32 mf mfplat mfuuid msvcrt ntdll normaliz ole32 oleaut32 powrprof propsys psapi rpcrt4 secur32 setupapi shcore shell32 shlwapi ucrtbase user32 userenv uxtheme version winhttp wininet winmm winspool wintrust wldap32 ws2_32 wtsapi32'.split())

def sha(path):
    with path.open('rb') as source:
        return hashlib.file_digest(source, 'sha256').hexdigest()
def command(*args): return subprocess.check_output(args, text=True)
def system(name):
    stem = Path(name).stem.lower()
    return stem in SYSTEM or stem in {'avicap32','iphlpapi','opengl32'} or stem.startswith(('api-ms-win-','ext-ms-win-'))

def submodules(source, work):
    # Some recipes intentionally replace gitlinks with a separately locked
    # library via symlink. `git submodule status` rejects those valid layouts.
    entries = []
    for line in command('git','-C',str(source),'ls-tree','-r','HEAD').splitlines():
        match = re.fullmatch(r'160000 commit ([0-9a-f]+)\t(.+)',line)
        if not match: continue
        commit,path = match.groups(); target = source/path
        entry = {'path':path,'gitlink':commit,'state':'not-initialized'}
        if target.is_symlink():
            replacement = target.resolve()
            entry.update(state='external-locked-source',replacement=replacement.relative_to(work).as_posix())
            entry['built'] = command('git','-C',str(replacement),'rev-parse','HEAD').strip()
        elif (target/'.git').exists():
            subprocess.run(['git','-C',str(target),'merge-base','--is-ancestor',commit,'HEAD'],check=True)
            entry.update(state='initialized',built=command('git','-C',str(target),'rev-parse','HEAD').strip())
        entries.append(entry)
    return entries

def package(work, output):
    lock = json.loads((HERE/'sources.lock.json').read_text())
    cargo_lock = json.loads((work/'cargo-source-lock.json').read_text())
    if sha(work/'sources/subrandr/Cargo.lock') != cargo_lock['cargo_lock_sha256']: raise RuntimeError('Cargo.lock changed during the build')
    runtime = output/'runtime'; runtime.mkdir(parents=True, exist_ok=True)
    symbols = output/'symbols'; symbols.mkdir(exist_ok=True)
    licenses = output/'licenses'; licenses.mkdir(exist_ok=True)
    readobj = str(work/'clang_root/bin/llvm-readobj')
    candidates = {p.name.lower():p for directory in ('sysroot','build') for p in (work/directory).rglob('*.dll')}
    root = work/'build/koukei-runtime/libmpv-2.dll'
    if not root.exists(): raise RuntimeError('libmpv-only target produced no DLL')
    pending = [root]
    vulkan = candidates.get('vulkan-1.dll')
    if vulkan is None: raise RuntimeError('Vulkan loader DLL is missing')
    pending.append(vulkan)
    imports = {}
    while pending:
        binary = pending.pop()
        if binary.name.lower() in imports: continue
        names = re.findall(r'\bName: (\S+\.dll)', command(readobj,'--coff-imports',str(binary)), re.I)
        imports[binary.name.lower()] = names
        shutil.copy2(binary, runtime/binary.name)
        for name in names:
            if system(name): continue
            dependency = candidates.get(name.lower())
            if dependency is None: raise RuntimeError('Unresolved non-system import: '+name)
            pending.append(dependency)
    exports = command(readobj,'--coff-exports',str(root))
    for name in ('mpv_koukei_runtime_api_version','mpv_koukei_acquire_display_swapchain'):
        if name not in exports: raise RuntimeError('Missing Koukei ABI export: '+name)
    for path in (work/'build').rglob('*.pdb'):
        shutil.copy2(path, symbols/(path.parent.name+'-'+path.name))
    for path in (work/'build').rglob('*.debug'):
        shutil.copy2(path, symbols/(path.parent.name+'-'+path.name))
    if not any(symbols.iterdir()): raise RuntimeError('Native build produced no symbol files')
    commits = []
    for item in lock['sources']:
        if item['name'] in lock['excluded_gpl_dependencies']: continue
        source = work/'sources'/item['name']
        if not source.exists() or not any(source.iterdir()): continue # Unbuilt ExternalProject placeholders.
        if 'commit' in item:
            subprocess.run(['git','-C',str(source),'merge-base','--is-ancestor',item['commit'],'HEAD'], check=True)
            commits.append({'name':item['name'],'locked':item['commit'],'built':command('git','-C',str(source),'rev-parse','HEAD').strip(),
                'submodules':submodules(source,work)})
        for path in source.rglob('*'):
            if path.is_file() and path.name.upper().startswith(('COPYING','LICENSE','LICENCE','COPYRIGHT','NOTICE')) and '.git' not in path.parts:
                target = licenses/item['name']/path.relative_to(source)
                target.parent.mkdir(parents=True, exist_ok=True); shutil.copy2(path,target)
    manifest = {'schema':1,'extension_abi':1,'architecture':'x86-64','gpl':False,'container':lock['container'],
        'recipe_commit':lock['recipe'],'mpv_commit':lock['mpv'],'patch_sha256':sha(HERE/'koukei-abi-v1.patch'),
        'imports':imports,'sources':commits,'files':{p.relative_to(output).as_posix():sha(p) for p in runtime.iterdir()},
        'validation':{'exports':True,'dependency_closure':True,'windows_runtime':False,'hardware_acceptance':False},
        'reproducibility':'Not yet compared with a second clean build'}
    (output/'build-manifest.json').write_text(json.dumps(manifest,indent=2)+'\n')
    # Keep configure/build diagnostics alongside the redistributable package.
    with tarfile.open(output/'build-records.tar.gz','w:gz') as records:
        for path in (work/'build').rglob('*'):
            if path.is_file() and (path.name.endswith(('-out.log','-err.log')) or path.name == 'CMakeCache.txt'):
                records.add(path,arcname=path.relative_to(work).as_posix())
    shutil.copy2(work/'cargo-source-lock.json',output/'cargo-source-lock.json')
    shutil.copy2(HERE/'sources.lock.json',output/'sources.lock.json')
    shutil.copy2(HERE/'koukei-abi-v1.patch',output/'koukei-abi-v1.patch')
    package_source(work, output)
    with zipfile.ZipFile(output/'koukei-libmpv-win-x64.zip','w',zipfile.ZIP_DEFLATED) as archive:
        for directory in (runtime,symbols,licenses):
            for path in directory.rglob('*'):
                if path.is_file(): archive.write(path,path.relative_to(output))
        for name in ('build-manifest.json','sources.lock.json','cargo-source-lock.json','koukei-abi-v1.patch'): archive.write(output/name,name)
    for path in list(output.glob('*.zip'))+list(output.glob('*.tar.gz')):
        if path.stat().st_size >= 2_000_000_000:
            raise RuntimeError('Release asset exceeds the 2 GB upload limit; split corresponding source before publishing: '+path.name)
        (output/(path.name+'.sha256')).write_text(sha(path)+'  '+path.name+'\n')

if __name__ == '__main__':
    parser = argparse.ArgumentParser(); parser.add_argument('work',type=Path); parser.add_argument('output',type=Path)
    args = parser.parse_args(); package(args.work.resolve(),args.output.resolve())
