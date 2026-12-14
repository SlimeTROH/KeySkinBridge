-- Standalone non-destructive LN tail shortening for any native Malody V skin.
-- Reuse value types in the IL2CPP/xLua render path.
--   1. Subscribes to NoteLayer.onAfterUpdate + List<T>._version to track active hold notes.
--   2. Sample NoteLayer:CalculateDeltaY twice per non-empty frame. Cache the
--      actual widget distances for chords, including nonlinear 3D projections.
--   3. Checks PlayKeyTrackScaledObject once on note root (native V prefabs have root scale = 1
--      even on 3D tilted tracks) so Transform.localScale is never boxed per frame.
--   4. Drive UISpriteRect from reusable sizeDelta and position vectors.
-- Wrap in a local function so LnCutStandalone never consumes the host chunk's 200-local budget.
local function installKeyBridgeLnCut()
    local lnCutPx=LN_CUT_PX
    local shortHolds={}
    local prevInit,prevRetry,prevInput,prevUpdate,prevFinish=Init,OnRetry,OnInput,Update,OnFinish
    local abs=math.abs
    local unity,root,camera,widget,layer,screen,v2,v3,spriteType,uiRectType,scaledType,simple
    local vZero,vUp100,vUp1000,v2Zero,v2TailCut,v2BodyHalfCut
    local beforeCb,afterCb,afterUpdateCb
    local poolField,versionField,lastPool,lastVersion,lastChildCount
    local viewType,szuField,speedFactor=nil,nil,1.0
    local byLane,pendingRelease,hasPendingRelease={},{},false
    local hasScaleComp,hasAffine,hasSeenInput=true,false,false
    local cache,activeHolds,saved={},{},{}
    local cachedCount,activeHoldCount,savedCount=0,0,0
    local lastW,lastH,cachedBaseCut,cachedTopY,cutTick=0,0,0,1e9,0
    local lastTailCutUnits=-1
    local distKeys,distValues,distStamp={},{},{}
    local distFrame,sharedRevision,linearScale,linearViewport=0,nil,nil,false
    local lastDistance
    local function exactDistance(delta)
        -- Bounded frame-local cache. Keep the original coordinate as the key,
        -- so overlapping lanes with different speed factors never alias.
        local slot=math.floor(delta*4)%257+1
        if distStamp[slot]==distFrame and distKeys[slot]==delta then return distValues[slot] end
        local value=widget:GetNoteDistanceFromDeltaY(delta,true)
        distKeys[slot],distValues[slot],distStamp[slot]=delta,value,distFrame
        return value
    end
    local function distance(delta)
        if linearScale and delta>=-450 and delta<=2000 then return delta*linearScale end
        return exactDistance(delta)
    end
    local function sampleProjection()
        -- V's perspective compensation may curve and clamp this map. Only
        -- interpolate inside the tested range, and recheck after a speed change.
        local d=widget:GetNoteDistanceFromDeltaY(632.5,true)
        if d<=0 then linearScale=nil; return end
        local scale=d/632.5
        if lastDistance==d and cutTick~=0 and distFrame%30~=0 then return end
        lastDistance=d
        linearScale=nil
        if abs(widget:GetNoteDistanceFromDeltaY(316.25,true)-d*.5)<.002
            and abs(widget:GetNoteDistanceFromDeltaY(2000,true)-2000*scale)<.005
            and abs(widget:GetNoteDistanceFromDeltaY(-450,true)+450*scale)<.005 then
            linearScale=scale
        end
    end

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
        linearViewport=false
        local cut=0
        if dy>0.0001 then
            local p2=camera:WorldToViewportPoint(root:TransformPoint(vUp1000))
            linearViewport=p1.y>p0.y and abs(p2.y-p0.y-10*dy)<.0001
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
            if e.isSimple then
                local r=sp.rect
                e.ppuDivH=(r.height>0) and (sp.pixelsPerUnit/r.height) or 0
            else
                local sy=abs(e.bodyTr.localScale.y)
                e.cachedBodySy=(sy>=0.00001) and sy or 1
            end
            e.lastOrigY=nil
        end
    end

    local function readHoldTiming(e,carrier)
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
        -- Dynamic scrolling uses per-object distances. For native V skins
        -- use the actual rendered strip length, including early held heads.
        local data=carrier.sye
        local dyn=data and data.DynamicScrollVisual
        if dyn and dyn.IsValid then return end
        if gea and gef and type(hs)=='number' and hs>0 then
            local sy,ey=gea.displayY,gef.displayY
            if type(sy)=='number' and type(ey)=='number' and ey>=sy then
                e.startY,e.endY,e.hs,e.hasY=sy,ey,hs,true
            end
        end
    end

    local function scanActiveHolds(force)
        local count=root.childCount
        local pool,ver
        local shared=notePool and notePool.root==root and notePool.count==count and notePool.items
        if shared and notePool.revision then
            if not force and sharedRevision==notePool.revision then return end
            pool=shared
        elseif versionField then
            pool=poolField:GetValue(layer)
            if pool then
                ver=versionField:GetValue(pool)
                if not force and pool==lastPool and ver==lastVersion and count==lastChildCount then
                    return
                end
            end
        end
        if count<cachedCount or pool~=lastPool then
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
            cache[i]={
                tr=tr,
                view=view,
                rootScaled=rootScaled,
                headSr=headSr,
                bodyTr=bodyTr,
                bodyGo=bodyTr and bodyTr.gameObject or nil,
                bodySr=bodySr,
                bodyUi=bodyUi,
                tailTr=tailTr,
                tailSr=tailSr,
                wasActive=false,startMs=0,endMs=0,lane=1,wasHeld=false,everHeld=false,vanished=false,
                hasY=false,startY=0,endY=0,hs=1,
                sprite=nil,isSimple=false,ppuDivH=0,cachedBodySy=1,
                lastOrigX=nil,lastOrigY=nil,lastOrigZ=nil,lastCutU=nil,cachedCutVec=nil,
                lastSdCut=nil,cachedSdVec=nil,
                lastBpShift=nil,cachedBpVec=nil,
                lastTpCut=nil,cachedTpVec=nil,
                rec={headSr=headSr,bodySr=bodySr,bodyTr=bodyTr,bodyUi=bodyUi,tailSr=tailSr,tailTr=tailTr}
            }
        end
        cachedCount=count

        local n=0
        for _,row in pairs(byLane) do row.n=0 end
        for i=0,count-1 do
            local e=cache[i]
            local entry=shared and shared[i]
            if (not entry or (entry.active and entry.hold)) and e.bodySr and e.bodyGo.activeInHierarchy and (e.bodySr.enabled or (e.tailSr and e.tailSr.enabled)) then
                syncEntrySprite(e)
                -- V can retire and reassign a hold without an inactive frame.
                -- Test identity on pool changes, not just the active bit.
                local id=entry and entry.note
                local carrier
                if not id then
                    carrier=e.view and szuField and szuField:GetValue(e.view)
                    id=carrier
                end
                if not e.wasActive or e.carrier~=id then
                    e.carrier=id
                    if not carrier and e.view and szuField then carrier=szuField:GetValue(e.view) end
                    e.wasActive=true
                    e.wasHeld,e.everHeld,e.vanished=false,false,false
                    e.startMs,e.endMs,e.lane=0,0,1
                    e.hasY=false
                    if e.bodyTr then
                        local bsd=e.bodyTr.sizeDelta
                        e.origSd,e.origSdX,e.origSdY,e.lastSdCut=bsd,bsd.x,bsd.y,nil
                        e.bodySdZero=abs(bsd.x)<.001 and abs(bsd.y)<.001
                        local bp=e.bodyTr.anchoredPosition
                        e.origBp,e.origBpX,e.origBpY,e.lastBpShift=bp,bp.x,bp.y,nil
                        e.bodyZero=abs(bp.x)<.001 and abs(bp.y)<.001
                        e.bodyPivotY=e.bodyTr.pivot.y
                    end
                    if e.tailTr then
                        local tp=e.tailTr.anchoredPosition
                        e.origTp,e.origTpX,e.origTpY,e.lastTpCut=tp,tp.x,tp.y,nil
                        e.tailZero=abs(tp.x)<.001 and abs(tp.y)<.001
                    end
                    pcall(readHoldTiming,e,carrier)
                    local limit=shortHolds[e.lane]
                    e.minSpan=limit and limit[1] or 0
                end
                if e.endMs>e.startMs then
                    local row=byLane[e.lane]
                    if not row then row={n=0};byLane[e.lane]=row end
                    row.n=row.n+1
                    row[row.n]=e
                end
                n=n+1
                activeHolds[n]=e
            else
                e.wasActive,e.carrier=false,nil
            end
        end
        for _,row in pairs(byLane) do
            for i=#row,row.n+1,-1 do row[i]=nil end
        end
        for i=n+1,activeHoldCount do activeHolds[i]=nil end
        activeHoldCount=n
        sharedRevision=shared and notePool.revision or nil
        lastPool,lastVersion,lastChildCount=pool,ver,count
    end

    local function applyCut()
        if lnCutPx<=0.5 then return end
        if root.childCount~=cachedCount or (not afterUpdateCb and
            (not sharedRevision or not notePool or notePool.revision~=sharedRevision)) then
            scanActiveHolds(false)
        end
        if activeHoldCount==0 then return end
        local baseCut,topY=refreshMetrics()
        if baseCut<=0.01 then return end
        distFrame=distFrame+1

        local dy0,dScale,useFrameAff=0,0,false
        if hasAffine then
            dy0=layer:CalculateDeltaY(0,1,false)
            local dy1=layer:CalculateDeltaY(632.5,1,false)
            dScale=(dy1-dy0)/632.5
            useFrameAff=(abs(dScale)>1e-6)
            if useFrameAff and activeHoldCount>=8 then sampleProjection() else linearScale,lastDistance=nil,nil end
        end

        for idx=1,activeHoldCount do
            local e=activeHolds[idx]
            local tr=e.tr
            local useAff=useFrameAff and e.hasY
            local hDy,tDy=0,0
            if useAff then
                hDy=(dy0+dScale*e.startY)*e.hs
                if hDy>1200 or (linearScale and linearViewport and hDy*linearScale>topY) then goto nextHold end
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

            -- Register before mutating so a failed native call can be unwound.
            savedCount=savedCount+1
            saved[savedCount]=rec
            if e.vanished then
                if headSr and headSr.enabled then headSr.enabled=false; rec.hidHead=true end
                if bodySr and bodySr.enabled then bodySr.enabled=false; rec.hidBody=true end
                if tailSr and tailSr.enabled then tailSr.enabled=false; rec.hidTail=true end
            else
                local noteSy=1
                if e.rootScaled then
                    noteSy=abs(tr.localScale.y)
                    if noteSy<0.0001 then noteSy=1 end
                end
                local cutUnits=(noteSy==1) and baseCut or (baseCut/noteSy)

                local reserve=e.minSpan or 0
                local hideAll=false
                local usedUiFast=false
                if (not e.isSimple) and e.bodyUi and useAff then
                    -- Preserve the engine's clamped distance, including 3D.
                    usedUiFast=true
                    local tDist=distance(tDy)
                    -- A negative cut expands only the drawn strip and tail.
                    -- The body pivot must follow this signed shift as well.
                    if reserve>0 then
                        local span
                        if hDy>0 then
                            span=tDist-distance(hDy)
                        elseif tDist<=cutUnits+reserve+20 then
                            -- Includes frozen heads and native AutoPlay, where
                            -- there is no OnInput event to identify the latch.
                            span=bodySr.size.y*e.cachedBodySy
                        end
                        if span then cutUnits=math.min(cutUnits,span-reserve) end
                        if abs(cutUnits)<=0.0005 then goto nextHold end
                    elseif linearScale and (abs(tDist-cutUnits-.05)<.02 or abs(tDist-cutUnits-20)<.02) then
                        tDist=exactDistance(tDy)
                    end
                    if reserve==0 and hDy>0 then
                        local hDist=distance(hDy)
                        if linearScale and abs(tDist-hDist-cutUnits-.05)<.02 then
                            tDist,hDist=exactDistance(tDy),exactDistance(hDy)
                        end
                        if (tDist-hDist)<=cutUnits+0.05 then hideAll=true end
                    elseif reserve==0 and tDist<=cutUnits+20 then
                        local hDistRaw=distance(hDy)
                        if linearScale and abs(tDist-hDistRaw-cutUnits-.05)<.02 then
                            tDist,hDistRaw=exactDistance(tDy),exactDistance(hDy)
                        end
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
                        if reserve>0 then
                            cutUnits=math.min(cutUnits,h-reserve)
                            if abs(cutUnits)<=0.0005 then goto nextHold end
                        end
                        if h<=cutUnits+0.05 then
                            hideAll=true
                        else
                            local sy=(sc.y<0 and -1 or 1)*((h-cutUnits)*e.ppuDivH)
                            if e.lastOrigX~=sc.x or e.lastOrigY~=sc.y or e.lastOrigZ~=sc.z or e.lastCutU~=cutUnits then
                                e.lastOrigX,e.lastOrigY,e.lastOrigZ,e.lastCutU=sc.x,sc.y,sc.z,cutUnits
                                local vec=e.cutScale or v3(0,0,0)
                                vec.x,vec.y,vec.z=sc.x,sy,sc.z
                                e.cutScale=vec
                            end
                            rec.bodyScale,rec.hasScale=sc,true
                            bodyTr.localScale=e.cutScale
                        end
                    end
                else
                    local bsy=e.cachedBodySy
                    local cur=bodySr.size
                    if reserve>0 then
                        cutUnits=math.min(cutUnits,cur.y*bsy-reserve)
                        if abs(cutUnits)<=0.0005 then goto nextHold end
                    end
                    local cutSizeY=cutUnits/bsy
                    if cur.y<=cutSizeY+0.0005 then
                        hideAll=true
                    else
                        if e.lastOrigX~=cur.x or e.lastOrigY~=cur.y or e.lastCutU~=cutSizeY then
                            e.lastOrigX,e.lastOrigY,e.lastCutU=cur.x,cur.y,cutSizeY
                            local vec=e.cachedCutVec or v2(0,0)
                            vec.x,vec.y=cur.x,cur.y-cutSizeY
                            e.cachedCutVec=vec
                        end
                        rec.bodySize,rec.hasSize=cur,true
                        bodySr.size=e.cachedCutVec
                    end
                end

                if hideAll then
                    if bodySr.enabled then bodySr.enabled=false;rec.hidBody=true end
                    if tailSr and tailSr.enabled then
                        tailSr.enabled=false
                        rec.hidTail=true
                    end
                else
                    if e.bodySdZero and cutUnits==baseCut and v2TailCut then
                        rec.bodyDelta,rec.hasDelta=v2Zero,true
                        bodyTr.sizeDelta=v2TailCut
                    else
                        if e.lastSdCut~=cutUnits or not e.cachedSdVec then
                            e.lastSdCut=cutUnits
                            e.cachedSdVec=e.cachedSdVec or v2(0,0)
                            e.cachedSdVec.x,e.cachedSdVec.y=e.origSdX,e.origSdY-cutUnits
                        end
                        rec.bodyDelta,rec.hasDelta=e.origSd,true
                        bodyTr.sizeDelta=e.cachedSdVec
                    end
                    local bodyShift=cutUnits*e.bodyPivotY
                    if abs(bodyShift)>0.001 then
                        if e.bodyZero and cutUnits==baseCut and abs(e.bodyPivotY-0.5)<0.001 and v2BodyHalfCut then
                            rec.bodyPos,rec.hasBodyPos=v2Zero,true
                            bodyTr.anchoredPosition=v2BodyHalfCut
                        else
                            if e.lastBpShift~=bodyShift or not e.cachedBpVec then
                                e.lastBpShift=bodyShift
                                e.cachedBpVec=e.cachedBpVec or v2(0,0)
                                e.cachedBpVec.x,e.cachedBpVec.y=e.origBpX,e.origBpY-bodyShift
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
                        if e.tailZero and cutUnits==baseCut and v2TailCut then
                            rec.tailPos,rec.hasTailPos=v2Zero,true
                            tailTr.anchoredPosition=v2TailCut
                        else
                            if e.lastTpCut~=cutUnits or not e.cachedTpVec then
                                e.lastTpCut=cutUnits
                                e.cachedTpVec=e.cachedTpVec or v2(0,0)
                                e.cachedTpVec.x,e.cachedTpVec.y=e.origTpX,e.origTpY-cutUnits
                            end
                            rec.tailPos,rec.hasTailPos=e.origTp,true
                            tailTr.anchoredPosition=e.cachedTpVec
                        end
                    end
                end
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
        sharedRevision,linearScale,lastDistance=nil,nil,nil
        viewType,szuField,uiRectType,scaledType=nil,nil,nil,nil
        hasAffine,hasSeenInput=false,false
        byLane,pendingRelease,hasPendingRelease={},{},false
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
            vZero,vUp100,vUp1000,v2Zero=v3(0,0,0),v3(0,100,0),v3(0,1000,0),v2(0,0)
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
                    -- In bridge-native mode NoteBehavior publishes the complete
                    -- snapshot after this listener. Consume it once at pre-cull.
                    if notePool then return end
                    local callback=function()
                        local success,reason=pcall(scanActiveHolds,false)
                        if not success then
                            detach()
                            Game:Log('KeyBridge LN pool: '..tostring(reason))
                        end
                    end
                    layer.onAfterUpdate:AddListener(callback)
                    afterUpdateCb=callback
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
        if not ok then detach();Game:Log('KeyBridge LN cut: '..tostring(err)) end
    end

    function OnInput(...)
        if prevInput then prevInput(...) end
        if lnCutPx<=0.5 then return end
        local ev=Game:InputEvent()
        if not ev then return end
        hasSeenInput=true
        if activeHoldCount==0 then return end
        local typ,col=ev:Type(),ev:HitX()
        local row=byLane[col]
        if not row or row.n==0 then return end
        if typ==1 then
            local nowMs=Game:Time()
            local candidate
            for idx=1,row.n do
                local e=row[idx]
                if not e.vanished and nowMs>=e.startMs-200 and nowMs<=e.endMs
                    and (not candidate or e.startMs<candidate.startMs) then
                    candidate=e
                end
            end
            if candidate then candidate.wasHeld,candidate.everHeld=true,true end
        elseif typ==3 then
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
            local row=byLane[col]
            for idx=1,row and row.n or 0 do
                local e=row[idx]
                if not e.vanished and (e.wasHeld or (e.everHeld and fn)) then
                    local dismiss=fn and fn(col,e.startMs,e.endMs,relMs,false)
                    if dismiss==nil then dismiss=(e.endMs-relMs)<=240*speedFactor end
                    if dismiss and relMs>=e.startMs then e.vanished=true end
                    e.wasHeld=false
                end
            end
        end
    end

    function OnRetry(...)
        if prevRetry then prevRetry(...) end
        restoreCut(true)
        byLane,pendingRelease,hasPendingRelease={},{},false
        lastVersion,lastPool,lastChildCount,hasSeenInput,sharedRevision=nil,nil,nil,false,nil
        cache,activeHolds,cachedCount,activeHoldCount={},{},0,0
        cachedBaseCut=0
    end

    function OnFinish(...)
        detach()
        if prevFinish then return prevFinish(...) end
    end
end
installKeyBridgeLnCut()
