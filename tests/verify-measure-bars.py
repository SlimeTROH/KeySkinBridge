"""Check actual MSP bar selection and exercise native chart carriers in an xLua API mock."""
import argparse
import runpy
import subprocess
import tempfile
import zipfile
from pathlib import Path


here = Path(__file__).resolve().parent
runtime = runpy.run_path(str(here/'verify-runtime.py'))
message = runtime['message']


def check(pack, requires_bar):
    with zipfile.ZipFile(pack) as z:
        modules = [message(raw) for raw in message(z.read('info.asm'))[3]]
        bars = [m for m in modules if message(m[3][0])[3][0] == b'bar']
        assert len(bars) == int(requires_bar), (pack, len(bars))
        script = z.read('key-skin.lua').decode()
        marker = '-- V creates and pools PlayBarKey'
        assert (marker in script) == requires_bar
        if not requires_bar:
            return None
        bar = bars[0]
        assert bar[1] == [9] and bar[2] == [4600] and 5 not in bar
        image = message(bar[7][0])
        assert image[1][0].decode() in z.namelist() and image[6][0] > 0
        start=script.index(marker)
        return script[start:script.index('\nend\n',start)+len('\nend\n')]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exe', type=Path)
    parser.add_argument('xlua', type=Path)
    parser.add_argument('--musedash', type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        tmp = Path(tmp)
        def convert(src, dest):
            subprocess.run([str(args.exe.resolve()), '--convert', '--out', str(dest), str(src)],
                           capture_output=True, check=True, timeout=90)
            return next(dest.glob('*4K.msp'))
        src = tmp/'bars.msz'
        for name, angle, image, zorder in [('flat',0,True,None),('behind',0,True,6),('perspective',30,True,15),('empty',0,False,None)]:
            with zipfile.ZipFile(src, 'w') as z:
                z.writestr('sprite.png', runtime['png']())
                text = ('@unit 720\n' + ('@apply 3d\n@angle 30\n' if angle else '') +
                        'note-[1-4]\n  tex=sprite.png\n  pos=20%$20%,100%\n  pos2=20%$20%,0\n' +
                        'bar\n  anchor=1\n  pos=80%,75%\n  pos2=25%,10%\n' +
                        '  size=60%,10%\n  size2=40%,20%\n' +
                        ('  zindex='+str(zorder)+'\n' if zorder is not None else '')+
                        ('  tex=sprite.png\n' if image else '  frame=unused/0-0\n')+
                        '_low\n  tex=sprite.png\n  zindex=6\n_mid\n  tex=sprite.png\n  zindex=9\n'+
                        '_high\n  tex=sprite.png\n  zindex=10\n_edge\n  tex=sprite.png\n  zindex=15\n')
                z.writestr('script-key-4K.mui', text)
            pack=convert(src,tmp/name)
            lua=check(pack,image)
            if lua:
                harness = (here/'verify-measure-bars.lua').read_text(encoding='utf-8')
                expected=-1 if zorder is None else -20 if zorder<10 else 20
                runtime['run_lua'](args.xlua.resolve(),harness+'\n'+lua+f'\ncheckBars({angle},{expected})')
                with zipfile.ZipFile(pack) as z: script=z.read('key-skin.lua').decode()
                marker='-- Keep source UI that belongs between the measure and note containers'
                assert (marker in script)==(zorder is not None)
                if zorder is not None:
                    start=script.index(marker)
                    band=script[start:script.index('\nend\n',start)+5]
                    names="'_low','_mid'" if zorder<10 else "'_high'"
                    assert 'local names={'+names+'}' in band
                    harness=(here/'verify-bar-order.lua').read_text(encoding='utf-8')
                    runtime['run_lua'](args.xlua.resolve(),harness+'\n'+band+'\ncheckOrder({'+names+'},'+str(expected//2)+')')
        if args.musedash:
            check(convert(args.musedash,tmp/'real'), True)
    print('Native bar module, missing texture, chart timing, horizontal offset, size, projection, reuse and cleanup passed.')


if __name__ == '__main__':
    main()
