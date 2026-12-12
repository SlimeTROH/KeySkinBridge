"""Usage: python tests/verify-motion.py EXE [xlua.dll]. Runs complete conversions; the optional VM uses API mocks."""
import importlib.util
import math
import plistlib
import re
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

spec = importlib.util.spec_from_file_location("bridge_tests",Path(__file__).with_name("verify-runtime.py"))
helper=importlib.util.module_from_spec(spec)
spec.loader.exec_module(helper)
message=helper.message

mui="""@unit 720
_test
  type=2
  color=#ffffff
  size=50,50
  pos=25%,50%
  motion=a
:a
  n=m,f=(100,25%),to=(200,75%),t=(100,+400),r=(r4,17),tr=easeout
  n=w,f=10w,to=20w,t=99,r=999999999
  n=h,f=10,to=20,t=99,r=(9999999999999999,2000)
  n=sx,f=1,to=2
  n=sy,f=2,to=3
  n=s,f=(1,2),to=(2,3)
  n=r,to=90
  n=mx,f=25%,to=75%,t=(20,+240),tr=(.2,.1,.8,.9),r=-1
_visibility
  type=2
  color=#ffffff
  size=50,50
  opacity=80
  motion=b
:b
  n=hide,t=(10,10)
  n=show,t=(70,70)
  n=f,f=100,to=0,t=(30,130)
  n=tint,f=#000000,to=#ff8040,t=(30,130)
"""

def main(exe,dll):
    with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
        tmp=Path(tmp); source=tmp/'motion.msz'
        with zipfile.ZipFile(source,'w') as z:z.writestr('script-key-4K.mui',mui)
        for aspect,width in [('16:9',1280),('4:3',960)]:
            out=tmp/aspect.replace(':','-')
            p=subprocess.run([exe,'--convert','--aspect',aspect,'--out',out,source],capture_output=True,timeout=60)
            assert p.returncode==0,(p.stdout,p.stderr)
            with zipfile.ZipFile(next(out.glob('*.msp'))) as z:
                skin=message(z.read('info.asm'))
                m={message(message(x)[3][0])[3][0].decode():message(x) for x in skin[3]}
                curves=[message(x) for x in m['_test'][20]]
                assert [c[1][0] for c in curves]==[3,4,5,7,8,9,11]
                move=curves[0]
                for field,x in {2:100,3:500,4:100*1920/width-480,5:200*1920/width-480,6:-270,7:270,8:4,9:2,10:17,11:2}.items():
                    assert abs(move[field][0]-x)<1e-4,(aspect,field,move,x)
                assert curves[1][8]==[999999999] and curves[1][4]==[15] and curves[1][5]==[30] and curves[2][5]==[30]
                assert curves[2][8]==[2147483646] and curves[2][10]==[2000]
                assert curves[3][5]==[2] and curves[4][5]==[3] and curves[5][7]==[3] and curves[6][5]==[-90]
                assert 20 not in m['_visibility']
                lua=z.read('key-skin.lua').decode()
                if dll:
                    mock="""
local now=0; local requested={}
local v={Alpha=80,SetColor=function(o,r,g,b) o.rgb={r,g,b} end}
local x={ DoMoveX=function(o,a) requested[#requested+1]=a;return #requested end,
          CancelAnimate=function(o,id) o.cancelled=id end}
Game={Time=function()return now end,Log=function(_,msg) if not msg:find('hold layout',1,true) then error(msg) end end}
Module={Find=function(_,n) if n=='_test' then return x else return v end end}
xlua={load_assembly=function()end}
CS={Malody={Composer={ScriptAnimateFloat2=function()return {}end,ScriptBezier=function()return {}end}}}
"""
                    checks="""
Init();Update()
local a=assert(requested[1]);assert(a.start==20 and a.finish==260 and a.from==0 and a.to==960)
assert(a.repeats==2147483646 and a.repeatType==1 and math.abs(a.custom.p3-.8)<1e-6)
assert(v.Alpha==80);now=20;Update();assert(v.Alpha==0)
now=60;Update();assert(v.Alpha==0 and v.rgb[1]==76 and v.rgb[2]==38)
now=80;Update();assert(v.Alpha==50 and v.rgb[1]==127 and v.rgb[2]==64)
now=140;Update();assert(v.Alpha==0 and v.rgb[3]==64)
OnRetry();assert(#requested==2 and x.cancelled==1)
"""
                    helper.run_lua(dll,mock+lua+'\n'+checks)
            print(aspect,'MSP axis/value/repeat +'+(' Lua custom curve, tint, visibility and retry worked' if dll else ' embedded motion code'))
