"""Vendor the pinned Rust graph and record every Cargo.lock checksum."""
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tomllib
from source_archive import vendor_config

work = Path(sys.argv[1]).resolve()
source = work/'sources/subrandr'
lock_path = source/'Cargo.lock'
if not lock_path.exists(): raise RuntimeError('The pinned subrandr source must include Cargo.lock')
before = hashlib.sha256(lock_path.read_bytes()).hexdigest()
subprocess.run([str(work/'build/exec'),'LD_PRELOAD=','cargo','vendor','--locked','--manifest-path',str(source/'Cargo.toml'),str(work/'sources/subrandr-vendor')],check=True)
(source/'.cargo').mkdir(exist_ok=True)
target = source/'.cargo/config.toml'
target.write_text(vendor_config(source))
value = {'cargo_lock_sha256':before,'packages':tomllib.loads(lock_path.read_text())['package']}
(work/'cargo-source-lock.json').write_text(json.dumps(value,indent=2)+'\n')
