"""Check the legacy note factory branches in a generated MSP, then exercise
chord-head substitution and the Scale3 body in a Lua VM. No game art needed.
Usage: python tests/verify-note-renderer.py EXE WORK_DIRECTORY xlua.dll
"""
import io
import pathlib
import re
import runpy
import struct
import subprocess
import sys
import zipfile
import zlib
from PIL import Image

tests=pathlib.Path(__file__).resolve().parent
util=runpy.run_path(str(tests/'verify-runtime.py'))
read=util['message']

def bitmap(color,width=16,height=24):
    def chunk(k,b):
        return struct.pack('>I',len(b))+k+b+struct.pack('>I',zlib.crc32(k+b))
    header=struct.pack('>2I5B',width,height,8,6,0,0,0)
    return b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',header)+chunk(b'IDAT',zlib.compress((b'\0'+bytes(color)*width)*height))+chunk(b'IEND',b'')

def main():
    exe,target,dll=map(lambda x:pathlib.Path(x).resolve(),sys.argv[1:4])
    target.mkdir(exist_ok=True,parents=True)
    msz=target/'note-factory.msz'
    with zipfile.ZipFile(msz,'w') as z:
        for i,name in enumerate(['tap','body','tail','alternate','holdhead']):
            z.writestr(name+'.png',bitmap([90,30*i,100,255],32 if name=='holdhead' else 16))
        z.writestr('script-key-6K.mui','''@unit 720
note-[1-6]
  anchor=4
  size=122,55
  pos=50%-305$122,720
  pos2=50%-305$122,70
  tex2=body.png
note-[1,2,3,4,6]
  tex=tap.png
note-[2,3,4,5]
  tex5=holdhead.png
  tex4=alternate.png
note-1
  type=1
  toggle=1+2
  tex3=tail.png
note-2
  type=2
  toggle=1+2
  color=#80FF00
  tex3=tail.png
  size=0,48
  part=3px,17px
note-3
  type=3
  toggle=1
  color=#80FF00
  part=2px,13px
note-4
  type=1
  part=2px,18px
note-5
  type=2
  toggle=2
note-6
  type=2
  tex2=not-shipped.png
hit-fast
  tex=tap.png
''')
    result=subprocess.run([str(exe),'--convert','--out',str(target),str(msz)],capture_output=True,timeout=50)
    assert result.returncode==0,result.stdout+result.stderr
    z=zipfile.ZipFile(max(target.glob('note-factory*.msp'),key=lambda p:p.stat().st_mtime_ns))
    mods={read(read(m)[3][0])[3][0].decode():read(m) for m in read(z.read('info.asm'))[3]}
    def slots(n):
        return [read(x).get(1,[b''])[0].decode() for x in read(mods[n][11][0])[1]]
    assert 'tap 5' not in mods and 'hold 5' in mods and 'hold 6' not in mods
    assert slots('hold 1')[0]==slots('hold 1')[2]=='hud_clear.png'
    assert slots('hold 4')[0]==slots('hold 4')[2]=='hud_clear.png'
    assert slots('hold 3')[0]==slots('hold 3')[2] and slots('hold 3')[1].startswith('body_')
    assert slots('hold 2')[0]!=slots('hold 2')[2] and slots('hold 5')[0]==slots('hold 5')[2]
    def center(name):
        with Image.open(io.BytesIO(z.read(name))) as picture:
            return picture.convert('RGBA').getpixel((picture.width//2,picture.height//2))
    assert center(slots('tap 2')[0])==(45,0,0,255)
    assert center(slots('hold 2')[1])==(45,30,0,255)
    assert center(slots('hold 3')[1])==(90,30,100,255)
    lua=z.read('key-skin.lua').decode()
    assert '[1]={1,16,24,0,1,false,false}' in lua and '[2]={2,16,24,3,17,false,false}' in lua
    assert '[3]={3,122,16,24,24}' in lua and '[4]={1,16,24,2,18,false,false}' in lua
    sizes=next(line for line in lua.splitlines() if 'local paths=' in line)
    caps=[list(map(float, vector.split(','))) for vector in re.findall(r'\{([\d.,-]+)\}',sizes)]
    expected=[64/1280,48/720,64/1280,48/720,0,0], [32/1280,48/720,32/1280,48/720,0,0]
    for size in expected:
        assert any(len(cap)==6 and all(abs(a-b)<1e-8 for a,b in zip(cap,size)) for cap in caps), sizes
    util['run_lua'](dll,(tests/'verify-note-renderer.lua').read_text()+'\n'+lua+'\nVerify(buildStrips)')
    print('Type 1/2/3, note colors, chord heads, held-head modes, hit visibility, callbacks and pool reuse passed.')

if __name__=='__main__': main()
