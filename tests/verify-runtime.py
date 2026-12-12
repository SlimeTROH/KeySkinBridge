"""Converts two synthetic 4K archives and checks the generated V model and callbacks.
Usage: python tests/verify-runtime.py PATH_TO_EXE [PATH_TO_xlua.dll]
Uses only Python's standard library. The optional DLL executes game callbacks in Lua;
Module/Game are mocks, not the Unity scene (real client smoke is separate).
"""
import ctypes
import struct
import subprocess
import sys
import tempfile
import zipfile
import zlib
from pathlib import Path


def message(b):
    i = 0
    def var():
        nonlocal i
        n = 0
        for k in range(10):
            c = b[i]; i += 1; n |= (c & 127) << (7*k)
            if c < 128:
                return n
        raise ValueError("oversized varint")
    out = {}
    while i < len(b):
        tag = var()
        if tag & 7 == 2:
            n = var(); v = b[i:i+n]; i += n
        elif tag & 7 == 5:
            v, = struct.unpack_from('<f', b, i); i += 4
        elif tag & 7 == 0:
            v = var()
        else:
            raise ValueError(tag)
        out.setdefault(tag >> 3, []).append(v)
    return out


def png(pixel=b'\xff\xff\xff\xff', width=2, height=2):
    def chunk(t, data):
        return struct.pack('>I', len(data))+t+data+struct.pack('>I',zlib.crc32(t+data))
    return (b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>2I5B',width,height,8,6,0,0,0))
            +chunk(b'IDAT',zlib.compress((b'\0'+pixel*width)*height))+chunk(b'IEND',b''))


def run_lua(path, code):
    dll = ctypes.CDLL(str(path)); p=ctypes.c_void_p; i=ctypes.c_int; s=ctypes.c_char_p
    for name, result, args in [('luaL_newstate',p,[]),('lua_close',None,[p]),('luaL_openlibs',None,[p]),
        ('luaL_loadstring',i,[p,s]),('lua_pcallk',i,[p,i,i,i,ctypes.c_ssize_t,p]),('lua_tolstring',s,[p,i,p])]:
        fn=getattr(dll,name); fn.restype=result; fn.argtypes=args
    vm=dll.luaL_newstate()
    try:
        dll.luaL_openlibs(vm)
        if dll.luaL_loadstring(vm,code.encode()) or dll.lua_pcallk(vm,0,0,0,0,None):
            raise AssertionError(dll.lua_tolstring(vm,-1,None).decode())
    finally:
        dll.lua_close(vm)


