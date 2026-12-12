-- Keep the original V paint order. Each parent's children share a full-canvas
-- coordinate system with that parent but remain siblings in the rendered tree.
-- A private, transform-only anchor for each child composes the parent's motion.
do
    local rows={PARENT_LINKS}
    local previousInit,previousUpdate,previousRetry,previousFinish=Init,Update,OnRetry,OnFinish
    local links,u
    local function clear()
        for i=#links,1,-1 do
            local l=links[i]
            if not l.host:Equals(nil) then
                if not l.child:Equals(nil) and not l.canvas:Equals(nil) then
                    l.child:SetParent(l.canvas,false)
                    l.child.anchoredPosition=l.offset
                    l.child.localRotation=l.rotation
                    l.child:SetSiblingIndex(l.host:GetSiblingIndex())
                end
                l.host.gameObject:SetActive(false)
                u.Object.Destroy(l.host.gameObject)
            end
        end
        links={}
    end
    local function mount()
        if links then clear() else links={} end
        u=CS.UnityEngine
        local found={}
        local function rect(name)
            if found[name]==nil then found[name]=Module:Find(name) or false end
            return found[name]
        end
        local byPart={}
        for _,r in ipairs(rows) do
            local cm,pm=rect(r[1]),rect(r[2])
            if cm and pm then
                local child,par=cm.transform,pm.transform
                local canvas=child.parent
                local host=u.GameObject('KeyBridge parent',typeof(u.RectTransform)).transform
                host:SetParent(canvas,false)
                host:SetSiblingIndex(child:GetSiblingIndex())
                host.anchorMin,host.anchorMax=canvas.pivot,canvas.pivot
                host.sizeDelta=u.Vector2.zero
                local frame=u.GameObject('KeyBridge parent transform',typeof(u.RectTransform)).transform
                frame:SetParent(host,false)
                frame.anchorMin,frame.anchorMax=host.pivot,host.pivot
                frame.sizeDelta=u.Vector2.zero
                local offset=child.anchoredPosition
                local rotation=child.localRotation
                local w,h=canvas.rect.width,canvas.rect.height
                local x,y=r[3]*w,r[4]*h
                local a=math.rad(r[5])
                local dx,dy=x*math.cos(a)+y*math.sin(a),-x*math.sin(a)+y*math.cos(a)
                child:SetParent(frame,false)
                -- V stores the authored position as an anchor and animation as
                -- anchoredPosition. Preserve that offset for its native animator.
                child.anchoredPosition=offset
                child.localRotation=u.Quaternion.Euler(0,0,r[6])
                local item={child=child,par=par,canvas=canvas,host=host,frame=frame,parentName=r[2],offset=offset,rotation=rotation,
                    dx=dx,dy=dy,pw=par.rect.width,ph=par.rect.height,
                    cascade=r[7],initialVisible=r[8],parentModule=pm,ancestor=byPart[r[2]],
                    group=host.gameObject:AddComponent(typeof(u.CanvasGroup)),
                    parentGroup=pm.gameObject:GetComponent(typeof(u.CanvasGroup))}
                byPart[r[1]]=item
                links[#links+1]=item
            end
        end
    end
    local function follow()
        for _,l in ipairs(links) do
            -- The proxy is a sibling of the native child at its original draw
            -- index. Read the complete ancestor transform, including nested links.
            local par=(legacyShearTransforms and legacyShearTransforms[l.parentName]) or l.par
            local canvas=l.canvas
            local sx=l.pw~=0 and l.par.rect.width/l.pw or 1
            local sy=l.ph~=0 and l.par.rect.height/l.ph or 1
            l.host.position=par:TransformPoint(u.Vector3(l.dx*sx,l.dy*sy,0))
            -- Two factors preserve the complete affine matrix, including shear
            -- from a rotated child under a nonuniformly scaled ancestor.
            local origin=canvas:InverseTransformPoint(par:TransformPoint(u.Vector3(0,0,0)))
            local x=canvas:InverseTransformPoint(par:TransformPoint(u.Vector3(sx,0,0)))
            local y=canvas:InverseTransformPoint(par:TransformPoint(u.Vector3(0,sy,0)))
            local a,b,c,d=x.x-origin.x,y.x-origin.x,x.y-origin.y,y.y-origin.y
            local theta,phi=math.atan(c-b,a+d),math.atan(c+b,a-d)
            local sum,difference=math.sqrt((a+d)^2+(c-b)^2),math.sqrt((a-d)^2+(c+b)^2)
            l.host.localRotation=u.Quaternion.Euler(0,0,math.deg((theta+phi)*.5))
            l.host.localScale=u.Vector3((sum+difference)*.5,(sum-difference)*.5,1)
            l.frame.localRotation=u.Quaternion.Euler(0,0,math.deg((theta-phi)*.5))
            local visible=legacyMotionVisibility and legacyMotionVisibility[l.parentName]
            if visible==nil then visible=l.initialVisible end
            l.visible=visible and l.par.gameObject.activeInHierarchy and (not l.ancestor or l.ancestor.visible)
            local inherited=l.ancestor and l.ancestor.alpha or 1
            local gate=l.parentGroup and l.parentGroup.alpha or 1
            l.alpha=l.cascade and inherited*gate*l.parentModule.Alpha/100 or 1
            l.group.alpha=l.visible and l.alpha or 0
        end
    end
    local function reset()
        local ok,err=pcall(function()
            xlua.load_assembly('UnityEngine.UIModule')
            mount()
            follow()
        end)
        if not ok then Game:Log('KeyBridge parent: '..tostring(err)) end
    end
    function Init()
        if previousInit then previousInit() end
        reset()
    end
    function OnRetry()
        if previousRetry then previousRetry() end
        -- Retries can keep live module objects. Their host and initial dimensions
        -- stay valid; V rewinds the underlying module animations.
        if links then follow() else reset() end
    end
    function Update()
        if previousUpdate then previousUpdate() end
        if links then follow() end
    end
    function OnFinish(...)
        if links then clear() end
        if previousFinish then return previousFinish(...) end
    end
end
