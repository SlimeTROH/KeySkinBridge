"""Exercise native LN cut with real xLua and value-equivalent Unity mocks.
Usage: python tests/verify-native-cut.py xlua.dll [a5efdf5]
"""
import runpy
import subprocess
import sys
from pathlib import Path

root = Path(__file__).resolve().parents[1]
run = runpy.run_path(str(root/"tests/verify-runtime.py"))["run_lua"]
dll = Path(sys.argv[1]).resolve()
before = sys.argv[2] if len(sys.argv) > 2 else None

fixture = r"""
local function vec(x,y,z) return {x=x,y=y,z=z} end
local calls,now,typ,nonlinear,reads=0,200,1,false,0
local function id(o) return o end
local function typeOf()
    return {GetField=function(t,k)
        return {GetValue=function(f,o) return o[k] end}
    end}
end
local callback={AddListener=function(s,f) s.fn=f end,RemoveListener=function(s,f) assert(f==s.fn);s.fn=nil end}
local pool={GetType=typeOf,_version=1}
local layer={GetType=typeOf,tai=pool,onAfterUpdate=callback,CalculateDeltaY=function(s,t,hs) return t*hs end}
local widget={GetType=typeOf,compensationOnScale=0,GetNoteDistanceFromDeltaY=function(s,y)
    calls=calls+1
    if nonlinear then return y*(1+y*.0001) end
    return y*2
end}
local camera={WorldToViewportPoint=function(s,v) return vec(0,.1+v.y/1440,0) end,Equals=function() return false end}
local root={childCount=60,GetComponent=function() return layer end,TransformPoint=function(s,p) return p end}
local views={}
local function carrier(i,x,y)
    return {syf=i%6,ikf=200,ikk=650,gea={displayY=x},gef={displayY=y},sya=1}
end
local function part()
    local sr={enabled=true,drawMode=1,sprite={rect={height=100},pivot=vec(0,50)},size=vec(50,400)}
    local tr={gameObject={activeInHierarchy=true},sizeDelta=vec(0,0),localScale=vec(1,1,1),
        anchoredPosition=vec(0,0),pivot=vec(.5,.5),sr=sr}
    function tr:GetComponent(t) if t=='ui' then return {UpdateSpriteSize=function() end} end return sr end
    return tr
end
for i=0,59 do
    local tr={Head=part(),Body=part(),Tail=part(),view={szu=carrier(i,10,300)},localPosition=vec(0,0),
        Find=function(s,k) return s[k] end,GetComponent=function(s,k) if k~='scaled' then return s.view end end}
    views[i]=tr
end
function root:GetChild(i) reads=reads+1;return views[i] end
CS={System={Reflection={BindingFlags={__CastFrom=id}}},UnityEngine={Vector2=vec,Vector3=vec,
   SpriteDrawMode={Simple=0},Camera={},Screen={width=1920,height=1080},SpriteRenderer='renderer',
   Object={FindObjectOfType=function() return widget end},Events={UnityAction=id},
   GameObject={Find=function(n) return n=='RootPlay/Camera' and {GetComponent=function() return camera end} or {transform=root} end}},
   Malody={UI={UISpriteRect='ui'},Scene={Play={PlayKeyTrackScaledObject='scaled',Note={PlayNoteKey=typeOf()},Widget={WidgetKeyTrack3D={}}}},Play={NoteLayer={}}}}
xlua={load_assembly=function() end}
typeof=id
Module={GetString=function() return '80' end}
Game={Log=function(s,msg) error(msg) end, PlayMeta=function() return 1 end,Time=function() return now end,
    InputEvent=function() return {Type=function() return typ end,HitX=function() return 1 end} end}
local hooks={}
local function cameraListener(k,v,add) if add then hooks[k]=v else hooks[k]=nil end end
"""
checks = r"""
Init()
local function pre()
    if callback.fn then callback.fn() end
    hooks.onPreCull(camera)
end
local function post() hooks.onPostRender(camera) end
local a,b=views[0],views[1]
for j=1,100 do
    pre()
    assert(math.abs(a.Body.sizeDelta.y+160)<.001 and math.abs(a.Tail.anchoredPosition.y+160)<.001)
    post()
    assert(a.Body.sizeDelta.y==0 and a.Body.anchoredPosition.y==0 and a.Tail.anchoredPosition.y==0)
end
print('60 x 100 chord hold distance calls',calls)
assert(reads==60)
if current then
    assert(calls < 150)
    if OnInput then OnInput() end
    now=440;typ=3
    if OnInput then OnInput() end
    if Update then Update() end
    pre()
    assert(a.Head.sr.enabled and a.Body.sr.enabled and a.Tail.sr.enabled and b.Head.sr.enabled,'key-up hid an unfinished hold')
    assert(math.abs(a.Tail.anchoredPosition.y+160)<.001,'tail shortening lost after release')
    post()
    assert(views[6].Head.sr.enabled,"release leaked to another hold")
    a.view.szu=carrier(2,10,300)
    pool._version=2
    pre();assert(a.Head.sr.enabled and a.Body.sr.enabled,'reused hold must be visible');post()
    -- Short body, custom anchor, and a disabled native body must survive a render.
    a.Body.sr.enabled=false
    a.Tail.anchoredPosition=vec(2,8)
    a.view.szu=carrier(1,10,15);pool._version=3
    pre();assert(not a.Tail.sr.enabled);post()
    assert(a.Tail.sr.enabled and not a.Body.sr.enabled)
    a.Body.sr.enabled=true
    a.view.szu=carrier(1,10,301);pool._version=4
    pre();assert(math.abs(a.Tail.anchoredPosition.y+152)<.001);post()
    assert(a.Tail.anchoredPosition.y==8)
    -- Crossing the 80px boundary must use the curved widget, not a linear approximation.
    nonlinear=true
    a.view.szu=carrier(1,300,453);pool._version=5
    pre();assert(a.Body.sr.enabled);post()
    a.view.szu=carrier(1,300,400);pool._version=6
    pre();assert(not a.Body.sr.enabled);post()
    OnRetry();pre();post();assert(a.Body.sr.enabled)
    a.view.szu=carrier(0,20,45)
    a.view.szu.ikf=900; a.view.szu.ikk=933;pool._version=7
    a.view.szu.sye={DynamicScrollVisual={IsValid=true}}
    a.Body.sr.size=vec(50,250)
    pre();assert(a.Body.sr.enabled,"dynamic cut ignored rendered body");post()
    now=830;typ=1;if OnInput then OnInput() end
    now=860;typ=3;if OnInput then OnInput() end
    if Update then Update() end
    pre();assert(a.Head.sr.enabled,"early press/release hid a future head");post()
end
OnFinish()
assert(not hooks.onPreCull and not hooks.onPostRender and not callback.fn)
"""
for revision in ([before,None] if before else [None]):
    path = 'src/LnCutStandalone.lua'
    src = subprocess.check_output(['git','show',f'{revision}:{path}'],cwd=root).decode() if revision else (root/path).read_text(encoding='utf-8')
    run(dll, fixture + src.replace('LN_CUT_PX','80') + '\nlocal current=' + ('false' if revision else 'true') + '\n' + checks)