def fixture(tmp, exe, dll, many):
    tag = 'lanes' if many else 'global'
    source = tmp/(tag+'.msz'); dest = tmp/tag; n=4 if many else 1
    with zipfile.ZipFile(source,'w') as z:
        script = ['@unit 720','@best keys.wav','@cool keys.wav','@miss keys.wav']
        if many: script+=['@apply soundend']
        script+=['hit-3','  frame=j/0-0','  frame2=j/1-1','  frame3=j/2-2']
        script+=['press-2','  frame=j/0-0','  frame2=j/1-1','  interval=33']
        script+=['hit-fast','  frame=j/0-2','  interval=30','  opacity=65',
                 'hit-slow','  frame=j/0-3','  interval=25','  opacity=85']
        z.writestr('keys.wav',b'RIFF'+struct.pack('<I',38)+b'WAVEfmt '+struct.pack('<IHHIIHH',16,1,1,8000,16000,2,16)+b'data'+struct.pack('<Ih',2,0))
        for lane in range(1,n+1):
            script += ['judge-'+str(lane),'  type='+('2' if many else '1'),'  size=80,50','  frame=j/0-3',
                       '  frame2=d/0-9','  size2=0.75px,0','  pos=50%,50%','  zindex=120',
                       '  color=#FF2500','  opacity='+('50' if many else '0')]
        script += ['_decor','  type=3','  pos=50%,50%','  size=64,48','  frame=j/0-3','  interval=33.9',
                   '_label','  type=1','  text={version}:{level}:{length}',
                   'score-score','  frame=d/0-9','  pos2=0.75px,0','  pos=50%,50%','  color=#FE12a0',
                   'score-acc','  color=#123456',
                   'hp-1','  type=0','  type2=1','  tex=j-0.png','  size=100,50',
                   'hp-2','  type=0','  tex=j-0.png','progress','  type=0','  tex=j-0.png',
                   'touch','  type=1']
        touch_lanes=(1,2,3,4) if many else (1,3,4)
        for lane in touch_lanes:
            script += ['  rect'+('' if lane==1 else str(lane))+'='+str(25*(lane-1))+'%,0,25%,100%']
        script += ['score-hp','  type=1','  count=4','  anchor=4','  frame=j/0-1',
                   '  size=100,2','  pos2=25,0']
        z.writestr('script-key-4K.mui','\n'.join(script))
        for frame in range(4):
            z.writestr('j-'+str(frame)+'.png',png())
        for digit in range(10):
            z.writestr('d-'+str(digit)+'.png',png())
    result=subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],capture_output=True,timeout=120)
    assert result.returncode==0, (result.stdout,result.stderr)
    pack, = dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        data=message(z.read('info.asm'))
        meta=message(data[1][0]); off=set(data[2][0])
        modules={message(message(r)[3][0])[3][0].decode():message(r) for r in data[3]}
        assert 'kb.audio.miss' not in modules
        audio=modules['kb.audio.best']; cool=modules['kb.audio.cool']
        assert audio[2]==[5006] and 5 not in audio and 5 not in cool
        assert message(audio[13][0])[1]==message(cool[13][0])[1]
        assert z.read(message(audio[13][0])[1][0].decode()).startswith(b'RIFF')
        assert {8,9,12,13}.issubset(off)
        press=modules['press-2 frame'];release=modules['press-2 frame2']
        assert message(press[5][0])=={1:[7],3:[1]}
        assert message(release[5][0])=={1:[7],3:[3]}
        assert message(release[7][0])[16]==[1] and 16 not in message(press[7][0])
        for lane in range(1,n+1):
            m=modules['judge-'+str(lane)]
            assert m[2]==[4800] and m[1]==[7]
            assert message(m[6][0])[2]==[6] and b'rgb_s' not in m[9][0]
            assert (message(m[4][0]) if 4 in m else {}) == ({1:[1],3:[lane]} if many else {})
            groups=message(m[9][0])[1]; assert len(groups)==4
            for k,group in enumerate(groups):
                g=message(group)
                assert g[3]==[1] and g.get(4,[0])==[0] and g.get(12,[0])==[k]
                assert (g[11][0]+str(k).encode()+b'.png').decode() in z.namelist()
        decor=message(modules['_decor'][7][0]); assert decor[4]==[30] and decor[5]==[1]
        assert message(modules['_label'][8][0])[1]==[b'{ver}::{total}']
        assert message(modules['score-score'][10][0])[4] == [-0.5]
        assert message(modules['score-acc'][8][0])[3]==[b'#123456']
        for name,usage,origin in [('hp-1',4,1),('hp-2',4,0),('progress',5,0)]:
            m=modules[name]; assert m[1]==[usage] and m[2]==[4900] and message(m[7][0]).get(13,[0])==[origin]
        assert {2,10}.issubset(off)
        assert message(modules['score-hp'][7][0])[1]==[b'hud_clear.png']
        for i in range(1,5):
            for state in ('on','off'):
                child=modules['kb.dot.score-hp.'+state+str(i)]
                assert child[2]==[5000] and message(child[6][0]).get(6,[0])==[0]
        if many:
            assert message(modules['judge-1 count'][10][0])[4] == [-0.5]
        assert 20 in off
        for lane in range(1,5):
            if lane in touch_lanes:
                r=modules['touch-'+str(lane)]
                assert r[1]==[10] and r[2]==[4500] and message(r[7][0])[12]==[lane]
                assert message(r[7][0])[6]==[25] and message(r[7][0])[7]==[100]
                assert message(r[6][0]).get(4,[0])==[25*(lane-1)]
            else:
                assert 'touch-'+str(lane) not in modules
        if not many:
            assert '有 1 个轨道未定义触摸区' in result.stdout.decode('utf-8')
        if dll:
            lua=z.read(meta[23][0].decode()).decode()
            mock="""
local now,lane,grade=1000,1,1
local mods={}
Module={ Find=function(_,n)
 if not mods[n] then
  local m={Width=80,Height=50,Value=100,Alpha=100,Rotate=0,ScaleX=1,ScaleY=1,X=0,Y=0,
           plays=0,stops=0,Play=function(self) self.plays=self.plays+1 end,
           SetColor=function(self,r,g,b) self.rgb=r*65536+g*256+b end}
  if n=='hit-fast' or n=='hit-slow' then
   m.Play=function()m.plays=m.plays+1;m.Alpha=100 end
   m.Stop=function()m.stops=m.stops+1;m.Alpha=100 end
   m.GetType=function()return {GetField=function(_,key)
    assert(key=='framePlayer')
    return {GetValue=function()return {}end}
   end}end
  end
  mods[n]=m
 end
 return mods[n] end }
local ty={GetField=function(_,key) return {GetValue=function(_,obj)return obj[key] end} end}
local function object(t) t.GetType=function()return ty end;return t end
CS={System={Reflection={BindingFlags={__CastFrom=function(v) assert(v==52);return v end}}}}
local note=object({}); local flag=object({tps=4}); local carrier=object({syd=note,syh=flag})
local head,offset,kind=1000,0,1
Game={Time=function() return now end,Log=function() end,
HitEvent=function() return object({HitX=function()return lane end,JudgeResult=function()return grade end,bhs=carrier,
NoteTime=function()return head end,Time=function()return now end,Offset=function()return offset end,
NoteType=function()return kind end}) end}
"""
            checks="""
Init()
assert(mods['score-score'].rgb==0xfe12a0)
mods['score-score'].rgb=nil;OnRetry();assert(mods['score-score'].rgb==0xfe12a0)
Update()
assert(mods['kb.dot.score-hp.on1'].Alpha==100 and mods['kb.dot.score-hp.off4'].Alpha==0)
mods['score-hp'].Value=0
now=2250; Update()
assert(mods['kb.dot.score-hp.on2'].Alpha==0 and mods['kb.dot.score-hp.on3'].Alpha==100)
assert(mods['kb.dot.score-hp.off1'].X==-40 and mods['kb.dot.score-hp.on4'].X==20)
mods['score-hp'].Rotate=90
Update()
assert(math.abs(mods['kb.dot.score-hp.off1'].X+25)<1e-6 and
       math.abs(mods['kb.dot.score-hp.off1'].Y-40)<1e-6)
now=3500;Update();assert(mods['kb.dot.score-hp.on4'].Alpha==0)
now=1000; OnRetry();Update();assert(mods['kb.dot.score-hp.on4'].Alpha==0)
local a=assert(mods['judge-1']); assert(a.Alpha==0)
OnHit(); assert(a.Alpha==100 and math.abs(a.ScaleX-1.15)<0.001)
now=1160;Update();assert(a.Alpha==100 and a.ScaleX==1)
now=1240;Update();assert(a.Alpha==50)
lane=3;OnHit()
local b=mods['judge-3'] or a;assert(b.Alpha==100)
now=1320;Update();if b~=a then assert(a.Alpha==0) end
grade=0;now=1560;OnHit();Update();assert(b.Alpha==0)
grade=4;OnHit();assert(b.Alpha==100);OnRetry();assert(b.Alpha==0)
if mods['judge-3 count'] then
  local c=mods['judge-3 count'];assert(c.Alpha==0)
  grade=1;OnHit();Update();assert(c.Text=='1' and c.Alpha==100)
  OnHit();Update();assert(c.Text=='2')
  grade=2;OnHit();Update();assert(c.Text=='1')
  grade=1;OnHit();Update();assert(c.Text=='3')
  assert(mods['judge-1 count'].Alpha==0)
  OnRetry();OnHit();Update();assert(c.Text=='1')
end
-- Explicit note samples take priority. Ordinary Miss and hold ticks have no skin sound.
grade=1;local sound=mods['kb.audio.best'];local base=sound.plays
OnHit();assert(sound.plays==base+1)
note.sample={};OnHit();assert(sound.plays==base+1);note.sample=nil
note.extraSamples={Count=1};OnHit();assert(sound.plays==base+1);note.extraSamples=nil
grade=4;OnHit();assert(sound.plays==base+1)
grade=2;local cool=mods['kb.audio.cool'];local cb=cool.plays;OnHit();assert(cool.plays==cb+1)
kind=2;now,head,grade=2000,2000,1;note['end']=object({offset=2400});OnHit()
assert(sound.plays==base+2);grade=6;now=2100;OnHit();Update();assert(sound.plays==base+2)
now=2400;flag.tps=8;Update();Update()
assert(sound.plays==base+2+tailExpected)
base=sound.plays;now,head,grade=3000,3000,1;note['end'].offset=3500;OnHit()
grade=8;now=3200;OnHit();now=3500;Update();assert(sound.plays==base+1)
OnRetry();now,head,grade=4000,4000,1;note['end'].offset=4400;note.sample={};OnHit()
now=4400;Update();assert(sound.plays==base+1)
note.sample=nil;lane=1;grade=1;now,head=5000,5000;note['end'].offset=5250
OnHit();now=5250;Update();assert(sound.plays==base+2)

-- The two timing sprites play separately. Only Cool/Good starts one.
kind=1;now=6000;OnRetry()
local fast,slow=mods['hit-fast'],mods['hit-slow']
assert(fast.Alpha==0 and slow.Alpha==0)
assert(fast.stops>=1 and slow.stops>=1)
local fastPlays,slowPlays=fast.plays,slow.plays
grade,offset=2,9;OnHit();assert(fast.Alpha==65 and fast.plays==fastPlays+1 and slow.Alpha==0)
now,grade,offset=6030,3,-9;OnHit();assert(fast.Alpha==65 and slow.Alpha==85 and slow.plays==slowPlays+1)
now,grade=6050,1;OnHit();assert(fast.Alpha==65 and slow.Alpha==85)
now,grade=6070,4;OnHit();assert(fast.Alpha==65 and slow.Alpha==85)
now=6095;Update();assert(fast.Alpha==0 and slow.Alpha==85)
now=6131;Update();assert(slow.Alpha==0)
now,grade,offset=6200,2,9;OnHit()
now=6260;OnHit();assert(fast.plays==fastPlays+3)
now=6300;Update();assert(fast.Alpha==65)
OnRetry();assert(fast.Alpha==0 and slow.Alpha==0)
now,offset=6400,-9;OnHit();assert(slow.Alpha==85)
OnFinish();assert(fast.Alpha==0 and slow.Alpha==0)
"""
            run_lua(dll,mock+lua+'\nlocal tailExpected='+str(int(many))+'\n'+checks)
    print(tag, 'package, frames, text, gauges, touch, judgments, timing and audio routing OK'+(' (Lua callbacks executed)' if dll else ''))


