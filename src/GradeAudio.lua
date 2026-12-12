-- V's public NoteInfoEx returns a Free-mode ScriptNote, not a Key note.
-- Keep reflection read-only and cache the field handles; only skins with
-- grade sounds use this path. Match the 4.3.7 per-note sound priority.
do
    local previousInit,previousHit,previousRetry,previousUpdate=Init,OnHit,OnRetry,Update
    local names={GRADE_MODULES}
    local tailSound=PLAY_HOLD_END
    local tailLanes={SOUND_END_LANES}
    local sounds,holds={},{}
    local fields,flags={},nil
    local unavailable=false
    local function field(obj,name)
        local f=fields[name]
        if not f then
            if not flags then flags=CS.System.Reflection.BindingFlags.__CastFrom(52) end
            f=assert(obj:GetType():GetField(name,flags),'missing '..name)
            fields[name]=f
        end
        return f:GetValue(obj)
    end
    local function read(hit)
        local carrier=field(hit,'bhs')
        local note=field(carrier,'syd')
        local extra=field(note,'extraSamples')
        local hasSample=field(note,'sample')~=nil or (extra~=nil and extra.Count>0)
        local tail=field(note,'end')
        return hasSample,tail and field(tail,'offset'),carrier
    end
    local function warn(err)
        if not unavailable then
            Game:Log('KeyBridge: Key note audio metadata unavailable; using grade-only audio: '..tostring(err))
            unavailable=true
        end
    end
    local function reset()
        holds,sounds={},{}
        for grade,name in pairs(names) do sounds[grade]=Module:Find(name) end
    end
    function Init() if previousInit then previousInit() end; reset() end
    function OnRetry() if previousRetry then previousRetry() end; reset() end
    local function play(grade)
        local m=sounds[grade]
        if m then m:Play() end
    end
    function OnHit()
        if previousHit then previousHit() end
        local h=Game:HitEvent()
        if not h then return end
        local grade=h:JudgeResult()
        if grade==0 then return end
        local lane,head=h:HitX(),h:NoteTime()
        local prev=holds[lane]
        if prev and prev.head==head then
            if grade==4 or grade==8 then prev.cancelled=true end
            return
        end
        if grade<1 or grade>3 then return end
        local sampled,tail,carrier=false,nil,nil
        if not unavailable then
            local ok,a,b,c=pcall(read,h)
            if ok then sampled,tail,carrier=a,b,c else warn(a) end
        end
        if h:NoteType()==2 then
            -- One head per lane/time; hold ticks and released tails never
            -- retrigger the attack, including when the hold is missed.
            if h:Time()+h:Offset()~=head then return end
            holds[lane]={head=head,tail=tail,carrier=carrier,grade=grade,done=sampled or not tailSound or not tailLanes[lane]}
        end
        if not sampled then play(grade) end
    end
    local function canReplay(c)
        -- HitState.Holding=4, HoldCompleted=8. ChartPlayer dispatches the
        -- score to the skin before/after state updates depending on the mode.
        local state=field(field(c,'syh'),'tps')
        state=type(state)=='number' and state or CS.System.Convert.ToInt32(state)
        return math.floor(state/4)%4~=0
    end
    function Update()
        if previousUpdate then previousUpdate() end
        if not tailSound or unavailable then return end
        local now=Game:Time()
        for _,row in pairs(holds) do
            if not row.done and not row.cancelled and row.tail and now>=row.tail then
                row.done=true
                local ok,held=pcall(canReplay,row.carrier)
                if not ok then warn(held) elseif held then play(row.grade) end
            end
        end
    end
end
