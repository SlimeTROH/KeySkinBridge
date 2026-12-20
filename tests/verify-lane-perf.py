"""xLua camera/pool regression with mock Unity objects. No game window.

python tests/verify-lane-perf.py PATH_TO_xlua.dll [baseline_commit]
The elapsed CPU time is for the mock only. Assert callback counts, not FPS.
"""
from pathlib import Path
import runpy
import subprocess
import sys

tests = Path(__file__).resolve().parent
run = runpy.run_path(str(tests / 'verify-runtime.py'))['run_lua']
dll = Path(sys.argv[1]).resolve()
harness = (tests / 'verify-lanes.lua').read_text(encoding='utf-8')


def script(rev=None):
    def read(name):
        if rev:
            return subprocess.check_output(['git', 'show', f'{rev}:src/{name}.lua'],
                                           cwd=tests.parent).decode('utf-8-sig')
        return (tests.parent / 'src' / (name+'.lua')).read_text(encoding='utf-8-sig')

    paths = ','.join('{%g,.13,%g,1,.08,.06,.08,.06,0,0}' % (x, x)
                     for x in (.25, .35, .45, .55, .65, .75))
    lane = (read('LanePaths').replace('GEOMETRY_PATHS', paths)
            .replace('SOURCE_WIDTH', '1280').replace('SOURCE_PLANE', 'false')
            .replace('LN_CUT_PX', '80'))
    behavior = read('NoteBehavior').replace('NOTE_BEHAVIOR', '').replace('KEYCOUNT', '6')
    return '\n'.join((read('UnityListeners'), lane, behavior))


bench = r"""
local reads,calls=0,0
local list={_version=1,GetType=view.GetType}
local callbacks={AddListener=function(self,f) self.callback=f end,
                 RemoveListener=function(self) self.callback=nil end}
local layer={GetType=view.GetType,tai=list,onAfterUpdate=callbacks,
             CalculateDeltaY=function(_,y,hs) calls=calls+1;return y*hs end}
function root:GetComponent() return layer end
function root:Equals(o) return o==self end
local pool={}
function root:GetChild(i) return pool[i] end
function widget:GetNoteDistanceFromDeltaY(dy) return travel*dy/632.5 end
CS.UnityEngine.Events={UnityAction=function(f) return f end}
local matrix={Equals=function(a,b) return a==b end}
camera.projectionMatrix=matrix;camera.worldToCameraMatrix=matrix;root.localToWorldMatrix=matrix
local function gettype()
    return {GetField=function(_,k) return {GetValue=function(_,obj)
        if k=='szu' then reads=reads+1 end
        return obj[k]
    end} end}
end
root.childCount=240
for i=0,239 do
    local n={gameObject={activeInHierarchy=i<60},localScale=vec(1,1,1),
             localPosition=vec(0,travel*.6),anchorMin=vec((i%6)/6,0),
             offsetMin=vec(0,.6*travel),offsetMax=vec(0,.8*travel)}
    n.view={GetType=gettype,szw={GetType=gettype,['end']={}},
            szu={gea={displayY=632.5*3},gef={displayY=632.5*3.2},sya=1,ikf=10+i*100,ikk=500+i*100}}
    function n:GetComponent() return self.view end
    function n:Equals(o) return o==self end
    local child={Head=part(),Tail=part(),Body=part()}
    function n:Find(name) return child[name] end
    pool[i]=n
end
Init()
local function tick()
    callbacks.callback()
    CS.UnityEngine.Camera.onPreCull(camera)
end
local function measure(tag,count)
    calls=0
    local t=os.clock()
    for _=1,count do tick() end
    print(tag,count,'frames',1000*(os.clock()-t),'ms','CalculateDeltaY',calls)
end
tick()
local r0=reads
for i=1,20 do screen.width=1280+i; tick() end
print('20 resizes, extra szu reads',reads-r0)
if check then assert(reads==r0,'resize invalidated carrier identity') end
measure('60 parked holds',10000)
assert(pool[0].localScale.x==0)
for i=0,59 do
    local v=pool[i].view
    v.szu.gea.displayY=632.5*.6
    v.szu.gef.displayY=632.5*.8
    v.szw={GetType=gettype,['end']={}}
end
list._version=2
measure('60 visible holds',500)
assert(pool[0].localScale.x==1 and pool[0]:Find('Tail').rect.width>0)
if check then
    local typeId,now=1,10
    function Game:Time() return now end
    local ev={Type=function() return typeId end,HitX=function() return 1 end}
    function Game:InputEvent() return ev end
    -- The next hold shares the lane and falls within the old 200 ms
    -- lookahead. Neither its press nor release belongs to that hold.
    pool[6].view.szu.ikf=100
    pool[6].view.szu.ikk=520
    pool[6].view.szw={GetType=gettype,['end']={}}
    list._version=3
    tick()
    if OnInput then OnInput() end
    screen.width=1330
    tick()
    typeId,now=3,290
    -- An early key-up alone cannot authoritatively remove a visual. Even
    -- an already-finalized score leaves the original tail on screen.
    _kbOsuHoldInfo=function() return true end
    if OnInput then OnInput() end
    Update();tick()
    assert(pool[0].localScale.x==1 and pool[1].localScale.x==1 and pool[6].localScale.x==1,'release hid this hold or its neighbor')
    assert(pool[0]:Find('Body').rect.height>0,'remaining body lost after release')
    _kbOsuHoldInfo=nil
    pool[0].view.szw={GetType=gettype,['end']={}}
    list._version=4
    tick()
    assert(pool[0].localScale.x==1,'release must not leak to next hold')
end
for i=0,239 do pool[i].gameObject.activeInHierarchy=false end
list._version=5
tick()
measure('inactive',10000)
if check then assert(calls==0,'idle scrolling cost') end
OnFinish()
"""

