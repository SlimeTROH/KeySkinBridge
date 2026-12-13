-- Standalone non-destructive LN tail shortening for any native Malody V skin.
-- Zero-allocation hot path for IL2CPP/xLua (zero UnityEngine.*Wrap):
--   1. Subscribes to NoteLayer.onAfterUpdate + List<T>._version to track active hold notes.
--   2. Samples NoteLayer:CalculateDeltaY just twice per frame (pure doubles) to cull off-screen
--      lookahead holds and compute hold heights with ZERO Vector2/Vector3 struct boxing!
--   3. Checks PlayKeyTrackScaledObject once on note root (native V prefabs have root scale = 1
--      even on 3D tilted tracks) so Transform.localScale is never boxed per frame.
--   4. Drives UISpriteRect:UpdateSpriteSize() directly from pre-allocated sizeDelta constants
--      (v2TailCut / v2Zero / cachedSdVec / cachedTpVec) -> ZERO per-frame Lua userdata/GC churn!
-- Wrap in a local function so LnCutStandalone never consumes the host chunk's 200-local budget.
local function installKeyBridgeLnCut()
    local lnCutPx=LN_CUT_PX
    local prevInit,prevRetry,prevInput,prevUpdate,prevFinish=Init,OnRetry,OnInput,Update,OnFinish
    local abs=math.abs
    local unity,root,camera,widget,layer,screen,v2,v3,spriteType,uiRectType,scaledType,simple
    local vZero,vUp100,v2Zero,v2TailCut,v2BodyHalfCut
    local beforeCb,afterCb,afterUpdateCb
    local poolField,versionField,lastPool,lastVersion,lastChildCount
    local viewType,szuField,speedFactor=nil,nil,1.0
    local laneDown,pendingRelease,hasPendingRelease={},{},false
    local hasScaleComp,hasAffine,hasSeenInput=true,false,false
    local cache,activeHolds,saved={},{},{}
    local cachedCount,activeHoldCount,savedCount=0,0,0
    local lastW,lastH,cachedBaseCut,cachedTopY,cutTick=0,0,0,1e9,0
    local lastTailCutUnits=-1

    local function restoreCut(safe)
        if savedCount==0 then return end
        for i=savedCount,1,-1 do
            local s=saved[i]
            saved[i]=nil
            local hsr=s.headSr
            if hsr and s.hidHead and (not safe or not hsr:Equals(nil)) then
                hsr.enabled=true
            end
            local bsr=s.bodySr
            if bsr and (not safe or not bsr:Equals(nil)) then
                if s.hidBody then bsr.enabled=true end
                if s.hasDelta then s.bodyTr.sizeDelta=s.bodyDelta end
                if s.hasScale then s.bodyTr.localScale=s.bodyScale end
                if s.hasSize then bsr.size=s.bodySize end
                if s.hasBodyPos then s.bodyTr.anchoredPosition=s.bodyPos end
                if s.syncUi and s.bodyUi then s.bodyUi:UpdateSpriteSize() end
            end
            local tsr=s.tailSr
            if tsr and (not safe or not tsr:Equals(nil)) then
                if s.hidTail then tsr.enabled=true end
                if s.hasTailPos then s.tailTr.anchoredPosition=s.tailPos end
            end
        end
        savedCount=0
    end

    local function refreshMetrics()
        local w,h=screen.width,screen.height
        cutTick=cutTick+1
        if w==lastW and h==lastH and cachedBaseCut>0 and cutTick<600 then
            return cachedBaseCut,cachedTopY
        end
        lastW,lastH,cutTick=w,h,0
        local p0=camera:WorldToViewportPoint(root:TransformPoint(vZero))
        local p1=camera:WorldToViewportPoint(root:TransformPoint(vUp100))
        local dy=abs(p1.y-p0.y)
        local cut=0
        if dy>0.0001 then
            cut=lnCutPx/(dy*7.2)
            local topUnits=((1.15-p0.y)/dy)*100
            if topUnits>100 then cachedTopY=topUnits else cachedTopY=1e9 end
        elseif widget then
            local travel=widget:GetNoteDistanceFromDeltaY(632.5,true)
            if travel>0 then cut=lnCutPx*(travel/720.0) end
            cachedTopY=1e9
        end
        cachedBaseCut=cut
        if abs(cut-lastTailCutUnits)>0.005 then
            lastTailCutUnits=cut
            v2TailCut=v2(0,-cut)
            v2BodyHalfCut=v2(0,-cut*0.5)
        end
        return cut,cachedTopY
    end

    local function syncEntrySprite(e)
        local bsr=e.bodySr
        local sp=bsr and bsr.sprite
        if sp and sp~=e.sprite then
            e.sprite=sp
            e.isSimple=(bsr.drawMode==simple)
            local r=sp.rect
            e.spPivotY=(r.height>0) and (sp.pivot.y/r.height) or 0.5
            if e.isSimple then
                e.ppuDivH=(r.height>0) and (sp.pixelsPerUnit/r.height) or 0
            else
                local sy=abs(e.bodyTr.localScale.y)
                e.cachedBodySy=(sy>=0.00001) and sy or 1
            end
            e.lastOrigY=nil
        end
    end

    local function readHoldTiming(e)
        if not e.view or not szuField then return end
        local carrier=szuField:GetValue(e.view)
        if not carrier then return end
        e.lane=(carrier.syf or 0)+1
        if type(carrier.ikf)=='number' then
            e.startMs,e.endMs=carrier.ikf,carrier.ikk
        else
            local nd=carrier.syd
            e.startMs=nd and nd.start and nd.start.Offset or 0
            e.endMs=(nd and nd['end']) and nd['end'].Offset or e.startMs
        end
        local gea,gef,hs=carrier.gea,carrier.gef,carrier.sya
        if gea and gef and type(hs)=='number' and hs>0 then
            local sy,ey=gea.displayY,gef.displayY
            if type(sy)=='number' and type(ey)=='number' and ey>=sy then
                e.startY,e.endY,e.hs,e.hasY=sy,ey,hs,true
            end
        end
    end

    local function scanActiveHolds(force)
        local count=root.childCount
        if (not force) and versionField then
            local pool=poolField:GetValue(layer)
            if pool then
                local ver=versionField:GetValue(pool)
                if pool==lastPool and ver==lastVersion and count==lastChildCount then
                    return
                end
                lastPool,lastVersion,lastChildCount=pool,ver,count
            else
                lastPool=nil
            end
        end
        if count<cachedCount then
            cache={}
            cachedCount=0
        end
        for i=cachedCount,count-1 do
            local tr=root:GetChild(i)
            local headTr=tr:Find('Head')
            local bodyTr=tr:Find('Body')
            local tailTr=tr:Find('Tail')
            local headSr=headTr and headTr:GetComponent(spriteType) or nil
            local bodySr=bodyTr and bodyTr:GetComponent(spriteType) or nil
            local tailSr=tailTr and tailTr:GetComponent(spriteType) or nil
            local bodyUi=(bodyTr and uiRectType) and bodyTr:GetComponent(uiRectType) or nil
            local view=viewType and tr:GetComponent(viewType) or nil
            local rootScaled=(hasScaleComp and scaledType and tr:GetComponent(scaledType)~=nil) or false
            local bodyZero,bodySdZero=false,false
            local origBp,origBpX,origBpY=nil,0,0
            local origSd,origSdX,origSdY=nil,0,0
            if bodyTr then
                local bp=bodyTr.anchoredPosition
                origBp,origBpX,origBpY=bp,bp.x,bp.y
                bodyZero=(abs(origBpX)<0.001 and abs(origBpY)<0.001)
                local bsd=bodyTr.sizeDelta
                origSd,origSdX,origSdY=bsd,bsd.x,bsd.y
                bodySdZero=(abs(origSdX)<0.001 and abs(origSdY)<0.001)
            end
            local tailZero=false
            local origTp,origTpX,origTpY=nil,0,0
            if tailTr then
                local tp=tailTr.anchoredPosition
                origTp,origTpX,origTpY=tp,tp.x,tp.y
                tailZero=(abs(origTpX)<0.001 and abs(origTpY)<0.001)
            end
            cache[i]={
                tr=tr,
                view=view,
                rootScaled=rootScaled,
                headSr=headSr,
                bodyTr=bodyTr,
                bodyGo=bodyTr and bodyTr.gameObject or nil,
                bodySr=bodySr,
                bodyUi=bodyUi,
                bodyZero=bodyZero,
                bodySdZero=bodySdZero,
                origBp=origBp,origBpX=origBpX,origBpY=origBpY,
                origSd=origSd,origSdX=origSdX,origSdY=origSdY,
                bodyPivotY=bodyTr and bodyTr.pivot.y or 0,
                tailTr=tailTr,
                tailGo=tailTr and tailTr.gameObject or nil,
                tailSr=tailSr,
                tailZero=tailZero,
                origTp=origTp,origTpX=origTpX,origTpY=origTpY,
                wasActive=false,startMs=0,endMs=0,lane=1,wasHeld=false,everHeld=false,vanished=false,
                hasY=false,startY=0,endY=0,hs=1,
                sprite=nil,isSimple=false,spPivotY=0.5,ppuDivH=0,cachedBodySy=1,
                lastOrigX=nil,lastOrigY=nil,lastOrigZ=nil,lastCutU=nil,cachedCutVec=nil,
                lastSdCut=nil,cachedSdVec=nil,
                lastBpShift=nil,cachedBpVec=nil,
                lastTpCut=nil,cachedTpVec=nil,
                rec={headSr=headSr,bodySr=bodySr,bodyTr=bodyTr,bodyUi=bodyUi,tailSr=tailSr,tailTr=tailTr}
            }
        end
        cachedCount=count

        local n=0
        for i=0,count-1 do
            local e=cache[i]
            if e.bodySr and e.bodyGo.activeInHierarchy and (e.bodySr.enabled or (e.tailSr and e.tailSr.enabled)) then
                syncEntrySprite(e)
                if not e.wasActive then
                    e.wasActive=true
                    e.wasHeld,e.everHeld,e.vanished=false,false,false
                    e.startMs,e.endMs=0,0
                    e.hasY=false
                    if (not e.bodySdZero) and e.bodyTr then
                        local bsd=e.bodyTr.sizeDelta
                        e.origSd,e.origSdX,e.origSdY,e.lastSdCut=bsd,bsd.x,bsd.y,nil
                    end
                    if (not e.bodyZero) and e.bodyTr then
                        local bp=e.bodyTr.anchoredPosition
                        e.origBp,e.origBpX,e.origBpY,e.lastBpShift=bp,bp.x,bp.y,nil
                    end
                    if (not e.tailZero) and e.tailTr then
                        local tp=e.tailTr.anchoredPosition
                        e.origTp,e.origTpX,e.origTpY,e.lastTpCut=tp,tp.x,tp.y,nil
                    end
                    pcall(readHoldTiming,e)
                end
                n=n+1
                activeHolds[n]=e
            else
                e.wasActive=false
            end
        end
        for i=n+1,activeHoldCount do activeHolds[i]=nil end
        activeHoldCount=n
    end

    local function applyCut()
        if lnCutPx<=0.5 then return end
        local baseCut,topY=refreshMetrics()
        if baseCut<=0.01 then return end
        if not afterUpdateCb then scanActiveHolds(true) end
        if activeHoldCount==0 then return end

        local dy0,dScale,useFrameAff=0,0,false
        if hasAffine then
            dy0=layer:CalculateDeltaY(0,1,false)
            local dy1=layer:CalculateDeltaY(632.5,1,false)
            dScale=(dy1-dy0)/632.5
            useFrameAff=(abs(dScale)>1e-6)
        end

        for idx=1,activeHoldCount do
            local e=activeHolds[idx]
            local tr=e.tr
            local useAff=useFrameAff and e.hasY
            local hDy,tDy=0,0
            if useAff then
                hDy=(dy0+dScale*e.startY)*e.hs
                if hDy>1200 then goto nextHold end
                tDy=(dy0+dScale*e.endY)*e.hs
                if tDy<-450 then goto nextHold end
            else
                if tr.localPosition.y>topY then goto nextHold end
            end

            local headSr=e.headSr
            local bodyTr,bodySr=e.bodyTr,e.bodySr
            local tailTr,tailSr=e.tailTr,e.tailSr
            local rec=e.rec
            rec.hidHead=false
            rec.hidBody=false
            rec.hidTail=false
            rec.hasDelta=false
            rec.hasScale=false
            rec.hasSize=false
            rec.hasBodyPos=false
            rec.hasTailPos=false
            rec.syncUi=false

            if e.vanished then
                if headSr and headSr.enabled then headSr.enabled=false; rec.hidHead=true end
                if bodySr and bodySr.enabled then bodySr.enabled=false; rec.hidBody=true end
                if tailSr and tailSr.enabled then tailSr.enabled=false; rec.hidTail=true end
                savedCount=savedCount+1
                saved[savedCount]=rec
            else
                local noteSy=1
                if e.rootScaled then
                    noteSy=abs(tr.localScale.y)
                    if noteSy<0.0001 then noteSy=1 end
                end
                local cutUnits=(noteSy==1) and baseCut or (baseCut/noteSy)

                local hideAll=false
                local usedUiFast=false
                if (not e.isSimple) and e.bodyUi and useAff then
                    -- Zero-allocation fast path: pure float height check + UISpriteRect C++ sync
                    usedUiFast=true
                    local tDist=widget:GetNoteDistanceFromDeltaY(tDy,true)
                    if hDy>0 then
                        local hDist=widget:GetNoteDistanceFromDeltaY(hDy,true)
                        if (tDist-hDist)<=cutUnits+0.05 then hideAll=true end
                    elseif tDist<=cutUnits+20 then
                        local hDistRaw=widget:GetNoteDistanceFromDeltaY(hDy,true)
                        if (tDist-hDistRaw)<=cutUnits+0.05 then
                            hideAll=true
                        elseif e.wasHeld then
                            if tDist<=cutUnits+0.05 then hideAll=true end
                        elseif not hasSeenInput then
                            -- AutoPlay fallback only during the final ~80ms of a hold
                            local cur=bodySr.size
                            if cur.y<=(cutUnits/e.cachedBodySy)+0.0005 then hideAll=true end
                        end
                    end
                elseif e.isSimple then
                    if e.ppuDivH>0 then
                        local sc=bodyTr.localScale
                        local h=abs(sc.y)/e.ppuDivH
                        if h<=cutUnits+0.05 then
                            hideAll=true
                        else
                            local sy=(sc.y<0 and -1 or 1)*((h-cutUnits)*e.ppuDivH)
                            if e.lastOrigX~=sc.x or e.lastOrigY~=sc.y or e.lastOrigZ~=sc.z or e.lastCutU~=cutUnits then
                                e.lastOrigX,e.lastOrigY,e.lastOrigZ,e.lastCutU=sc.x,sc.y,sc.z,cutUnits
                                e.cachedCutVec=v3(sc.x,sy,sc.z)
                            end
                            rec.bodyScale,rec.hasScale=sc,true
                            bodyTr.localScale=e.cachedCutVec
                        end
                    end
                else
                    local bsy=e.cachedBodySy
                    local cur=bodySr.size
                    local cutSizeY=cutUnits/bsy
                    if cur.y<=cutSizeY+0.0005 then
                        hideAll=true
                    else
                        if e.lastOrigX~=cur.x or e.lastOrigY~=cur.y or e.lastCutU~=cutSizeY then
                            e.lastOrigX,e.lastOrigY,e.lastCutU=cur.x,cur.y,cutSizeY
                            e.cachedCutVec=v2(cur.x,cur.y-cutSizeY)
                        end
                        rec.bodySize,rec.hasSize=cur,true
                        bodySr.size=e.cachedCutVec
                    end
                end

                if hideAll then
                    bodySr.enabled=false
                    rec.hidBody=true
                    if tailSr and tailSr.enabled then
                        tailSr.enabled=false
                        rec.hidTail=true
                    end
                else
                    if e.bodySdZero and noteSy==1 and v2TailCut then
                        rec.bodyDelta,rec.hasDelta=v2Zero,true
                        bodyTr.sizeDelta=v2TailCut
                    else
                        if e.lastSdCut~=cutUnits or not e.cachedSdVec then
                            e.lastSdCut=cutUnits
                            e.cachedSdVec=v2(e.origSdX,e.origSdY-cutUnits)
                        end
                        rec.bodyDelta,rec.hasDelta=e.origSd,true
                        bodyTr.sizeDelta=e.cachedSdVec
                    end
                    local bodyShift=cutUnits*e.bodyPivotY
                    if bodyShift>0.001 then
                        if e.bodyZero and noteSy==1 and abs(e.bodyPivotY-0.5)<0.001 and v2BodyHalfCut then
                            rec.bodyPos,rec.hasBodyPos=v2Zero,true
                            bodyTr.anchoredPosition=v2BodyHalfCut
                        else
                            if e.lastBpShift~=bodyShift or not e.cachedBpVec then
                                e.lastBpShift=bodyShift
                                e.cachedBpVec=v2(e.origBpX,e.origBpY-bodyShift)
                            end
                            rec.bodyPos,rec.hasBodyPos=e.origBp,true
                            bodyTr.anchoredPosition=e.cachedBpVec
                        end
                    end
                    if usedUiFast then
                        e.bodyUi:UpdateSpriteSize()
                        rec.syncUi=true
                    end
                    if tailTr and tailSr then
                        if e.tailZero and noteSy==1 and v2TailCut then
                            rec.tailPos,rec.hasTailPos=v2Zero,true
                            tailTr.anchoredPosition=v2TailCut
                        else
                            if e.lastTpCut~=cutUnits or not e.cachedTpVec then
                                e.lastTpCut=cutUnits
                                e.cachedTpVec=v2(e.origTpX,e.origTpY-cutUnits)
                            end
                            rec.tailPos,rec.hasTailPos=e.origTp,true
                            tailTr.anchoredPosition=e.cachedTpVec
                        end
                    end
                end
                savedCount=savedCount+1
                saved[savedCount]=rec
            end
            ::nextHold::
        end
    end

    local function detach()
        pcall(restoreCut,true)
        if beforeCb then cameraListener('onPreCull',beforeCb,false);beforeCb=nil end
        if afterCb then cameraListener('onPostRender',afterCb,false);afterCb=nil end
        if afterUpdateCb and layer then
            local old=afterUpdateCb;afterUpdateCb=nil
            pcall(function()
                local ev=layer.onAfterUpdate
                local act=CS.UnityEngine.Events.UnityAction(old)
                if ev.RemoveListener then ev:RemoveListener(act)
                elseif removeUnityListener then removeUnityListener(ev,act) end
            end)
        end
        cache,activeHolds,saved={},{},{}
        cachedCount,activeHoldCount,savedCount=0,0,0
        lastW,lastH,cachedBaseCut,cachedTopY,cutTick,lastTailCutUnits=0,0,0,1e9,0,-1
        poolField,versionField,lastPool,lastVersion,lastChildCount=nil,nil,nil,nil,nil
        viewType,szuField,uiRectType,scaledType=nil,nil,nil,nil
        hasAffine,hasSeenInput=false,false
        laneDown,pendingRelease,hasPendingRelease={},{},false
        root,camera,widget,layer,screen=nil,nil,nil,nil,nil
    end

    function Init(...)
        if prevInit then prevInit(...) end
        local okVar,vStr=pcall(function() return Module:GetString('投机取巧缩短 (px, 0=关闭)') end)
        if okVar and vStr and vStr~='' then
            local nv=tonumber(vStr)
            if nv then lnCutPx=math.max(0,math.min(300,nv)) end
        end
        detach()
        if lnCutPx<=0.5 then return end
        local ok,err=pcall(function()
            xlua.load_assembly('UnityEngine.CoreModule')
            xlua.load_assembly('Framework')
            xlua.load_assembly('Assembly-CSharp')
            unity=CS.UnityEngine
            screen=unity.Screen
            v2,v3=unity.Vector2,unity.Vector3
            vZero,vUp100,v2Zero=v3(0,0,0),v3(0,100,0),v2(0,0)
            spriteType=typeof(unity.SpriteRenderer)
            pcall(function() uiRectType=typeof(CS.Malody.UI.UISpriteRect) end)
            pcall(function() scaledType=typeof(CS.Malody.Scene.Play.PlayKeyTrackScaledObject) end)
            simple=unity.SpriteDrawMode.Simple
            speedFactor=1.0
            pcall(function()
                local oks,sp=pcall(function() return Game:PlayMeta('speed') end)
                if oks and type(sp)=='number' and sp>0.1 and sp<=4.0 then
                    speedFactor=math.floor(sp*10000+0.5)/10000
                else
                    local okm,mb=pcall(function() return Game:PlayMeta('mod') end)
                    if okm and mb then
                        if (mb & 32)~=0 then speedFactor=1.5
                        elseif (mb & 16)~=0 then speedFactor=1.2
                        elseif (mb & 256)~=0 then speedFactor=0.8 end
                    end
                end
            end)
            pcall(function()
                viewType=typeof(CS.Malody.Scene.Play.Note.PlayNoteKey)
                if viewType then
                    local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
                    local tp=viewType
                    while tp and not szuField do
                        szuField=tp:GetField('szu',flags)
                        tp=tp.BaseType
                    end
                end
            end)
            local go=unity.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
            local eye=unity.GameObject.Find('RootPlay/Camera')
            if not go or not eye then return end
            root=go.transform
            camera=eye:GetComponent(typeof(unity.Camera))
            widget=unity.Object.FindObjectOfType(typeof(CS.Malody.Scene.Play.Widget.WidgetKeyTrack3D))
            if not camera then return end
            hasScaleComp=true
            pcall(function()
                if widget then
                    local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
                    local f=widget:GetType():GetField('compensationOnScale',flags)
                    if f and abs(f:GetValue(widget) or 0)<0.0001 then hasScaleComp=false end
                end
            end)
            pcall(function()
                layer=root:GetComponent(typeof(CS.Malody.Play.NoteLayer))
                if layer then
                    local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
                    local function findField(obj,name)
                        local tp=obj:GetType()
                        while tp do
                            local f=tp:GetField(name,flags)
                            if f then return f end
                            tp=tp.BaseType
                        end
                    end
                    local pf=findField(layer,'tai')
                    local list=pf and pf:GetValue(layer)
                    if list then
                        local vf=findField(list,'_version')
                        if vf and type(vf:GetValue(list))=='number' then
                            poolField,versionField=pf,vf
                        end
                    end
                    afterUpdateCb=function()
                        pcall(scanActiveHolds,false)
                    end
                    layer.onAfterUpdate:AddListener(afterUpdateCb)
                end
            end)
            hasAffine=(layer~=nil and layer.CalculateDeltaY~=nil and widget~=nil and widget.GetNoteDistanceFromDeltaY~=nil)
            beforeCb=function(c)
                if c==camera then
                    if savedCount>0 then restoreCut(false) end
                    local ok2,err2=pcall(applyCut)
                    if not ok2 then detach();Game:Log('KeyBridge LN cut: '..tostring(err2)) end
                elseif camera:Equals(nil) then detach() end
            end
            afterCb=function(c)
                if c==camera and savedCount>0 then restoreCut(false) end
            end
            cameraListener('onPreCull',beforeCb,true)
            cameraListener('onPostRender',afterCb,true)
            scanActiveHolds(true)
        end)
        if not ok then Game:Log('KeyBridge LN cut: '..tostring(err)) end
    end

    function OnInput(...)
        if prevInput then prevInput(...) end
        if lnCutPx<=0.5 then return end
        hasSeenInput=true
        if activeHoldCount==0 then return end
        local ev=Game:InputEvent()
        if not ev then return end
        local typ,col=ev:Type(),ev:HitX()
        if not col or col<1 then return end
        if typ==1 then
            laneDown[col]=true
            local nowMs=Game:Time()
            for idx=1,activeHoldCount do
                local e=activeHolds[idx]
                if e.lane==col and (not e.vanished) and e.endMs>e.startMs and nowMs>=e.startMs-200 and nowMs<=e.endMs+400 then
                    e.wasHeld=true
                    e.everHeld=true
                end
            end
        elseif typ==3 then
            laneDown[col]=false
            pendingRelease[col]=Game:Time()
            hasPendingRelease=true
        end
    end

    function Update(...)
        if prevUpdate then prevUpdate(...) end
        if not hasPendingRelease then return end
        hasPendingRelease=false
        local fn=_kbOsuHoldInfo
        for col,relMs in pairs(pendingRelease) do
            pendingRelease[col]=nil
            for idx=1,activeHoldCount do
                local e=activeHolds[idx]
                if e.lane==col and (not e.vanished) and e.endMs>e.startMs and (e.wasHeld or (e.everHeld and fn)) then
                    local dismiss=fn and fn(col,e.startMs,e.endMs,relMs,false)
                    if dismiss==nil then dismiss=(e.endMs-relMs)<=240*speedFactor end
                    if dismiss then
                        e.vanished=true
                    else
                        e.wasHeld=false
                    end
                end
            end
        end
    end

    function OnRetry(...)
        if prevRetry then prevRetry(...) end
        laneDown,pendingRelease,hasPendingRelease={},{},false
        for i=0,cachedCount-1 do
            local e=cache[i]
            if e then e.wasActive,e.wasHeld,e.everHeld,e.vanished,e.hasY=false,false,false,false,false end
        end
    end

    function OnFinish(...)
        detach()
        if prevFinish then return prevFinish(...) end
    end
end
installKeyBridgeLnCut()
