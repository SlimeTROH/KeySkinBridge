-- Drive one legacy hit effect per lane.
do
    local rows={HIT_EFFECTS}
    local previousInit,previousRetry,previousInput,previousUpdate,previousFinish=Init,OnRetry,OnInput,Update,OnFinish
    local lanes={}
    local subscription
    local multiple=false

    local function stop(mod)
        mod:Stop()
        mod.Alpha=0
    end

    local function play(lane,stage)
        local old=lane.modules[lane.stage]
        if old then stop(old) end
        lane.stage=stage
        local mod=lane.modules[stage]
        if mod then
            mod:Play()
            mod.Alpha=lane.alpha
        end
    end

    local function finishHold(lane,completed)
        lane.completed=completed
        if lane.stage==2 then play(lane,3) end
    end

    local function reset()
        for _,lane in pairs(lanes) do
            lane.stage,lane.note,lane.tail,lane.down,lane.completed=nil,nil,nil,0,false
            for _,mod in pairs(lane.modules) do stop(mod) end
        end
    end

    local function clear()
        if subscription then
            subscription:Dispose()
            subscription=nil
        end
        -- Unity can dispose the old scene before a repeated Init/OnFinish.
        pcall(reset)
        lanes={}
    end

    local function mount()
        for lane,names in pairs(rows) do
            local entry={modules={},alpha=names[4],down=0}
            lanes[lane]=entry
            for stage=1,3 do
                if names[stage] then
                    local mod=Module:Find(names[stage])
                    if mod then
                        entry.modules[stage]=mod
                        stop(mod)
                    end
                end
            end
        end
        xlua.load_assembly('Assembly-CSharp')
        local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime.instance
        local trigger=CS.Malody.Composer.SkinModuleTrigger
        local watcher=runtime:WatchForInt(trigger.Note)
        local function change(stage)
            local carrier=watcher.Carrier
            local lane=carrier and lanes[carrier.syf+1]
            if not lane then return end
            local note=carrier.syd
            if not note then return end
            if stage==1 then
                -- V only reports selector 1 for Best, Cool, or Good.
                lane.note,lane.tail=nil,nil
                play(lane,1)
            elseif stage==2 and note.IsHold then
                local tail=note['end']
                if not tail or Game:Time()>=tail.Offset then return end
                local previous=lane.note==note
                if previous and (lane.stage==2 or lane.completed or lane.down==0) then return end
                local flags=carrier.syh
                if not previous and flags then
                    local state=CS.System.Convert.ToInt32(flags.tps)
                    local timing=CS.System.Convert.ToInt32(flags.bjh)
                    local valid=math.floor(timing/2)%8~=0
                    local holding=math.floor(state/4)%2~=0
                    if not valid and not holding then return end
                end
                lane.note,lane.tail,lane.completed=note,tail.Offset,false
                if lane.stage~=2 or not previous then
                    play(lane,2)
                end
            elseif stage==4 and lane.note==note then
                finishHold(lane,Game:Time()>=lane.tail)
            end
        end
        subscription=watcher:Bind(change,false)
        local ok,playInput=pcall(function() return CS.Malody.Play.PlayInput.instance end)
        multiple=ok and playInput and playInput.allowMultiplePress==true
    end

    function Init(...)
        clear()
        if previousInit then previousInit(...) end
        if CS and xlua then
            local ok,err=pcall(mount)
            if not ok then Game:Log('KeyBridge hit effects: '..tostring(err)) end
        end
    end

    function OnInput(...)
        if previousInput then previousInput(...) end
        local input=Game:InputEvent()
        local lane=input and lanes[input:HitX()]
        if not lane then return end
        local op=input:Type()
        if op==1 then
            lane.down=multiple and lane.down+1 or 1
        elseif op==3 then
            lane.down=multiple and math.max(0,lane.down-1) or 0
            if lane.down==0 and lane.stage==2 then finishHold(lane,false) end
        end
    end

    function Update(...)
        if previousUpdate then previousUpdate(...) end
        local now=Game:Time()
        for _,lane in pairs(lanes) do
            if lane.stage==2 and lane.tail and now>=lane.tail then finishHold(lane,true) end
        end
    end

    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        reset()
    end

    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
