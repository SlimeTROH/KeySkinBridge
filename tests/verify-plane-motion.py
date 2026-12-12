"""Run the converted moving layout and its pointer mapping against an independent camera model."""
import runpy
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

tests=Path(__file__).resolve().parent
runtime=runpy.run_path(str(tests/'verify-runtime.py'))
projection=runpy.run_path(str(tests/'verify-projection.py'))
exe,dll=[Path(s).resolve() for s in sys.argv[1:3]]
with tempfile.TemporaryDirectory() as folder:
    tmp=Path(folder)
    skin=tmp/'moving.msz'
    with zipfile.ZipFile(skin,'w') as z:
        z.writestr('tile.png',runtime['png']())
        z.writestr('script-key-4K.mui','''@unit 720
@apply 3d
@angle 30
_moving
  tex=tile.png
  size=280,140
  pos=550,400
  zindex=7
  motion=travel
:travel
  n=my,f=200,to=850,t=1000
_child
  tex=tile.png
  parent=_moving
  pos=50%,50%
  size=80,60
_static
  tex=tile.png
  pos=50%,50%
  size=180,100
  zindex=8
_hud
  tex=tile.png
  zindex=100
  motion=travel
key-1
  tex=tile.png
  zindex=7
press-1
  tex=tile.png
  zindex=7
''')
    result=subprocess.run([exe,'--convert','--out',tmp,skin],capture_output=True)
    assert result.returncode==0,result.stderr
    with zipfile.ZipFile(next(tmp.glob('*.msp'))) as z:
        mods=projection['modules'](z)
        msg=runtime['message']
        source=lambda n: msg(mods[n][7][0])[1][0].decode()
        assert source('_moving')==source('_child')==source('_hud')
        assert source('_static').startswith('plane_')
        order=lambda n: msg(mods[n][6][0]).get(8,[0])[0]
        assert order('press-1 frame')<order('key-1')<order('_moving')
        lua=z.read('key-skin.lua').decode()
        start=lua.index('-- Project moving source-space graphics')
        script=lua[start:lua.index('\nend\n',start)+5]
        assert "local names={'_moving','_child'}" in script
        assert "{'_child','_moving'," in lua
        harness=tests.joinpath('verify-plane-motion.lua').read_text(encoding='utf-8')
        runtime['run_lua'](dll,harness+'\n'+script+'\nverifyPlane(legacyPlanePointer)')
    print('Animated plane, child and HUD selection, frame changes, rotated clipping, pointer inversion and renderer cleanup passed.')
