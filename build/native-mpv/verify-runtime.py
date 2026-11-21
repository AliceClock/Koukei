"""Windows ABI and owned COM-reference smoke test. No user data is opened."""
import argparse
import ctypes as c
import hashlib
import json
import os
from pathlib import Path
import struct
import tempfile
import time

def check(result):
    if result < 0: raise RuntimeError(f'libmpv error {result}')

def verify(directory, composition, hardware=False):
    if os.name != 'nt': raise RuntimeError('Runtime validation requires Windows')
    dependency_path = os.add_dll_directory(str(directory.resolve()))
    dll = c.CDLL(str((directory/'libmpv-2.dll').resolve()))
    dll.mpv_koukei_runtime_api_version.restype = c.c_uint32
    if dll.mpv_koukei_runtime_api_version() != 1: raise RuntimeError('Koukei ABI v1 is required')
    dll.mpv_create.restype = c.c_void_p
    dll.mpv_initialize.argtypes = [c.c_void_p]
    dll.mpv_terminate_destroy.argtypes = [c.c_void_p]
    dll.mpv_set_option_string.argtypes = [c.c_void_p,c.c_char_p,c.c_char_p]
    dll.mpv_set_property_string.argtypes = [c.c_void_p,c.c_char_p,c.c_char_p]
    dll.mpv_command.argtypes = [c.c_void_p,c.POINTER(c.c_char_p)]
    dll.mpv_koukei_acquire_display_swapchain.argtypes = [c.c_void_p,c.POINTER(c.c_void_p)]
    dll.mpv_wait_event.argtypes = [c.c_void_p,c.c_double]; dll.mpv_wait_event.restype = c.c_void_p
    handle = dll.mpv_create()
    if not handle: raise RuntimeError('mpv_create failed')
    owned = c.c_void_p()
    try:
        if dll.mpv_koukei_acquire_display_swapchain(None,c.byref(owned)) != -4 or owned.value: raise RuntimeError('Invalid argument contract failed')
        if dll.mpv_koukei_acquire_display_swapchain(handle,None) != -4: raise RuntimeError('Null output contract failed')
        if dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(owned)) != -3 or owned.value: raise RuntimeError('Uninitialized contract failed')
        options = {'config':'no','load-scripts':'no','media-controls':'no','idle':'yes','pause':'yes','audio':'no','terminal':'no'}
        if composition: options.update({'vo':'gpu','gpu-api':'d3d11','gpu-context':'d3d11','d3d11-warp':'no' if hardware else 'yes','d3d11-output-mode':'composition','d3d11-composition-size':'640x360','image-display-duration':'inf'})
        else: options['vo'] = 'null'
        for key,value in options.items():
            result = dll.mpv_set_option_string(handle,key.encode(),value.encode())
            if result < 0: raise RuntimeError(f'libmpv option {key}={value}: error {result}')
        check(dll.mpv_initialize(handle))
        check(dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(owned)))
        if owned.value: raise RuntimeError('Idle handle unexpectedly has a swapchain')
        if composition:
            with tempfile.TemporaryDirectory(prefix='koukei-native-') as temporary:
                # Tiny uncompressed BMP exercises the real D3D11 output without ffmpeg.exe.
                width,height = 64,36
                pixels = bytes([48,96,160])*width*height
                bmp = struct.pack('<2sIHHI',b'BM',54+len(pixels),0,0,54)+struct.pack('<IiiHHIIiiII',40,width,height,1,24,0,len(pixels),0,0,0,0)+pixels
                path = Path(temporary)/'frame.bmp'; path.write_bytes(bmp)
                check(dll.mpv_command(handle,(c.c_char_p*4)(b'loadfile',str(path).encode(),b'replace',None)))
                deadline = time.monotonic()+20
                while time.monotonic()<deadline:
                    dll.mpv_wait_event(handle,0.05)
                    check(dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(owned)))
                    if owned.value: break
                if not owned.value: raise RuntimeError('D3D11 output produced no owned swapchain')
                # Multiple queued leases remain independently owned across resize/destroy.
                leases = [owned.value]
                for _ in range(16):
                    lease = c.c_void_p(); check(dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(lease)))
                    if not lease.value: raise RuntimeError('Output disappeared while acquiring leases')
                    leases.append(lease.value)
                check(dll.mpv_set_property_string(handle,b'd3d11-composition-size',b'800x450'))
                # Keep every old lease while the VO is destroyed and recreated.
                check(dll.mpv_command(handle,(c.c_char_p*2)(b'stop',None)))
                deadline = time.monotonic()+10
                while time.monotonic()<deadline:
                    dll.mpv_wait_event(handle,0.05)
                    probe = c.c_void_p()
                    check(dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(probe)))
                    if not probe.value: break
                    table = c.cast(probe,c.POINTER(c.POINTER(c.c_void_p))).contents
                    c.WINFUNCTYPE(c.c_ulong,c.c_void_p)(table[2])(probe)
                else: raise RuntimeError('VO did not release its output after stop')
                check(dll.mpv_command(handle,(c.c_char_p*4)(b'loadfile',str(path).encode(),b'replace',None)))
                deadline = time.monotonic()+20
                while time.monotonic()<deadline:
                    dll.mpv_wait_event(handle,0.05)
                    probe = c.c_void_p()
                    check(dll.mpv_koukei_acquire_display_swapchain(handle,c.byref(probe)))
                    if probe.value:
                        leases.append(probe.value)
                        break
                else: raise RuntimeError('VO rebuild did not produce an output')
                dll.mpv_terminate_destroy(handle); handle = None
                for lease in leases:
                    table = c.cast(lease,c.POINTER(c.POINTER(c.c_void_p))).contents
                    query = c.WINFUNCTYPE(c.c_long,c.c_void_p,c.c_void_p,c.POINTER(c.c_void_p))(table[0])
                    addref = c.WINFUNCTYPE(c.c_ulong,c.c_void_p)(table[1])
                    release = c.WINFUNCTYPE(c.c_ulong,c.c_void_p)(table[2])
                    # Query the live COM vtable after mpv has destroyed its output.
                    iid_unknown = (c.c_ubyte*16).from_buffer_copy(bytes.fromhex('0000000000000000c000000000000046'))
                    queried = c.c_void_p()
                    if query(lease,iid_unknown,c.byref(queried)) < 0 or not queried.value: raise RuntimeError('QueryInterface failed after output destruction')
                    queried_table = c.cast(queried,c.POINTER(c.POINTER(c.c_void_p))).contents
                    c.WINFUNCTYPE(c.c_ulong,c.c_void_p)(queried_table[2])(queried)
                    if addref(lease)<2: raise RuntimeError('Owned reference did not survive destruction')
                    release(lease); release(lease)
    finally:
        if handle: dll.mpv_terminate_destroy(handle)
        dependency_path.close()
    mode = 'd3d11-hardware' if hardware else 'd3d11-warp' if composition else 'idle-output'
    print('Koukei native ABI and '+mode+' validation passed')
    with (directory/'libmpv-2.dll').open('rb') as binary:
        digest = hashlib.file_digest(binary,'sha256').hexdigest()
    return {'schema':1,'passed':True,'mode':mode,'extension_abi':1,'dll_sha256':digest}

if __name__ == '__main__':
    parser = argparse.ArgumentParser(); parser.add_argument('runtime',type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--composition',action='store_true'); mode.add_argument('--hardware',action='store_true')
    parser.add_argument('--report',type=Path)
    args = parser.parse_args(); result = verify(args.runtime,args.composition or args.hardware,args.hardware)
    if args.report: args.report.write_text(json.dumps(result,indent=2)+'\n')
