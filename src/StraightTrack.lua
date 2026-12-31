-- [KeyBridge-Track-Begin]
do
    local center,width=TRACK_CENTER,TRACK_WIDTH
    local init,retry,finish=Init,OnRetry,OnFinish
    local root,original,position,screen,scaleParent,rect
    local function restore()
        if root and not root:Equals(nil) then
            root.localScale=original
            root.localPosition=position
        end
        root=nil
    end
    local function apply()
        if not root or root:Equals(nil) then return end
        local w=scaleParent.rect.width
        local basis=rect.rect.width
        if w<=0 or basis<=0 then return end
        local s,p=root.localScale,root.localPosition
        local factor=w*width/basis
        local dx=w*(center-.5)
        if math.abs(s.x-factor)>.00001 then root.localScale=screen.Vector3(factor,s.y,s.z) end
        if math.abs(p.x-dx)>.001 then root.localPosition=screen.Vector3(dx,p.y,p.z) end
    end
    local function setup()
        screen=CS.UnityEngine
        local node=screen.GameObject.Find('RootPlay/Track 3D/Track Scale')
        local inner=screen.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect')
        if not node or not inner then return end
        root=node.transform
        scaleParent,rect=root.parent,inner.transform
        original,position=root.localScale,root.localPosition
        apply()
    end
    function Init(...)
        restore()
        if init then init(...) end
        if CS and xlua then
            local ok,err=pcall(setup)
            if not ok then restore();Game:Log('KeyBridge track: '..tostring(err)) end
        end
    end
    function OnRetry(...)
        if retry then retry(...) end
        apply()
    end
    -- Recheck layout only during scene warm-up and after a viewport change.
    local update,counter,w,h=Update,0,0,0
    function Update(...)
        if update then update(...) end
        if not root then return end
        counter=counter+1
        if counter<=4 or counter%60==0 then
            local x,y=screen.Screen.width,screen.Screen.height
            if counter<=4 or w~=x or h~=y then
                w,h=x,y
                apply()
            end
        end
    end
    function OnFinish(...)
        restore()
        if finish then return finish(...) end
    end
end
-- [KeyBridge-Track-End]