def check_missing_frames(tmp,exe):
    source=tmp/'gaps.msz'
    output=tmp/'gaps'
    with zipfile.ZipFile(source,'w') as z:
        z.writestr('a-2.png',png())
        z.writestr('a-4.png',png(b'\x90\x20\x40\xff'))
        z.writestr('script-key-4K.mui','''
judge-1
  type=3
  interval=12
  frame=a/1-4
  frame2=a/2-4
  frame3=a/2-2
  frame4=a/4-4
judge-2
  type=3
  frame=a/2-2
  frame2=a/2-2
  frame3=a/2-2
  tex4=a-4.png
judge-3
  type=1
  frame=a/1-4
hit-1
  frame=a/2-4
  frame2=a/2-2
  frame3=a/4-4
''')
    subprocess.run([str(exe),'--convert','--out',str(output),str(source)],
                   check=True,capture_output=True,timeout=120)
    pack,=output.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        data=message(z.read('info.asm'))
        modules={message(message(raw)[3][0])[3][0].decode():message(raw) for raw in data[3]}
        assert 'judge-1' in modules and 'judge-2' not in modules and 'judge-3' not in modules
        groups=message(modules['judge-1'][9][0])[1]
        assert len(groups)==4
        for raw,start,count in zip(groups,(1,2,2,4),(4,3,1,1)):
            group=message(raw)
            assert group[3]==[count] and group[4]==[83] and group[12]==[start]
            prefix=group[11][0].decode()
            frames=[z.read(prefix+str(i)+'.png') for i in range(start,start+count)]
            if count>=3:
                offset=2-start
                assert frames[offset]==frames[offset+1]!=frames[offset+2]
            if start==1:
                assert frames[0]!=frames[1] and frames[0][16:24]==frames[1][16:24]
        hold_frames=message(modules['hit-1 frame3'][7][0])
        assert hold_frames[3]==[1] and hold_frames[12]==[4]
    print('Missing animated frame slots and judgment grade validation OK')


