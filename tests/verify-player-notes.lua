local Init,Update,OnHit,OnRetry,OnFinish
xlua.load_assembly('Assembly-CSharp')
xlua.load_assembly('Helper')
xlua.load_assembly('UnityEngine.CoreModule')
local actual=CS.Malody.Scene.Play.Note
local native=actual.PlayNoteHoldRuntime
local mode=native.HeadType
local function close(a,b) assert(math.abs(a-b)<1e-6,tostring(a)..' ~= '..b) end
local s=native()
s.headType=mode.StopOnHit;s:UpdateDelta(20,200);close(s.headDeltaY,20)
s.isHolding=true;s:UpdateDelta(-10,170);close(s.headDeltaY,20)
s.isHolding=false;s:UpdateDelta(-50,130);close(s.headDeltaY,-20)
s=native();s.headType=mode.None;s.isHolding=true;s:UpdateDelta(-20,160);close(s.headDeltaY,-20)
local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
local function field(obj,name)
    local t=obj:GetType()
    while t do
        local f=t:GetField(name,flags)
        if f then return f end
        t=t.BaseType
    end
    error(name)
end
local function empty(t)
    return CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject(t)
end
local view=empty(typeof(actual.PlayNoteKeySkin))
local rawField=field(view,'cpx')
local holding=rawField:GetValue(view)
holding.isHolding=true;holding.headRatio=.25;holding.headType=mode.SnapToJudge
holding.headDeltaY=20;holding.headY=140
rawField:SetValue(view,holding)
view.holdHeadType=mode.SnapToJudge
local carrier=empty(field(view,'szu').FieldType)
field(view,'szu'):SetValue(view,carrier)
field(carrier,'syb'):SetValue(carrier,view)
local note=empty(field(view,'szw').FieldType)
field(view,'szw'):SetValue(view,note)
local tail=field(note,'end')
tail:SetValue(note,empty(tail.FieldType))
field(note,'start'):SetValue(note,empty(tail.FieldType))
local handles=CS.System.Runtime.InteropServices.GCHandle
local rawHit=handles.FromIntPtr(CS.System.IntPtr(HIT_HANDLE)).Target
field(rawHit,'bhs'):SetValue(rawHit,carrier)
local Game={Log=function(_,msg)error(msg)end}
-- Keep the generated callback and real note/field reflection. The player builds
-- its hit event from an actual native carrier; only the injected input is synthetic.
local root={childCount=1,GetComponent=function()return nil end}
local rect={gameObject={activeInHierarchy=true},anchorMin={x=0},GetComponent=function()return view end}
function root:GetChild()return rect end
local mockSceneRoot={transform=root}
function Game:HitEvent()return rawHit end
-- PACKAGE_HANDLERS
Init()
local after=rawField:GetValue(view)
assert(after.isHolding and after.headRatio==.25)
local rule=(CONFIG_UNDER_TEST)[1]
if rule and rule.hold then
    local expected=rule.single and mode.None or mode.SnapToJudge
    assert(after.headType==expected and view.holdHeadType==expected)
end
field(carrier,'syd'):SetValue(carrier,note)
assert(rawHit:HitX()==1 and rawHit:JudgeResult()==1 and rawHit:NoteType()==2)
local done=field(view,'cex');done:SetValue(view,true)
OnHit()
if rule and rule.hold then
    local expectedDone=(not rule.single) or (rule.flags%2==1)
    assert(done:GetValue(view)==expectedDone)
end
if rule and rule.hold and not rule.single then
    done:SetValue(view,false)
    local state=rawField:GetValue(view)
    state.isHolding=false
    state.headRatio=1
    rawField:SetValue(view,state)
    OnHit()
    Update()
    assert(done:GetValue(view)==true)
end
OnRetry()
OnFinish()
