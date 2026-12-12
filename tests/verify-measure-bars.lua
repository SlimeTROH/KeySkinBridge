local function vec(x,y,z) return {x=x,y=y,z=z} end
local time=0
local function reflect(obj)
    obj.GetType=function()
        return {GetField=function(_,name)
            return {GetValue=function(_,o) return o[name] end}
        end}
    end
    return obj
end
local function carrier(y) return reflect({gea={displayY=y},sya=2}) end
local view=reflect({szs=carrier(0)})
local renderer={sprite={rect={width=10,height=20},pixelsPerUnit=100},sortingOrder=-1,Equals=function()return false end}
local bar={gameObject={activeInHierarchy=true},
    GetComponent=function(_,t) if t=='view' then return view else return renderer end end}
local event={}
function event:AddListener(f) assert(not self.current);self.current=f end
function event:RemoveListener(f) assert(self.current==f);self.current=nil end
local layer={onAfterUpdate=event,CalculateDeltaY=function(_,start,hs,clamp)
    assert(clamp==false);return (start-time)*hs
end}
local root={childCount=1,GetChild=function() return bar end,GetComponent=function() return layer end,
    InverseTransformPoint=function(_,v) return v end,InverseTransformVector=function(_,v) return v end}
local camera={ViewportToWorldPoint=function(_,v)
    return vec(v.x*1280,v.y*720,v.z-1)
end}
local unity={Camera={},Screen={width=1280,height=720},Vector3=vec,SpriteRenderer='sr',Quaternion={Euler=function(x,y,z) return z end},
    Events={UnityAction=function(f) return f end},GameObject={Find=function(name)
        if name=='RootPlay/Camera' then return {GetComponent=function() return camera end} end
        assert(name:match('/Content/Bars$'));return {transform=root}
    end}}
CS={UnityEngine=unity,System={Reflection={BindingFlags={__CastFrom=function()return 52 end}}},
    Malody={Play={BarLayer={}},Scene={Play={Note={PlayBarKey='view'}}}}}
typeof=function(x) return x end
xlua={load_assembly=function() end}
Game={Log=function(_,err)error(err)end}
local function close(a,b) assert(math.abs(a-b)<.003,tostring(a)..' expected '..b) end
function checkBars(degrees,expectedOrder)
    local function project(x,y)
        local a=math.rad(degrees);local f=720/1.1566
        local k=math.cos(math.atan(360/f))/math.cos(math.atan(360/f)+a)
        local d=1+y*k*math.sin(a)/f
        return 640+(x-640)/d,360+(k*y*math.cos(a)-360)/d
    end
    Init();assert(event.current);Init();assert(event.current)
    for _,t in ipairs({0,.25,.75,1}) do
        view.szs=carrier(27+632.5*t/2);time=27
        event.current()
        close(renderer.sortingOrder,expectedOrder)
        local w,h=512+256*t,144-72*t
        local x,y=320+704*t,72+468*t-h/2
        local cx,cy=project(x,y)
        local rx=project(x+w/2,y)
        local ux,uy=project(x,y+h/2)
        close(bar.localPosition.x,cx);close(bar.localPosition.y,cy)
        close(bar.localScale.x*.1,2*(rx-cx))
        close(bar.localScale.y*.2,2*math.sqrt((ux-cx)^2+(uy-cy)^2))
        close(bar.localRotation,0)
    end
    view.szs=carrier(3027);event.current();close(bar.localScale.x,0)
    view.szs=carrier(27);event.current();assert(bar.localScale.x>0)
    OnFinish();assert(not event.current and renderer.sortingOrder==-1)
end
