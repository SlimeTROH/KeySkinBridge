-- Keep V's PlayNoteKeySkin in charge of all head, tail and body transforms.
-- Only the viewport scale, texture gutters and tiling need adaptation.
notePool={}
do
    local lanes={LANES}
    local stretched={NATIVE_STRETCH}
    local straight=STRAIGHT
    local prevInit,prevUpdate,prevFinish=Init,Update,OnFinish
    local root,screen,baseScale,lastWidth,lastHeight,lastTrack,unity
    local tiled,tiles,flippedTiles,borders={},{},{},{}
    local warmup,rectTick=0,0
    local function restore(sr,t)
        if sr.sprite==t.art then sr.sprite=t.source end
        if t.flipped then sr.transform.localRotation=t.rotation end
        sr.drawMode=t.mode
        t.sizer[t.property]=t.multiplier
        t.sizer:UpdateSpriteSize()
    end
    local function hasBorder(sprite)
        local result=borders[sprite]
        if result==nil then
            local b=sprite.border
            result=b and (b.x>0 or b.y>0 or b.z>0 or b.w>0) or false
            borders[sprite]=result
        end
        return result
    end
    local function reset()
        for sr,t in pairs(tiled) do
            if not sr:Equals(nil) then restore(sr,t) end
        end
        for _,sprite in pairs(tiles) do unity.Object.Destroy(sprite) end
        for _,sprite in pairs(flippedTiles) do unity.Object.Destroy(sprite) end
        if root and not root:Equals(nil) then root.localScale=baseScale end
        root,lastWidth,tiled,tiles,flippedTiles=nil,nil,{},{},{}
        borders,warmup,rectTick={},0,0
    end
    local function updateTiles(items,count)
        for i=0,count-1 do
            local entry=items[i]
            local sr=entry.active and entry.hold and entry.view and entry.view.body
            if sr then
                local t=tiled[sr]
                local sprite=sr.sprite
                local repeatArt=lanes[entry.lane]==true
                local source=t and sprite==t.art and t.source or sprite
                if source and (repeatArt or stretched[entry.lane] and not hasBorder(source)) then
                    if not t then
                        local sizer=sr:GetComponent(typeof(CS.Malody.UI.UISpriteRect))
                        local key=sizer.PixelsPerUnitMultiplier~=nil and 'PixelsPerUnitMultiplier' or 'bamz'
                        local tr=sr.transform
                        t={sizer=sizer,mode=sr.drawMode,property=key,multiplier=sizer[key],rotation=tr.localRotation}
                        tiled[sr]=t
                    end
                    local mode=repeatArt and unity.SpriteDrawMode.Tiled or unity.SpriteDrawMode.Sliced
                    if sprite~=t.art or sr.drawMode~=mode or (t.flipped==true)~=repeatArt then
                        if sprite==t.art then sprite=t.source end
                        local cache=repeatArt and flippedTiles or tiles
                        local art=cache[sprite]
                        if not art then
                            local r=sprite.textureRect
                            local inset=r.height>1 and .5 or 0
                            -- UISpriteRect.UpdateSpriteSize sets RectTransform.pivot from sprite.pivot
                            -- and forces positive localScale. Center-pivot + 180° X rotation flips Y
                            -- in place so Tiled mode anchors at the unclamped tail and scrolls downward.
                            local pivot=unity.Vector2(.5,repeatArt and .5 or 0)
                            art=unity.Sprite.Create(sprite.texture,unity.Rect(r.x,r.y+inset,r.width,r.height-2*inset),
                                pivot,sprite.pixelsPerUnit,0,unity.SpriteMeshType.FullRect)
                            cache[sprite]=art
                        end
                        t.source,t.art=sprite,art
                        local tr=sr.transform
                        if repeatArt then
                            tr.localRotation=unity.Quaternion.Euler(180,0,0)
                            t.flipped=true
                        elseif t.flipped then
                            tr.localRotation=t.rotation
                            t.flipped=false
                        end
                        sr.sprite=art
                        sr.drawMode=mode
                        t.sizer[t.property]=repeatArt and tr.rect.width/art.rect.width or t.multiplier
                        t.sizer:UpdateSpriteSize()
                    end
                elseif t then
                    restore(sr,t)
                    tiled[sr]=nil
                end
            end
        end
    end
    local function resize()
        if not root then return end
        local w,h=screen.width,screen.height
        if w==lastWidth and h==lastHeight then
            if warmup>=30 then
                rectTick=rectTick+1
                if rectTick<60 then return end
                rectTick=0
            else warmup=warmup+1 end
        else warmup,rectTick=0,0 end
        local track=root.rect.width
        if w<=0 or h<=0 or track<=0 or w==lastWidth and h==lastHeight and track==lastTrack then return end
        local ratio=(w/h)*(720/SOURCE_WIDTH)*(1679.506/track)
        root.localScale=unity.Vector3(baseScale.x*ratio,baseScale.y*(straight and ratio or 1),baseScale.z)
        lastWidth,lastHeight,lastTrack=w,h,track
    end
    function Init()
        if prevInit then prevInit() end
        reset()
        if not CS or not xlua then return end
        pcall(function()
            xlua.load_assembly('UnityEngine.CoreModule')
            xlua.load_assembly('Framework')
            unity=CS.UnityEngine
            screen=unity.Screen
            local go=unity.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
            if not go then return end
            root=go.transform
            baseScale=root.localScale
            if next(lanes) or next(stretched) then notePool.tiles=updateTiles end
            resize()
        end)
    end
    function Update()
        if prevUpdate then prevUpdate() end
        resize()
    end
    function OnFinish(...)
        notePool.tiles=nil
        reset()
        if prevFinish then return prevFinish(...) end
    end
end
