-- This V build imports 3K osu!mania charts but has no native 3K keyboard preset.
-- Supply a per-scene binding via PlayInput; leave chart events and scoring native.
do
    local priorInit,priorRetry,priorFinish=Init,OnRetry,OnFinish
    local input,methods,args,defaultFlags,setCount,originalBinding,originalCount,state
    local installed
    local function codes(config)
        return config and config.keyCodes
    end
    local function isOurs(config)
        local a=codes(config)
        local key=CS.UnityEngine.KeyCode
        return a and a.Length==3 and a[0]==key.F and a[1]==key.Space and a[2]==key.J
    end
    local function read(name)
        return methods[name]:Invoke(input,defaultFlags,nil,nil,nil)
    end
    local function write(name,value)
        args[0]=value
        methods[name]:Invoke(input,defaultFlags,nil,args,nil)
    end
    local function ensureCapacity(count)
        local lanes=state and state:GetValue(input)
        if state and (not lanes or lanes.Length<count) then
            methods.ResetInput:Invoke(input,defaultFlags,nil,nil,nil)
        end
    end
    local function clear()
        if installed and not input:Equals(nil) and isOurs(read('get_KeyBinding')) then
            setCount(originalCount)
            write('set_KeyBinding',originalBinding)
            -- ChartPlayer continues polling between onFinish and scene unload.
            -- set_KeyCount changes a field only, not the indexed input array.
            ensureCapacity(originalCount)
        end
        input,installed=nil,false
    end
    local function setup()
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('UnityEngine.CoreModule')
        local unity=CS.UnityEngine
        input=assert(unity.Object.FindObjectOfType(typeof(CS.Malody.Play.PlayInput)),'PlayInput for 3K')
        local flags=CS.System.Reflection.BindingFlags.__CastFrom
        defaultFlags=flags(0)
        methods={}
        local typ=input:GetType()
        for _,name in ipairs({'get_KeyBinding','set_KeyBinding','get_KeyCount','set_KeyCount','ResetInput'}) do
            methods[name]=assert(typ:GetMethod(name,flags(52)),name)
        end
        -- XLua boxes a Lua integer as Int64 in Object[]. A typed delegate
        -- calls the actual Int32 setter without the reflection conversion.
        local action=typeof(CS.System.Action).Assembly:GetType('System.Action`1')
        local actionInt=action:MakeGenericType(typeof(CS.System.Int32))
        setCount=CS.System.Delegate.CreateDelegate(actionInt,input,methods.set_KeyCount)
        args=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
        originalBinding,originalCount=read('get_KeyBinding'),read('get_KeyCount')
        local originalCodes=codes(originalBinding)
        if originalCodes and originalCount==3 and originalCodes.Length==3 then
            local none=unity.KeyCode.None
            if originalCodes[0]~=none and originalCodes[1]~=none and originalCodes[2]~=none then return end
        end
        local keys=CS.System.Array.CreateInstance(typeof(CS.System.Int32),3)
        keys[0],keys[1],keys[2]=102,32,106 -- Unity KeyCode.F, Space, J
        local binding=CS.Malody.Utils.dsj.BindingConfig(keys)
        setCount(3)
        local ok,err=pcall(write,'set_KeyBinding',binding)
        if not ok then setCount(originalCount);error(err) end
        installed=true
        -- Some initializers have not yet allocated the per-lane input state.
        state=typ:GetField('bzs',flags(52))
        ensureCapacity(3)
    end
    local function reset()
        local ok,err=pcall(function() clear();setup() end)
        if not ok then Game:Log('KeyBridge 3K input: '..tostring(err)) end
    end
    function Init(...)
        if priorInit then priorInit(...) end
        reset()
    end
    function OnRetry(...)
        if priorRetry then priorRetry(...) end
        reset()
    end
    function OnFinish(...)
        local ok,err=pcall(clear)
        if not ok then Game:Log('KeyBridge 3K input: '..tostring(err)) end
        if priorFinish then return priorFinish(...) end
    end
end
