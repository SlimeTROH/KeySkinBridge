-- The 4.x gauge starts with current HP and changes by 100% per 2.5 seconds.
-- Subscribe to the same target as V, and independently update rendered fill.
do
    local previousInit, previousUpdate, previousRetry=Init,Update,OnRetry
    local dots={ DOT_GAUGES }
    local fills={ FILL_GAUGES }
    local watchers,values={},{}
    local function fraction(g)
        local watch=watchers[g.source]
        local value=values[g.source]
        if watch and value==nil then
            value=watch.Value
            values[g.source]=value
        end
        if value==nil then value=g.control.Value end
        if watch and value<0 then return nil end -- V watcher starts at −1.
        return math.max(0,math.min(1,value/100))
    end
    local function setupWatchers()
        xlua.load_assembly('Assembly-CSharp')
        local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime.instance
        local trigger=CS.Malody.Composer.SkinModuleTrigger
        watchers[4]=runtime:WatchForDouble(trigger.HP)
        watchers[5]=runtime:WatchForDouble(trigger.Progress)
    end
    local function reset(retry)
        watchers={}
        if CS and xlua then
            local ok,err=pcall(setupWatchers)
            if not ok then Game:Log('KeyBridge gauge target: '..tostring(err)) end
        end
        for _,g in ipairs(fills) do
            g.control=Module:Find(g.name)
            if not retry or g.source~=5 then g.fraction=nil end
            g.lastTime,g.lastShown,g.shear,g.shearGraph=nil,nil,nil,nil
            g.image=g.control and g.control.image
        end
        for _,g in ipairs(dots) do
            g.control=Module:Find(g.name)
            if not retry or g.source~=5 then g.fraction=nil end
            g.lastTime,g.lit=nil,nil
            g.on,g.off={},{}
            for i=1,g.count do
                g.on[i]=Module:Find(g.prefix..'on'..i)
                g.off[i]=Module:Find(g.prefix..'off'..i)
            end
        end
    end
    function Init() if previousInit then previousInit() end;reset(false) end
    function OnRetry() if previousRetry then previousRetry() end;reset(true) end
    local function advance(g,now)
        local target=fraction(g)
        if not target then return nil end
        if g.fraction==nil or g.lastTime and now<g.lastTime and g.source==4 then
            g.fraction=g.source==4 and target or 0
        end
        local dt=g.lastTime and math.max(0,now-g.lastTime)/2500 or 0
        g.lastTime=now
        g.fraction=g.fraction+math.max(-dt,math.min(dt,target-g.fraction))
        return g.fraction
    end
    local function refresh(g,now)
        local m=g.control
        if not m then return end
        if not advance(g,now) then return end
        local lit=math.floor(g.fraction*g.count+1e-6)
        local a=m.Alpha; local x,y=m.X,m.Y
        local angle,sx,sy=m.Rotate,m.ScaleX,m.ScaleY
        local width,height=m.Width,m.Height
        -- A new HP segment only changes the two sprites in that cell. Keep
        -- animation transforms independent of brightness and segment changes.
        local previous=g.lit
        local moved=previous==nil or x~=g.x or y~=g.y or angle~=g.angle or
            sx~=g.sx or sy~=g.sy or width~=g.w or height~=g.h
        local faded=previous==nil or a~=g.a
        if not moved and not faded and lit==previous then return end
        g.lit,g.a,g.x,g.y,g.angle,g.sx,g.sy,g.w,g.h=lit,a,x,y,angle,sx,sy,width,height
        if faded or lit~=previous then
            local first=faded and 1 or (g.count-math.max(lit,previous)+1)
            local last=faded and g.count or (g.count-math.min(lit,previous))
            for i=first,last do
                local on,off=g.on[i],g.off[i]
                local visible=i>g.count-lit
                if on then on.Alpha=visible and a or 0 end
                if off then off.Alpha=visible and 0 or a end
            end
        end
        if not moved then return end
        -- Module.Rotate reports the negative of Unity's rendered Z angle.
        local radians=math.rad(-angle)
        local cs,sn=math.cos(radians),math.sin(radians)
        local dy=-g.ay*height*sy
        for i=1,g.count do
            local dx=((i-1)*g.pitch-g.ax)*width*sx
            for k=1,2 do
                local cell
                if k==1 then cell=g.on[i] else cell=g.off[i] end
                if cell then
                    cell.X,cell.Y=x+dx*cs-dy*sn,y+dx*sn+dy*cs
                    cell.Rotate,cell.ScaleX,cell.ScaleY=angle,sx,sy
                end
            end
        end
    end
    function Update()
        if previousUpdate then previousUpdate() end
        local now=Game:Time()
        values[4],values[5]=nil,nil
        for _,g in ipairs(fills) do
            if g.image and watchers[g.source] then
                local shown=advance(g,now)
                local shear=legacyShearTransforms and legacyShearTransforms[g.name]
                if shear~=g.shear then
                    g.shear=shear
                    g.shearGraph=shear and shear:GetComponent(typeof(CS.UnityEngine.UI.Image))
                    g.lastShown=nil
                end
                if shown and shown~=g.lastShown and (not g.lastShown or shown==0 or shown==1 or math.abs(shown-g.lastShown)>0.0005) then
                    g.lastShown=shown
                    g.image.fillAmount=shown
                    if g.shearGraph then g.shearGraph.fillAmount=shown end
                end
            end
        end
        for _,g in ipairs(dots) do refresh(g,now) end
    end
end
