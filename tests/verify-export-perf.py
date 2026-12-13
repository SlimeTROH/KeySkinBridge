"""Benchmark a many-frame note skin with an external judge pack, compare V assets.
Usage: python tests/verify-export-perf.py old.exe new.exe
"""
import hashlib
import runpy
from pathlib import Path
from statistics import median
import subprocess
import sys
import tempfile
import time
from zipfile import ZipFile, ZIP_DEFLATED

helpers = runpy.run_path(str(Path(__file__).with_name('verify-osu.py')))
executables = [Path(exe).resolve() for exe in sys.argv[1:3]]
assert len(executables) == 2
with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    skin = root/'source.osk'
    judge = root/'judges.osk'
    helpers['build_synthetic_osu_skin'](skin)
    helpers['build_synthetic_osu_skin'](judge,keys_list=(4,))
    with ZipFile(skin,'a',ZIP_DEFLATED) as z:
        for i in range(96):
            z.writestr(f'mania-note1-{i}.png', helpers['png_bytes'](512,256,(125,i+60,240,255)))
    with ZipFile(judge,'a',ZIP_DEFLATED) as z:
        for i in range(2000):
            z.writestr(f'extras/{i}.txt',str(i))
    def convert(index, serial):
        dst = root/f'out-{serial}'
        cmd = [str(executables[index]),'--convert','--to','v','--osu-judge-source',str(judge),
               '--out',str(dst),str(skin)]
        start = time.perf_counter()
        subprocess.run(cmd,check=True,capture_output=True,timeout=120)
        elapsed = time.perf_counter()-start
        packs = sorted(dst.glob('*.msp'))
        assert len(packs) == 8
        assets = {}
        for pack in packs:
            with ZipFile(pack) as z:
                assert 'kb_osu_j1.png' in z.namelist()
                for name in z.namelist():
                    if name.endswith('.lua'): continue
                    assets[(pack.name,name)] = hashlib.sha256(z.read(name)).digest()
        return elapsed,assets

    times = [[],[]]
    ref = None
    for serial,index in enumerate([0,1,1,0,0,1]):
        elapsed,assets = convert(index,serial)
        if ref is None: ref = assets
        assert assets == ref, "non-script result changed"
        times[index].append(elapsed)
    for idx,series in enumerate(times):
        print(executables[idx].name, 'seconds', [round(t,3) for t in series], 'median', round(median(series),3))
    print('8 output packs,',len(ref),'non-Lua entries identical')
