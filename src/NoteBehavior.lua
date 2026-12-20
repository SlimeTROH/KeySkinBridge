-- Legacy input flags belong to each lane.
-- A release can finish scoring before the tail reaches the judgement line.
-- Delay only the matching visual's retirement. Never touch the processor.
do
    local lanes={NOTE_BEHAVIOR}
    local keys=KEYCOUNT
    local prevInit,prevUpdate,prevHit,prevRetry,prevFinish=Init,Update,OnHit,OnRetry,OnFinish
    local root,layer,viewType,mode,flags,listener
    local fields,items={},{}
    local ready=false
    local poolField,versionField,lastPool,lastVersion,lastCount
    local pending,live={},{}
    local standalone=not notePool and not next(lanes)
    local function field(obj,name)
        local f=fields[name]
        if not f then
            local typ=obj:GetType()
            while typ and not f do f=typ:GetField(name,flags);typ=typ.BaseType end
            f=assert(f,'missing note field '..name);fields[name]=f
        end
        return f
    end

    -- V sets cex on PlayNoteKey before notifying the skin. Keep the
    -- original anchor and let V scroll the unconsumed body after key-up.
    local function deferEarlyEnd(view,e)
        if not e.finish or not Game.Time then return end
        local done=field(view,'cex')
        if done:GetValue(view) and Game:Time()<e.finish then
            done:SetValue(view,false)
            e.deferred=true
        end
    end

    local function configure(view,rule)
        if not rule.single then return end
        local wanted=mode.None
        if view.holdHeadType==wanted then return end
        local f=field(view,'cpx')
        local state=f:GetValue(view)
        state.headType=wanted
        f:SetValue(view,state)
        view.holdHeadType=wanted
    end

    local function follow(view,note)
        local e=pending[view]
        if e.note~=note then pending[view]=nil;return end
        if e.deferred then
            if Game:Time()<e.finish then return end
        elseif view.holdHeadType==mode.None or field(view,'cpx'):GetValue(view).headRatio<1 then
            return
        end
        field(view,'cex'):SetValue(view,true)
        pending[view]=nil
    end

    local function allocated()
        local count=root.childCount
        -- ObjectLayer.UpdateGraphics (0x12F2640..0x12F2771) finishes
        -- adding/removing live views before raising onAfterUpdate. An
        -- allocation and a retirement can leave Count unchanged, but both
        -- change List<T>._version. Read-only hint, never alter the list.
        local pool,version
        if versionField then
            -- A retry/scene rebuild can replace the list without changing its
            -- count or version. Checking the reference costs one read per frame,
            -- independent of the number of notes.
            pool=poolField:GetValue(layer)
            if pool then
                version=versionField:GetValue(pool)
                if pool==lastPool and version==lastVersion and count==lastCount then
                    for view,e in pairs(pending) do follow(view,e.note) end
                    return
                end
            end
        end
        -- Test the old count BEFORE publishing the new snapshot. A removal
        -- shifts sibling indices, so even entries below count may be different.
        if lastCount and (count<lastCount or pool~=lastPool) then
            items,live={},{}
            if pool~=lastPool then pending={}
            else
                for view in pairs(pending) do
                    if view:Equals(nil) or not view.gameObject.activeInHierarchy then pending[view]=nil end
                end
            end
        end
        local n=0
        for i=0,count-1 do
            local entry=items[i]
            local tr
            if entry then
                tr=entry.tr
            else
                tr=root:GetChild(i)
                entry={tr=tr,go=tr.gameObject,view=tr:GetComponent(viewType)};items[i]=entry
            end
            local view=entry.view
            entry.active=entry.go.activeInHierarchy
            if entry.active then n=n+1; live[n]=i end
            if view and entry.active then
                local note=field(view,'szw'):GetValue(view)
                if entry.note~=note then
                    entry.note=note
                    entry.lane=math.floor(tr.anchorMin.x*keys+.5)+1
                    local rule=lanes[entry.lane]
                    entry.hold=note and field(note,'end'):GetValue(note)~=nil
                    if entry.hold and rule and rule.hold then configure(view,rule) end
                end
                if pending[view] then follow(view,entry.note) end
            else
                entry.lane,entry.note,entry.hold=nil,nil,nil
                if view then pending[view]=nil end
            end
        end
        lastPool,lastVersion,lastCount=pool,version,count
        if notePool and listener then
            notePool.root,notePool.count,notePool.items,notePool.sync=root,count,items,allocated
            notePool.live,notePool.liveCount=live,n
            notePool.revision=(notePool.revision or 0)+1
            if notePool.chords then notePool.chords(items) end
            if notePool.tiles then notePool.tiles(items,count) end
        end
    end

    local function detach()
        if notePool then
            notePool.items,notePool.ticking,notePool.sync=nil,nil,nil
            notePool.live,notePool.liveCount,notePool.count=nil,nil,nil
        end
        live={}
        pending,poolField,versionField,lastPool,lastVersion,lastCount={},nil,nil,nil,nil,nil
        if listener then
            local old=listener;listener=nil
            local ok,err=pcall(function()
                local event=layer.onAfterUpdate
                old=CS.UnityEngine.Events.UnityAction(old)
                if event.RemoveListener then event:RemoveListener(old)
                else removeUnityListener(event,old) end
            end)
            if not ok then Game:Log('KeyBridge note listener: '..tostring(err)) end
        end
    end

    local function failed(err)
        ready=false;detach()
        Game:Log('KeyBridge note behavior: '..tostring(err))
    end

    local function refreshStandalone()
        for view,e in pairs(pending) do
            if view:Equals(nil) or not view.gameObject.activeInHierarchy then pending[view]=nil
            else follow(view,field(view,'szw'):GetValue(view)) end
        end
    end

    local function refresh()
        if ready then
            local ok,err=pcall(standalone and refreshStandalone or allocated)
            if not ok then failed(err) end
        end
    end

    function Init(...)
        if prevInit then prevInit(...) end
        detach();fields,items={},{}
        local ok,err=pcall(function()
            xlua.load_assembly('Assembly-CSharp')
            root=assert(CS.UnityEngine.GameObject.Find(
                'RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes'),'note root').transform
            viewType=typeof(CS.Malody.Scene.Play.Note.PlayNoteKey)
            mode=CS.Malody.Scene.Play.Note.PlayNoteHoldRuntime.HeadType
            flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
            -- Existing V packages need release handling only. Do not add
            -- a second pool walk or another layer callback to their script.
            if standalone then return end
            layer=root:GetComponent(typeof(CS.Malody.Play.NoteLayer))
            if layer then
                if layer.GetType then
                    -- Other builds can strip these fields. Always retain
                    -- the per-update scan as the compatible fallback.
                    pcall(function()
                        local f=field(layer,'tai')
                        local list=f:GetValue(layer)
                        if list then
                            local v=field(list,'_version')
                            if type(v:GetValue(list))=='number' then poolField,versionField=f,v end
                        end
                    end)
                end
                layer.onAfterUpdate:AddListener(refresh);listener=refresh
                if notePool then notePool.ticking=layer.CalculateDeltaY~=nil end
            end
        end)
        ready=ok
        if not ok then failed(err) elseif not standalone then refresh() end
    end

    local function hit()
        local event=Game:HitEvent()
        if not event then return end
        local grade=event:JudgeResult()
        if grade==0 then
            -- Hold_End without grade bits can report a stale lane and
            -- carrier. Only a tracked view with its own cex set can retire.
            for view,e in pairs(pending) do
                if field(view,'szw'):GetValue(view)==e.note then deferEarlyEnd(view,e) end
            end
            return
        end
        local lane=event:HitX()
        local rule=lanes[lane]
        local hold=event:NoteType()==2
        if not hold and (not rule or not rule.tap) then return end
        local carrier=field(event,'bhs'):GetValue(event)
        local view=carrier and field(carrier,'syb'):GetValue(carrier)
        if not view or not viewType:IsInstanceOfType(view) then return end
        if field(view,'szu'):GetValue(view)~=carrier then return end
        local finished=field(view,'cex')
        if not hold then
            if grade==4 or (rule.flags%2==0 and grade>=1 and grade<=3) then
                finished:SetValue(view,false)
            end
            return
        end
        if rule and rule.hold and rule.single then
            configure(view,rule)
            if rule.flags%2==1 and grade>=1 and grade<=3
                and event:Time()+event:Offset()==event:NoteTime() then
                finished:SetValue(view,true)
                return
            end
        end
        local note=field(view,'szw'):GetValue(view)
        if not note then return end
        local e=pending[view]
        if not e or e.note~=note then
            local last=note['end']
            -- Use the assigned note's end even on a tail miss. The event's
            -- NoteTime can still point to its head, and scoring can end
            -- before a very short hold has even crossed the judgement line.
            e={note=note,finish=last and last.Offset}
            pending[view]=e
        end
        deferEarlyEnd(view,e)
        if rule and rule.hold and rule.single and not e.deferred and finished:GetValue(view) then
            finished:SetValue(view,false)
        end
    end

    function OnHit(...)
        if prevHit then prevHit(...) end
        if ready then
            local ok,err=pcall(hit)
            if not ok then failed(err) end
        end
    end
    function Update(...)
        if prevUpdate then prevUpdate(...) end
        if not listener and (not standalone or next(pending)) then refresh() end
    end
    function OnRetry(...)
        if notePool then notePool.items,notePool.count,notePool.live=nil,nil,nil end
        pending,live,lastPool,lastVersion,lastCount={},{},nil,nil,nil
        items={}
        if prevRetry then return prevRetry(...) end
    end
    function OnFinish(...)
        ready=false;detach();items,fields={},{}
        root,layer=nil,nil
        if prevFinish then return prevFinish(...) end
    end
end
