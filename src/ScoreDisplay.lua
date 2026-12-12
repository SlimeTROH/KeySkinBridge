-- 4.3.7 score numbers advance once whenever their 42 ms countdown expires.
-- The V watchers still supply the scores of the current play.
do
    local rows={SCORE_ROWS}
    local previousInit,previousRetry,previousUpdate,previousHit,previousFinish=Init,OnRetry,Update,OnHit,OnFinish
    local displays={}
    local judged=false
    local tick=42
    local function display(d,value)
        d.text=value
        d.mod.Text=value
        if scoreVersions then scoreVersions[d.name]=(scoreVersions[d.name] or 0)+1 end
    end

    local function reset(retry)
        judged=false
        for _,d in ipairs(displays) do
            if d.comboScale~=nil then d.mod.ScaleX=d.comboScale end
            d.pulse,d.pulseBase=nil,nil
            d.shown,d.target,d.step=0,0,0
            if not retry then d.remaining=tick
            elseif d.trigger==3 then d.remaining=0 end
            display(d,d.trigger==3 and '0.00%' or '0')
        end
    end

    function Init(...)
        if previousInit then previousInit(...) end
        displays={}
        if not xlua or not CS then return end
        local ok,err=pcall(function()
            xlua.load_assembly('Assembly-CSharp')
            local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime.instance
            local trigger=CS.Malody.Composer.SkinModuleTrigger
            for _,r in ipairs(rows) do
                local mod=Module:Find(r[1])
                if mod then
                    local kind=trigger.__CastFrom(r[2])
                    local value
                    if r[2]==3 then value=runtime:WatchForDouble(kind)
                    else value=runtime:WatchForInt(kind) end
                    displays[#displays+1]={name=r[1],mod=mod,watch=value,trigger=r[2],interval=r[3],
                        comboScale=r[2]==2 and mod.ScaleX or nil}
                end
            end
            reset(false)
        end)
        if not ok then displays={};Game:Log('KeyBridge score display: '..tostring(err)) end
    end

    function OnHit(...)
        if previousHit then previousHit(...) end
        if not judged and #displays>0 then
            local event=Game:HitEvent()
            local grade=event and event:JudgeResult() or 0
            judged=grade>=1 and grade<=4
        end
    end

    function Update(...)
        if previousUpdate then previousUpdate(...) end
        if not judged or #displays==0 then return end
        local dt=CS.UnityEngine.Time.deltaTime*1000
        for _,d in ipairs(displays) do
            local target=d.watch.Value
            local changed=target>=0 and target~=d.target
            if d.comboScale~=nil then
                -- The original only stretches X. It reads Y as the target scale,
                -- so a new hit during an existing pulse does not accumulate zoom.
                if changed then
                    d.pulse,d.pulseBase=0,d.mod.ScaleY
                    d.mod.ScaleX=d.pulseBase*1.1
                elseif d.pulse then
                    d.pulse=math.min(d.pulse+dt,160)
                    d.mod.ScaleX=d.pulseBase*(1+0.1*(1-d.pulse/160))
                    if d.pulse==160 then d.pulse=nil end
                end
            end
            if target>=0 then
                if changed then
                    d.target=target
                    d.step=(target-d.shown)*math.min(1,tick/math.max(1,d.interval))
                end
                if target~=d.shown then
                    d.remaining=d.remaining-dt
                    if d.remaining<0 then
                        d.remaining=d.remaining+tick
                        local nextValue=d.shown+d.step
                        if d.step>0 then d.shown=math.min(target,nextValue)
                        else d.shown=math.max(target,nextValue) end
                        local value
                        if d.trigger==3 then value=string.format('%.2f%%',d.shown)
                        elseif d.trigger==1 then value=tostring(math.floor(d.shown))
                        else value=tostring(math.ceil(d.shown)) end
                        if value~=d.text then display(d,value) end
                    end
                end
            end
        end
    end

    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        reset(true)
    end

    function OnFinish(...)
        displays={}
        if previousFinish then return previousFinish(...) end
    end
end
