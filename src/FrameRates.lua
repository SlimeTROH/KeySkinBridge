-- .msp stores an integer FPS. The native frame player accepts a float.
do
    local rows={FRAME_RATES}
    local previousInit,previousRetry=Init,OnRetry

    local function apply()
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        for _,r in ipairs(rows) do
            local m=Module:Find(r[1])
            if m then
                local field=m:GetType():GetField('framePlayer',flags)
                local player=field and field:GetValue(m)
                if player then
                    local old=player.FPS
                    local rate=r[2]
                    if math.abs(rate-old)>0.0001 then
                        player.FPS=rate
                        -- Setup can start a decoration before Lua Init.
                        -- Play updates the deadline without changing the frame.
                        if player.IsPlaying then player:Play() end
                    end
                end
            end
        end
    end

    local function refresh()
        local ok,err=pcall(apply)
        if not ok then Game:Log('KeyBridge frame interval: '..tostring(err)) end
    end
    function Init(...)
        if previousInit then previousInit(...) end
        refresh()
    end
    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        refresh()
    end
end
