-- 4.3.7 marks starts with the same integer millisecond and replaces the
-- head frame with tex4. V's overlap draw slot has different semantics.
do
    local named={CHORD_IMAGES}
    local keys=KEYCOUNT
    local prevInit,prevUpdate=Init,Update
    local root,viewType,spriteType,flags,runtime
    local items,fields,sprites,groups={},{},{},{}
    local ready=false
    local function field(obj,key)
        local f=fields[key]
        if not f then
            local t=obj:GetType()
            while t and not f do f=t:GetField(key,flags); t=t.BaseType end
            assert(f,'note field '..key)
            fields[key]=f
        end
        return f:GetValue(obj)
    end
    local function prepare()
        xlua.load_assembly('Assembly-CSharp')
        local u=CS.UnityEngine
        local go=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
        root=assert(go,'note root').transform
        viewType=typeof(CS.Malody.Scene.Play.Note.PlayNoteKey)
        spriteType=typeof(u.SpriteRenderer)
        runtime=assert(CS.Malody.Scene.Play.Skin.SkinRuntime.instance,'SkinRuntime')
        flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        for _,names in pairs(named) do
            for _,n in pairs(names) do
                if n and not sprites[n] then sprites[n]=assert(runtime:GetSprite(n,false),n) end
            end
        end
    end
    function Init()
        if prevInit then prevInit() end
        items,fields,sprites,groups={},{},{},{}
        local ok,err=pcall(prepare); ready=ok
        if not ok then Game:Log('KeyBridge chord: '..tostring(err)) end
    end
    local function update(snapshot)
        -- Keep the chord flag for a held note after the other heads retire.
        -- Full start groups are initially visible together. The amount of
        -- persistent state is bounded by V's live note pool.
        for k in pairs(groups) do groups[k]=nil end
        local count=root.childCount
        if not notePool or notePool.root~=root or notePool.count~=count then snapshot=nil end
        for i=0,count-1 do
            local entry=snapshot and snapshot[i]
            local go=entry and entry.tr or root:GetChild(i)
            local item=items[i]
            if not item or item.go~=go then
                local h=go:Find('Head')
                item={go=go,view=go:GetComponent(viewType),head=h and h:GetComponent(spriteType)}
                items[i]=item
            end
            item.active=(entry and entry.active or not entry and go.gameObject.activeInHierarchy) and item.view and item.head
            if item.active then
                local data=entry and entry.note or field(item.view,'szw')
                if not data then item.active=false;item.data=nil
                else
                    if item.data~=data then
                        item.data=data; item.chord=false
                        item.ms=field(field(data,'start'),'offset')
                        item.hold=field(data,'end')~=nil
                        item.lane=entry and entry.lane or math.floor(go.anchorMin.x*keys+.5)+1
                    end
                    groups[item.ms]=(groups[item.ms] or 0)+1
                end
            else item.data=nil end
        end
        for i=0,count-1 do
            local item=items[i]
            if item.active then
                if groups[item.ms]>1 then item.chord=true end
                local n=named[item.lane]
                if n then
                    local normal=n.tap
                    if item.hold then normal=n.hold end
                    if normal then
                        local wanted=sprites[item.chord and n.alt or normal]
                        if item.head.sprite~=wanted then item.head.sprite=wanted end
                    end
                end
            end
        end
    end
    local function refresh(snapshot)
        if ready then
            local ok,err=pcall(update,snapshot)
            if not ok then ready=false;Game:Log('KeyBridge chord: '..tostring(err)) end
        end
    end
    if notePool then notePool.chords=refresh end
    function Update()
        if prevUpdate then prevUpdate() end
        -- With a live snapshot the layer callback refreshes the sprites
        -- before culling. Detached layouts still run independently.
        if not notePool or not notePool.items or not notePool.ticking then refresh() end
    end
end
