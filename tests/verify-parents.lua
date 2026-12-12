-- Only the generated motion and parent adapters run against this Unity API mock.
local function vec(x,y,z) return {x=x,y=y,z=z or 0} end
local function remove(t)
    if not t.parent then return end
    local siblings=t.parent.children
    for i,v in ipairs(siblings) do
        if v==t then table.remove(siblings,i);return end
    end
end
local function node(name,parent,w,h)
    local t={name=name,children={},pivot=vec(.5,.5),rect={width=w or 0,height=h or 0},
        anchoredPosition=vec(0,0),localRotation=0,position=vec(0,0),rotation=0,lossyScale=vec(1,1,1)}
    function t:Equals(other) return self==other end
    function t:SetParent(target) remove(self);self.parent=target;table.insert(target.children,self) end
    function t:GetSiblingIndex()
        for i,v in ipairs(self.parent.children) do if v==self then return i-1 end end
        error('missing sibling '..self.name)
    end
    function t:SetSiblingIndex(index) remove(self);table.insert(self.parent.children,index+1,self) end
    function t:TransformPoint(v)
        if self.matrix then
            local m=self.matrix
            return vec(self.position.x+m[1]*v.x+m[2]*v.y,self.position.y+m[3]*v.x+m[4]*v.y)
        end
        local a=math.rad(self.rotation)
        local x,y=v.x*self.lossyScale.x,v.y*self.lossyScale.y
        return vec(self.position.x+x*math.cos(a)-y*math.sin(a),
                   self.position.y+x*math.sin(a)+y*math.cos(a))
    end
    function t:InverseTransformPoint(v) assert(self.name=='canvas');return v end
    local obj={activeInHierarchy=true,transform=t}
    function obj:SetActive(value) self.activeInHierarchy=value end
    function obj:AddComponent() self.group={alpha=1};return self.group end
    function obj:GetComponent() return self.group end
    t.gameObject=obj
    if parent then t:SetParent(parent) end
    return t
end
local canvas=node('canvas',nil,1280,720)
local back=node('_back',canvas)
local par=node('_rotated',canvas,120,80)
local front=node('_front',canvas)
local sibling=node('_sibling',canvas)
local fadeRoot=node('_fade_root',canvas,8,8)
local fadeMid=node('_fade_mid',canvas,8,8)
local fadeLeaf=node('_fade_leaf',canvas,8,8)
local fadeTip=node('_fade_tip',canvas,8,8)
local mods={}
for _,t in ipairs(canvas.children) do mods[t.name]={transform=t,gameObject=t.gameObject,Alpha=100} end
mods._fade_root.Alpha,mods._fade_mid.Alpha,mods._fade_leaf.Alpha=40,50,30
par.position,par.rotation=vec(600,400),-90
front.localRotation=-120
front.anchoredPosition=vec(3,2)
CS={UnityEngine={Vector2={zero=vec(0,0)},Vector3=vec,RectTransform={},CanvasGroup={},
    Quaternion={Euler=function(x,y,z) return z end},
    GameObject=function(name) return node(name).gameObject end,
    Object={Destroy=function(obj) remove(obj.transform) end}}}
xlua={load_assembly=function() end}
typeof=function(t) return t end
local now=0
Game={Time=function() return now end,Log=function(_,err) error(err) end}
Module={Find=function(_,name) return mods[name] end}
local function close(a,b) assert(math.abs(a-b)<.002,tostring(a)..' expected '..b) end
local function fade(mid,leaf,tip)
    close(fadeMid.parent.parent.gameObject.group.alpha,mid)
    close(fadeLeaf.parent.parent.gameObject.group.alpha,leaf)
    close(fadeTip.parent.parent.gameObject.group.alpha,tip)
end
function verifyParents()
    Init()
    local host=front.parent.parent
    assert(host~=canvas and host==canvas.children[3] and back.parent.parent==canvas.children[1])
    assert(canvas.children[2]==par and canvas.children[4]==sibling)
    close(host.position.x,600);close(host.position.y,340)
    close(front.localRotation,-30);close(front.anchoredPosition.x,3)
    par.position,par.rotation=vec(670,430),-180;Update()
    close(host.position.x,610);close(host.position.y,430)
    par.rect.width=240;mods._rotated.Alpha=50;Update()
    close(host.position.x,550);close(host.localScale.x,2);close(host.gameObject.group.alpha,.5)
    par.gameObject.activeInHierarchy=false;Update();close(host.gameObject.group.alpha,0)
    par.gameObject.activeInHierarchy=true;par.position,par.rotation,par.rect.width=vec(600,400),-90,120
    par.matrix={1,.75,-.5,2};Update()
    local function rotate(x,y,angle)
        local a=math.rad(angle)
        return x*math.cos(a)-y*math.sin(a),x*math.sin(a)+y*math.cos(a)
    end
    for _,v in ipairs({{1,0},{0,1},{2.5,-3}}) do
        local x,y=rotate(v[1],v[2],front.parent.localRotation)
        x,y=rotate(x*host.localScale.x,y*host.localScale.y,host.localRotation)
        close(x,v[1]+.75*v[2]);close(y,-.5*v[1]+2*v[2])
    end
    par.matrix=nil
    fade(.4,1,.3)
    now=10;Update();assert(mods._fade_mid.Alpha==0);fade(.4,1,.3)
    now=20;Update();fade(.4,0,0)
    now=30;Update();fade(.4,1,.3)
    now=40;Update();fade(0,0,0)
    now=50;Update();fade(.4,1,.3)
    fadeRoot.gameObject.activeInHierarchy=false;Update();fade(0,0,0)
    fadeRoot.gameObject.activeInHierarchy=true
    now=20;Update();fade(.4,0,0)
    now=0;OnRetry();Update();fade(.4,1,.3)
    assert(front.parent.parent==host and #canvas.children==8)
    Init();assert(front.parent.parent~=host and #canvas.children==8);close(front.parent.parent.position.y,340)
    OnFinish()
    assert(canvas.children[1]==back and canvas.children[2]==par and canvas.children[3]==front and canvas.children[4]==sibling)
    close(front.localRotation,-120);close(front.anchoredPosition.x,3)
end
