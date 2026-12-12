-- The legacy musicbar displays chart density and the worst judgment in each
-- completed time bin. The V note layer owns the playable, processed carriers.
do
    local count,margin,leftWidth,rightWidth,baseFile,leftFile,rightFile,seekFile=MUSIC_BAR_LAYOUT
    local inner=1-leftWidth-rightWidth-4*margin
    local left=(1-inner)*.5
    local priorInit,priorUpdate,priorHit,priorRetry,priorFinish=Init,Update,OnHit,OnRetry,OnFinish
    local u,mod,root,group,cursor,flags,fields,layer
    local bins,held,first,span,lastProgress={},{}
    local ready,failed=false,false
    local colors={{.937,.4,.4},{.96,.819,.337},{.186,.733,.553},{.4,.4,.4}}

    local function field(obj,key)
        local f=fields[key]
        if not f then
            local t=obj:GetType()
            while t and not f do f=t:GetField(key,flags);t=t.BaseType end
            assert(f,'musicbar field '..key);fields[key]=f
        end
        return f:GetValue(obj)
    end
    local function rect(tr,x,y,w,h)
        tr.anchorMin=u.Vector2(x,y)
        tr.anchorMax=u.Vector2(x+w,y+h)
        tr.offsetMin=u.Vector2.zero
        tr.offsetMax=u.Vector2.zero
    end
    local function graphic(name,file,x,y,w,h,alpha)
        local object=u.GameObject(name,typeof(u.RectTransform))
        object.layer=root.gameObject.layer
        local t=object.transform
        t:SetParent(root,false)
        rect(t,x,y,w,h)
        local img=object:AddComponent(typeof(u.UI.Image))
        img.raycastTarget=false
        if file then img.sprite=CS.Malody.Scene.Play.Skin.SkinRuntime.instance:GetSprite(file,false) end
        img.color=u.Color(1,1,1,alpha)
        return img
    end
    local function clear()
        if root and not root:Equals(nil) then
            root.gameObject:SetActive(false)
            u.Object.Destroy(root.gameObject)
        end
        root,group,mod,cursor,layer,first,span,lastProgress=nil,nil,nil,nil,nil,nil,nil,nil
        bins,held,fields={},{},{}
        ready,failed=false,false
    end
    local function setup()
        xlua.load_assembly('UnityEngine.UI')
        u=CS.UnityEngine
        mod=assert(Module:Find('musicbar'),'musicbar module')
        local img=mod.image or mod.gameObject:GetComponentInChildren(typeof(u.UI.Image),true)
        local host=assert(img,'musicbar Image').rectTransform
        local object=u.GameObject('4.x musicbar',typeof(u.RectTransform))
        root=object.transform
        root:SetParent(host,false)
        object.layer=host.gameObject.layer
        rect(root,0,0,1,1)
        group=object:AddComponent(typeof(u.CanvasGroup))
        group.alpha=mod.Alpha/100
        group.blocksRaycasts=false
        graphic('background',baseFile,0,0,1,1,40/255)
        if leftFile then graphic('start',leftFile,margin,.2,leftWidth,.6,1) end
        if rightFile then graphic('end',rightFile,1-margin-rightWidth,.2,rightWidth,.6,1) end
        if inner>0 then cursor=graphic('cursor',seekFile,left,0,inner/100,1,1).rectTransform end
        flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
    end
    local function index(ms)
        return math.floor((ms-first)/span*count)
    end
    local function paint(bin,grade)
        local c=colors[grade]
        bin.image.color=u.Color(c[1],c[2],c[3],1)
    end
    local function loadChart()
        if not cursor then ready=true; return end
        if not layer then
            local notes=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
            layer=notes and notes:GetComponent(typeof(CS.Malody.Play.NoteLayer))
        end
        if not layer then return end
        local notes=field(layer,'bsrb')
        if not notes or notes.Count==0 then return end
        local starts={}
        local earliest,latest,lastEnd
        for i=0,notes.Count-1 do
            local note=field(notes[i],'syd')
            if note then
                local ms=field(field(note,'start'),'offset')
                starts[#starts+1]=ms
                if not earliest or ms<earliest then earliest=ms end
                if not latest or ms>=latest then
                    latest=ms
                    local tail=field(note,'end')
                    lastEnd=tail and field(tail,'offset') or ms
                end
            end
        end
        ready=true
        if not earliest then return end
        first,span=earliest,math.max(1,lastEnd-earliest)
        for _,ms in ipairs(starts) do
            local k=index(ms)
            if k>=0 and k<count then
                local bin=bins[k]
                if not bin then bin={density=0,hits=0,worst=1};bins[k]=bin end
                bin.density=math.min(100,bin.density+1)
            end
        end
        local w=inner/count
        for k,bin in pairs(bins) do
            bin.image=graphic('bin '..k,false,left+(k+.15)*w,.2,.7*w,.6*math.min(1,bin.density/10),1)
            paint(bin,4)
        end
        cursor:SetAsLastSibling()
    end
    local function warn(err)
        failed=true
        Game:Log('KeyBridge musicbar: '..tostring(err))
    end
    local function ensureChart()
        if failed or not root then return false end
        if not ready then
            local ok,err=pcall(loadChart)
            if not ok then warn(err) end
        end
        return first~=nil and not failed
    end
    function Init(...)
        if priorInit then priorInit(...) end
        clear()
        local ok,err=pcall(setup)
        if not ok then clear();warn(err) end
    end
    function Update(...)
        if priorUpdate then priorUpdate(...) end
        if group then group.alpha=mod.Alpha/100 end
        if not ensureChart() then return end
        local progress=math.max(0,math.min(1,(Game:Time()-first)/span))
        if progress~=lastProgress then
            rect(cursor,left+inner*.99*progress,0,inner/100,1)
            lastProgress=progress
        end
    end
    function OnHit(...)
        if priorHit then priorHit(...) end
        if not ensureChart() then return end
        local hit=Game:HitEvent()
        if not hit then return end
        local grade=hit:JudgeResult()
        if grade<1 or grade>4 then return end
        local ms=hit:NoteTime()
        if hit:NoteType()==2 then
            local lane=hit:HitX()
            if held[lane]==ms then return end
            held[lane]=ms
        end
        local bin=bins[index(ms)]
        if not bin then return end
        bin.worst=math.max(bin.worst,grade)
        -- The Key scene reports graded heads twice (0x5ADD54 and 0x5ADD7C).
        -- 0x4EFABB updates the displayed color only on byte equality.
        for i=1,2 do
            bin.hits=(bin.hits+1)%256
            if bin.hits==bin.density then paint(bin,bin.worst) end
        end
    end
    function OnRetry(...)
        if priorRetry then priorRetry(...) end
        held,lastProgress={},nil
        if cursor then rect(cursor,left,0,inner/100,1) end
        for _,bin in pairs(bins) do
            bin.hits,bin.worst=0,1
            if bin.image then paint(bin,4) end
        end
    end
    function OnFinish(...)
        clear()
        if priorFinish then return priorFinish(...) end
    end
end