def check_glyph_spacing(tmp, exe, dll):
    source=tmp/'spaced.msz'
    dest=tmp/'spaced'
    with zipfile.ZipFile(source,'w') as z:
        layouts=['@unit 720']
        for name, type, frames in [('score-combo',0,9),('score-acc',1,11)]:
            layouts += [name, '  type='+str(type), '  pos2=0.5px,0', '  fsize=40',
                        '  pos=50%,50%', '  anchor=4', '  frame=d/0-'+str(frames)]
        z.writestr('script-key-4K.mui','\n'.join(layouts))
        for digit in range(12):
            width,height={0:(10,20),1:(6,20),2:(12,20),10:(14,20),11:(4,12)}.get(digit,(10,20))
            z.writestr('d-'+str(digit)+'.png',png(width=width,height=height))
    result=subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],capture_output=True,timeout=120)
    assert result.returncode==0,(result.stdout,result.stderr)
    pack,=dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        script=z.read('key-skin.lua').decode()
        assert "{'score-combo',0.5,false,10,20,{" in script
        assert "{'score-acc',0.5,true,10,20,{" in script
        if dll:
            # Extract the score-only hook; other scripts have their own fixtures.
            part=script[script.index('-- Preserve the width of each legacy image'):]
            part=part[:part.index('\nend\n')+5]
            data=message(z.read('info.asm'))
            modules={message(message(raw)[3][0])[3][0].decode():message(raw) for raw in data[3]}
            prefixes=[message(modules[name][10][0])[5][0].decode() for name in ('score-combo','score-acc')]
            mocks=r"""
local function vec(x,y) return {x=x,y=y} end
local function glyph(name,alpha)
    return {image={color={a=alpha},sprite={name=name,textureRect={width=999,height=999}}},
            sizeDelta=vec(18,40),anchoredPosition=vec(99,4),
            GetComponent=function(self) return self.image end}
end
local function number(prefix)
    local children={glyph(prefix..'1',1),glyph(prefix..'2.png',0.8),glyph(prefix..'11',1),
                    glyph(prefix..'0',0)}
    return {displayHeight=40,transform={childCount=4,sizeDelta=vec(19,40),
            GetChild=function(_,i) return children[i+1] end}},children
end
local fixed,a=number('FIXED_PREFIX')
local proportional,b=number('PROPORTIONAL_PREFIX')
CS={UnityEngine={Vector2=vec,UI={Image={}}},Malody={UI={UIDynamicNumber={}}}}
typeof=function(t) return t end
local loaded={}
xlua={load_assembly=function(name) loaded[name]=true end}
Module={Find=function(_,n)
    return {gameObject={GetComponentInChildren=function()
        return n=='score-combo' and fixed or proportional
    end}}
end}
Game={Log=function(_,msg) error(msg) end}
"""
            assertions=r"""
Init()
assert(loaded.Framework and loaded['UnityEngine.UI'])
assert(a[1].sizeDelta.x==12 and a[2].sizeDelta.x==24)
assert(a[1].anchoredPosition.x==0 and a[2].anchoredPosition.x==10)
-- Combo only has ten glyphs. Its third cached child is truly inactive.
a[3].image.color.a=0
Update()
assert(fixed.transform.sizeDelta.x==30 and fixed.transform.sizeDelta.y==40)
assert(a[2].image.color.a==0.8 and a[2].anchoredPosition.y==4)
assert(b[3].sizeDelta.x==8 and b[3].sizeDelta.y==24 and b[3].anchoredPosition.x==18)
assert(proportional.transform.sizeDelta.x==26)
a[2].image.color.a=0
b[2].image.sprite.name='PROPORTIONAL_PREFIX0'
b[2].image.sprite={name='PROPORTIONAL_PREFIX0'}
b[2].anchoredPosition=vec(99,4)
OnRetry()
assert(fixed.transform.sizeDelta.x==20 and b[2].sizeDelta.x==20)
assert(b[2].anchoredPosition.x==6 and b[3].anchoredPosition.x==16)
assert(proportional.transform.sizeDelta.x==24)
OnFinish()
a[1].anchoredPosition=vec(5,4)
Update()
assert(a[1].anchoredPosition.x==5)
"""
            run_lua(dll,(mocks+part+assertions).replace('FIXED_PREFIX',prefixes[0])
                    .replace('PROPORTIONAL_PREFIX',prefixes[1]))
    print('Legacy fixed and proportional score spacing OK')


