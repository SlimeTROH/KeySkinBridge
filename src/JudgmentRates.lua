-- V rewinds each native judgment with the integer FPS from its image group.
-- Its score watcher calls the added subscribers after the native handlers.
do
    local rows={JUDGMENT_RATES}
    local previousInit,previousFinish=Init,OnFinish
    local subscription

    local function clear()
        if not subscription then return end
        subscription:Dispose()
        subscription=nil
    end

    local function setup()
        xlua.load_assembly('Assembly-CSharp')
        local skin=CS.Malody.Scene.Play.Skin
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local watcher=skin.SkinRuntime.instance:WatchForInt(CS.Malody.Composer.SkinModuleTrigger.Judge)
        local players={}
        for lane,row in pairs(rows) do
            local mod=Module:Find(row[1])
            local field=mod and mod:GetType():GetField('framePlayer',flags)
            local player=field and field:GetValue(mod)
            if player then players[lane]={player,row[2]} end
        end
        local function change(grade)
            if _kbSixActive or grade<1 or grade>4 then return end
            local entry=players[0]
            if not entry then
                local lane=watcher.Carrier and watcher.Carrier.syf
                entry=lane and players[lane+1]
            end
            if entry then
                local player,rate=entry[1],entry[2]
                if player.IsPlaying and math.abs(player.FPS-rate)>.0001 then
                    player.FPS=rate
                    -- Play recomputes the first deadline without changing the
                    -- frame the native judgment has just selected.
                    player:Play()
                end
            end
        end
        subscription=watcher:Bind(change,false)
    end

    function Init(...)
        if previousInit then previousInit(...) end
        clear()
        if not CS or not xlua then return end
        local ok,err=pcall(setup)
        if not ok then Game:Log('KeyBridge judgment interval: '..tostring(err)) end
    end
    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