print("Native shortening, nonlinear distance, release, restore and retry OK")

# Only lane 1 has a thin cap. Reusing the same view on lane 2 must immediately
# recover the original head-only behavior. Verify every native size path.
thin_checks = r"""
Init()
local function pre()
    if callback.fn then callback.fn() end
    hooks.onPreCull(camera)
end
local function post() hooks.onPostRender(camera) end
local a=views[0]
local function play(x,y,lane,delta)
    a.view.szu=carrier(lane-1,x,y)
    if x>0 then a.Body.sr.size=vec(50,(y-x)*(nonlinear and (1+(x+y)*.0001) or 2)) end
    local length=a.Body.sr.size.y
    pool._version=pool._version+1
    pre()
    assert(a.Head.sr.enabled and a.Tail.sr.enabled and a.Body.sr.enabled)
    assert(math.abs(a.Tail.anchoredPosition.y+delta)<.001,'wrong tail shift')
    assert(math.abs(a.Body.sizeDelta.y+delta)<.001,'wrong body size')
    assert(math.abs(a.Body.anchoredPosition.y+delta*.5)<.001,'wrong pivot compensation')
    post()
    assert(a.Tail.anchoredPosition.y==0 and a.Body.sizeDelta.y==0 and a.Body.anchoredPosition.y==0)
    assert(a.Body.sr.size.y==length)
end
-- 80 px maps to 160 game units. Retain 40 of the original 100.
play(10,60,1,60)
play(10,20,1,-20)
play(10,200,1,160)
a.Body.sr.size=vec(50,100);a.view.szu=carrier(1,10,60);pool._version=pool._version+1
pre();assert(not a.Body.sr.enabled and not a.Tail.sr.enabled);post()
nonlinear=true
play(100,150,1,11.25)
nonlinear=false
-- The visual head is frozen, so only the actual remaining size matters.
a.Body.sr.size=vec(50,70)
play(-20,35,1,30)
a.Body.sr.size=vec(50,10)
play(-20,5,1,-30)
-- Simple SpriteRenderer. Scale and tail must both be restored.
a.Body.sr.drawMode=0
a.Body.sr.sprite={rect={height=100},pixelsPerUnit=1}
play(10,60,1,60)
assert(a.Body.localScale.y==1)
a.Body.localScale=vec(1,.2,1)
play(10,20,1,-20)
assert(a.Body.localScale.y==.2)
OnFinish()
"""
src=(root/'src/LnCutStandalone.lua').read_text(encoding='utf8').replace('LN_CUT_PX','80')
src=src.replace('local shortHolds={}','local shortHolds={[1]={40,40}}')
for ui in (True, False):
    harness=fixture if ui else fixture.replace("return {UpdateSpriteSize=function() end}", "return nil")
    run(dll, harness+src+'\n'+thin_checks)
print("Protected native spans, clamp, per-lane reset, scaled/simple/UISpriteRect restore OK")