def check_key_sprites(tmp, exe, dll):
    layout = '''key-1
  tex=idle.png
  tex2=down.png
  pos=60%,25%
  size=100,80
  anchor=4px,5px
  opacity=67
  zindex=20
  frame=extra/0-1
  frame2=extra/0-1
  press=name=width, from=10, to=50, time=100
  motion=name=tint, from=#ffffff, to=#000000, time=100
key-2
  frame=extra/0-1
  tex2=down.png
'''
    marker = '-- 4.3.7 swaps the frame'
    for three_d in (False, True):
        name = 'key-3d' if three_d else 'key-flat'
        source, dest = tmp/(name+'.msz'), tmp/name
        with zipfile.ZipFile(source, 'w') as z:
            z.writestr('script-key-4K.mui', '@unit 720\n'+('@apply 3d\n@angle 30\n' if three_d else '')+layout)
            z.writestr('idle.png', png(width=10, height=20))
            z.writestr('down.png', png(width=6, height=10))
            for frame in range(2):
                z.writestr(f'extra-{frame}.png', png())
        result = subprocess.run([str(exe), '--convert', '--out', str(dest), str(source)],
                                check=True, capture_output=True, timeout=60)
        assert '专用键帽' in result.stdout.decode('utf-8')
        pack, = dest.glob('*.msp')
        with zipfile.ZipFile(pack) as z:
            modules = [message(raw) for raw in message(z.read('info.asm'))[3]]
            assert [message(m[3][0])[3][0] for m in modules] == [b'key-1']
            assert modules[0][2]==[5000] and 20 not in modules[0]
            script = z.read('key-skin.lua').decode()
            assert 'KeyBridge motion:' not in script
            start = script.index(marker)
            part = script[start:script.index('\nend\n', start)+5]
            if three_d:
                assert sum(file.startswith('plane_') for file in z.namelist()) == 2
            if dll:
                run_lua(dll, r"""
local function vec(x,y) return {x=x,y=y} end
local idle,pressed={},{}
local m={Alpha=67,Width=100,Height=80,X=3,Y=5,image={sprite=idle},
         transform={anchorMin=vec(.6,.25),anchorMax=vec(.6,.25)},Equals=function()return false end}
xlua={load_assembly=function()end}
CS={UnityEngine={Vector2=vec},Malody={Scene={Play={Skin={SkinRuntime={instance={
    GetSprite=function(_,name)
        assert(name:find(THREE_D and 'plane_' or 'down_',1,true))
        return pressed
    end}}}}}}}
local op=1
Game={Log=function(_,err)error(err)end,InputEvent=function()
    return {HitX=function()return 1 end,Type=function()return op end}
end}
Module={Find=function(_,name)assert(name=='key-1');return m end}
local function near(a,b) assert(math.abs(a-b)<1e-6,tostring(a)..' != '..tostring(b)) end
local threeD=THREE_D
""".replace('THREE_D',str(three_d).lower())+part+r"""
Init();OnInput();OnInput()
assert(m.image.sprite==pressed and m.Alpha==67 and m.X==3 and m.Y==5)
if not threeD then
    near(m.Width,60)
    near(m.Height,40)
    near(m.transform.anchorMin.x,.6+16/1280)
    near(m.transform.anchorMin.y,.25+10/720)
else
    assert(m.Width>0 and m.Width<60 and m.Height>40 and m.Height<80)
    assert(m.transform.anchorMin.x>.6 and m.transform.anchorMin.y<.25)
end
op=2;OnInput();assert(m.image.sprite==pressed)
op=3;OnInput();OnInput();assert(m.image.sprite==idle)
near(m.Width,100);near(m.Height,80)
near(m.transform.anchorMin.x,.6);near(m.transform.anchorMin.y,.25)
op=1;OnInput();OnRetry();assert(m.image.sprite==idle)
OnInput();OnFinish();assert(m.image.sprite==idle)
""")
    print('Key sprite replacement, projected frames, repeat input and reset OK')


