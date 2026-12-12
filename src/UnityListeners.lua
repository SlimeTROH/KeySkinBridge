-- V can strip the public removal overload. XLua unwraps the managed delegate
-- target into a Lua closure, so the remaining target/method overload cannot
-- identify this subscription. Remove the original invokable by delegate identity.
local function removeUnityListener(event, listener)
    if event.RemoveListener then
        event:RemoveListener(listener)
        return
    end
    local flags=CS.System.Reflection.BindingFlags.__CastFrom(36)
    local eventType=typeof(CS.UnityEngine.Events.UnityEventBase)
    local calls=assert(eventType:GetField('m_Calls',flags)):GetValue(event)
    local callType=calls:GetType()
    local runtime=assert(callType:GetField('m_RuntimeCalls',flags)):GetValue(calls)
    for i=runtime.Count-1,0,-1 do
        local call=runtime[i]
        local field=call:GetType():GetField('Delegate',flags)
        local action=field and field:GetValue(call)
        if action and action:Equals(listener) then
            -- Keep the list currently being invoked intact. Unity rebuilds its
            -- cached list on the next invocation, unless we replace it now.
            local persistent=assert(callType:GetField('m_PersistentCalls',flags)):GetValue(calls)
            local replacement=CS.System.Activator.CreateInstance(runtime:GetType())
            replacement:AddRange(persistent)
            for j=0,runtime.Count-1 do
                if j~=i then replacement:Add(runtime[j]) end
            end
            runtime:RemoveAt(i)
            assert(callType:GetField('m_ExecutingCalls',flags)):SetValue(calls,replacement)
            return
        end
    end
end

-- NoteBehavior publishes the current native pool after NoteLayer updates.
-- Only scenes with lane geometry consume it and other scripts work standalone.
local notePool
local scoreVersions={}

-- Keep one managed callback per camera event. Combining every handler
-- separately exposes intermediate multicast lists to XLua's object pool.
-- With copy-on-write, removing a handler during a frame preserves that
-- frame's invocation order without allocating lists on the rendering path.
local cameraEvents={}
local function cameraListener(field,callback,add)
    local group=cameraEvents[field]
    if not group then
        if not add then return end
        group={list={}}
        group.dispatch=function(view)
            local current=group.list
            for i=1,#current do current[i](view) end
        end
    end
    local list={}
    for _,item in ipairs(group.list) do
        if item~=callback then list[#list+1]=item end
    end
    if add then list[#list+1]=callback end
    if (#group.list>0)==(#list>0) then group.list=list;return end
    local camera=CS.UnityEngine.Camera
    local managed=camera.CameraCallback(group.dispatch)
    local previous=camera[field]
    local op=add and CS.System.Delegate.Combine or CS.System.Delegate.Remove
    local result=op(previous,managed)
    camera[field]=result
    group.list=list
    cameraEvents[field]=add and group or nil
    -- Unity owns the installed delegate. Release this script's temporary
    -- wrappers immediately, leaving other subscribers untouched.
    if xlua and xlua.release then
        if add and previous and result then xlua.release(result) end
        xlua.release(managed)
    end
end
