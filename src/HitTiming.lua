-- In 4.x only the Cool and Good windows produce fast/slow feedback.
do
    local previousInit, previousUpdate, previousRetry, previousHit, previousFinish = Init, Update, OnRetry, OnHit, OnFinish
    local indicators = { TIMING_INDICATORS }

    local function hide(indicator)
        if indicator.animated and indicator.module then indicator.module:Stop() end
        if indicator.module then indicator.module.Alpha=0 end
        indicator.started=nil
    end

    local function clear()
        for _,indicator in pairs(indicators) do
            if indicator.started then hide(indicator) end
        end
    end

    local function setFrameRate(indicator)
        if not indicator.animated or not CS or not indicator.module then return end
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local frameField=indicator.module:GetType():GetField('framePlayer',flags)
        local player=frameField and frameField:GetValue(indicator.module)
        if player then player.FPS=indicator.fps end
    end

    function Init()
        if previousInit then previousInit() end
        clear()
        for _, indicator in pairs(indicators) do
            indicator.module = Module:Find(indicator.name)
            local ok,err=pcall(setFrameRate,indicator)
            if not ok then Game:Log('KeyBridge timing interval: '..tostring(err)) end
            hide(indicator)
        end
    end

    function OnRetry()
        clear()
        if previousRetry then previousRetry() end
    end

    function OnHit()
        if previousHit then previousHit() end
        local hit = Game:HitEvent()
        if not hit then return end
        local judge = hit:JudgeResult()
        if judge ~= 2 and judge ~= 3 and judge ~= 10 then return end
        local offset = hit:Offset() -- V reports scheduled time minus input time.
        if offset == 0 then return end
        local indicator = indicators[offset > 0 and 'fast' or 'slow']
        if not indicator or not indicator.module then return end
        indicator.started=Game:Time()
        if indicator.animated then indicator.module:Play() end
        indicator.module.Alpha = indicator.alpha
    end

    function Update()
        if previousUpdate then previousUpdate() end
        local now=Game:Time()
        for _,indicator in pairs(indicators) do
            if indicator.started then
                local elapsed=now-indicator.started
                if elapsed<0 or indicator.duration and elapsed>=indicator.duration then
                    hide(indicator)
                end
            end
        end
    end
    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
