-- Ordinary Key skips the skin OnFinish binding. Release render hooks as soon
-- as ChartPlayer finishes. Pause-menu exits disable the script host before the
-- client disposes its VM during OnDestroy, without firing onFinish.
do
    local init,finish,retry,update,input,hit=Init,OnFinish,OnRetry,Update,OnInput,OnHit
    local tokenBox,finished,finishEvent,onEnd,watch

    local function unsubscribe()
        if watch then
            local old=watch
            watch=nil
            old:Cancel()
            old:Dispose()
        end
        if finishEvent and onEnd then
            local ok,err=pcall(removeUnityListener,finishEvent,CS.UnityEngine.Events.UnityAction(onEnd))
            finishEvent,onEnd=nil,nil
            if not ok then Game:Log('KeyBridge finish listener: '..tostring(err)) end
        end
        if tokenBox then
            local old=tokenBox[0]
            tokenBox[0]=nil
            tokenBox=nil
            if old then old:Dispose() end
        end
    end

    local function clean(...)
        if finished then return end
        finished=true
        unsubscribe()
        if finish then return finish(...) end
    end

    local function notify(chartFinished)
        if not finished and keyBridgeResultGate and finishEvent then
            keyBridgeResultGate.chart = chartFinished == true
        end
        local ok,err=pcall(clean)
        if not ok then Game:Log('KeyBridge scene cleanup: '..tostring(err)) end
        -- Let XLua release temporary delegate wrappers before the client
        -- checks for outstanding bridges during its own LuaEnv.Dispose.
        if collectgarbage then
            -- The first pass finalizes userdata held by the old listeners.
            -- A second pass can reclaim their now-unreachable wrappers.
            collectgarbage('collect')
            collectgarbage('collect')
        end
    end

    local function watchDisable(scene)
        xlua.load_assembly('UniTask')
        local t=typeof(CS.Cysharp.Threading.Tasks.Triggers.AsyncDisableTrigger)
        local host=CS.UnityEngine.Object.FindObjectOfType(typeof(CS.Malody.Scene.Play.Skin.SkinScriptRuntime))
        local go=(host or scene).gameObject
        local trigger=go:GetComponent(t) or go:AddComponent(t)
        local source=CS.System.Threading.CancellationTokenSource()
        local token=source.Token
        local task=trigger:OnDisableAsync(token)
        local waiter=task:GetAwaiter()
        -- A pending UniTask holds its continuation. Keep the state in one
        -- mutable slot so clearing it also breaks the link in any old wrapper.
        local slot=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
        slot[0]=waiter
        watch=source
        waiter:UnsafeOnCompleted(function()
            local current=watch==source
            if current then watch=nil end
            local active=slot[0]
            slot[0]=nil
            local ok=pcall(function() active:GetResult() end)
            active=nil
            if current then source:Dispose() end
            source=nil
            if current and ok then notify() end
        end)
        if xlua.release then
            xlua.release(waiter)
            xlua.release(task)
            xlua.release(token)
        end
    end

    local function watchScene()
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('UnityEngine.CoreModule')
        if not (CS.UnityEngine and CS.UnityEngine.Object and CS.UnityEngine.Object.FindObjectOfType
            and CS.Malody and CS.Malody.Scene and CS.Malody.Scene.ScenePlay) then return end
        local scene=CS.UnityEngine.Object.FindObjectOfType(typeof(CS.Malody.Scene.ScenePlay))
        if not scene then return end
        local player=CS.UnityEngine.Object.FindObjectOfType(typeof(CS.Malody.Play.ChartPlayer))
        if player and player.onFinish then
            finishEvent=player.onFinish
            onEnd=function() notify(true) end
            finishEvent:AddListener(onEnd)
        end
        local ok,err=pcall(watchDisable,scene)
        if not ok then
            Game:Log('KeyBridge disable fallback: '..tostring(err))
            local token=scene.destroyCancellationToken
            if not token then return end
            local slot=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
            local registration=token:Register(notify)
            slot[0]=registration
            tokenBox=slot
            if xlua.release then xlua.release(registration) end
        end
    end

    function Init(...)
        unsubscribe()
        if keyBridgeResultGate then keyBridgeResultGate.chart=nil end
        finished=false
        if init then init(...) end
        if CS and xlua then
            local ok,err=pcall(watchScene)
            if not ok then Game:Log('KeyBridge scene lifecycle: '..tostring(err)) end
        end
    end

    function OnFinish(...) return clean(...) end
    -- V may run one more update between chart completion and the scene change.
    -- Short incremental steps amortize xLua userdata finalizers. This only
    -- advances the skin's VM and never forces a managed collection in play.
    if update then
        local gcTick=0
        function Update(...)
            if finished then return end
            update(...)
            if notePool and collectgarbage then
                gcTick=gcTick+1
                if gcTick>=16 then gcTick=0; collectgarbage('step',8) end
            end
        end
    end
    if input then function OnInput(...) if not finished then return input(...) end end end
    if hit then function OnHit(...) if not finished then return hit(...) end end end
    if retry then
        function OnRetry(...)
            if finished then Init() end
            return retry(...)
        end
    end
end
