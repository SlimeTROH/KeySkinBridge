-- Keep source UI that belongs between the measure and note containers in that band.
do
    local names={BAR_MODULES}
    local previousInit,previousFinish=Init,OnFinish
    local u,groups,parts
    local function clear()
        if not groups then return end
        for _,p in ipairs(parts) do
            if not p.tr:Equals(nil) and not p.parent:Equals(nil) then p.tr:SetParent(p.parent,false) end
        end
        for _,g in pairs(groups) do
            if not g.tr:Equals(nil) then
                g.tr.gameObject:SetActive(false)
                g.tr:SetAsLastSibling()
                u.Object.Destroy(g.tr.gameObject)
            end
        end
        table.sort(parts,function(a,b)return a.index<b.index end)
        for _,p in ipairs(parts) do if not p.tr:Equals(nil) then p.tr:SetSiblingIndex(p.index) end end
        groups,parts=nil,nil
    end
    local function setup()
        xlua.load_assembly('UnityEngine.UIModule')
        xlua.load_assembly('UnityEngine.UI')
        u=CS.UnityEngine
        local canvasType=typeof(u.Canvas)
        local bars=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Bars')
        if not bars then return end
        local layer=bars:GetComponent(canvasType).sortingLayerID
        groups,parts={},{}
        -- Capture every native index before moving the first module.
        for _,name in ipairs(names) do
            local m=Module:Find(name)
            if m then parts[#parts+1]={tr=m.transform,parent=m.transform.parent,index=m.transform:GetSiblingIndex()} end
        end
        for _,p in ipairs(parts) do
            local id=p.parent:GetInstanceID()
            local g=groups[id]
            if not g then
                local obj=u.GameObject('KeyBridge measure order',typeof(u.RectTransform))
                g={tr=obj.transform};groups[id]=g
                obj.layer=p.parent.gameObject.layer
                g.tr:SetParent(p.parent,false)
                g.tr.anchorMin,g.tr.anchorMax=u.Vector2(0,0),u.Vector2(1,1)
                g.tr.pivot=p.parent.pivot
                g.tr.anchoredPosition,g.tr.sizeDelta=u.Vector2.zero,u.Vector2.zero
                local canvas=obj:AddComponent(canvasType)
                canvas.overrideSorting=true;canvas.sortingLayerID=layer;canvas.sortingOrder=BAND_ORDER
                local ray=typeof(u.UI.GraphicRaycaster)
                if p.parent:GetComponentInParent(ray,true) then obj:AddComponent(ray) end
            end
            p.tr:SetParent(g.tr,false)
        end
    end
    function Init()
        if previousInit then previousInit() end
        clear()
        local ok,err=pcall(setup)
        if not ok then clear();Game:Log('KeyBridge measure order: '..tostring(err)) end
    end
    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
