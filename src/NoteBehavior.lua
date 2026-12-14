-- Legacy input flags belong to each lane.
-- Preserve V's player hold-head preference and Hold_End retirement on
-- multi-part holds. Single-body holds and legacy tap/miss flags still adapt here.
do
    local lanes={NOTE_BEHAVIOR}
    local keys=KEYCOUNT
    local prevInit,prevUpdate,prevHit,prevRetry,prevFinish=Init,Update,OnHit,OnRetry,OnFinish
    local root,layer,viewType,mode,flags,listener
    local fields,items,watch={},{},{}
    local ready=false
    local poolField,versionField,lastPool,lastVersion,lastCount
    local pending,live={},{}
    local early={}
    local function field(obj,name)
        local f=fields[name]
        if not f then
            local typ=obj:GetType()
            while typ and not f do f=typ:GetField(name,flags);typ=typ.BaseType end
            f=assert(f,'missing note field '..name);fields[name]=f
        end
        return f
    end

    -- Hold_End may be sent before a short head reaches the line. Delay
    -- only the view's retirement, never the engine's hold or score state.
    local function deferEarlyEnd(view,note)
        local e=early[view]
        if not e then return end
        if e.note~=note then early[view]=nil;return end
        local done=field(view,'cex')
        if Game:Time()>=e.start then
            if e.retired then done:SetValue(view,true) end
            early[view]=nil
        elseif done:GetValue(view) then
            e.retired=true
            done:SetValue(view,false)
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
        if watch[view] then
            if watch[view]~=note then watch[view]=nil
            elseif note and view.holdHeadType~=mode.None and field(view,'cpx'):GetValue(view).headRatio>=1 then
                field(view,'cex'):SetValue(view,true);watch[view]=nil
            end
        end
        deferEarlyEnd(view,note)
        if not watch[view] and not early[view] then pending[view]=nil end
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
                    for view,note in pairs(pending) do follow(view,note) end
                    return
                end
            end
        end
        -- Test the old count BEFORE publishing the new snapshot. A removal
        -- shifts sibling indices, so even entries below count may be different.
        if lastCount and (count<lastCount or pool~=lastPool) then
            items,live={},{}
            pending={}
            if pool~=lastPool then watch,early={},{} end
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
                    if watch[view] and watch[view]~=note then watch[view]=nil end
                    if entry.hold and rule and rule.hold then configure(view,rule) end
                end
                if watch[view] or early[view] then
                    pending[view]=entry.note
                    follow(view,entry.note)
                else pending[view]=nil end
            else
                entry.lane,entry.note,entry.hold=nil,nil,nil
                if view then watch[view]=nil;pending[view]=nil;early[view]=nil end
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

    local function refresh()
        if ready then
            local ok,err=pcall(allocated)
            if not ok then failed(err) end
        end
    end

    function Init()
        if prevInit then prevInit() end
        detach();fields,items,watch,early={},{},{},{}
        local ok,err=pcall(function()
            xlua.load_assembly('Assembly-CSharp')
            root=assert(CS.UnityEngine.GameObject.Find(
                'RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes'),'note root').transform
            viewType=typeof(CS.Malody.Scene.Play.Note.PlayNoteKey)
            mode=CS.Malody.Scene.Play.Note.PlayNoteHoldRuntime.HeadType
            flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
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
        if ready then refresh() else failed(err) end
    end

    local function hit()
        local event=Game:HitEvent()
        if not event then return end
        -- bgj.uqk (0x35AE65) leaves carrier/HitX stale when Hold_End carries no
        -- basic grade bits (grade==0). V's native PlayNoteKey.OnHit already retired it.
        local grade=event:JudgeResult()
        if grade==0 then
            -- Do not trust the stale carrier or lane on this notification.
            for view in pairs(early) do deferEarlyEnd(view,field(view,'szw'):GetValue(view)) end
            return
        end
        local rule=lanes[event:HitX()]
        if not rule then return end
        local hold=event:NoteType()==2
        if hold and not rule.hold or not hold and not rule.tap then return end
        local carrier=field(event,'bhs'):GetValue(event)
        -- 0x54C629 reads the live view from this carrier; an inactive note
        -- can already have returned its view to the layer.
        local view=carrier and field(carrier,'syb'):GetValue(carrier)
        if not view or not viewType:IsInstanceOfType(view) then return end
        if field(view,'szu'):GetValue(view)~=carrier then return end
        local finished=field(view,'cex')
        if hold then
            configure(view,rule)
            if rule.single then
                if rule.flags%2==1 and grade>=1 and grade<=3
                    and event:Time()+event:Offset()==event:NoteTime() then
                    finished:SetValue(view,true)
                elseif finished:GetValue(view) then
                    finished:SetValue(view,false)
                end
            elseif view.holdHeadType~=mode.None then
                -- Retire collapsed hold caps once shortened to the tail, while
                -- keeping V's immediate Hold_End retirement intact.
                local note=field(view,'szw'):GetValue(view)
                if note then
                    watch[view]=note
                    pending[view]=note
                end
            end
            if grade>=1 and grade<=3 and event.Offset and event:Offset()>0 then
                local note=field(view,'szw'):GetValue(view)
                local start=note and note.start and note.start.Offset
                if start and Game.Time and Game:Time()<start and math.abs(event:NoteTime()-start)<2 then
                    early[view]={note=note,start=start}
                    pending[view]=note
                    deferEarlyEnd(view,note)
                end
            end
        elseif grade==4 or (rule.flags%2==0 and grade>=1 and grade<=3) then
            finished:SetValue(view,false)
        end
    end

    function OnHit()
        if prevHit then prevHit() end
        if ready then
            local ok,err=pcall(hit)
            if not ok then failed(err) end
        end
    end
    function Update()
        if prevUpdate then prevUpdate() end
        if not listener then refresh() end
    end
    function OnRetry()
        if notePool then notePool.items,notePool.count,notePool.live=nil,nil,nil end
        pending,live,lastPool,lastVersion,lastCount={},{},nil,nil,nil
        items,watch,early={},{},{}
        if prevRetry then prevRetry() end
    end
    function OnFinish(...)
        ready=false;detach();items,fields,watch,early={},{},{},{}
        root,layer=nil,nil
        if prevFinish then return prevFinish(...) end
    end
end