def check_animated_crop_skew(exe,dll):
    if not dll: return
    with tempfile.TemporaryDirectory(dir=Path.cwd()) as tmp:
        temp=Path(tmp)
        source=temp/'animated-crop-skew.msz'
        with zipfile.ZipFile(source,'w') as pack:
            pack.writestr('sheet.png',helper.png(width=52,height=38))
            pack.writestr('sheet.plist',plistlib.dumps({
                'frames':{'cropped.png':{'frame':'{{0,0},{48,34}}',
                                         'sourceSize':'{40,30}','offset':'{3,-4}'}},
                'metadata':{'format':2,'textureFileName':'sheet.png'}}))
            pack.writestr('script-key-4K.mui','''@unit 720
@version 4.3.7
@texpack sheet
_cropped
  tex=cropped.png
  pos=50%,50%
  size=120,60
  anchor=8px,5px
  rotate=90
  motion=a
:a
  n=skew,f=(0,0),to=(30,-15),t=200
''')
        output=temp/'result'
        result=subprocess.run([str(exe),'--convert','--out',str(output),str(source)],
                              capture_output=True,timeout=60)
        assert result.returncode==0,(result.stdout,result.stderr)
        with zipfile.ZipFile(next(output.glob('*.msp'))) as pack:
            raw,=message(pack.read('info.asm'))[3]
            mod=message(raw)
            base=message(mod[6][0])
            visual=message(mod[7][0])
            args={'POS_X':base[4][0]*12.8,'POS_Y':base[5][0]*7.2,
                  'WIDTH':visual[6][0]*12.8,'HEIGHT':visual[7][0]*7.2}
            mock=Path(__file__).with_name('verify-motion-skew.lua').read_text(encoding='utf-8')
            for name,value in args.items(): mock=mock.replace(name,str(value))
            script=pack.read('key-skin.lua').decode()
            start=script.index('local legacyShearTransforms={}')
            helper.run_lua(dll,mock+'\n'+script[start:]+'\nverifyAnimatedSkew()')
    print('Animated skew retains the authored atlas pivot during nonuniform scaling')


def check_versioned_skew(exe):
    # One 10x10 sprite displayed at 120x60 gives the native scale ratio 2:1.
    def adjusted(angle, vertical=False):
        return math.degrees(math.atan(math.tan(math.radians(angle))*(.5 if vertical else 2)))

    target='  n=skew,f=(10,20),to=(30,-15),t=200'
    with tempfile.TemporaryDirectory() as temp:
        temp=Path(temp)
        source=temp/'versioned-skew.msz'
        blocks=['@unit 720',':implicit',target,
                '@version 4.1.2',':old',target,':pre_old',
                '  n=skewx,f=0,to=30,t=(-200,-100)',
                '@include version.mui',':new',target,':compensated_x',
                '  n=skewxo,f=10,to=30,t=200',':compensated_y',
                '  n=skewyo,f=20,to=-15,t=200',':pre_new',
                '  n=skewx,f=0,to=30,t=(-200,-100)']
        for name in ('implicit','old','new','compensated_x','compensated_y','pre_old','pre_new'):
            blocks.extend((f'_{name}','  tex=art.png','  size=120,60',f'  motion={name}'))
        blocks.extend(('@version 3.6.3','_property','  tex=art.png','  size=120,60','  skew=30,0'))
        with zipfile.ZipFile(source,'w') as pack:
            pack.writestr('script-key-4K.mui','\n'.join(blocks))
            pack.writestr('version.mui','@version 4.1.3\n')
            pack.writestr('art.png',helper.png(width=10,height=10))
        dest=temp/'result'
        subprocess.run([exe,'--convert','--out',dest,source],check=True,capture_output=True,timeout=60)
        with zipfile.ZipFile(next(dest.glob('*.msp'))) as pack:
            lua=pack.read('key-skin.lua').decode()
            rows={}
            for name,kind,args in re.findall(r"\{'(_[^']+)',(15|16|17),([^}]+)\}",lua):
                rows[name]=(int(kind),[float(n) for n in args.split(',')[2:6]])
            old=[adjusted(10),adjusted(30),adjusted(20,True),adjusted(-15,True)]
            expected={'_implicit':(15,old),'_old':(15,old),'_new':(15,[10,30,20,-15]),
                      '_compensated_x':(16,old[:2]+[0,0]),'_compensated_y':(17,old[2:]+[0,0])}
            assert rows.keys()==expected.keys()
            for name,(kind,angles) in expected.items():
                assert rows[name][0]==kind
                assert all(math.isclose(a,b,abs_tol=1e-7) for a,b in zip(angles,rows[name][1])),(name,rows[name])
            modules={message(m[3][0])[3][0].decode():m for m in map(message,message(pack.read('info.asm'))[3])}
            for name,width in [('_pre_old',192),('_pre_new',168),('_property',168)]:
                pic=message(modules[name][7][0])
                assert math.isclose(pic[6][0]*12.8,width,abs_tol=1e-4),(name,pic)
    print('Declared and inherited MUI versions select the legacy skew for baked and animated actions')


if __name__=='__main__':
    exe=Path(sys.argv[1]).resolve()
    dll=Path(sys.argv[2]).resolve() if len(sys.argv)>2 else None
    main(exe,dll)
    check_animated_crop_skew(exe,dll)
    check_versioned_skew(exe)
