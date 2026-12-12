-- V creates and pools PlayBarKey for the chart's own measure boundaries. Its
-- renderer uses the supplied sprite, while its update writes only (0, distance, 0).
-- Apply the 4.x image endpoints after that update, keeping the chart carrier intact.
do
    local nearX,nearY,farX,farY,nearW,nearH,farW,farH,anchorX,anchorY,angle,rotation,flipX,flipY,order=BAR_LAYOUT
    local prevInit,prevFinish=Init,OnFinish
    local u,root,eye,layer,viewType,rendererType,callback,flags,fields,items
    local angleRad=math.rad(angle)
    local c,si=math.cos(math.rad(rotation)),math.sin(math.rad(rotation))
    local eyeDistance=1/1.1566
    local halfView=math.atan(.5/eyeDistance)
    local stretch=math.cos(halfView)/math.cos(halfView+angleRad)
    local depth=stretch*math.sin(angleRad)/eyeDistance
    local cosAngle=stretch*math.cos(angleRad)
    local nearDepth,farDepth=10/(720*eyeDistance),1+4/eyeDistance
    local function point(x,y)
        local divisor=1+y*depth
        if divisor<nearDepth or divisor>farDepth then return nil end
        local sx=.5+(x-.5)/divisor
        local sy=.5+(cosAngle*y-.5)/divisor
        -- V strips ViewportPointToRay and InverseTransformVector. Intersect
        -- the ray through two available viewport samples with the bar plane.
        local origin=root:InverseTransformPoint(eye:ViewportToWorldPoint(u.Vector3(sx,sy,0)))
        local probe=root:InverseTransformPoint(eye:ViewportToWorldPoint(u.Vector3(sx,sy,1000)))
        local dz=probe.z-origin.z
        if math.abs(dz)<.000001 then return nil end
        local distance=-origin.z/dz
        return origin.x+(probe.x-origin.x)*distance,origin.y+(probe.y-origin.y)*distance
    end
    local function field(obj,name)
        local f=fields[name]
        if not f then
            local typ=obj:GetType()
            while typ and not f do f=typ:GetField(name,flags);typ=typ.BaseType end
            assert(f,'missing Key bar field '..name);fields[name]=f
        end
        return f:GetValue(obj)
    end
    local function restoreOrder(item)
        if item and item.originalOrder~=nil and not item.renderer:Equals(nil) and item.renderer.sortingOrder==order then
            item.renderer.sortingOrder=item.originalOrder
        end
    end
    local function update()
        for i=0,root.childCount-1 do
            local tr=root:GetChild(i)
            if tr.gameObject.activeInHierarchy then
                local item=items[i]
                if not item or item.transform~=tr then
                    restoreOrder(item)
                    item={transform=tr,view=tr:GetComponent(viewType),renderer=tr:GetComponent(rendererType)}
                    if item.renderer then item.originalOrder=item.renderer.sortingOrder end
                    items[i]=item
                end
                local sr=item.renderer
                if sr and sr.sortingOrder~=order then sr.sortingOrder=order end
                local sprite=sr and sr.sprite
                local carrier=item.view and field(item.view,'szs')
                if sprite and carrier then
                    -- 0x35F951..0x35F986 uses StartY and the carrier HS. Reading
                    -- these avoids feeding our own previous transform into the path.
                    local y=field(carrier,'gea').displayY
                    local t=layer:CalculateDeltaY(y,field(carrier,'sya'),false)/632.5
                    if t>1 then
                        tr.localScale=u.Vector3(0,0,1)
                    else
                        local s=math.max(0,t)
                        local w,h=nearW+(farW-nearW)*s,nearH+(farH-nearH)*s
                        local x,py=nearX+(farX-nearX)*t,nearY+(farY-nearY)*t
                        local aspect=u.Screen.width/math.max(1,u.Screen.height)
                        local wx,wy=w*c,w*aspect*si
                        local hx,hy=-h*si/aspect,h*c
                        x=x+(.5-anchorX)*wx+(.5-anchorY)*hx
                        py=py+(.5-anchorX)*wy+(.5-anchorY)*hy
                        local cx,cy=point(x,py)
                        local rx,ry=point(x+wx*.5,py+wy*.5)
                        local ux,uy=point(x+hx*.5,py+hy*.5)
                        if cx and rx and ux then
                            local dx,dy=rx-cx,ry-cy
                            local pixel=sprite.rect
                            if pixel.width>0 and pixel.height>0 then
                                local unit=2*sprite.pixelsPerUnit
                                tr.localPosition=u.Vector3(cx,cy,0)
                                tr.localRotation=u.Quaternion.Euler(0,0,math.deg(math.atan(dy,dx)))
                                tr.localScale=u.Vector3(flipX*unit*math.sqrt(dx*dx+dy*dy)/pixel.width,
                                    flipY*unit*math.sqrt((ux-cx)^2+(uy-cy)^2)/pixel.height,1)
                            end
                        else
                            tr.localScale=u.Vector3(0,0,1)
                        end
                    end
                end
            end
        end
    end
    local function detach()
        if callback then
            local old=callback;callback=nil
            local ok,err=pcall(function()
                local event=layer.onAfterUpdate
                old=u.Events.UnityAction(old)
                if event.RemoveListener then event:RemoveListener(old)
                else removeUnityListener(event,old) end
            end)
            if not ok then Game:Log('KeyBridge measure listener: '..tostring(err)) end
        end
        if items then for _,item in pairs(items) do restoreOrder(item) end end
    end
    function Init()
        if prevInit then prevInit() end
        local ok,err=pcall(function()
            detach()
            u=CS.UnityEngine;xlua.load_assembly('Assembly-CSharp')
            root=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Bars').transform
            eye=u.GameObject.Find('RootPlay/Camera'):GetComponent(typeof(u.Camera))
            layer=root:GetComponent(typeof(CS.Malody.Play.BarLayer))
            viewType,rendererType=typeof(CS.Malody.Scene.Play.Note.PlayBarKey),typeof(u.SpriteRenderer)
            fields,items={},{}
            flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
            local function listener()
                local good,why=pcall(update)
                if not good then detach();Game:Log('KeyBridge measure bars: '..tostring(why)) end
            end
            layer.onAfterUpdate:AddListener(listener)
            callback=listener
        end)
        if not ok then Game:Log('KeyBridge measure bars: '..tostring(err)) end
    end
    function OnFinish(...)
        detach()
        if prevFinish then return prevFinish(...) end
    end
end
