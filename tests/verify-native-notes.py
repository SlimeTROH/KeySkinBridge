"""Exercise native note selection, mixed key counts and fallback with generated art."""
from pathlib import Path
import json
import runpy
import subprocess
import sys
import tempfile
import zipfile

helpers = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
exe = Path(sys.argv[1]).resolve()
with tempfile.TemporaryDirectory() as temp:
    root = Path(temp)
    source = root/'source.msz'
    with zipfile.ZipFile(source, 'w') as z:
        z.writestr('cap.png', helpers['png']())
        for k in range(4, 10):
            header = '@unit 720\n' + ('@apply 3d\n@angle 37\n' if k==7 else '')
            kind = 3 if k in (6,8) else 2
            lanes = [f'note-[1-{k}]', '  tex=cap.png', '  tex2=cap.png',
                     '  tex3=cap.png', '  anchor=4', f'  type={kind}', '  size=90,50']
            if k==8:
                lanes.append('  size3=1,0')
            if k==9:
                lanes.append('  part=0,1')
            for lane in range(k):
                x = lane-(k-1)/2
                y = 150 if k==5 and lane==0 else 65
                lanes.extend([f'note-{lane+1}',f'  pos={640+x*(36 if k==7 else 100):g},740',
                              f'  pos2={640+x*100:g},{y}'])
            z.writestr(f'script-key-{k}K.mui',header+'\n'.join(lanes))

    def convert(name,*flags):
        dest = root/name
        subprocess.run([str(exe),'--convert','--out',str(dest),*flags,str(source)],
                       check=True,capture_output=True,timeout=60)
        packs = {}
        for f in dest.glob('*.msp'):
            with zipfile.ZipFile(f) as z:
                info = json.loads(z.read('info.json'))
                lua = z.read('key-skin.lua').decode()
                native = 'PlayNoteKeySkin in charge' in lua
                assert native==(' (V) - ' in f.name)==info['title'].endswith(' · V')
                assert native==('legacyNoteGeometry' not in lua)
                assert not native or 'cameraListener(\'onPreCull\'' not in lua
                packs[info['key']] = (native,z.read('info.asm'),lua)
        assert sorted(packs)==list(range(4,10))
        return packs

    default = convert('default')
    preferred = convert('native','--native-notes')
    thickness = convert('thickness','--native-notes','--thickness','100')
    assert [k for k in sorted(default) if default[k][0]]==[4,6]  # straight only
    for k in (4,6):assert default[k]==preferred[k]
    assert [k for k in sorted(preferred) if preferred[k][0]]==[4,6,7]
    for k in [5,8,9]:
        assert preferred[k]==default[k],k
    assert 'local lanes={[1]=true' in preferred[6][2]
    assert thickness[7][1]!=preferred[7][1]
    print('Native tap, stretched body, tiling, thickness and per-key fallback passed.')
