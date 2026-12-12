-- Run the generated skew adapter with a small RectTransform scene mock.
local function vec(x,y,z) return {x=x,y=y,z=z or 0} end
local v2=setmetatable({zero=vec(0,0)},{__call=function(_,x,y) return vec(x,y) end})
local function rotate(x,y,degrees)
    local a=math.rad(degrees)
    return math.cos(a)*x-math.sin(a)*y,math.sin(a)*x+math.cos(a)*y
end
local function node(name)
    local t={name=name,children={},rect={width=0,height=0},pivot=vec(0,0),localScale=vec(1,1,1),
        anchoredPosition=vec(0,0),position=vec(0,0),localRotation=0}
    function t:SetParent(target)
        self.parent=target
        target.children[#target.children+1]=self
    end
    function t:Equals(value) return self==value end
    function t:TransformPoint(value)
        local scale=self.localScale
        local x,y=rotate(value.x*scale.x,value.y*scale.y,self.localRotation)
        local p=vec(x+self.anchoredPosition.x+self.position.x,y+self.anchoredPosition.y+self.position.y)
        return self.parent and self.parent:TransformPoint(p) or p
    end
    local gameObject={transform=t}
    function gameObject:SetActive(active) self.active=active end
    function gameObject:AddComponent() self.graph={rectTransform=t};return self.graph end
    t.gameObject=gameObject
    return t
end
local original=node('_cropped')
original.rect={width=WIDTH,height=HEIGHT}
original.position,original.localRotation=vec(POS_X,POS_Y),-90
local renderer={color={a=.8}}
function renderer:GetColor() return {a=self.color.a} end
function renderer:SetColor(clr) self.color=clr end
local image={rectTransform=original,canvasRenderer=renderer,sprite={},enabled=true}
local module={image=image,transform=original,gameObject=original.gameObject}
CS={UnityEngine={Vector2=v2,Vector3=vec,RectTransform={},UI={Image={}},
    Quaternion={Euler=function(x,y,z)return z end},
    GameObject=function(name) return node(name).gameObject end,
    Object={Destroy=function(obj)
        local t=obj.transform
        for i,child in ipairs(t.parent.children) do
            if child==t then table.remove(t.parent.children,i);return end
        end
    end}}}
xlua={load_assembly=function() end}
typeof=function(t) return t end
local now=0
Game={Time=function()return now end,Log=function(_,msg)error(msg)end}
Module={Find=function(_,name)assert(name=='_cropped');return module end}
local function close(a,b) assert(math.abs(a-b)<.002,tostring(a)..' expected '..b) end

function verifyAnimatedSkew()
    Init();Update()
    assert(renderer.color.a==0 and #original.children==1)
    local function check(time,scaleX,scaleY)
        now=time;Update()
        local outer=assert(original.children[1])
        local inner=assert(outer.children[1])
        local surface=inner.children[1] or inner
        local angleX,angleY=math.rad(30*time/200),math.rad(-15*time/200)
        for _,point in ipairs({{.0,.0},{15,20},{48,34}}) do
            local u,v=point[1],point[2]
            -- The cropped image starts at (-1,2) measured from the logical
            -- top-left. The packed canvas starts higher, at (-1,0).
            local before=vec(3*u,2*(34-v))
            local observed=surface:TransformPoint(before)
            local x=3*(u-1-8)*(scaleX or 1)
            local y=2*(30-2-v-5)*(scaleY or 1)
            close(observed.x,640+y+math.tan(angleY)*x)
            close(observed.y,360-x-math.tan(angleX)*y)
        end
    end
    check(0);check(100);check(200)
    -- The source's own scale may change without the skew angles advancing.
    original.localScale=vec(1.8,.65,1)
    check(200,1.8,.65)
    original.localScale=vec(1,1,1)
    now=0;OnRetry();Update();check(0)
    assert(#original.children==1)
    OnFinish();assert(#original.children==0 and renderer.color.a==.8)
end
