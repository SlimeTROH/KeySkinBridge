"""Exercise pixel pivots, parent space, animated skew and native video payloads."""
import argparse
import math
import runpy
import struct
import subprocess
import tempfile
import zipfile
import zlib
from pathlib import Path


runtime = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
message = runtime['message']


def png(red, blue):
    def chunk(tag, data):
        return struct.pack('>I', len(data)) + tag + data + struct.pack('>I', zlib.crc32(tag + data))
    row = b'\0' + bytes([red, 0, blue, 255]) * 8
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>2I5B', 8, 8, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(row * 8)) + chunk(b'IEND', b''))


def avi():
    """One 2×2 RGB frame, uncompressed Windows AVI."""
    def chunk(tag, data):
        return tag + struct.pack('<I', len(data)) + data + b'\0' * (len(data) % 2)
    header = struct.pack('<14I', 1000000, 16, 0, 0, 1, 0, 1, 16, 2, 2, 0, 0, 0, 0)
    stream = struct.pack('<4s4sIHH8I4h', b'vids', b'DIB ', 0, 0, 0, 0, 1, 1, 0, 1, 16, 0xffffffff, 0, 0, 0, 2, 2)
    bitmap = struct.pack('<IiiHHIIiiII', 40, 2, 2, 1, 24, 0, 16, 0, 0, 0, 0)
    strl = chunk(b'LIST', b'strl' + chunk(b'strh', stream) + chunk(b'strf', bitmap))
    hdrl = chunk(b'LIST', b'hdrl' + chunk(b'avih', header) + strl)
    return chunk(b'RIFF', b'AVI ' + hdrl + chunk(b'LIST', b'movi' + chunk(b'00db', bytes(16))))


def check(exe, root, dll=None):
    src = root / 'generic.msz'
    media = avi()
    with zipfile.ZipFile(src, 'w') as z:
        z.writestr('img.png', png(255, 0))
        z.writestr('a-3.png', png(255, 0))
        z.writestr('a-4.png', png(0, 255))
        z.writestr('media/example.avi', media)
        z.writestr('script-key-4K.mui', '''@unit 720
_parent
  tex=img.png
  size=160,80
  pos=320,240
  anchor=2.9,2.1
_child
  parent=_parent
  tex=img.png
  pos=75%,50%
  anchor=6
_natural
  tex=img.png
  pos=800,400
  anchor=4
_attached
  parent=_natural
  tex=img.png
  pos=3,6
  anchor=6
_skew
  type=3
  frame=a/3-4
  skew=20,0
_video
  type=6
  file=media/example.avi
  toggle=3
  size=320,180
  pos=320,240
_once
  type=6
  file=media/example.avi
_rotated
  tex=img.png
  size=120,80
  anchor=4
  pos=600,400
  rotate=90
  zindex=4
  motion=turn
:turn
  n=r,f=90,to=180,t=(100,200)
_front
  tex=img.png
  parent=_rotated
  pos=100%,50%
  anchor=4
  rotate=30
  zindex=99
_back
  tex=img.png
  parent=_rotated
  pos=0,0
  zindex=-20
_sibling
  tex=img.png
  zindex=4
_fade_root
  tex=img.png
  opacity=40
  motion=root_visible
:root_visible
  n=hide,t=(40,40)
  n=show,t=(50,50)
_fade_mid
  type=3
  frame=a/3-4
  parent=_fade_root
  opacity=50
  show=0
  motion=middle_visible
:middle_visible
  n=f,f=50,to=0,t=(0,10)
  n=hide,t=(20,20)
  n=show,t=(30,30)
_fade_leaf
  tex=img.png
  parent=_fade_mid
  opacity=30
_fade_tip
  tex=img.png
  parent=_fade_leaf
_laterchild
  tex=img.png
  parent=_later
  pos=7,9
_later
  tex=img.png
  pos=350,200
+unused
_template
  tex=img.png
+__def_group
_returned
  tex=img.png
''')
        # Ignored entries must not prevent conversion of the skin. Each old
        # package used to reject even an unreferenced file above 96 MiB.
        entry = zipfile.ZipInfo('unused.bin')
        entry.compress_type = zipfile.ZIP_DEFLATED
        with z.open(entry, 'w') as unused:
            block = bytes(1 << 20)
            for _ in range(97):
                unused.write(block)
    p = subprocess.run([str(exe), '--convert', '--out', str(root), str(src)], capture_output=True)
    assert p.returncode == 0, (p.stdout, p.stderr)
    with zipfile.ZipFile(next(root.glob('*.msp'))) as z:
        model = message(z.read('info.asm'))
        modules = {message(m[3][0])[3][0].decode(): m for m in map(message, model[3])}
        def xy(name, expected):
            data = message(modules[name][6][0])
            actual = (data[4][0]*12.8, data[5][0]*7.2)
            assert all(math.isclose(a, b, abs_tol=.001) for a, b in zip(actual, expected)), (name, actual, expected)
        xy('_parent', (280, 220))
        xy('_child', (400, 260))
        xy('_attached', (799, 402))
        xy('_front',(600,340))
        xy('_back',(560,460))
        xy('_laterchild',(7,9))
        assert '_template' not in modules and '_returned' in modules
        def layout(n): return message(modules[n][6][0])
        assert layout('_front')[3][0] % (1<<32)==(-120) % (1<<32)
        subtree=['_back','_rotated','_front','_sibling']
        assert [layout(n)[7][0] for n in subtree]==[1]*4
        orders=[layout(n).get(8,[0])[0] for n in subtree]
        assert orders==sorted(set(orders)),orders
        lua=z.read('key-skin.lua').decode()
        assert "{'_front','_rotated'," in lua and "{'_back','_rotated'," in lua
        assert "{'_laterchild','_later'," not in lua
        assert layout('_fade_mid')[6] == [50]
        if dll:
            motion = lua[lua.index('-- The MSZ supplies only numeric values'):lua.index('-- Keep the original V paint order.')]
            links = lua[lua.index('-- Keep the original V paint order.'):]
            mock = Path(__file__).with_name('verify-parents.lua').read_text(encoding='utf-8')
            runtime['run_lua'](dll, mock+'\n'+motion+links+'\nverifyParents()')
        seq = message(modules['_skew'][7][0])
        assert seq[3] == [2] and seq[5] == [1] and seq[12] == [3], seq
        a, b = (z.read((seq[11][0]+str(i).encode()+b'.png').decode()) for i in (3, 4))
        assert seq[11][0].startswith(b'skew_') and a != b and struct.unpack_from('>I', a, 16)[0] > 8
        for name, repeat in (('_video', 1), ('_once', 0)):
            m = modules[name]
            image = message(m[7][0])
            assert m[2] == [5005] and image[4] == [100] and image.get(5, [0]) == [repeat]
            assert z.read(image[1][0].decode()) == media
        assert len([n for n in z.namelist() if n.endswith('.avi')]) == 1
    print('OK: pixel anchors, parent rotations and sibling order, multiframe skew and video')
    if dll:
        print('Parent motion, scale, opacity, retry, reinitialization and cleanup passed in xLua.')


if __name__ == '__main__':
    cli = argparse.ArgumentParser()
    cli.add_argument('exe', type=Path)
    cli.add_argument('xlua', type=Path, nargs='?')
    args = cli.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        check(args.exe.resolve(), Path(tmp), args.xlua.resolve() if args.xlua else None)
