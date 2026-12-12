-- Preserve the width of each legacy image and re-space the native score row.
-- 4.3.7 0x4F624B uses glyph 0's advance unless the score element sets type.
do
    local rows={GLYPH_ROWS}
    local previousInit,previousUpdate,previousRetry,previousFinish=Init,Update,OnRetry,OnFinish
    local numbers={}
    local vector2,imageType

    local function layout(force)
        for _,entry in ipairs(numbers) do
            local number,rect=entry.number,entry.rect
            local height=number.displayHeight
            local version=scoreVersions and scoreVersions[entry.name]
            local count=rect.childCount
            if height>0 and (force or not version or entry.version~=version or entry.count~=count or entry.height~=height) then
                entry.version,entry.count,entry.height=version,count,height
                local scale=height/entry.sourceHeight
                local defaultWidth=entry.sourceWidth*scale
                local left,last=0,nil
                for i=0,count-1 do
                    local glyph=entry.glyphs[i]
                    if glyph==nil then
                        local child=rect:GetChild(i)
                        local image=child:GetComponent(imageType)
                        glyph=image and {rect=child,image=image} or false
                        entry.glyphs[i]=glyph
                    end
                    -- UIDynamicNumber reuses its children and hides unused ones
                    -- by zeroing Image.color.a, independent of the row CanvasGroup.
                    local sprite=glyph and glyph.image.color.a>0 and glyph.image.sprite
                    if sprite then
                        if glyph.sprite~=sprite then
                            glyph.sprite=sprite
                            glyph.size=entry.dimensions[sprite.name:gsub('%.png$','')]
                        end
                        local size=glyph.size
                        if not size then size={sprite.textureRect.width,sprite.textureRect.height};glyph.size=size end
                        local w,h=size[1]*scale,size[2]*scale
                        local child=glyph.rect
                        local bounds=child.sizeDelta
                        if math.abs(bounds.x-w)>.0001 or math.abs(bounds.y-h)>.0001 then
                            child.sizeDelta=vector2(w,h)
                        end
                        local pos=child.anchoredPosition
                        if math.abs(pos.x-left)>.0001 then child.anchoredPosition=vector2(left,pos.y) end
                        last=entry.proportional and w or defaultWidth
                        left=left+last*entry.factor
                    end
                end
                -- The trailing advance uses one unscaled spacing unit.
                if last then
                    local width=left+(1-entry.factor)*last
                    local bounds=rect.sizeDelta
                    if math.abs(bounds.x-width)>.0001 then rect.sizeDelta=vector2(width,bounds.y) end
                end
            end
        end
    end

    local function update(force)
        local ok,err=pcall(layout,force)
        if not ok then numbers={};Game:Log('KeyBridge number layout: '..tostring(err)) end
    end

    function Init()
        if previousInit then previousInit() end
        numbers={}
        local ok,err=pcall(function()
            xlua.load_assembly('Framework')
            xlua.load_assembly('UnityEngine.UI')
            local unity=CS.UnityEngine
            vector2,imageType=unity.Vector2,typeof(unity.UI.Image)
            local numberType=typeof(CS.Malody.UI.UIDynamicNumber)
            for _,r in ipairs(rows) do
                local mod=Module:Find(r[1])
                local number=mod and mod.gameObject:GetComponentInChildren(numberType,true)
                if number then
                    numbers[#numbers+1]={name=r[1],number=number,rect=number.transform,glyphs={},factor=r[2],
                        proportional=r[3],sourceWidth=r[4],sourceHeight=r[5],dimensions=r[6]}
                end
            end
            layout()
        end)
        if not ok then numbers={};Game:Log('KeyBridge number setup: '..tostring(err)) end
    end

    function Update(...)
        if previousUpdate then previousUpdate(...) end
        if #numbers>0 then update() end
    end
    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        if #numbers>0 then update(true) end
    end
    function OnFinish(...)
        numbers={}
        if previousFinish then return previousFinish(...) end
    end
end
