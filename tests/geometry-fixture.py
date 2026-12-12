"""Create a synthetic 4K fan, no third-party artwork. Converts it with the supplied EXE."""
import importlib.util
import json
import subprocess
import sys
import zipfile
from pathlib import Path

def build(exe,out):
    spec=importlib.util.spec_from_file_location('runtimecheck',Path(__file__).with_name('verify-runtime.py'))
    runtime=importlib.util.module_from_spec(spec)
    spec.loader.exec_module(runtime)
    out.mkdir(exist_ok=True,parents=True)
    fixture=out/'fan.msz'
    with zipfile.ZipFile(fixture,'w') as z:
        z.writestr('info.png',runtime.png())
        z.writestr('preview.json',json.dumps({'title':'KeyBridge Geometry Check','cover':'info.png'}))
        script=['@unit 720','note-[1-4]','  type=2','  toggle=1','  anchor=4','  tex=info.png','  tex2=info.png','  tex3=info.png','  size=15,15','  size2=64,64','  pos=50%,80%']
        for i,(x,y) in enumerate(((10,40),(35,15),(65,15),(90,40)),1):
            script.extend(['note-'+str(i),'  pos2=%d%%,%d%%'%(x,y),'  type2='+str((i-1)%3)])
        z.writestr('script-key-4K.mui','\n'.join(script))
    subprocess.run([str(exe.resolve()),'--convert','--out',str(out),str(fixture)],check=True)
    return runtime
if __name__=='__main__':
    destination=Path(sys.argv[2])
    runtime=build(Path(sys.argv[1]),destination)
    if len(sys.argv)>3:
        archive=max(destination.glob('KeyBridge Geometry Check*.msp'),key=lambda p:p.stat().st_mtime_ns)
        with zipfile.ZipFile(archive) as z:
            lua=z.read('key-skin.lua').decode()
        harness=Path(__file__).with_name('verify-lanes.lua').read_text()
        runtime.run_lua(Path(sys.argv[3]).resolve(),harness+'\n'+lua+'\nverifyPaths()')
        runtime.run_lua(Path(sys.argv[3]).resolve(),harness+'\n'+lua+'\nverifyPool()')
        print('72 fan cases (four lanes, six scroll positions, three aspects); endpoints, visible sprite sizes, pre-spawn and clipped holds passed in Lua VM.')
        start=lua.index('-- NoteSpritePart3 (4.3.7)')
        end=lua.index('\n-- Legacy input flags belong to each lane.',start)
        hooks=lua[:lua.index('-- Malody 4 type 3')]
        quad=hooks+lua[start:end]
        harness=Path(__file__).with_name('verify-hold-quads.lua').read_text(encoding='utf-8')
        runtime.run_lua(Path(sys.argv[3]).resolve(),harness+'\n'+quad+'\nverifyHoldQuads()')
        print('Stretched-body axes, homogeneous UVs, clipping, sorting, visibility, pooling and cleanup passed in Lua VM.')
