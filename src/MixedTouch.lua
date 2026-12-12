-- For a new touch, give the earliest eligible lane priority in V's native raycast.
-- Keep this order for the gesture so a stationary finger does not change lanes.
do
    local count=TOUCH_COUNT
    local priorInit,priorUpdate,priorRetry,priorFinish=Init,Update,OnRetry,OnFinish
    local play,flags,fingers,lastTime,stateNumber
    local areas,lanes,ordered={},{},{}
    local firstOrder,disabled
    local function earlier(a,b)
        return a.time<b.time or a.time==b.time and a.lane<b.lane
    end

    local function restoreOrder()
        for _,entry in ipairs(areas) do
            local area=entry.area
            if not area:Equals(nil) and area[entry.property]~=entry.order then
                area[entry.property]=entry.order
            end
        end
        areas,ordered={},{}
    end

    local function clear()
        restoreOrder()
        lanes,fingers,lastTime={},nil,nil
        disabled=false
    end

    local function readField(obj,name)
        local t=obj:GetType()
        while t do
            local f=t:GetField(name,flags)
            if f then return f:GetValue(obj) end
            t=t.BaseType
        end
        error('missing field '..name)
    end

    local function loadChart()
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('UnityEngine.CoreModule')
        local unity=CS.UnityEngine
        play=CS.Malody.Play
        flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        stateNumber=CS.System.Convert.ToInt32
        local player=unity.Object.FindObjectOfType(typeof(play.ChartPlayer))
        if not player then return false end
        local input=readField(player,'playInput')
        local layer=readField(player,'noteLayer')
        if not input or not layer then return false end
        local carriers=readField(layer,'bsrb')
        if not carriers then return false end
        fingers=assert(readField(input,'tca'),'PlayInput touch state')
        for i=1,count do lanes[i]={cursor=1} end
        for i=0,carriers.Count-1 do
            local carrier=carriers[i]
            local lane=lanes[carrier.syf+1]
            local note=carrier.syd
            if lane and note and (note.IsNormal or note.IsHold) then
                lane[#lane+1]={carrier=carrier,time=carrier.gea.offset,hold=note.IsHold}
            end
        end
        for _,lane in ipairs(lanes) do table.sort(lane,function(a,b) return a.time<b.time end) end
        return true
    end

    local function mountAreas()
        local found={}
        local areaType=typeof(play.TouchAreaBase)
        for lane=1,count do
            local module=Module:Find('touch-'..lane)
            if not module then return false end
            local area=module.gameObject:GetComponent(areaType)
            if not area or not area.enabled then
                local parent=module.transform
                for i=0,parent.childCount-1 do
                    area=parent:GetChild(i).gameObject:GetComponent(areaType)
                    if area and area.enabled then break end
                end
            end
            if not area or not area.enabled or (area.KeyIndex or area.behu)~=lane-1 then return false end
            local property=area.SortOrder~=nil and 'SortOrder' or 'behv'
            found[lane]={lane=lane,area=area,property=property,order=area[property]}
        end
        areas=found
        firstOrder=math.huge
        for i,entry in ipairs(areas) do
            ordered[i]=entry
            firstOrder=math.min(firstOrder,entry.order)
        end
        return true
    end

    local function candidate(lane,now)
        while lane.cursor<=#lane do
            local note=lane[lane.cursor]
            local status=note.carrier.syh
            local state=status and stateNumber(status.tps) or 0
            local bit=note.hold and 8 or 1
            if math.floor(state/bit)%2==0 then
                if note.time<=now+160 or note.carrier.begu then return note.time end
                return math.huge
            end
            lane.cursor=lane.cursor+1
        end
        return math.huge
    end

    local function update()
        if #lanes==0 and not loadChart() then return end
        -- V keeps one entry here for each live touch or simulated mouse finger.
        if fingers.Count~=0 then return end
        local now=Game:Time()
        if lastTime and now<lastTime then for _,lane in ipairs(lanes) do lane.cursor=1 end end
        lastTime=now
        for _,entry in ipairs(areas) do
            if entry.area:Equals(nil) or not entry.area.enabled then restoreOrder();break end
        end
        if #areas==0 and not mountAreas() then return end
        for _,entry in ipairs(areas) do entry.time=candidate(lanes[entry.lane],now) end
        table.sort(ordered,earlier)
        for i,entry in ipairs(ordered) do
            local order=firstOrder+i-1
            if entry.area[entry.property]~=order then entry.area[entry.property]=order end
        end
    end

    function Init(...)
        clear()
        if priorInit then priorInit(...) end
    end
    function Update(...)
        if priorUpdate then priorUpdate(...) end
        if disabled then return end
        local ok,err=pcall(update)
        if not ok then clear();disabled=true;Game:Log('KeyBridge mixed touch: '..tostring(err)) end
    end
    function OnRetry(...)
        clear()
        if priorRetry then return priorRetry(...) end
    end
    function OnFinish(...)
        clear()
        if priorFinish then return priorFinish(...) end
    end
end
