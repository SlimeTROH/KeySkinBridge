-- V's Composer creates a TouchAreaUIRect for each Key touch module.
-- Keep its layout and key index; let PlayInput raycast the authored shape.
do
    local shapes = {SHAPES}
    local previousInit, previousUpdate, previousRetry, previousFinish = Init, Update, OnRetry, OnFinish
    local mounted, waiting, disabled = {}, 0, false
    local unity, play
    local function setUp()
        if not unity then
            xlua.load_assembly('Assembly-CSharp')
            xlua.load_assembly('UnityEngine.CoreModule')
            unity, play = CS.UnityEngine, CS.Malody.Play
        end
        for i, shape in ipairs(shapes) do
            local item = mounted[i]
            if not item then
                local mod = Module:Find('touch-'..shape.lane)
                if not mod then return false end
                local rect = mod.gameObject:GetComponent(typeof(play.TouchAreaUIRect))
                if not rect then return false end
                local parent = mod.transform
                if parent.rect.width <= 0 or parent.rect.height <= 0 then return false end
                local go = unity.GameObject('KeyBridge Touch '..shape.lane)
                go:SetActive(false)
                go.transform:SetParent(parent, false)
                item = {go=go, rect=rect, parent=parent, originalEnabled=rect.enabled}
                mounted[i] = item
                local area = go:AddComponent(shape.circle and typeof(play.TouchAreaCircle) or typeof(play.TouchAreaPolygon))
                -- V's IL2CPP metadata uses renamed PropertyInfo entries even though
                -- the compiled getter/setter names are preserved.
                local keyProp=area.KeyIndex~=nil and 'KeyIndex' or 'behu'
                local orderProp=rect.SortOrder~=nil and 'SortOrder' or 'behv'
                area[keyProp] = shape.lane - 1
                area[orderProp] = rect[orderProp]
                area.allowSlide, area.penetrate = rect.allowSlide, rect.penetrate
                if shape.circle then area.radius = 0.5
                else
                    local points = CS.System.Array.CreateInstance(typeof(unity.Vector2), 3)
                    for j=0,2 do points[j] = unity.Vector2(shape.vertices[j*2+1],shape.vertices[j*2+2]) end
                    area.vertices = points
                end
            end
            local r = item.parent.rect
            if item.w ~= r.width or item.h ~= r.height or item.x ~= r.xMin or item.y ~= r.yMin then
                item.w,item.h,item.x,item.y = r.width,r.height,r.xMin,r.yMin
                item.go.transform.localScale = unity.Vector3(r.width,r.height,1)
                item.go.transform.localPosition = unity.Vector3(shape.circle and r.center.x or r.xMin,shape.circle and r.center.y or r.yMin,0)
            end
        end
        if not mounted.active then
            for _,entry in ipairs(mounted) do entry.go:SetActive(true);entry.rect.enabled=false end
            mounted.active=true
        end
        return true
    end
    local function clear()
        for _,item in ipairs(mounted) do
            if not item.go:Equals(nil) then item.go:SetActive(false); unity.Object.Destroy(item.go) end
            if not item.rect:Equals(nil) then item.rect.enabled=item.originalEnabled end
        end
        mounted, waiting, disabled = {}, 0, false
    end
    function Init()
        clear()
        if previousInit then previousInit() end
    end
    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        for _,item in ipairs(mounted) do
            if item.go:Equals(nil) or item.rect:Equals(nil) then clear();return end
        end
    end
    function Update()
        if previousUpdate then previousUpdate() end
        if disabled then return end
        local ok,ready = pcall(setUp)
        if ok and ready then return end
        waiting=waiting+1
        if not ok or waiting>120 then
            clear()
            disabled=true;Game:Log('KeyBridge touch: '..tostring(ready))
        end
    end
    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
