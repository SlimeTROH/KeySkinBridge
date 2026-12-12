-- The MSZ supplies only numeric values and quoted module names. Code is converter-owned.
local legacyShearTransforms={}
local legacyMotionVisibility={}
do
    local previousInit, previousRetry, previousUpdate, previousInput = Init, OnRetry, Update, OnInput
    local rows = { MOTION_ROWS }
    local groups, manual, registered, interactive = {}, {}, {}, {}
    local methods = {'DoMoveX','DoMoveY','DoMove','DoWidth','DoHeight','DoResize','DoScaleX','DoScaleY','DoScale','DoAlpha','DoRotate'}
    local properties = {{'X'},{'Y'},{'X','Y'},{'Width'},{'Height'},{'Width','Height'},{'ScaleX'},{'ScaleY'},{'ScaleX','ScaleY'},{'Alpha'},{'Rotate'}}
    local unity
    local function warn(message) Game:Log('KeyBridge motion: '..tostring(message)) end

    local function addAxis(r, i, axis, origin)
        local a = CS.Malody.Composer.ScriptAnimateFloat2()
        a.start, a.finish, a.from, a.to = origin+r[3], origin+r[4], r[i], r[i+1]
        if r[18] then a.from=r.owner.mod[properties[r[2]][axis]] end
        a.repeats, a.repeatType, a.delay, a.ease = r[9], r[10], r[11], r[12]
        if r[13] then
            local b = CS.Malody.Composer.ScriptBezier()
            b.p1, b.p2, b.p3, b.p4 = r[13][1], r[13][2], r[13][3], r[13][4]
            a.custom = b
        end
        return a
    end

    local function startRow(r,origin)
        local kind,g = r[2],r.owner
        if kind>=12 or (kind==10 and r[16]) then
            if r[18] then
                if kind==10 then r.from=g.alpha
                elseif kind==12 then
                    local img=g.mod.image
                    if img then
                        local c=img.color
                        r.from=math.floor(c.r*255+.5)*65536+math.floor(c.g*255+.5)*256+math.floor(c.b*255+.5)
                    else r.from=g.rgb or 16777215 end
                elseif kind==15 or kind==16 then r.from,r.fromY=g.sx,g.sy
                elseif kind==17 then r.from=g.sy end
            end
            r.origin=origin
            manual[r]=true
        else
            local m,method=g.mod,methods[kind]
            if r.id~=nil then m:CancelAnimate(r.id) end
            local a=addAxis(r,5,1,origin)
            if kind==3 or kind==6 or kind==9 then r.id=m[method](m,a,addAxis(r,7,2,origin))
            else r.id=m[method](m,a) end
            registered[r]=true
        end
    end

    local function trigger(g,binding)
        local sequence=g.bindings[binding]
        if not sequence then return end
        local origin=Game:Time()
        for _,r in ipairs(sequence) do
            if r[17]~='motion' then
                local key=r[2]
                if not r.seen then -- cancellation is by action type, before the new sequence starts
                    for _,other in ipairs(g.rows) do
                        if other[2]==key and other[17]~='motion' and other~=r then
                            if other.id~=nil then g.mod:CancelAnimate(other.id); other.id=nil end
                            manual[other]=nil
                        end
                    end
                end
            end
        end
        for _,r in ipairs(sequence) do startRow(r,origin) end
    end

    -- R(a) * diag(x,y) * R(b) is the exact 2D matrix [1,u;v,1].
    -- Keep the native Image for sprite/font/trigger updates and draw a child
    -- image with the same sprite and color under the two transform factors.
    local function setSourceAlpha(renderer,a)
        local c=renderer:GetColor()
        c.a=a
        renderer:SetColor(c)
    end
    local function drawShear(g)
        if g.shearFailed then return end
        local original=g.mod.image
        if not original then error('missing source Image for '..g.name) end
        local tr=original.rectTransform
        if not g.outer then
            xlua.load_assembly('UnityEngine.UIModule')
            xlua.load_assembly('UnityEngine.UI')
            g.nativeAlpha=original.canvasRenderer:GetColor().a
            local function rectChild(name,parent)
                local obj=unity.GameObject(name,typeof(unity.RectTransform))
                local rect=obj.transform
                rect:SetParent(parent,false)
                rect.anchorMin,rect.anchorMax=parent.pivot,parent.pivot
                rect.pivot=parent.pivot
                rect.anchoredPosition=unity.Vector2.zero
                rect.sizeDelta=unity.Vector2.zero
                return rect
            end
            g.outer=rectChild('KeyBridge skew',tr)
            g.inner=rectChild('KeyBridge surface',g.outer)
            g.surface=g.inner
            if g.cropX~=0 or g.cropY~=0 then
                g.surface=rectChild('KeyBridge image',g.inner)
            end
            g.graph=g.surface.gameObject:AddComponent(typeof(unity.UI.Image))
            g.graph.raycastTarget=false
            legacyShearTransforms[g.name]=g.inner
        end
        local sx,sy=tr.localScale.x,tr.localScale.y
        if g.drawX~=g.sx or g.drawY~=g.sy or g.scaleX~=sx or g.scaleY~=sy then
            -- Unity's parent already applies its scale. Express the legacy
            -- post-scale shear in that parent's local coordinates.
            local u=sx~=0 and math.tan(math.rad(g.sx))*sy/sx or 0
            local v=sy~=0 and math.tan(math.rad(g.sy))*sx/sy or 0
            local a,b=math.atan(v-u,2),math.atan(v+u,0)
            local q=math.sqrt(4+(v-u)^2)
            g.outer.localRotation=unity.Quaternion.Euler(0,0,math.deg((a+b)/2))
            g.outer.localScale=unity.Vector3((q+math.abs(v+u))/2,(q-math.abs(v+u))/2,1)
            g.inner.localRotation=unity.Quaternion.Euler(0,0,math.deg((a-b)/2))
            g.drawX,g.drawY=g.sx,g.sy
            g.scaleX,g.scaleY=sx,sy
        end
        if g.sw~=tr.rect.width or g.sh~=tr.rect.height then
            g.sw,g.sh=tr.rect.width,tr.rect.height
            g.surface.sizeDelta=unity.Vector2(g.sw,g.sh)
            if g.surface~=g.inner then
                g.surface.anchoredPosition=unity.Vector2(g.cropX*g.sw,g.cropY*g.sh)
            end
        end
        local sprite=original.overrideSprite or original.sprite
        if g.graph.sprite~=sprite then g.graph.sprite=sprite end
        g.graph.type=original.type
        g.graph.fillMethod,g.graph.fillOrigin=original.fillMethod,original.fillOrigin
        g.graph.fillClockwise,g.graph.fillAmount=original.fillClockwise,original.fillAmount
        g.graph.color,g.graph.material=original.color,original.material
        g.graph.preserveAspect,g.graph.enabled=original.preserveAspect,original.enabled
        setSourceAlpha(original.canvasRenderer,0)
    end

    local function clearSurfaces()
        for _,g in pairs(groups) do
            if g.outer then
                if not g.outer:Equals(nil) then
                    setSourceAlpha(g.mod.image.canvasRenderer,g.nativeAlpha)
                    g.outer.gameObject:SetActive(false)
                    unity.Object.Destroy(g.outer.gameObject)
                end
                g.outer=nil
            end
        end
        legacyShearTransforms={}
    end
    local function reset()
        for r in pairs(registered) do
            if r.id~=nil then pcall(function() r.owner.mod:CancelAnimate(r.id) end);r.id=nil end
        end
        clearSurfaces()
        legacyMotionVisibility={}
        groups,manual,registered,interactive={},{},{},{}
        xlua.load_assembly('Assembly-CSharp')
        for _,r in ipairs(rows) do
            local g=groups[r[1]]
            if not g then
                local m=Module:Find(r[1])
                local sx,sy=r[23] or 0,r[24] or 0
                g={name=r[1],mod=m,base=r[14],alpha=r[14],initial=r[15],visible=r[15],sx=sx,sy=sy,
                    cropX=r[21] or 0,cropY=r[22] or 0,rows={},bindings={},lane=r[20]}
                g.hasSkew=sx~=0 or sy~=0 or g.cropX~=0 or g.cropY~=0
                groups[r[1]]=g
                legacyMotionVisibility[r[1]]=g.visible
            end
            if g.mod then
                r.owner,r.from,r.fromY,r.id=g,nil,nil,nil
                g.rows[#g.rows+1]=r
                if r[19] or r[2]>=15 or r[17]~='motion' then
                    xlua.load_assembly('UnityEngine.CoreModule')
                    unity=CS.UnityEngine
                end
                if r[19] and not g.gate then
                    xlua.load_assembly('UnityEngine.UIModule')
                    local T=typeof(unity.CanvasGroup)
                    g.gate=g.mod.gameObject:GetComponent(T) or g.mod.gameObject:AddComponent(T)
                    g.gate.alpha=g.visible and g.base/100 or 0
                end
                if r[17]=='motion' then startRow(r,0)
                else
                    local list=g.bindings[r[17]] or {}
                    list[#list+1]=r;g.bindings[r[17]]=list
                    interactive[g]=true
                end
            end
        end
        for _,g in pairs(groups) do
            if g.mod and g.hasSkew then drawShear(g) end
        end
    end
    local function safeReset()
        local ok,e=pcall(reset);if not ok then warn(e) end
    end
    function Init() if previousInit then previousInit() end;safeReset() end
    function OnRetry() if previousRetry then previousRetry() end;safeReset() end
    local previousFinish=OnFinish
    function OnFinish(...)
        clearSurfaces()
        if previousFinish then return previousFinish(...) end
    end

    -- 4.3.7 dispatches Key presses/releases on the key-N node itself.
    function OnInput()
        if previousInput then previousInput() end
        if next(interactive)==nil then return end
        local input=Game:InputEvent()
        if not input then return end
        local lane,op=input:HitX(),input:Type()
        if lane<1 or (op~=1 and op~=3) then return end
        for g in pairs(interactive) do
            if g.lane==lane then
                local down=op==1
                if g.keyDown~=down then g.keyDown=down;trigger(g,down and 'press' or 'release') end
            end
        end
    end
    local function pointer(g)
        local rt=g.mod.transform
        if not g.canvas then g.canvas=g.mod.gameObject:GetComponentInParent(typeof(unity.Canvas),true) end
        if not g.canvas then return end
        local cam=g.canvas.worldCamera
        if CS.System.Convert.ToInt32(g.canvas.renderMode)==0 then cam=nil end
        local pos=unity.Input.mousePosition
        local point=unity.Vector2(pos.x,pos.y)
        if legacyPlanePointer then point=legacyPlanePointer(g.name,point) end
        local inside=unity.RectTransformUtility.RectangleContainsScreenPoint(rt,point,cam)
        if inside~=g.inside then
            if inside or g.inside~=nil then trigger(g,inside and 'hover' or 'leave') end
            g.inside=inside
        end
        if g.lane==0 then
            if inside and unity.Input.GetMouseButtonDown(0) then g.pressed=true;trigger(g,'press') end
            if g.pressed and unity.Input.GetMouseButtonUp(0) then g.pressed=false;trigger(g,'release') end
        end
    end

    local easeIn,easeOut={1/3,0,1,2/3},{0,1/3,2/3,1}
    local function cubic(t,p,q)
        local u=1-t
        return 3*u*u*t*p+3*u*t*t*q+t*t*t
    end
    -- Last write time also controls which of two overlapping authored actions wins.
    local function factor(r,now)
        local start=r.origin+r[3]
        local duration,delay=r[4]-r[3],r[11]
        if now<start then return nil end
        if duration<=0 then
            local last=delay>0 and math.min(r[9],math.floor((now-start)/delay))*delay or 0
            return 1,start+last
        end
        local elapsed=now-start
        local t,at
        if elapsed<=duration then
            t,at=elapsed/duration,now
        else
            local period=duration+delay
            local cycle=math.floor((elapsed-duration)/period)
            local offset=(elapsed-duration)%period
            if cycle>=r[9] then return 1,start+duration+period*r[9] end
            if offset<delay then return 1,now-offset end
            t,at=(offset-delay)/duration,now
            if r[10]==2 and cycle%2==0 then t=1-t end
        end
        local b=r[13] or (r[12]==1 and easeIn) or (r[12]==2 and easeOut)
        if not b or t<=0 or t>=1 then return t,at end
        local lo,hi=0,1
        for i=1,18 do local mid=(lo+hi)/2;if cubic(mid,b[1],b[3])<t then lo=mid else hi=mid end end
        return cubic((lo+hi)/2,b[2],b[4]),at
    end
    local function color(a,b,t,divisor)
        local x,y=math.floor(a/divisor)%256,math.floor(b/divisor)%256
        return math.max(0,math.min(255,math.floor(x+(y-x)*t)))
    end
    function Update()
        if previousUpdate then previousUpdate() end
        for g in pairs(interactive) do
            if not g.pointerFailed and (g.bindings.hover or g.bindings.leave or g.lane==0) then
                local ok,e=pcall(pointer,g)
                if not ok then g.pointerFailed=true;warn(e) end
            end
        end
        if next(manual)==nil then return end
        local now=Game:Time()
        for _,g in pairs(groups) do
            g.visibilityTime,g.alphaTime,g.tintTime,g.sxTime,g.syTime=-math.huge,-math.huge,-math.huge,-math.huge,-math.huge
            g.alpha,g.visible=g.base,g.initial
        end
        for _,r in ipairs(rows) do
            if manual[r] then
                local g,t,at=r.owner,factor(r,now)
                if t then
                    local kind=r[2]
                    local a,b=r.from or r[5],r[6]
                    if kind==13 or kind==14 then
                        if at>=g.visibilityTime then g.visibilityTime,g.visible=at,kind==13 end
                        g.hasAlpha=true
                    elseif kind==10 then
                        if at>=g.alphaTime then g.alphaTime,g.alpha=at,a+(b-a)*t end
                        g.hasAlpha=true
                    elseif kind==12 and at>=g.tintTime then
                        g.tintTime=at
                        g.r,g.g,g.b=color(a,b,t,65536),color(a,b,t,256),color(a,b,t,1)
                    elseif kind>=15 then
                        if kind~=17 and at>=g.sxTime then g.sxTime,g.sx=at,a+(b-a)*t end
                        if kind~=16 and at>=g.syTime then
                            if kind==15 then a,b=r.fromY or r[7],r[8] end
                            g.syTime,g.sy=at,a+(b-a)*t
                        end
                        g.hasSkew=true
                    end
                end
            end
        end
        for _,g in pairs(groups) do
            if g.hasAlpha then
                legacyMotionVisibility[g.name]=g.visible
                local alpha=g.visible and math.max(0,math.min(100,math.floor(g.alpha+.5))) or 0
                if g.lastAlpha~=alpha then
                    if g.gate then g.gate.alpha=alpha/100 else g.mod.Alpha=alpha end
                    g.lastAlpha=alpha
                end
            end
            if g.tintTime>-math.huge then
                local rgb=g.r*65536+g.g*256+g.b
                if rgb~=g.rgb then g.mod:SetColor(g.r,g.g,g.b);g.rgb=rgb end
            end
            if g.hasSkew and not g.shearFailed then
                local ok,e=pcall(drawShear,g)
                if not ok then g.shearFailed=true;warn(e) end
            end
        end
    end
end

