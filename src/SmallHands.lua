-- [KeyBridge-SmallHands-Begin]
do
    local scale,aspect=HAND_SCALE,HAND_ASPECT
    local widths={HAND_WIDTHS}
    local init,update,retry,finish=Init,Update,OnRetry,OnFinish
    local u,cam,bg,mask,bar,oldBar
    local cameras,canvases,panels,originals
    local lastW,lastH,tick
    local function present(x) return x and not x:Equals(nil) end
    local function reset()
        if not u then return end
        if present(mask) then mask:SetActive(false); u.Object.Destroy(mask) end
        for c,v in pairs(cameras) do
            if present(c) then c.rect=v[1]; if c==cam then c.fieldOfView=v[2] end end
        end
        for c,v in pairs(canvases) do
            if present(c) then
                c.scaleFactor=v[1]
                if present(v[2]) then v[2].enabled=v[3] end
            end
        end
        for t,d in pairs(originals) do if present(t) then t.sizeDelta=d end end
        if present(bar) then
            bar.anchorMin=oldBar[1]; bar.anchorMax=oldBar[1]; bar.localScale=oldBar[2]
        end
        mask,bar,cam,bg,u=nil,nil,nil,nil,nil
        cameras,canvases,originals,panels=nil,nil,nil,nil
    end
    local function panel(n,l,b,r,t)
        local tr=panels[n]
        if not tr then
            local obj=u.GameObject("Matte"..n)
            local image=obj:AddComponent(typeof(u.UI.Image))
            image.color=u.Color(0,0,0,1)
            image.raycastTarget=false
            tr=obj.transform
            tr:SetParent(mask.transform,false)
            panels[n]=tr
        end
        tr.anchorMin=u.Vector2(l,b); tr.anchorMax=u.Vector2(r,t)
        tr.offsetMin=u.Vector2(0,0); tr.offsetMax=u.Vector2(0,0)
    end
    local function layout(force)
        local w,h=u.Screen.width,u.Screen.height
        if w<=0 or h<=0 or (not force and w==lastW and h==lastH) then return end
        lastW,lastH=w,h
        local z=scale*math.min(w/aspect,h)/1080
        local rw,rh=1080*aspect*z/w,1080*z/h
        local x,y=(1-rw)/2,(1-rh)/2
        local viewport=u.Rect(x,y,rw,rh)
        local fit=math.min(1,1080*aspect/1680)
        for c in pairs(cameras) do c.rect=viewport end
        cam.fieldOfView=fit==1 and 71.4495087 or math.deg(2*math.atan(0.72/fit))
        for c,v in pairs(canvases) do
            local f=v[4]
            c.scaleFactor=z*(f==1 and fit or f==2 and math.min(1,1080*aspect/1920) or 1)
        end
        -- Screen-space images are measured in physical screen percentages once
        -- at load time. Rebuild widths from their declared units, never compound.
        for name,pct in pairs(widths) do
            local m=Module:Find(name)
            if m and m.transform then
                local tr=m.transform
                if not originals[tr] then originals[tr]=tr.sizeDelta end
                tr.sizeDelta=u.Vector2(10.8*aspect*pct,tr.sizeDelta.y)
            end
        end
        local obj=u.GameObject.Find('KeyBridge_OsuHitBar/BarRoot')
        if obj then
            if not present(bar) or obj.transform~=bar then
                bar=obj.transform
                oldBar={bar.anchorMin,bar.localScale}
            end
            local anchor=u.Vector2(x+rw*oldBar[1].x,y+rh*oldBar[1].y)
            bar.anchorMin=anchor; bar.anchorMax=anchor
            bar.localScale=u.Vector3(oldBar[2].x*rh,oldBar[2].y*rh,1)
        end
        panel(1,0,0,x,1);panel(2,1-x,0,1,1)
        panel(3,x,0,1-x,y);panel(4,x,1-y,1-x,1)
    end
    local function setup()
        if not CS or not xlua then return end
        xlua.load_assembly("UnityEngine.CoreModule")
        xlua.load_assembly("UnityEngine.UIModule")
        xlua.load_assembly("UnityEngine.UI")
        cameras,canvases,panels,originals={},{},{},{}
        u=CS.UnityEngine
        cam=assert(u.GameObject.Find("RootPlay/Camera")):GetComponent(typeof(u.Camera))
        cameras[cam]={cam.rect,cam.fieldOfView}
        local b=u.GameObject.Find("CameraBG")
        if b then
            bg=b:GetComponent(typeof(u.Camera))
            if bg then cameras[bg]={bg.rect} end
        end
        for _,path in ipairs({'RootPlay/Foreground','RootPlay/Background','RootPlay/Top UI',
                             'RootPlay/Track 3D','RootPlay/Track UI','CanvasBG'}) do
            local go=u.GameObject.Find(path)
            local c=go and go:GetComponent(typeof(u.Canvas))
            if c then
                local s=go:GetComponent(typeof(u.UI.CanvasScaler))
                local kind=path:find('/Track ',1,true) and 1 or path=='RootPlay/Top UI' and 2 or 0
                canvases[c]={c.scaleFactor,s,s and s.enabled,kind}
                if s then s.enabled=false end
            end
        end
        mask=u.GameObject("KeyBridge_SmallHands")
        local cv=mask:AddComponent(typeof(u.Canvas))
        -- Behind menu and result overlays. Input stays with V's normal raycaster.
        cv.renderMode=u.RenderMode.ScreenSpaceOverlay
        cv.sortingOrder=-2
        tick=0
        layout(true)
    end
    local function failed(err)
        pcall(reset)
        u=nil
        Game:Log('KeyBridge viewport: '..tostring(err))
    end
    function Init(...)
        reset()
        if init then init(...) end
        local ok,err=pcall(setup)
        if not ok then failed(err) end
    end
    function Update(...)
        if u then
            tick=tick+1
            if tick==2 or tick%60==0 then
                local ok,err=pcall(layout,tick==2)
                if not ok then failed(err) end
            end
        end
        if update then update(...) end
    end
    function OnRetry(...)
        if retry then retry(...) end
        if u then tick=0 end
    end
    function OnFinish(...)
        pcall(reset)
        if finish then return finish(...) end
    end
end
-- [KeyBridge-SmallHands-End]