def read_rgba(data):
    # GDI+ can apply any PNG scanline filter when saving the padded RGBA images.
    width,height,depth,color,compression,filter_method,interlace=struct.unpack_from('>2I5B',data,16)
    assert (depth,color,compression,filter_method,interlace)==(8,6,0,0,0)
    chunks=[]
    offset=8
    while offset<len(data):
        size,kind=struct.unpack_from('>I4s',data,offset)
        if kind==b'IDAT': chunks.append(data[offset+8:offset+8+size])
        offset+=size+12
    scanlines=zlib.decompress(b''.join(chunks))
    stride=width*4+1
    rows=[]
    prev=bytes(width*4)
    for y in range(height):
        start=y*stride
        mode=scanlines[start]
        row=bytearray(scanlines[start+1:start+stride])
        for i in range(len(row)):
            a=row[i-4] if i>=4 else 0
            b=prev[i]
            c=prev[i-4] if i>=4 else 0
            if mode==0: continue
            if mode==1: delta=a
            elif mode==2: delta=b
            elif mode==3: delta=(a+b)//2
            elif mode==4:
                prediction=a+b-c
                delta=min((a,b,c),key=lambda v:abs(prediction-v))
            else: raise AssertionError(mode)
            row[i]=(row[i]+delta)%256
        rows.append(row)
        prev=row
    return width,height,rows


def check_judgment_frame_sizes(tmp, exe, dll):
    source=tmp/'judgment-frame-sizes.msz'
    dest=tmp/'judgment-frame-sizes'
    with zipfile.ZipFile(source,'w') as z:
        z.writestr('script-key-4K.mui','''@unit 720
judge-1
  type=1
  frame=static/0-3
  pos=25%,50%
  size=80,60
  anchor=7
judge-2
  type=3
  frame=animated/0-1
  frame2=animated/2-3
  frame3=animated/4-5
  frame4=animated/6-7
  pos=75%,50%
  size=80,80
  anchor=4
  interval=25
judge-3
  type=2
  frame=static/0-3
  frame2=digits/0-9
  pos=50%,50%
  size=80,60
  size2=0.5px,0
  anchor=4
''')
        static=[(4,3),(6,5),(2,2),(4,3)]
        animated=[(4,4),(2,6),(5,2),(4,3),(2,6),(5,4),(3,5),(4,4)]
        for prefix,sizes in [('static',static),('animated',animated)]:
            for index,(width,height) in enumerate(sizes):
                z.writestr(f'{prefix}-{index}.png',png(bytes((index+1,40,80,255)),width,height))
        for index,width in enumerate((10,3,6,18,9,10,8,11,10,10)):
            z.writestr(f'digits-{index}.png',png(width=width,height=20))
    result=subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],capture_output=True,timeout=120)
    assert result.returncode==0,(result.stdout,result.stderr)
    pack,=dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        modules={message(message(raw)[3][0])[3][0].decode():message(raw)
                 for raw in message(z.read('info.asm'))[3]}
        # Old frames share a fixed origin at the lower-left of the first sprite.
        checks=[('judge-1',7,25,(8,5),(160,100),static,[(2,2),(2,0),(2,3),(2,2)],1,0),
                ('judge-2',4,75,(6,8),(120,160),animated,
                 [(1,2),(1,0),(1,4),(1,3),(1,0),(1,2),(1,1),(1,2)],2,40)]
        for name,pivot,x,raster,box,sizes,origins,frame_count,fps in checks:
            mod=modules[name]
            base=message(mod[6][0])
            assert base[2]==[pivot] and base[4]==[x] and base[5]==[50],base
            for grade,raw in enumerate(message(mod[9][0])[1]):
                group=message(raw)
                assert group[3]==[frame_count] and group.get(4,[0])==[fps],group
                assert abs(group[6][0]-box[0]*100/1280)<1e-5
                assert abs(group[7][0]-box[1]*100/720)<1e-5
                prefix=group[11][0].decode()
                start=group.get(12,[0])[0]
                for k in range(frame_count):
                    index=grade*frame_count+k
                    width,height,rows=read_rgba(z.read(f'{prefix}{start+k}.png'))
                    assert (width,height)==raster
                    left,top=origins[index]
                    sw,sh=sizes[index]
                    fill=bytes((index+1,40,80,255))
                    for y,row in enumerate(rows):
                        ink=fill*sw if top<=y<top+sh else bytes(4*sw)
                        assert row==bytes(4*left)+ink+bytes(4*(width-left-sw)),(name,index,y)
        counter=message(modules['judge-3 count'][10][0])
        assert counter[4]==[-5]
        script=z.read('key-skin.lua').decode()
        assert "{'judge-3 count',0.5,false,10,20,{" in script
        if dll:
            start=script.index('-- 4.3.7 0x4fc78b')
            part=script[start:script.index('\nend\n',start)+5]
            run_lua(dll,r'''
local Init,Update,OnHit,OnRetry
local judge={Width=160,Height=140,X=0,Y=0}
local digits={}
Module={Find=function(_,name) return ({['judge-3']=judge,['judge-3 count']=digits})[name] end}
local now=500
Game={Time=function() return now end,HitEvent=function()
  return {JudgeResult=function() return 1 end,HitX=function() return 3 end}
end}
''' + part + r'''
Init()
OnHit();Update()
assert(digits.Text=='1' and math.abs(judge.X+17.25)<1e-4,tostring(judge.X))
for _=2,10 do OnHit() end
now=660;Update()
assert(digits.Text=='10' and math.abs(judge.X+22.5)<1e-4,tostring(judge.X))
OnRetry();OnHit();Update()
assert(digits.Text=='1' and math.abs(judge.X+17.25)<1e-4,tostring(judge.X))
''')
    print('Judgment frames retain grade sizes and the legacy lower-left origin')


