-- 4.3.7 0x4fc78b and 0x4fcc51: restore full opacity, pop to 115%, settle in
-- 160 ms, then fade until 320 ms. V's zero-FPS image stays indefinitely.
do
    local previousInit, previousUpdate, previousHit, previousRetry = Init, Update, OnHit, OnRetry
    local judges = {JUDGES}
    local active = {}
    local function resize(item,scale)
        item.mod.ScaleX,item.mod.ScaleY=scale,scale
        if item.ox then
            item.mod.X=item.ox*item.mod.Width*(scale-1)
            item.mod.Y=item.oy*item.mod.Height*(scale-1)
        end
    end
    local function reset()
        active = {}
        for _, item in pairs(judges) do
            item.mod = Module:Find(item.name)
            if item.mod then
                item.mod.Alpha = 0
                resize(item,1)
            end
            if item.counter then
                item.num = Module:Find(item.counter)
                item.counts = {0,0,0,0}
                if item.num then item.num.Alpha = 0 end
            end
        end
    end
    function Init()
        if previousInit then previousInit() end
        reset()
    end
    function OnRetry()
        if previousRetry then previousRetry() end
        reset()
    end
    function OnHit()
        if previousHit then previousHit() end
        if _kbSixActive then return end
        local hit = Game:HitEvent()
        if not hit then return end
        local grade = hit:JudgeResult()
        if grade < 1 or grade > 4 then return end
        local item = judges[0] or judges[hit:HitX()]
        if not item or not item.mod then return end
        item.start = Game:Time()
        item.mod.Alpha = 100
        resize(item,1.15)
        if item.num then
            item.counts[grade] = item.counts[grade]+1
            item.grade = grade
            item.digits = tostring(item.counts[grade])
            item.num.Text = item.digits
        end
        active[item] = true
    end
    function Update()
        if previousUpdate then previousUpdate() end
        if _kbSixActive or not next(active) then return end
        local now = Game:Time()
        for item in pairs(active) do
            local dt = now - item.start
            if dt < 0 or dt >= 320 then
                item.mod.Alpha = 0
                resize(item,1)
                if item.num then item.num.Alpha = 0 end
                active[item] = nil
            else
                local s = 1 + 0.15 * math.max(0, 1 - dt / 160)
                resize(item,s)
                item.mod.Alpha = math.floor(100 * math.min(1, (320 - dt) / 160) + 0.5)
                if item.num then
                    local height = item.mod.Height*item.logicalH
                    local initialWidth = item.mod.Width*item.logicalW
                    local gradeWidth = initialWidth*item.grades[item.grade]
                    -- ScoreSpriteIIDX uses NumberSprite's fixed advances based
                    -- on glyph 0, even when later digits have different widths.
                    local nw=height*item.advance*(1+(#item.digits-1)*item.space)
                    local rad=math.rad(item.angle)
                    local dx,dy = -item.ax*(gradeWidth-initialWidth+nw)*s, 0
                    local cx,cy = ((1-item.ax)*gradeWidth-item.ax*nw)*s, (0.5-item.ay)*height*s
                    -- X/Y offsets relative to both modules' common source anchor.
                    local ox=(item.ox or 0)*item.mod.Width*(s-1)
                    local oy=(item.oy or 0)*item.mod.Height*(s-1)
                    item.mod.X,item.mod.Y=ox+dx*math.cos(rad)-dy*math.sin(rad),
                        oy+dx*math.sin(rad)+dy*math.cos(rad)
                    item.num.X,item.num.Y=cx*math.cos(rad)-cy*math.sin(rad),cx*math.sin(rad)+cy*math.cos(rad)
                    item.num.ScaleX,item.num.ScaleY=s,s
                    item.num.Alpha=item.mod.Alpha
                end
            end
        end
    end
end
