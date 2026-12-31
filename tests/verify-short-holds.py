"""Build independent thin/thick lane fixtures, then measure the exported geometry in xLua.
Usage: python tests/verify-short-holds.py EXE xlua.dll
"""
from pathlib import Path
import re
import runpy
import struct
import subprocess
import sys
import tempfile
import zipfile
import zlib

here = Path(__file__).resolve().parent
exe, dll = (Path(t).resolve() for t in sys.argv[1:3])
lua = runpy.run_path(str(here / 'verify-runtime.py'))['run_lua']
harness = (here/'verify-lanes.lua').read_text(encoding='utf8').split('function verifyPaths()')[0]


def art(ink, margin=0):
    # PNG with alpha padding and near-transparent glow. Only the middle counts.
    def chunk(k, b):
        return struct.pack('>I',len(b))+k+b+struct.pack('>I',zlib.crc32(k+b))
    w, h = 40, 100
    data = b''.join(b'\0'+bytes([50,225,140,255 if margin<=y<margin+ink else 2])*w for y in range(h))
    return (b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>IIBBBBB',w,h,8,6,0,0,0))
            +chunk(b'IDAT',zlib.compress(data))+chunk(b'IEND',b''))


def export(src, out, cut, *options):
    cmd=[exe,'--convert','--to','v' if src.suffix=='.msz' else 'lncut',
         '--ln-cut',str(cut),'--out',out,*options,src]
    proc=subprocess.run(cmd,capture_output=True)
    assert proc.returncode==0, (proc.stdout+proc.stderr).decode('utf8','replace')
    pack,=out.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        script=z.read("key-skin.lua").decode('utf8').replace('\r\n','\n')
    lua(dll,script)
    return pack,script


def verify_geometry(script, cut):
    start=script.index('-- Each lane has independent')
    body=script[start:script.index('\nend\n',start)+5]
    test=r"""
local function cameraListener(k,fn,add) CS.UnityEngine.Camera[k]=add and fn or nil end
body.renderer.enabled=true
view.ces=true
local notePool
local function near(a,b) assert(math.abs(a-b)<.001,string.format('%.7f != %.7f',a,b)) end
""" + body + r"""
Init()
local function check(index,span,minimum)
    local t=.23
    local stop=t+span/640
    note.anchorMin.x=(index-1)/4
    note.offsetMin.y=t*travel;note.offsetMax.y=stop*travel
    CS.UnityEngine.Camera.onPreCull(camera)
    local h,e,map,visible=legacyNoteGeometry(0,note)
    assert(h and e and visible)
    near(h[2],80+t*640)
    local amount=CUT==0 and span or math.max(minimum,span-CUT)
    near(e[2]-h[2],amount)
    assert((e[3]>0)==(amount>0),'wrong tail visibility')
    near(body.rect.height,amount)
end
for _,length in ipairs({4,24,30,31,59,60,61,89,90,91,100,240,320,470}) do
    check(1,length,30)
    check(2,length,0)
    check(3,length,25)
    check(4,length,26)
end
-- One pooled view changing lanes and the remaining length of a held note.
for _,length in ipairs({230,120,90,45,20,1,1,70,275}) do check(1,length,30) end
OnRetry()
check(2,12,0)
check(1,12,30)
OnFinish()
"""
    lua(dll,harness+test.replace('CUT',str(cut)))


with tempfile.TemporaryDirectory() as t:
    d=Path(t)
    src=d/'arbitrary.msz'
    def make(src, center):
        with zipfile.ZipFile(src,'w') as z:
            z.writestr('top.png',art(10,45))
            z.writestr('tap.png',art(40,30))
            z.writestr('thin.png',art(10,45))
            z.writestr('half.png',art(20,40))
            z.writestr('under.png',art(19,40))
            z.writestr('body.png',art(100))
            lines=['@unit 720']
            for i,h in enumerate(['thin','tap','half','under'],1):
                x=center+(i-2.5)*120
                lines.extend([f'note-{i}', '  type=2', '  tex=tap.png','  tex2=body.png',
                              '  tex3=top.png', f'  tex5={h}.png', '  size=120,100','  anchor=4',
                              f'  pos={x:g},720',f'  pos2={x:g},80'])
            z.writestr('script-key-4K.mui','\n'.join(lines))
    # Off-centre paths require legacy geometry. A regular centred skin
    # automatically uses the native path even without --native-notes.
    make(src, 620)
    for cut in (0,60,110,300):
        pack,script=export(src,d/str(cut),cut)
        limits = re.search(r'local shortHolds=(.*)',script)[1]
        floors={int(k):(float(a),float(b)) for k,a,b in re.findall(r'\[(\d+)\]=\{([\d.]+),([\d.]+),',limits)}
        assert floors=={1:(30,30),3:(25,25),4:(26,26)},limits
        verify_geometry(script,cut)
    adjusted,reused=export(pack,d/'adjusted',60)
    verify_geometry(reused,60)
    make(src,640)
    _,native=export(src,d/'native',60)
    _,forced=export(src,d/'forced',60,'--native-notes')
    assert native==forced
    assert 'installKeyBridgeLnCut' in native
    limits=re.search(r'local shortHolds=(.*)',native)[1]
    assert '[1]=' in limits and '[2]=' not in limits and '[3]=' in limits,limits
    # Measured size is visual only: test the actual Lua projection with
    # asymmetric tap padding, varying cap heights, and both scroll directions.
    source=(here.parent/'src/LanePaths.lua').read_text(encoding='utf8')
    guard=source[source.index('    local paths='):source.index('    local function setup()')]
    guard=guard.replace('GEOMETRY_PATHS','{.2,.05,.4,1.05,.2,.14,.1,.07,0,0},{.3,1,.3,0,.2,.14,.1,.07,0,0}')
    guard=guard.replace('local shortHolds={}', 'local shortHolds={[1]={33,17,-.0625,.39,-.05,.05,-.05,.07},[2]={33,17,-.39,.0625,-.05,.05,-.07,.05}}')
    run=guard.replace('LN_CUT_PX','60').replace('SOURCE_WIDTH','1280')
    for angle in ('false','30','40'):
        lua(dll,run.replace('SOURCE_PLANE',angle)+r"""
local function project(y) return .5+(vertical*y-.5)/(1+depth*y) end
for lane,p in ipairs(paths) do
    local sign=lane==1 and 1 or -1
    for i=0,88 do
        local t=i/100
        local y=p[2]+(p[4]-p[2])*t
        local h=p[6]+(p[8]-p[6])*t
        local span=minimumSpan(p,t)
        local tailH=p[6]+(p[8]-p[6])*(t+span)
        local tap=math.abs(project(y+sign*.39*h)-project(y-sign*.0625*h))
        local hold=math.abs(project(y+sign*(span+.07*tailH))-project(y-sign*.05*h))
        assert(hold>=tap-1e-8 and hold<tap+.004, 'thin or oversized projected hold')
    end
end
""")
    print('Thin/half/thick caps, cut 0/60/110/300, short and held spans, projection, reverse scroll, lane reuse and native selection OK')
