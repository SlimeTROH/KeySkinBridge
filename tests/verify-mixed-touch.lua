local Init,Update,OnRetry,OnFinish
xlua.load_assembly('Assembly-CSharp')
xlua.load_assembly('Helper')
local native,u,play=CS,CS.UnityEngine,CS.Malody.Play
local flags=native.System.Reflection.BindingFlags.__CastFrom
local empty=native.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
local player=empty(typeof(play.ChartPlayer))
local input=play.PlayInput()
local layer=empty(typeof(play.NoteLayer))
local layerType=layer:GetType()
while not layerType:GetField('bsrb',flags(52)) do layerType=layerType.BaseType end
local notes=assert(layerType:GetField('bsrb',flags(52)))
local carrierType=typeof(play.ChartPlayer.blk)
local noteType=typeof(CS.Malody.Chart.iqy.NoteKey)
local noteKind=assert(noteType.BaseType:GetField('noteType',flags(52)))

local listType=typeof(CS.System.Action).Assembly:GetType('System.Collections.Generic.List`1'):MakeGenericType(carrierType)
local carriers=native.System.Activator.CreateInstance(listType)
notes:SetValue(layer,carriers)
player:GetType():GetField('playInput',flags(52)):SetValue(player,input)
player:GetType():GetField('noteLayer',flags(52)):SetValue(player,layer)

local function add(lane,time,hold)
    local carrier=empty(carrierType)
    local note=empty(noteType)
    if hold then noteKind:SetValue(note,native.System.Enum.ToObject(noteKind.FieldType,1)) end
    local timing=carrier.gea
    timing.offset=time
    carrier.gea=timing
    carrier.syd,carrier.syh,carrier.syf=note,play.bnd(),lane-1
    carriers:Add(carrier)
    return carrier.syh
end
local lane3=add(3,220,false)
local lane2=add(2,120,true)
local lane1=add(1,150,false)
local lane4=add(4,150,false)
local base=typeof(play.TouchAreaBase)
local matrix=assert(base:GetField('<bhv>k__BackingField',flags(36)))
local register=assert(base:GetMethod('OnEnable',flags(36)))
local remove=assert(base:GetMethod('OnDisable',flags(36)))
local registry=assert(base:GetField('activeAreasOrdered',flags(24))):GetValue(nil)
local modules,areas={},{}
for lane=1,4 do
    local area=empty(typeof(play.TouchAreaCircle))
    local v=u.Vector4
    matrix:SetValue(area,u.Matrix4x4(v(1,0,0,0),v(0,1,0,0),v(0,0,1,0),v(-lane+1,0,0,1)))
    area.radius=3
    area.KeyIndex,area.SortOrder,area.allowSlide=lane-1,6,true
    register:Invoke(area,flags(0),nil,nil,nil)
    areas[lane]=area
    -- The component API needs a Unity scene. Forward the order property to the
    -- real component so the player updates its production registry itself.
    local sceneArea=setmetatable({enabled=true,KeyIndex=lane-1,Equals=function() return false end},{
        __index=function(_,key) if key=='SortOrder' then return area.SortOrder end end,
        __newindex=function(_,key,value) assert(key=='SortOrder');area.SortOrder=value end})
    local host={GetComponent=function(_,kind) assert(kind==base);return sceneArea end}
    local child=lane==2 and {gameObject=host}
    modules['touch-'..lane]={gameObject=child and {GetComponent=function() return {enabled=false} end} or host,
        transform={childCount=child and 1 or 0,GetChild=function(_,i) assert(i==0);return child end}}
end
local CS={System=native.System,Malody=native.Malody,UnityEngine={Object={FindObjectOfType=function(t)
    assert(t==typeof(play.ChartPlayer));return player
end}}}
local Module={Find=function(_,name) return modules[name] end}
local now=0
local Game={Time=function() return now end,Log=function(_,message) error(message) end}
local shapeList=input:GetType():GetField('tcb',flags(52)):GetValue(input)
local touches=input:GetType():GetField('tca',flags(52)):GetValue(input)
local route=input:GetType():GetMethod('bwd',flags(52))
local fingers=play.PlayInput.buz(10)
local finger=fingers:GetFinger(0,play.PlayInput.FingerPhase.Down)
local args=native.System.Array.CreateInstance(typeof(native.System.Object),3)
local bits=native.Malody.Utils.Algorithm.BitStates
local function at(x,lane)
    shapeList:Clear()
    for i=0,registry.Count-1 do shapeList:Add(registry[i]) end
    args[0],args[1],args[2]=finger,bits(),bits()
    finger.bzk=u.Ray(u.Vector3(x,0,-1),u.Vector3(0,0,1))
    route:Invoke(input,flags(0),nil,args,nil)
    assert(args[1].state==2^(lane-1),'wrong selected lane at '..x..' for '..lane)
end

-- PACKAGE_HANDLERS

Init();Update()
at(0,2)
at(-2.5,1) -- Only one shape covers this location.
touches:Add(finger,bits())
lane2.tps=play.HitState.HoldCompleted
Update();at(0,2) -- The prior ordering stays stable until release.
touches:Clear();Update();at(2,1) -- Tied heads use the earlier touch lane.
lane1.tps=play.HitState.Hit
Update();at(2,4)
lane4.tps=play.HitState.Hit
Update();at(0,1) -- Lane 3 is more than 160 ms away and has no view.
now=60
Update();at(0,3)
lane3.tps=play.HitState.Hit
Update();at(0,1)
OnRetry()
for _,area in ipairs(areas) do assert(area.SortOrder==6) end
lane1:Reset();lane2:Reset();lane3:Reset();lane4:Reset()
lane2.tps=play.HitState.Holding
Update();at(0,2) -- A hold is eligible until its tail completes.
OnFinish()
for _,area in ipairs(areas) do
    assert(area.SortOrder==6)
    remove:Invoke(area,flags(0),nil,nil,nil)
end
assert(registry.Count==0)
