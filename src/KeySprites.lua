-- 4.3.7 swaps the frame of the key's only sprite and retains the node scale.
do
    local rows={KEY_SPRITES}
    local previousInit,previousInput,previousRetry,previousFinish=Init,OnInput,OnRetry,OnFinish
    local keys={}
    local vec

    local function setState(key,down)
        if key.pressed==down then return end
        local m=key.module
        local r=key.params
        if r[3]~=1 then m.Width=m.Width*(down and r[3] or 1/r[3]) end
        if r[4]~=1 then m.Height=m.Height*(down and r[4] or 1/r[4]) end
        if r[5]~=0 or r[6]~=0 then
            local rect=m.transform
            local lo,hi=rect.anchorMin,rect.anchorMax
            local x,y=(down and 1 or -1)*r[5],(down and 1 or -1)*r[6]
            rect.anchorMin=vec(lo.x+x,lo.y+y)
            rect.anchorMax=vec(hi.x+x,hi.y+y)
        end
        key.image.sprite=down and key.downSprite or key.idleSprite
        key.pressed=down
    end

    local function releaseAll()
        for _,key in pairs(keys) do
            if not key.module:Equals(nil) then setState(key,false) end
        end
    end

    local function mount()
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('UnityEngine.CoreModule')
        xlua.load_assembly('UnityEngine.UI')
        vec=CS.UnityEngine.Vector2
        local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime.instance
        for lane,r in pairs(rows) do
            local m=Module:Find(r[1])
            local image=m and m.image
            local pressed=runtime:GetSprite(r[2],false)
            if image and image.sprite and pressed then
                keys[lane]={module=m,image=image,idleSprite=image.sprite,downSprite=pressed,params=r,pressed=false}
            end
        end
    end

    function Init(...)
        releaseAll()
        if previousInit then previousInit(...) end
        keys={}
        local ok,err=pcall(mount)
        if not ok then Game:Log('KeyBridge key sprites: '..tostring(err)) end
    end
    function OnInput(...)
        if previousInput then previousInput(...) end
        local input=Game:InputEvent()
        if not input then return end
        local key=keys[input:HitX()]
        local op=input:Type()
        if key and (op==1 or op==3) then setState(key,op==1) end
    end
    function OnRetry(...)
        releaseAll()
        if previousRetry then previousRetry(...) end
    end
    function OnFinish(...)
        releaseAll()
        keys={}
        if previousFinish then return previousFinish(...) end
    end
end
