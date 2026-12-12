local modules,canvas,root,ray={},nil,nil,nil
local function node(name,parent)
    local t={name=name,pivot={x=.5,y=.5},kids={},Equals=function()return false end}
    function t:SetParent(p,world)
        assert(not world)
        if self.parent then table.remove(self.parent.kids,self:GetSiblingIndex()+1) end
        self.parent=p
        if p then table.insert(p.kids,self) end
    end
    function t:GetSiblingIndex() for i,c in ipairs(self.parent.kids) do if c==self then return i-1 end end end
    function t:SetSiblingIndex(index)
        table.remove(self.parent.kids,self:GetSiblingIndex()+1);table.insert(self.parent.kids,index+1,self)
    end
    function t:SetAsLastSibling() self:SetSiblingIndex(#self.parent.kids-1) end
    function t:GetComponentInParent(t,includeInactive) assert(t=='ray' and includeInactive);return true end
    function t:GetInstanceID()return 1 end
    local go={transform=t,layer=8,SetActive=function()end}
    function go:AddComponent(kind)
        if kind=='ray' then ray=true;return {} end
        assert(kind=='canvas');canvas={};return canvas
    end
    t.gameObject=go;t:SetParent(parent,false);return t
end
root=node('root')
local game=setmetatable({Find=function()return {GetComponent=function()return {sortingLayerID=73} end} end},
    {__call=function(_,name)return node(name).gameObject end})
local vec=setmetatable({zero={x=0,y=0}},{__call=function(_,x,y)return {x=x,y=y} end})
CS={UnityEngine={GameObject=game,Canvas='canvas',RectTransform='rect',UI={GraphicRaycaster='ray'},Vector2=vec,
    Object={Destroy=function(go)go.transform:SetParent(nil,false) end}}}
xlua={load_assembly=function()end};typeof=function(t)return t end
Module={Find=function(_,name)return modules[name] end}
Game={Log=function(_,msg)error(msg) end}
function checkOrder(names,expected)
    local siblings={}
    for _,n in ipairs({'first','_low','second','_mid','_high','last'}) do
        local tr=node(n,root);modules[n]={transform=tr};siblings[#siblings+1]=tr
    end
    Init();assert(ray and canvas.overrideSorting and canvas.sortingOrder==expected and canvas.sortingLayerID==73)
    local host=modules[names[1]].transform.parent
    assert(host~=root and host.parent==root and host.anchorMax.x==1 and host.sizeDelta.x==0)
    for i,n in ipairs(names) do assert(modules[n].transform==host.kids[i]) end
    Init();OnFinish()
    for i,tr in ipairs(siblings) do assert(root.kids[i]==tr) end
end