def check_frame_rates(tmp, exe, dll):
    source=tmp/'frame-rates.msz'
    dest=tmp/'frame-rates'
    with zipfile.ZipFile(source,'w') as z:
        z.writestr('script-key-4K.mui','''@unit 720
_loop
  type=3
  frame=f/0-2
  interval=150
hit-1
  frame=f/0-1~
  frame2=f/0-1~
  frame3=f/0-1+
  interval=35.9
_stopped
  type=3
  frame=f/0-1
  interval=0
_negative
  type=3
  frame=f/0-1
  interval=-1
hit-fast
  frame=f/0-1~
  interval=25
hit-slow
  frame=f/0-1+
  interval=25
''')
        for i in range(3): z.writestr(f'f-{i}.png',png())
    result=subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],capture_output=True,timeout=120)
    assert result.returncode==0,(result.stdout,result.stderr)
    pack,=dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        modules={message(message(raw)[3][0])[3][0].decode():message(raw)
                 for raw in message(z.read('info.asm'))[3]}
        expected={'_loop':(7,1,0),'hit-1 frame':(29,0,0),'hit-1 frame2':(29,1,1),
                  'hit-1 frame3':(29,1,1),'_stopped':(0,1,0),'_negative':(100,1,0),
                  'hit-fast':(40,0,0),'hit-slow':(40,1,1)}
        for name,flags in expected.items():
            visual=message(modules[name][7][0])
            assert tuple(visual.get(field,[0])[0] for field in (4,5,16))==flags,name
            start=visual.get(12,[0])[0]
            for frame in range(start,start+visual[3][0]):
                assert f'{visual[11][0].decode()}{frame}.png' in z.namelist()
        script=z.read('key-skin.lua').decode()
        assert "fast={name='hit-fast',alpha=100,duration=nil,animated=true,fps=40}" in script
        assert "slow={name='hit-slow',alpha=100,duration=nil,animated=true,fps=40}" in script
        if dll:
            marker='-- .msp stores an integer FPS.'
            part=script[script.index(marker):]
            part=part[:part.index('\nend\n')+5]
            run_lua(dll,r"""
local function player(rate,playing)
    return {FPS=rate,IsPlaying=playing,plays=0,Play=function(self)self.plays=self.plays+1 end}
end
local players={['_loop']=player(7,true),['hit-1 frame']=player(29,false),
    ['hit-1 frame2']=player(29,false),['hit-1 frame3']=player(29,false)}
CS={System={Reflection={BindingFlags={__CastFrom=function()return 52 end}}}}
Module={Find=function(_,name)
    local p=assert(players[name],name)
    return {GetType=function()return {GetField=function(_,field,flags)
        assert(field=='framePlayer' and flags==52)
        return {GetValue=function()return p end}
    end}end}
end}
Game={Log=function(_,err)error(err)end}
"""+part+r"""
Init()
assert(math.abs(players._loop.FPS-1000/150)<1e-6 and players._loop.plays==1)
assert(math.abs(players['hit-1 frame'].FPS-1000/35)<1e-6 and players['hit-1 frame'].plays==0)
OnRetry()
assert(players._loop.plays==1)
""")
    print('Legacy frame interval preserves fractional FPS, zero, looping and retained last frames')


def check_hit_frame_sizes(tmp, exe):
    source=tmp/'hit-frame-sizes.msz'
    dest=tmp/'hit-frame-sizes'
    sizes=[(6,4),(8,6),(10,6),(4,4),(2,2)]
    with zipfile.ZipFile(source,'w') as z:
        z.writestr('script-key-4K.mui','''@unit 720
hit-[1-2]
  frame=f/0-1
  frame2=f/2-3
  frame3=f/4-4
  interval=25
  pos=25%$320,50%
  size=60,40
hit-1
  anchor=3
  flip=0
''')
        for i,(width,height) in enumerate(sizes):
            z.writestr(f'f-{i}.png',png(bytes((i+1,40,80,255)),width,height))
    result=subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],capture_output=True,timeout=120)
    assert result.returncode==0,(result.stdout,result.stderr)
    pack,=dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        modules={message(message(raw)[3][0])[3][0].decode():message(raw)
                 for raw in message(z.read('info.asm'))[3]}
        # Frame 0 is 6x4; preserve its authored 10 units per texel when
        # drawing 10x6 hold art. Margins can differ between anchor policies.
        cases=[(1,3,25,1,[(4,1),(2,0),(0,0),(6,1),(8,2)]),
               (2,4,50,0,[(2,1),(1,0),(0,0),(3,1),(4,2)])]
        for lane,pivot,origin,flip,anchors in cases:
            for stage,field in enumerate(('frame','frame2','frame3')):
                mod=modules[f'hit-{lane} {field}']
                base=message(mod[6][0])
                assert base[2]==[pivot] and base[4]==[origin] and base[5]==[50],base
                visual=message(mod[7][0])
                assert visual.get(8,[0])==[flip]
                assert abs(visual[6][0]-100*100/1280)<1e-5
                assert abs(visual[7][0]-60*100/720)<1e-5
                assert visual[3]==[1 if stage==2 else 2]
                prefix=visual[11][0].decode()
                start=visual.get(12,[0])[0]
                for k in range(visual[3][0]):
                    i=stage*2+k
                    width,height,rows=read_rgba(z.read(f'{prefix}{start+k}.png'))
                    assert (width,height)==(10,6)
                    left,top=anchors[i]
                    sw,sh=sizes[i]
                    fill=bytes((i+1,40,80,255))
                    for y,row in enumerate(rows):
                        ink=fill*sw if top<=y<top+sh else bytes(4*sw)
                        assert row==bytes(4*left)+ink+bytes(4*(width-left-sw)),(lane,field,i,y)
    print('Hit groups retain frame sizes and authored anchors with flipped and centered sprites')


