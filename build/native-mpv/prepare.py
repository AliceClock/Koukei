"""Apply the locked Koukei recipe to a clean pinned winbuild checkout."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import urllib.request

HERE = Path(__file__).resolve().parent

def run(*args, cwd=None):
    subprocess.run(args, cwd=cwd, check=True)

def download(url, path, sha256):
    if path.exists():
        if hashlib.sha256(path.read_bytes()).hexdigest() != sha256: raise RuntimeError('Cached download hash mismatch: '+str(path))
        return
    data = urllib.request.urlopen(url, timeout=120).read()
    if hashlib.sha256(data).hexdigest() != sha256: raise RuntimeError('Download hash mismatch: '+url)
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(data)

def prepare(recipe, build):
    lock = json.loads((HERE/'sources.lock.json').read_text())
    if lock['unresolved']: raise RuntimeError('Source lock is incomplete')
    commit = subprocess.check_output(['git','rev-parse','HEAD'], cwd=recipe, text=True).strip()
    if commit != lock['recipe']: raise RuntimeError('Wrong winbuild recipe commit')
    # Preserve build trees, symbols and applied patches for the source package.
    # Upstream cleanup also assumes a tracking branch, which pinned commits lack.
    cleanup = recipe/'cmake/custom_steps.cmake'
    cleanup_text = cleanup.read_text()
    cleanup_text, count = re.subn(
        r'    ExternalProject_Add_Step\(\$\{_name\} postremovebuild\n.*?\n    \)',
        '''    ExternalProject_Add_Step(${_name} postremovebuild
        DEPENDEES ${_last_step}
        COMMENT "Preserving build evidence for ${_name}"
    )''', cleanup_text, count=1, flags=re.S)
    if count != 1: raise RuntimeError('Upstream cleanup recipe changed')
    cleanup.write_text(cleanup_text)
    for item in lock['sources']:
        path = recipe/item['recipe']
        text = path.read_text()
        if 'git' in item:
            text = re.sub(r'^\s+GIT_TAG\s+[^\n]+\n', '\n', text, flags=re.M)
            text = re.sub(r'(GIT_REPOSITORY\s+[^\n]+)', r'\1\n    GIT_TAG '+item['commit'], text, count=1)
            text = re.sub(r'(GIT_RESET\s+)[0-9a-fA-F]+',r'\g<1>'+item['commit'],text)
            # Reconfiguration may rerun ExternalProject patch steps. Always
            # restore the locked source before applying the recipe patches.
            text = re.sub(r'PATCH_COMMAND\s+([^\n]+)',
                'PATCH_COMMAND bash -c "git am --abort 2>/dev/null || true"\n'
                '        COMMAND git reset --hard '+item['commit']+'\n'
                r'        COMMAND \1', text, count=1) if item['name'] != 'subrandr' else text
        else:
            algorithm = 'sha256' if 'sha256' in item else 'sha512'
            text = re.sub(r'^\s+URL_HASH\s+[^\n]+\n', '\n', text, flags=re.M)
            text = re.sub(r'(\n\s+URL\s+[^\n]+)', r'\1\n    URL_HASH '+algorithm.upper()+'='+item[algorithm], text, count=1)
        path.write_text(text)
    excluded = set(lock['excluded_gpl_dependencies'])
    for name in ('CMakeLists.txt','mpv.cmake','ffmpeg.cmake','libarchive.cmake'):
        path = recipe/'packages'/name
        text = path.read_text()
        for dependency in excluded:
            text = re.sub(r'^\s+'+re.escape(dependency)+r'\s*\n', '\n', text, flags=re.M)
        if name == 'CMakeLists.txt': text = re.sub(r'^\s+mpv-release\s*\n','\n',text,flags=re.M)
        text = text.replace('${ffmpeg_x265}', '').replace('${ffmpeg_davs2}', '').replace('${ffmpeg_davs2_cmd}', '')
        if name == 'ffmpeg.cmake':
            text = text.replace('--enable-gpl', '--disable-gpl\n        --disable-nonfree')
            for feature in ('avisynth','libx264','libx265','libdvdnav','libdvdread','librubberband','libdavs2','openal'):
                text = text.replace('--enable-'+feature, '--disable-'+feature)
            text = re.sub(r'^\s+openal-soft\s*\n', '\n', text, flags=re.M)
        if name == 'libarchive.cmake': text = text.replace('-DENABLE_LZO=ON','-DENABLE_LZO=OFF')
        if name == 'mpv.cmake':
            text = re.sub(r'^\s+openal-soft\s*\n', '\n', text, flags=re.M)
            text = text.replace('-Dlibmpv=true', '-Dlibmpv=true\n        -Dcplayer=false\n        -Dgpl=false')
            text = text.replace('-Dpdf-build=enabled', '-Dpdf-build=disabled')
            for feature in ('dvdnav','rubberband','openal'): text = text.replace('-D'+feature+'=enabled','-D'+feature+'=disabled')
            text = text.replace('UPDATE_COMMAND ""', 'UPDATE_COMMAND ""\n    PATCH_COMMAND git reset --hard '+lock['mpv']+'\n        COMMAND git apply "'+str(HERE/'koukei-abi-v1.patch')+'"', 1)
            # Upstream package steps assume mpv.exe/com/pdf. libmpv never builds them.
            text = text[:text.index('ExternalProject_Add_Step(mpv strip-binary')]
            text += '''
add_custom_target(koukei-libmpv-package
    DEPENDS mpv
    COMMAND ${CMAKE_COMMAND} -E make_directory ${CMAKE_BINARY_DIR}/koukei-runtime
    COMMAND ${CMAKE_COMMAND} -E copy ${CMAKE_CURRENT_BINARY_DIR}/mpv-prefix/src/mpv-build/libmpv-2.dll ${CMAKE_BINARY_DIR}/koukei-runtime/libmpv-2.dll
)
'''
        path.write_text(text)
    # Build the Vulkan loader as a DLL so its non-system import is distributable.
    path = recipe/'packages/vulkan.cmake'
    path.write_text(path.read_text().replace('-DBUILD_SHARED_LIBS=OFF','-DBUILD_SHARED_LIBS=ON'))
    path = recipe/'packages/subrandr.cmake'
    path.write_text(path.read_text().replace('LD_PRELOAD=', 'LD_PRELOAD=\n        CARGO_NET_OFFLINE=true'))
    # Replace the upstream configure-time curl download with verified local bytes.
    helper = lock['cmake_helper']
    target = recipe/'cmake/ExternalProject.locked.cmake'
    download(helper['url'], target, helper['sha256'])
    (recipe/'cmake/download_externalproject.cmake').write_text('''
file(MAKE_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR}/cmake/Modules/ExternalProject)
execute_process(COMMAND unzip -o ${CMAKE_CURRENT_SOURCE_DIR}/cmake/CMake-v3.31.6-Modules-ExternalProject.zip -d ${CMAKE_CURRENT_BINARY_DIR}/cmake/Modules/ExternalProject COMMAND_ERROR_IS_FATAL ANY)
configure_file(${CMAKE_CURRENT_SOURCE_DIR}/cmake/ExternalProject.locked.cmake ${CMAKE_CURRENT_BINARY_DIR}/cmake/Modules/ExternalProject.cmake COPYONLY)
execute_process(COMMAND patch -p1 -i ${CMAKE_CURRENT_SOURCE_DIR}/packages/cmake-0001-ExternalProject-changes.patch WORKING_DIRECTORY ${CMAKE_CURRENT_BINARY_DIR}/cmake COMMAND_ERROR_IS_FATAL ANY)
include(${CMAKE_CURRENT_BINARY_DIR}/cmake/Modules/ExternalProject.cmake)
''')
    # Pin rustup itself and its dated channel. Never run `rustup update`.
    installer = build/'downloads/rustup-init'
    download(lock['rustup']['url'], installer, lock['rustup']['sha256'])
    installer.chmod(0o755)
    rust = lock['rust']
    manifest = build/'downloads/channel-rust-nightly.toml'
    date = rust['toolchain'].removeprefix('nightly-')
    download('https://static.rust-lang.org/dist/'+date+'/channel-rust-nightly.toml', manifest, rust['manifest_sha256'])
    (recipe/'toolchain/rustup.cmake').write_text('''ExternalProject_Add(rustup
    DOWNLOAD_COMMAND "" UPDATE_COMMAND ""
    CONFIGURE_COMMAND ${EXEC} CONF=1 '''+str(installer)+''' -y --default-toolchain '''+rust['toolchain']+''' --target x86_64-pc-windows-gnullvm --no-modify-path --profile minimal
    BUILD_COMMAND "" INSTALL_COMMAND ""
    LOG_CONFIGURE 1)
''')
    # Fail if the locked recipe changes to download another moving URL.
    if '--enable-gpl' in (recipe/'packages/ffmpeg.cmake').read_text(): raise RuntimeError('GPL configuration remains enabled')
    for dependency in excluded:
        if re.search(r'^\s+'+dependency+r'\s*$', (recipe/'packages/CMakeLists.txt').read_text(), re.M): raise RuntimeError('GPL-only dependency remains in package graph')

if __name__ == '__main__':
    parser = argparse.ArgumentParser()
    parser.add_argument('recipe', type=Path); parser.add_argument('build', type=Path)
    args = parser.parse_args(); prepare(args.recipe.resolve(), args.build.resolve())
