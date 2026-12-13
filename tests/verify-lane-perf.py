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
            szu={gea={displayY=632.5*3},gef={displayY=632.5*3.2},sya=1,ikf=10,ikk=500}}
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
    OnInput()
    screen.width=1330
    tick()
    typeId,now=3,491
    OnInput();Update();tick()
    assert(pool[0].localScale.x==0 and pool[1].localScale.x==1,'release after resize')
    pool[0].view.szw={GetType=gettype,['end']={}}
    list._version=3
    tick()
    assert(pool[0].localScale.x==1,'release must not leak to next hold')
end
for i=0,239 do pool[i].gameObject.activeInHierarchy=false end
list._version=4
tick()
measure('inactive',10000)
if check then assert(calls==0,'idle scrolling cost') end
OnFinish()
"""

for rev in ([sys.argv[2], None] if len(sys.argv) > 2 else [None]):
    print(rev or 'current', flush=True)
    run(dll, harness+'\nfunction bench(check)\n'+bench+'\nend\n'+script(rev)
        +'\nbench('+('false' if rev else 'true')+')')