def check_screen_blend(tmp, exe, dll):
    source=tmp/'blend.msz';dest=tmp/'blend'
    with zipfile.ZipFile(source,'w') as z:
        z.writestr('script-key-4K.mui', '''_light
    tex=lit.png
    blend=2
_additive
    tex=lit.png
    blend=1
_plain
    tex=lit.png
hit-fast
    tex=lit.png
    blend=2
''')
        z.writestr('lit.png',png(b'\xe0\x40\x80\x90'))
    subprocess.run([str(exe),'--convert','--out',str(dest),str(source)],check=True,capture_output=True,timeout=60)
    pack,=dest.glob('*.msp')
    with zipfile.ZipFile(pack) as z:
        modules={message(message(row)[3][0])[3][0].decode():message(row) for row in message(z.read('info.asm'))[3]}
        for name in ('_light','_additive','hit-fast'):
            assert message(modules[name][7][0])[19]==[1]
        assert 19 not in message(modules['_plain'][7][0])
        script=z.read('key-skin.lua').decode()
        start=script.index('-- The bundled unlit shader')
        script=script[start:script.index('\nend\n',start)+5]
    assert "local names={'_light','hit-fast'}" in script
    if dll:
        run_lua(dll,r'''
local shader={Equals=function() return false end}
local mask,rect={},{}
local made,deleted,warnings=0,0,0
local available=true
local function image(clipped)
    return {material='additive',opacity=.4,sprite='frame',Equals=function() return false end,
        gameObject={GetComponentInParent=function(_,kind) if kind==rect and clipped then return rect end end}}
end
local light,fast=image(false),image(true)
local lightModule={image=light}
CS={UnityEngine={Shader=shader,UI={Mask=mask,RectMask2D=rect},Resources={Load=function(path,kind)
    assert(path=='live2d/cubism/shaders/unlit' and kind==shader)
    return available and shader or nil
end},Material=function(s)
    assert(s==shader);made=made+1
    return {SetFloat=function(self,key,value) self[key]=value end}
end,Object={Destroy=function(m) assert(m._DstColor==1);deleted=deleted+1 end}}}
typeof=function(t) return t end
xlua={load_assembly=function() end}
Game={Log=function(_,msg) assert(msg:match('KeyBridge screen blend'));warnings=warnings+1 end}
Module={Find=function(_,n) if n=='_light' then return lightModule end
    if n=='hit-fast' then return {image=fast} end error(n) end}
local function check(m)
    assert(m._SrcColor==4 and m._DstColor==1 and m._SrcAlpha==8 and m._DstAlpha==1)
end
'''+script+r'''
Init();check(light.material)
assert(fast.material=='additive' and warnings==1 and made==1)
assert(light.opacity==.4 and light.sprite=='frame')
OnRetry();check(light.material);assert(made==1)
local prior=light
light=image(false);lightModule.image=light
OnRetry();check(light.material);assert(prior.material=='additive' and made==1)
OnFinish();assert(light.material=='additive' and fast.material=='additive' and deleted==1)
available=false
Init();assert(light.material=='additive' and warnings==2 and made==1)
OnFinish();assert(deleted==1)
''')
    print('Screen blend selection, blend factors, retry, and material fallback OK')


if __name__=='__main__':
    with tempfile.TemporaryDirectory(dir=Path.cwd()) as t:
        exe=Path(sys.argv[1]).resolve()
        dll=Path(sys.argv[2]).resolve() if len(sys.argv)>2 else None
        for many in (False,True):
            fixture(Path(t),exe,dll,many)
        check_missing_frames(Path(t),exe)
        check_glyph_spacing(Path(t),exe,dll)
        check_key_sprites(Path(t),exe,dll)
        check_judgment_frame_sizes(Path(t),exe,dll)
        check_frame_rates(Path(t),exe,dll)
        check_hit_frame_sizes(Path(t),exe)
        check_screen_blend(Path(t),exe,dll)
