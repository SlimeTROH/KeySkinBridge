"""Regression: a Percy body may own the visible cap even with a solid tail mask."""
from pathlib import Path
import re
import runpy
import struct
import tempfile
from zipfile import ZipFile
import zlib

here = Path(__file__).resolve().parent
helpers = runpy.run_path(str(here / 'verify-osu.py'))
msg = runpy.run_path(str(here / 'verify-runtime.py'))['message']
png = helpers['png_bytes']
rgba = helpers['png_rgba_at']
size = helpers['png_size']


def body():
    # A tapered end followed by a constant width strip and side margins.
    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data))
    rows = []
    for y in range(3000):
        w = min(14, max(0, y - 39))
        rows.append(b'\0' + bytes(4 * (16-w)) + bytes((190, 220, 255, 190)) * (2*w) + bytes(4 * (16-w)))
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>2I5B', 32, 3000, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(b''.join(rows))) + chunk(b'IEND', b''))


def check_tip(b, upside):
    w,h = size(b)
    y = h*3//4 if upside else h//4
    assert rgba(b,w//2,y)[3] > 150
    assert rgba(b,w//2,h-1-y)[3] == 0
    assert rgba(b,w//4,h-4 if upside else 3)[3] == 0
    assert rgba(b,w//4,h//2+4 if upside else h//2-5)[3] > 140


with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp)
    src = root/'caps.osk'
    with ZipFile(src,'w') as z:
        lines = ['[General]', 'Name: Caps', 'Version: 2.5']
        for k, upside in [(4,0),(6,1)]:
            lines.extend(['[Mania]',f'Keys: {k}',f'UpsideDown: {upside}','Colour1: 10,20,30'])
            for i in range(k):
                lines.extend([f'NoteImage{i}: tap',f'NoteImage{i}L: shaped'])
            lines += ['NoteImage0T: match','NoteImage1T: art','NoteImage2T: match',
                      'NoteImage3T: transparent']
            if k==6:
                lines += ['NoteImage4T: shadow']  # Lane 6 has no tail resource.
        z.writestr('skin.ini','\r\n'.join(lines))
        z.writestr('shaped.png',body())
        z.writestr('tap.png',png(32,12,(255,90,60,255)))
        z.writestr('match.png',png(32,12,(10,20,30,255)))
        z.writestr('art.png',png(32,12,(240,70,0,255),top_rgba=(0,0,0,255)))
        z.writestr('transparent.png',png(1,1,(0,0,0,0)))
        z.writestr('shadow.png',png(32,12,(0,0,0,255),top_rgba=(0,0,0,100)))
    for cut in (0,60):
        out = root/str(cut)
        code,log,err = helpers['run_cli']('--convert','--to','both','--ln-cut',str(cut),'--out',str(out),str(src))
        assert code == 0,(log,err)
        with ZipFile(next(out.glob('*.msz'))) as old:
            for k in (4,6):
                expected = [1,4] if k == 4 else [1,4,6]
                mui = old.read(f'script-key-{k}K.mui').decode('utf8')
                assert [int(n) for n in re.findall(r'# KeyBridge-CapJoin: (\d+)',mui)] == expected
                for i in expected:
                    tail = re.search(rf'note-{i}\s+[\s\S]*?tex3=(\S+)',mui)[1]
                    check_tip(old.read(tail),k==6)
                with ZipFile(next(out.glob(f'* - {k}K.msp'))) as pack:
                    lua = pack.read('key-skin.lua').decode('utf8')
                    assert lua.count('capJoin=true') == len(expected)
                    assert f'local lnCutPx={cut}\n' in lua.replace('\r\n','\n')
                    lanes = {}
                    for m in map(msg,msg(pack.read('info.asm'))[3]):
                        if m[1] == [1] and m[2] == [6]:
                            idx = msg(m[4][0])[3][0]
                            tex = msg(msg(m[11][0])[1][2])[1][0].decode()
                            lanes[idx] = pack.read(tex)
                    for i in expected:
                        check_tip(lanes[i],k==6)
                    # Real art, an unmatched solid colour and a black alpha pattern survive.
                    assert size(lanes[2]) == size(lanes[3]) == (32,12)
                    assert rgba(lanes[3],16,6) == (10,20,30,255)
                    if k==6: assert rgba(lanes[5],16,2)[3] == 100
print('Percy cap selection, independent artwork, per-lane colour, inversion and LN cut OK')
