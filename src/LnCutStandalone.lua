-- Standalone non-destructive LN tail shortening for any native Malody V skin.
-- Performance-tuned for IL2CPP/xLua (zero UnityEngine.*Wrap):
--   1. Subscribes to NoteLayer.onAfterUpdate + List<T>._version to track ONLY active hold notes
--      (skips all inactive pooled notes & tap notes — zero per-frame 65-child activeInHierarchy scans).
--   2. Never touches RectTransform.sizeDelta or RectTransform.rect (SpriteRenderer ignores sizeDelta;
--      computes height directly from SpriteRenderer.size or localScale).
--   3. Skips Body anchoredPosition completely when pivot.y == 0 (standard bottom-anchored V holds).
--   4. Caches pre-allocated Vector2/Vector3 cut values (v2_tailCut, v2_zero, per-note cachedCutVec)
--      so falling LNs allocate ZERO Vector2/Vector3 structs across frames!
--   5. Skips Transform.localScale reads on flat tracks with compensationOnScale == 0.
do
    local lnCutPx=LN_CUT_PX
    local prevInit,prevFinish=Init,OnFinish
    local abs=math.abs
    local unity,root,camera,widget,layer,screen,v2,v3,spriteType,simple
    local vZero,vUp100,v2Zero,v2TailCut,v2BodyHalfCut
    local beforeCb,afterCb,afterUpdateCb
    local poolField,versionField,lastPool,lastVersion,lastChildCount
    local hasScaleComp=true
    local cache,activeHolds,saved={},{},{}
    local cachedCount,activeHoldCount,savedCount=0,0,0
    local lastW,lastH,cachedBaseCut,cachedTopY,cutTick=0,0,0,1e9,0
    local lastTailCutUnits=-1

    local function restoreCut(safe)
        if savedCount==0 then return end
        for i=savedCount,1,-1 do
            local s=saved[i]
            saved[i]=nil
            local bsr=s.bodySr
            if bsr and (not safe or not bsr:Equals(nil)) then
                if s.hidBody then bsr.enabled=true end
                if s.hasDelta then s.bodyTr.sizeDelta=s.bodyDelta end
                if s.hasScale then s.bodyTr.localScale=s.bodyScale end
                if s.hasSize then bsr.size=s.bodySize end
                if s.hasBodyPos then s.bodyTr.anchoredPosition=s.bodyPos end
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
        if w==lastW and h==lastH and cachedBaseCut>0 and cutTick<120 then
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
            local bodyTr=tr:Find('Body')
            local tailTr=tr:Find('Tail')
            local bodySr=bodyTr and bodyTr:GetComponent(spriteType) or nil
            local tailSr=tailTr and tailTr:GetComponent(spriteType) or nil
            local bodyZero=false
            local bodySdZero=false
            if bodyTr then
                local bp=bodyTr.anchoredPosition
                bodyZero=(abs(bp.x)<0.001 and abs(bp.y)<0.001)
                local bsd=bodyTr.sizeDelta
                bodySdZero=(abs(bsd.x)<0.001 and abs(bsd.y)<0.001)
            end
            local tailZero=false
            if tailTr then
                local tp=tailTr.anchoredPosition
                tailZero=(abs(tp.x)<0.001 and abs(tp.y)<0.001)
            end
            cache[i]={
                tr=tr,
                bodyTr=bodyTr,
                bodyGo=bodyTr and bodyTr.gameObject or nil,
                bodySr=bodySr,
                bodyZero=bodyZero,
                bodySdZero=bodySdZero,
                bodyPivotY=bodyTr and bodyTr.pivot.y or 0,
                tailTr=tailTr,
                tailGo=tailTr and tailTr.gameObject or nil,
                tailSr=tailSr,
                tailZero=tailZero,
                sprite=nil,isSimple=false,spPivotY=0.5,ppuDivH=0,cachedBodySy=1,
                lastOrigX=nil,lastOrigY=nil,lastOrigZ=nil,lastCutU=nil,cachedCutVec=nil,
                lastSdX=nil,lastSdY=nil,lastSdCut=nil,cachedSdVec=nil,
                lastBpX=nil,lastBpY=nil,lastBpShift=nil,cachedBpVec=nil,
                rec={bodySr=bodySr,bodyTr=bodyTr,tailSr=tailSr,tailTr=tailTr}
            }
        end
        cachedCount=count

        local n=0
        for i=0,count-1 do
            local e=cache[i]
            if e.bodySr and e.bodyGo.activeInHierarchy and e.bodySr.enabled then
                syncEntrySprite(e)
                n=n+1
                activeHolds[n]=e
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

        for idx=1,activeHoldCount do
            local e=activeHolds[idx]
            local tr=e.tr
            -- Skip pooled future holds completely above the top of the viewport.
            if tr.localPosition.y<=topY then
                local noteSy=1
                if hasScaleComp then
                    noteSy=abs(tr.localScale.y)
                    if noteSy<0.0001 then noteSy=1 end
                end
                local cutUnits=(noteSy==1) and baseCut or (baseCut/noteSy)
                local bodyTr,bodySr=e.bodyTr,e.bodySr
                local tailTr,tailSr=e.tailTr,e.tailSr
                local rec=e.rec
                rec.hidBody=false
                rec.hidTail=false
                rec.hasDelta=false
                rec.hasScale=false
                rec.hasSize=false
                rec.hasBodyPos=false
                rec.hasTailPos=false

                local hideAll=false
                local effPy=e.spPivotY
                if e.isSimple then
                    if e.ppuDivH>0 then
                        local sc=bodyTr.localScale
                        if sc.y<0 then effPy=1-effPy end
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
                        local sd=bodyTr.sizeDelta
                        if e.lastSdX~=sd.x or e.lastSdY~=sd.y or e.lastSdCut~=cutUnits then
                            e.lastSdX,e.lastSdY,e.lastSdCut=sd.x,sd.y,cutUnits
                            e.cachedSdVec=v2(sd.x,sd.y-cutUnits)
                        end
                        rec.bodyDelta,rec.hasDelta=sd,true
                        bodyTr.sizeDelta=e.cachedSdVec
                    end
                    local bodyShift=cutUnits*e.bodyPivotY
                    if bodyShift>0.001 then
                        if e.bodyZero and noteSy==1 and abs(e.bodyPivotY-0.5)<0.001 and v2BodyHalfCut then
                            rec.bodyPos,rec.hasBodyPos=v2Zero,true
                            bodyTr.anchoredPosition=v2BodyHalfCut
                        else
                            local p=bodyTr.anchoredPosition
                            if e.lastBpX~=p.x or e.lastBpY~=p.y or e.lastBpShift~=bodyShift then
                                e.lastBpX,e.lastBpY,e.lastBpShift=p.x,p.y,bodyShift
                                e.cachedBpVec=v2(p.x,p.y-bodyShift)
                            end
                            rec.bodyPos,rec.hasBodyPos=p,true
                            bodyTr.anchoredPosition=e.cachedBpVec
                        end
                    end
                    if tailTr and tailSr then
                        if e.tailZero and noteSy==1 and v2TailCut then
                            rec.tailPos,rec.hasTailPos=v2Zero,true
                            tailTr.anchoredPosition=v2TailCut
                        else
                            local tp=tailTr.anchoredPosition
                            rec.tailPos,rec.hasTailPos=tp,true
                            tailTr.anchoredPosition=v2(tp.x,tp.y-cutUnits)
                        end
                    end
                end
                savedCount=savedCount+1
                saved[savedCount]=rec
            end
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
            simple=unity.SpriteDrawMode.Simple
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

    function OnFinish(...)
        detach()
        if prevFinish then return prevFinish(...) end
    end
end