for rev in ([sys.argv[2], None] if len(sys.argv) > 2 else [None]):
    print(rev or 'current', flush=True)
    run(dll, harness+'\nfunction bench(check)\n'+bench+'\nend\n'+script(rev)
        +'\nbench('+('false' if rev else 'true')+')')

# V dynamic visuals return offsets in elapsed-distance units. Deliberately
# make displayY and runtime headY differ by a large origin to catch a second
# subtraction at the old 20% boundary on non-linear and ordinary tracks.
motion = r"""
local scale,now,nonlinear=1.5,0,true
local current=10000
local layer={GetType=view.GetType, tai={_version=1,GetType=view.GetType},
    onAfterUpdate={AddListener=function(self,f) self.draw=f end,RemoveListener=function() end},
    CalculateDeltaY=function(_,y,hs) return (y-current)*hs*scale end}
function root:GetComponent()return layer end
function root:Equals(o)return self==o end
function note:Equals(o)return self==o end
function widget:GetNoteDistanceFromDeltaY(dy)
    return dy*(nonlinear and (1+dy*.001) or 1)
end
CS.UnityEngine.Events={UnityAction=function(f)return f end}
local clock={DisplayTime=0}
CS.Malody.Play.bmp=clock
local visual={IsValid=true,GetDelta=function(_,ms,display,hs,post)
    assert(math.abs(post-1.5)<1e-6 and hs==2)
    return (ms-display)*.5*hs
end}
view.szu={gea={displayY=18000,offset=2000},gef={displayY=19000,offset=2300},
          syf=0,sya=2,ikf=2000,ikk=2300,sye={DynamicScrollVisual=visual}}
view.szw={GetType=view.GetType,['end']={}}
view.ces=true;view.cpx={headY=0,headDeltaY=0,headRatio=0,isHolding=false}
note.localScale=vec(1,1,1)
body.renderer.enabled=true
Init()
local function frame(t,held,expected)
    clock.DisplayTime=2000-t*632.5/scale
    view.cpx.headRatio=held and .2 or 0
    view.cpx.isHolding=held
    view.cpx.headDeltaY=held and 0 or 2000-clock.DisplayTime
    view.cpx.headY=view.cpx.headDeltaY
    note.offsetMin.y=expected*632.5
    note.offsetMax.y=note.offsetMin.y+450
    layer.onAfterUpdate.draw()
    CS.UnityEngine.Camera.onPreCull(camera)
    local h=legacyNoteGeometry(0,note)
    assert(h and math.abs(h[2]-(.13+.87*expected)*720)<.001,'head jumped: '..t)
end
for _,v in ipairs({.85,.205,.201,.199,.15,.04,.001,0,-.04}) do frame(v,false,v) end
frame(-.08,true,0)
nonlinear=false
frame(.21,false,.21);frame(.19,false,.19);frame(-.1,true,0)
nonlinear=true
view.szu.sye=nil
view.szu.gea.displayY=current+632.5*.15/(2*scale)
view.szu.gef.displayY=view.szu.gea.displayY+100
view.szw={GetType=view.GetType,['end']={}}
layer.tai._version=2
frame(.35,false,.15)
OnFinish()
"""
run(dll,harness+'\n'+script()+'\n'+motion)
print('Dynamic hold approach, freeze, native linear and slot reuse OK')
