-- Each lane has independent start and hit points. Apply 4.x interpolation
-- before projection. Move only visual children, keeping V's native note state.
local legacyNoteGeometry
local legacyDepthBand
local visibleNotes,visibleCount={},0
local projectivePoint,projectCaps,projectBody,sourceAxes
notePool={}
do
    local paths={GEOMETRY_PATHS}
    local plane=SOURCE_PLANE
    local sourceWidth,sourceHeight=SOURCE_WIDTH,720
    local lnCutPx=LN_CUT_PX
    local shortHolds={}
    local prevInit,prevInput,prevUpdate,prevFinish=Init,OnInput,Update,OnFinish
    local root,camera,widget,spriteType,rectType,simple,v2,v3,quat,items,ready
    local listener
    local x0,y0,unitsX,unitsY
    local layer,viewType,flags,fields,holdSpeed,holdRel
    local rayBase,rayFar,zero,tmpV2,tmpV3,world,viewMatrix,projectionMatrix
    local lastWidth,lastHeight,viewport,camTick,camWarmup
    local poolRevision,poolSize,layoutRevision,pixelScale
    local axes={}
    local taper=false
    for lane,path in ipairs(paths) do
        if path then
            local dx,dy=(path[3]-path[1])*sourceWidth,(path[4]-path[2])*sourceHeight
            path.len=math.sqrt(dx*dx+dy*dy)
            local ink=shortHolds[lane]
            if ink and path.len>1 then
                local sign=dy<0 and -1 or 1
                local head,tail=path[11],path[12]
                local h0,h1=head and head[2] or path[6],head and head[4] or path[8]
                local r0,r1=tail and tail[2] or path[6],tail and tail[4] or path[8]
                local a,b=sign*ink[3],sign*ink[4]
                local low=sign*(head and head[6] or path[10])+math.min(0,sign*ink[5],sign*ink[6])
                local high=sign*(tail and tail[6] or path[10])+math.max(0,sign*ink[7],sign*ink[8])
                path.guard=ink
                ink.sign,ink.dy=sign,math.abs(dy)/sourceHeight
                ink.tapLow,ink.tapHigh=sign*path[10]+math.min(a,b),sign*path[10]+math.max(a,b)
                ink.lo,ink.dlo=low*h0,low*(h1-h0)
                ink.hi,ink.dhi=high*r0,high*(r1-r0)
                ink.head,ink.dhead=(ink[6]-ink[5])*h0,(ink[6]-ink[5])*(h1-h0)
            end
            -- Conservative lower visibility bound for vertical constant-size
            -- notes only. The full diagonal covers a rotated cap or body.
            -- Keep the native offsets authoritative at the lower boundary.
            if not plane and dx==0 and dy>0 and path[5]==path[7] and path[6]==path[8]
                and not path[11] and not path[12] then
                local w,h=path[5]*sourceWidth,path[6]*sourceHeight
                local radius=math.sqrt(w*w+h*h)*.5
                path.below=-(path[2]*sourceHeight+path[10]*h+radius+2)/dy
            end
            if path[5]~=path[7] or path[6]~=path[8] or path[11] or path[12] then taper=true end
        end
    end
    local depth,vertical=0,1
    if plane then
        local a,eye=math.rad(plane),1/1.1566
        local fov=math.atan(.5/eye)
        local stretch=math.cos(fov)/math.cos(fov+a)
        depth,vertical=stretch*math.sin(a)/eye,stretch*math.cos(a)
        local near,far=10/(sourceHeight*eye),1+4/eye
        local slope=vertical+depth*.5
        local lower,upper=-math.huge,math.huge
        local function constrain(a,b)
            if b>0 then lower=math.max(lower,-a/b)
            elseif b<0 then upper=math.min(upper,-a/b) end
        end
        constrain(1-near,depth)
        constrain(far-1,-depth)
        constrain(0,slope)
        constrain(1,depth-slope)
        legacyDepthBand={lower*sourceHeight,upper*sourceHeight}
    end
    -- For projection P(y)=(a*y+b)/(1+depth*y), the projected distance
    -- between two points is proportional to dy / (q0*q1). Invert that
    -- relation from the hold's bottom edge to match a tap at this head.
    -- All quantities below use fractions of the original 720-high plane.
    local function minimumSpan(path,t)
        local g=path.guard
        local height=path[6]+(path[8]-path[6])*t
        local target=(g.tapHigh-g.tapLow)*height
        if target<=0 or g.head+g.dhead*t>=target-1e-9 then return 0 end
        local lower=g.lo+g.dlo*t
        local upper=g.hi+g.dhi*t
        local span=target
        if depth~=0 then
            local q=1+depth*(path[2]+(path[4]-path[2])*t)
            local d=depth*g.sign
            local qb=q+d*lower
            local den=(q+d*g.tapLow*height)*(q+d*g.tapHigh*height)-d*target*qb
            if qb>0 and den>1e-6 then span=target*qb*qb/den end
        end
        local advance=g.dy+g.dhi
        if advance<.0001 then advance=path.len/sourceHeight end
        return math.max(target*.02,span+lower-upper)/advance
    end
    local function setup()
        local unity=CS.UnityEngine
        local go=unity.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
        local eye=unity.GameObject.Find('RootPlay/Camera')
        if not go or not eye then return false end
        root,camera=go.transform,eye:GetComponent(typeof(unity.Camera))
        xlua.load_assembly('Assembly-CSharp')
        widget=unity.Object.FindObjectOfType(typeof(CS.Malody.Scene.Play.Widget.WidgetKeyTrack3D))
        spriteType,simple=typeof(unity.SpriteRenderer),unity.SpriteDrawMode.Simple
        rectType=typeof(CS.Malody.UI.UISpriteRect)
        v2,v3,quat=unity.Vector2,unity.Vector3,unity.Quaternion
        zero=v3(0,0,1)
        tmpV2,tmpV3=v2(0,0),v3(0,0,1)
        viewport=unity.Screen
        world,viewMatrix,projectionMatrix=nil,nil,nil
        camTick,camWarmup=0,0
        layer=root:GetComponent(typeof(CS.Malody.Play.NoteLayer))
        if plane then assert(layer,'Key NoteLayer') end
        viewType=typeof(CS.Malody.Scene.Play.Note.PlayNoteKey)
        flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        fields={}
        items={}
        poolRevision,poolSize,layoutRevision=nil,0,0
        holdRel={pending={},dirty=false,lanes={}}
        for lane=1,#paths do holdRel.lanes[lane]={} end
        holdSpeed=1.0
        pcall(function()
            local oks,sp=pcall(function() return Game:PlayMeta('speed') end)
            if oks and type(sp)=='number' and sp>0.1 and sp<=4.0 then
                holdSpeed=math.floor(sp*10000+0.5)/10000
            else
                local okm,mb=pcall(function() return Game:PlayMeta('mod') end)
                if okm and mb then
                    if (mb & 32)~=0 then holdSpeed=1.5
                    elseif (mb & 16)~=0 then holdSpeed=1.2
                    elseif (mb & 256)~=0 then holdSpeed=0.8 end
                end
            end
        end)
        return camera~=nil and widget~=nil
    end
    local function surface(note,name)
        local rect=note:Find(name)
        if rect then return {rect=rect,renderer=rect:GetComponent(spriteType),sizer=rect:GetComponent(rectType),go=rect.gameObject} end
    end
    local function size(part,w,h,visible)
        local rect=part.rect
        if not visible then w,h=0,0 end
        local r=rect.rect
        if math.abs(r.width-w)+math.abs(r.height-h)>.02 then
            local d=rect.sizeDelta
            tmpV2.x,tmpV2.y=d.x+w-r.width,d.y+h-r.height
            rect.sizeDelta=tmpV2
            if part.sizer then part.sizer:UpdateSpriteSize() end
        end
        -- V's skinned heads also write SpriteRenderer.size independently of
        -- the RectTransform. A correct rectangle can still draw a lane-wide oval.
        local sr=part.renderer
        if not sr or not sr.sprite then return end
        if sr.drawMode==simple then
            if not visible then
                rect.localScale=zero
            else
                local pixels,ppu=sr.sprite.rect,sr.sprite.pixelsPerUnit
                if pixels.width>0 and pixels.height>0 then
                    tmpV3.x,tmpV3.y,tmpV3.z=w*ppu/pixels.width,h*ppu/pixels.height,1
                    rect.localScale=tmpV3
                end
            end
        else
            local scale=rect.localScale
            if math.abs(scale.x)<.00001 or math.abs(scale.y)<.00001 then return end
            local sw,sh=w/math.abs(scale.x),h/math.abs(scale.y)
            local current=sr.size
            if math.abs(current.x-sw)+math.abs(current.y-sh)>.00001 then
                tmpV2.x,tmpV2.y=sw,sh
                sr.size=tmpV2
            end
        end
    end
    local function field(obj,key)
        local f=fields[key]
        if not f then
            local typ=obj:GetType()
            while typ and not f do f=typ:GetField(key,flags);typ=typ.BaseType end
            fields[key]=assert(f,'Key lane field '..key)
        end
        return f:GetValue(obj)
    end
    -- V's dynamic scroll path calls GetDelta(objectTime, visualTime, hs,
    -- postScale) instead of subtracting the current display Y. In this path
    -- cpx.headY is already relative. Never feed it back into CalculateDeltaY.
    local visualTime
    local function scrollInfo(carrier)
        local info=carrier.sye
        local dyn=info and info.DynamicScrollVisual
        if dyn and dyn.IsValid and dyn.GetDelta then
            local clock=CS.Malody.Play.bmp
            if clock and type(clock.DisplayTime)=='number' then return dyn,clock end
        end
    end
    local function bindScroll(item,carrier,start,finish)
        item.scroll,item.clock=nil,nil
        if start and type(start.offset)=='number' and (not finish or type(finish.offset)=='number') then
            local ok,dyn,clock=pcall(scrollInfo,carrier)
            if ok and dyn then
                item.scroll,item.clock=dyn,clock
                item.firstMs,item.lastMs=start.offset,finish and finish.offset or start.offset
            end
        end
    end
    local function progress(item,base,scale)
        if item.scroll then
            if not visualTime then visualTime=item.clock.DisplayTime end
            local post=scale*632.5
            local head=item.scroll:GetDelta(item.firstMs,visualTime,item.hs,post)*scale
            if not item.hold then return head,head end
            return head,item.scroll:GetDelta(item.lastMs,visualTime,item.hs,post)*scale
        end
        return (base+scale*item.start)*item.hs,(base+scale*item.finish)*item.hs
    end
    local function times(item,nativeHead,nativeTail,travel,base,scale)
        if travel and nativeHead then return nativeHead/travel,(nativeTail or nativeHead)/travel end
        local head,tail=item.rawHead,item.rawTail
        if not head then
            local view=item.view
            local carrier=view and field(view,'szu')
            if not carrier then return nil end
            local start=carrier.gea or field(carrier,'gea')
            item.hold=field(view,'ces')
            local finish=item.hold and (carrier.gef or field(carrier,'gef')) or nil
            item.hs=carrier.sya or field(carrier,'sya')
            bindScroll(item,carrier,start,finish)
            if item.scroll and scale then
                head,tail=progress(item,base,scale)
            else
                head=layer:CalculateDeltaY(start.displayY,item.hs,false)/632.5
                tail=finish and layer:CalculateDeltaY(finish.displayY,item.hs,false)/632.5 or head
            end
        end
        if item.hold and head<=.20 and tail>=-.50 and item.view then
            local state=field(item.view,'cpx')
            -- Until V has actually shortened a hold, a head follows exactly
            -- the same path as a tap at the same time, even on early presses.
            if state and (state.headRatio or 0)>0 then
                if state.headDeltaY and scale then
                    head=state.headDeltaY*scale*(item.scroll and 1 or item.hs)
                else
                    head=head+(tail-head)*state.headRatio
                end
            end
        end
        return head,tail
    end
    local function samplePlane(distance,result)
        local function at(x,y)
            return root:InverseTransformPoint(camera:ViewportToWorldPoint(v3(x,y,distance)))
        end
        local a,b,c=at(0,0),at(1,0),at(0,1)
        result=result or {}
        result[1],result[2],result[3]=a.x,a.y,a.z
        result[4],result[5],result[6]=b.x-a.x,b.y-a.y,b.z-a.z
        result[7],result[8],result[9]=c.x-a.x,c.y-a.y,c.z-a.z
        return result
    end
    local function point(x,y)
        local divisor=1+depth*y
        if divisor<=.00001 then return nil end
        local sx=.5+(x-.5)/divisor
        local sy=.5+(vertical*y-.5)/divisor
        -- At a fixed camera depth, world coordinates are affine in viewport X/Y.
        -- Intersect two such samples with the note plane. Six native samples per
        -- frame serve all notes, even when an ancestor or the viewport changes.
        local a,b=rayBase,rayFar
        local ox,oy,oz=a[1]+sx*a[4]+sy*a[7],a[2]+sx*a[5]+sy*a[8],a[3]+sx*a[6]+sy*a[9]
        local dx,dy,dz=b[1]+sx*b[4]+sy*b[7]-ox,b[2]+sx*b[5]+sy*b[8]-oy,b[3]+sx*b[6]+sy*b[9]-oz
        if math.abs(dz)<.000001 then return nil end
        local t=-oz/dz
        if t<0 then return nil end
        return ox+t*dx,oy+t*dy
    end
    -- Give each corner a camera distance proportional to D/q. The GPU
    -- then interpolates u*q/D and v*q/D with denominator q/D, just like
    -- the old texture2DProj shader. The two cached ray planes are in the
    -- note parent's local coordinates. No per-vertex API calls are needed.
    local function weighted(owner,x,y,q)
        x,y=x/sourceWidth,y/sourceHeight
        local d=1+depth*y
        if d<=.00001 or q<=0 then return end
        local sx,sy=.5+(x-.5)/d,.5+(vertical*y-.5)/d
        local a,b=rayBase,rayFar
        local ox,oy,oz=a[1]+sx*a[4]+sy*a[7],a[2]+sx*a[5]+sy*a[8],a[3]+sx*a[6]+sy*a[9]
        local t=d/q
        return ox+t*(b[1]+sx*b[4]+sy*b[7]-ox)-owner.x,
               oy+t*(b[2]+sx*b[5]+sy*b[8]-oy)-owner.y,
               oz+t*(b[3]+sx*b[6]+sy*b[9]-oz)-(owner.z or 0)
    end
    -- At q=1 the source plane in the V carrier is affine. For the usual
    -- horizontal camera basis one native sprite has exactly the four desired
    -- corners. Compute that transform once for every cap in this frame.
    local origin={x=0,y=0,z=0}
    local function sampleAxes()
        local x,y,z=weighted(origin,0,0,1)
        local rx,ry,rz=weighted(origin,sourceWidth,0,1)
        local tx,ty,tz=weighted(origin,0,sourceHeight,1)
        if not tx or rx<=x or math.abs(ry-y)+math.abs(rz-z)+math.abs(tx-x)>.01 then return end
        local dy,dz=ty-y,tz-z
        local height=math.sqrt(dy*dy+dz*dz)
        if height<.001 then return end
        axes.x,axes.y,axes.z=x,y,z
        axes.sx,axes.sy,axes.sz=(rx-x)/sourceWidth,dy/sourceHeight,dz/sourceHeight
        axes.unitY=height/sourceHeight
        local angle=math.deg(math.atan(dz,dy))
        if not axes.angle or math.abs(angle-axes.angle)>.0001 then
            axes.angle,axes.rotation=angle,quat.Euler(angle,0,0)
        end
        return axes
    end
    local function sourceCap(path,t,sizes,cap)
        -- 4.3.7 0x4F1153 / 0x4F178F park a future head/tail at the authored
        -- start point. V pools them several seconds before they should be drawn.
        t=math.min(1,t)
        local size=sizes or path
        local i=sizes and 1 or 5
        -- 0x4F11F2/0x4F11F7 continue resizing a missed note past the line
        -- using the same signed progress as its position.
        local w=math.max(0,size[i]+(size[i+2]-size[i])*t)
        local h=math.max(0,size[i+1]+(size[i+3]-size[i+1])*t)
        local x=path[1]+(path[3]-path[1])*t+size[i+4]*w
        local y=path[2]+(path[4]-path[2])*t+size[i+5]*h
        cap[1],cap[2],cap[3],cap[4]=x*sourceWidth,y*sourceHeight,w*sourceWidth,h*sourceHeight
        return cap
    end
    local function project(cap)
        local x,y,w,h=cap[1]/sourceWidth,cap[2]/sourceHeight,cap[3]/sourceWidth,cap[4]/sourceHeight
        if not plane then return x0+x*unitsX,y0+y*unitsY,w*unitsX,h*unitsY end
        local cx,cy=point(x,y)
        local rx=point(x+w*.5,y)
        local _,bottom=point(x,y-h*.5)
        local _,top=point(x,y+h*.5)
        if not (cx and rx and bottom and top) then return nil end
        return cx,cy,2*math.abs(rx-cx),math.abs(top-bottom)
    end
    local function mapSource(owner,x,y)
        x,y=x/sourceWidth,y/sourceHeight
        local px,py
        if plane then px,py=point(x,y)
        else px,py=x0+x*unitsX,y0+y*unitsY end
        if px then return px-owner.x,py-owner.y end
    end
    local function endSprite(part,x,y,w,h,carrierX,carrierY,visible,stable)
        if not part then return end
        if not visible then w,h=0,0 end
        -- Cache the anchor offsets and scale on the first frame (even if hidden/cut
        -- on frame 1 so short cut LNs still use the zero-allocation fast path).
        local sr=part.renderer
        if not stable or (not part.fixed and not part.simpleScale) or (sr and sr.sprite~=part.art) then
            size(part,w,h,visible)
            part.w,part.h=w,h
            part.fixed,part.simpleScale=nil,nil
            local sp=sr and sr.sprite
            part.art=sp
            if sp then
                if sr.drawMode==simple then
                    local pixels,ppu=sp.rect,sp.pixelsPerUnit
                    if pixels.width>0 and pixels.height>0 then
                        part.simpleScale=true
                        part.simpFx,part.simpFy=ppu/pixels.width,ppu/pixels.height
                    end
                else
                    local d,scale=part.rect.sizeDelta,part.rect.localScale
                    local sx,sy=math.abs(scale.x),math.abs(scale.y)
                    if sx>=.00001 and sy>=.00001 then
                        part.dx,part.dy=d.x-w,d.y-h
                        part.sx,part.sy=sx,sy
                        part.delta=d
                        part.fixed=sr.size
                    end
                end
            end
        elseif part.simpleScale then
            if part.w~=w or part.h~=h then
                if not visible then
                    part.rect.localScale=zero
                else
                    tmpV3.x,tmpV3.y,tmpV3.z=w*part.simpFx,h*part.simpFy,1
                    part.rect.localScale=tmpV3
                end
                part.w,part.h=w,h
            end
        else
            -- Key resets the rectangle on every update, but its renderer
            -- retains a constant size until a resize or a sprite replacement.
            if part.w~=w or part.h~=h then
                part.delta.x,part.delta.y=part.dx+w,part.dy+h
                part.fixed.x,part.fixed.y=w/part.sx,h/part.sy
                part.w,part.h=w,h
                part.rect.sizeDelta=part.delta
                sr.size=part.fixed
            else
                part.rect.sizeDelta=part.delta
            end
        end
        if not visible then return end
        local ax,ay=x-carrierX,y-carrierY
        if not stable or not part.ax or math.abs(part.ax-ax)>.001 or math.abs(part.ay-ay)>.001 then
            part.ax,part.ay=ax,ay
            tmpV2.x,tmpV2.y=ax,ay
            part.rect.anchoredPosition=tmpV2
        end
    end
    local function forgetHold(item)
        if item.holdTimingReady then
            holdRel.lanes[item.holdLane][item]=nil
            item.holdTimingReady=false
        end
        item.wasHeld,item.everHeld,item.vanished=false,false,false
    end
    local function holdTimes(carrier)
        local start=carrier.ikf
        if type(start)=='number' then return start,carrier.ikk end
        local nd=carrier.syd
        return nd and nd.start and nd.start.Offset,nd and nd['end'] and nd['end'].Offset
    end
    local function initLaneHoldTiming(item,lane,carrier)
        if lnCutPx<=0.5 or item.holdTimingReady then return end
        item.holdTimingReady=true
        item.holdLane=lane
        item.holdStartMs,item.holdEndMs=0,0
        if not carrier then
            if not item.view then return end
            local ok,current=pcall(field,item.view,'szu')
            if not ok or not current then return end
            carrier=current
        end
        local ok,first,last=pcall(holdTimes,carrier)
        if ok and type(first)=='number' and type(last)=='number' and last>first then
            item.holdStartMs,item.holdEndMs=first,last
            holdRel.lanes[lane][item]=true
        end
    end

    local function drawNote(item,path,travel,lane,near,far,stable,pos,base,scale)
        local note=item.note
        local t,ft=times(item,near,far,travel,base,scale)
        item.geometry=nil
        if not t then return end
        item.t=t
        local body=false
        if item.body and item.hold~=false then
            if stable and item.bodyActive then body=true
            else body=item.body.go.activeInHierarchy; item.bodyActive=body end
        end
        local enabled=body and item.body.renderer and item.body.renderer.enabled
        local hold=enabled
        if item.hold~=nil then hold=item.hold
        elseif path[11] and item.view then hold=field(item.view,'ces') end
        item.isHold=hold
        local head=sourceCap(path,t,hold and path[11] or nil,item.first)
        local hasTail=body and enabled~=false or hold
        if hasTail and lnCutPx>0.5 and not item.holdTimingReady then initLaneHoldTiming(item,lane) end
        local vanished=hasTail and lnCutPx>0.5 and item.vanished==true or false
        local visFt,cutHidden=ft,vanished
        if hasTail and (not vanished) and lnCutPx>0 and path.len and path.len>1 then
            visFt=ft-lnCutPx/path.len
            local keep=path.guard and minimumSpan(path,t) or 0
            if keep>0 then
                -- Only move the visual tail, including for holds originally
                -- shorter than a tap. Native timing, release and culling win.
                visFt=math.max(visFt,t+keep)
            elseif visFt<=t+.0002 then
                visFt,cutHidden=t,true
            end
        end
        local tail=hasTail and sourceCap(path,visFt,hold and path[12] or nil,item.last) or head
        if hasTail then
            -- The dome and strip share one edge. Align that edge to a pixel
            -- boundary to avoid blending the translucent joint twice.
            if path.capJoin and pixelScale and not cutHidden then
                tail[2]=math.floor(tail[2]*pixelScale+.5)/pixelScale
            end
            if cutHidden then
                tail[3],tail[4],tail[5]=0,0,0
            else
                -- Keep the unclamped tail scroll distance so tiled hold patterns keep
                -- scrolling downward smoothly even before the tail enters the playfield.
                local extra=0
                if visFt>1 then extra=(visFt-1)*path.len end
                tail[5]=extra
            end
        end
        local owner=item.owner
        if pos then
            owner.x,owner.y,owner.z=pos.x,pos.y,pos.z
        elseif stable and item.ownerPivot and near and far then
            -- V uses a centered hold rect. Use the actual offsets (including
            -- frozen heads), never the frame-late chart clock, to reconstruct
            -- its local center without fetching a third boxed Vector3.
            owner.x,owner.y,owner.z=item.cx,near+(far-near)*item.ownerPivot,item.cz
        else
            local lp=note.localPosition
            owner.x,owner.y,owner.z=lp.x,lp.y,lp.z
            item.cx,item.cz=lp.x,lp.z
            item.ownerPivot=nil
            if near and far and item.hold and not stable then
                local pivot=note.pivot
                if pivot and math.abs(lp.y-near-(far-near)*pivot.y)<.005 then
                    item.ownerPivot=pivot.y
                end
            end
        end
        local visible=(not vanished) and (t<=1)
        local managedBody=enabled and projectBody and projectBody[lane]
        item.visible,item.lane,item.bodyEnabled=visible,lane,enabled
        if hasTail or plane then item.geometry=true end
        if plane and projectCaps and visible then
            -- Projected sprites own the four corners. Do not resize the hidden
            -- native rectangles first or force their UI layout rebuilds.
            if enabled and legacyBodies and legacyBodies[lane] then
                if legacyLaneBody(note,lane,head,tail,item.map,not cutHidden,legacyDepthBand,item.body,item) then return end
            end
            if not hasTail or managedBody then return end
        end
        if near==nil then near=note.offsetMin.y end
        local hx,hy,hw,hh=project(head)
        local showHead=visible and hx~=nil
        if not hx then hx,hy,hw,hh=0,0,0,0 end
        local cx=owner.x
        endSprite(item.head,hx,hy,hw,hh,cx,near,showHead,stable)
        if not hasTail then return end
        local tx,ty,tw,th=project(tail)
        local showTail=visible and not cutHidden and tx~=nil
        if not tx then tx,ty,tw,th=0,0,0,0 end
        if showTail and far==nil then far=note.offsetMax.y end
        endSprite(item.tail,tx,ty,tw,th,cx,far or near,showTail,stable)
        if body and visible and legacyBodies and legacyBodies[lane] and legacyLaneBody then
            if legacyLaneBody(note,lane,head,tail,item.map,not cutHidden,legacyDepthBand,item.body,item) then return end
        end
        if body and (not visible or not managedBody) then
            local dx,dy=tx-hx,ty-hy
            local bw,bh=(hw+tw)*.5,cutHidden and 0 or math.sqrt(dx*dx+dy*dy)
            endSprite(item.body,hx,hy,bw,bh,cx,near,showHead and showTail,stable)
            if showHead and showTail then
                local ang=-math.deg(math.atan(dx,dy))
                if item.bodyAngle~=ang then
                    item.bodyAngle=ang
                    item.body.rect.localRotation=quat.Euler(0,0,ang)
                end
            end
        end
    end
    local function makeItem(note,index,entry)
        local item={note=note,index=index,head=surface(note,'Head'),tail=surface(note,'Tail'),body=surface(note,'Body'),
                    view=entry and entry.view or note:GetComponent(viewType),first={},last={},owner={}}
        item.map=function(x,y) return mapSource(item.owner,x,y) end
        return item
    end
    local function unpark(item)
        if item.scale then
            item.note.localScale=item.scale
            item.scale=nil
        end
    end
    local function retire(item)
        if item.scale and not item.note:Equals(nil) then unpark(item) end
        item.data,item.geometry,item.start,item.finish,item.hs=nil,nil,nil,nil,nil
        item.scroll,item.clock,item.rawHead,item.rawTail=nil,nil,nil,nil
        forgetHold(item)
    end
    local function resetPool()
        for _,item in pairs(items or {}) do retire(item) end
        poolRevision=nil
        visibleCount=0
    end
    local function visit(i,note,entry,travel,base,scale)
        local item=items[i]
        if not item or item.note~=note then
            if item then retire(item) end
            item=makeItem(note,i,entry)
            items[i]=item
        end
        local same=entry and entry.note and item.data==entry.note
        local lane=entry and entry.lane or math.floor(note.anchorMin.x*#paths+.5)+1
        local p=paths[lane]
        item.geometry,item.visible=nil,false
        if not p then retire(item);return end
        item.hold=entry and entry.hold
        if not same then
            if item.data or item.scale or item.holdTimingReady and item.holdLane~=lane then retire(item) end
            item.data,item.start,item.finish,item.hs=entry and entry.note,nil,nil,nil
            item.bodyActive,item.ownerPivot,item.bodyAngle=nil,nil,nil
            item.scroll,item.clock=nil,nil
            -- CalculateDeltaYUnscaled uses (displayY-currentY)*hs. Sample
            -- the layer's affine map just twice per frame. Never box an
            -- offset vector for the bulk of V's multi-second lookahead.
            local carrier=base and entry and entry.note and entry.view and field(entry.view,'szu')
            if carrier then
                local gea=carrier.gea or field(carrier,'gea')
                item.start=gea and gea.displayY or nil
                item.hs=carrier.sya or field(carrier,'sya')
                if entry.hold then
                    local gef=carrier.gef or field(carrier,'gef')
                    item.finish=gef and gef.displayY or item.start
                    bindScroll(item,carrier,gea,gef)
                    if lnCutPx>0.5 then initLaneHoldTiming(item,lane,carrier) end
                else
                    item.finish=item.start
                    bindScroll(item,carrier,gea,nil)
                end
            end
        end
        local near,far,pos
        item.rawHead,item.rawTail=nil,nil
        -- Park distant dynamic notes by their actual scroll distance even
        -- on flat tracks, before reading any boxed Unity transform vectors.
        if base and item.start and item.hs then
            item.rawHead,item.rawTail=progress(item,base,scale)
        end
        local future=item.rawHead and item.rawHead>1.002 and item.rawTail>1.002
        local past=item.rawTail and item.rawTail<-.85 and item.rawHead<-.85
        if future or past or (item.data and item.vanished) then
            if not item.scale then item.scale=note.localScale;note.localScale=zero end
            return
        end
        if item.hold==false then
            -- V's tap carrier is a zero-height rect. One localPosition
            -- read supplies both the scroll distance and its origin.
            if not (plane and projectCaps) or travel then
                pos=note.localPosition
                near=pos.y
                far=near
            end
        elseif travel or not (plane and projectCaps) then
            near=note.offsetMin.y
        end
        if entry and travel and near and near>travel then
            if not item.scale then item.scale=note.localScale;note.localScale=zero end
            return
        end
        if travel and item.hold~=false then far=note.offsetMax.y end
        if entry and travel and p.below and near and far and near<=far and far<travel*p.below then
            if not item.scale then item.scale=note.localScale;note.localScale=zero end
            return
        end
        if item.scale then unpark(item);same=false end
        local stable=same and item.layoutRevision==layoutRevision
        item.layoutRevision=layoutRevision
        drawNote(item,p,travel,lane,near,far,stable,pos,base,scale)
        if item.visible then
            visibleCount=visibleCount+1
            visibleNotes[visibleCount]=item
        end
    end
    local function refreshCamera()
        -- Changing the note pool does not invalidate the camera. Refresh
        -- on a real transform, viewport or projection change only.
        -- Throttle Matrix4x4 reads after warmup to avoid 3x64B C# boxing per frame.
        local width,height=viewport.width,viewport.height
        pixelScale=height and height>0 and height/sourceHeight or nil
        if world and viewMatrix and projectionMatrix and lastWidth==width and lastHeight==height then
            if camWarmup>=30 then
                camTick=camTick+1
                if camTick<60 then return true end
                camTick=0
            else
                camWarmup=camWarmup+1
            end
        end
        local w=root.localToWorldMatrix
        if w then
            local v,p=camera.worldToCameraMatrix,camera.projectionMatrix
            if world and viewMatrix and projectionMatrix and lastWidth==width and lastHeight==height and
                world:Equals(w) and viewMatrix:Equals(v) and projectionMatrix:Equals(p) then return true end
            lastWidth,lastHeight=width,height
            world,viewMatrix,projectionMatrix=w,v,p
            camTick=0
        end
        local z=camera:WorldToViewportPoint(root.position).z
        if plane or taper and projectBody then
            rayBase=samplePlane(0,rayBase)
            rayFar=samplePlane(math.max(1,z),rayFar)
            projectivePoint=math.abs(rayBase[4])+math.abs(rayBase[8])<.001 and weighted or nil
            sourceAxes=plane and projectivePoint and sampleAxes()
        end
        if not plane then
            local bl=root:InverseTransformPoint(camera:ViewportToWorldPoint(v3(0,0,z)))
            local tr=root:InverseTransformPoint(camera:ViewportToWorldPoint(v3(1,1,z)))
            x0,y0,unitsX,unitsY=bl.x,bl.y,tr.x-bl.x,tr.y-bl.y
            if unitsX<=0 or unitsY<=0 then world=nil;return end
        end
        -- A camera change invalidates screen geometry, not chart identity,
        -- cached carrier timing, or whether the player released this hold.
        layoutRevision=layoutRevision+1
        return true
    end
    local function update()
        visibleCount=0
        -- 0x5AC343..0x5AC3A8 sets the source scroll window to 632.5 /
        -- speed. The V carrier already incorporates the player's speed and SV.
        local count=root.childCount
        if notePool.root==root and notePool.count~=count and notePool.sync then
            pcall(notePool.sync)
        end
        local active=notePool.root==root and notePool.items or nil
        local live=active and notePool.count==count and notePool.live
        local revision=live and notePool.revision or nil
        if count<poolSize then
            -- Restore parked scales before any shifted child gets rebound.
            resetPool()
            for i=count,poolSize-1 do items[i]=nil end
        end
        poolSize=count
        if live and poolRevision==revision then
            if notePool.liveCount==0 then return end
        else
            -- Only pool changes need a full pass to retire inactive slots.
            live=nil
        end
        -- Don't consume a revision if the camera is not available yet.
        -- The next cull must still restore retired slots.
        local travel=widget:GetNoteDistanceFromDeltaY(632.5,true)
        if travel<=0 or not refreshCamera() then return end
        poolRevision=revision
        visualTime=nil
        local base,scale
        if layer and layer.CalculateDeltaY then
            -- V computes d(t)=A*t/(1-B*t), then clamps it. Use the
            -- transform offsets directly for the linear, unclamped case.
            if math.abs(widget:GetNoteDistanceFromDeltaY(316.25,true)*2-travel)>.02 then travel=nil end
            base=layer:CalculateDeltaY(0,1,false)/632.5
            scale=(layer:CalculateDeltaY(632.5,1,false)/632.5-base)/632.5
        end
        if live then
            for j=1,notePool.liveCount do
                local i=live[j]
                local item=items[i]
                -- A parked note cannot change identity without a snapshot
                -- revision. Test its progress in Lua before touching Unity.
                if not (item and item.scale and item.data and
                    (item.vanished or not item.scroll and base and item.start and item.hs>0 and
                    ((base+scale*item.start)*item.hs>1.002 or
                     (base+scale*item.finish)*item.hs<-.85))) then
                    local entry=active[i]
                    visit(i,entry.tr,entry,travel,base,scale)
                end
            end
            return
        end
        for i=0,count-1 do
            local entry=active and active[i]
            local note=entry and entry.tr or root:GetChild(i)
            if entry and entry.active or not entry and note.gameObject.activeInHierarchy then
                visit(i,note,entry,travel,base,scale)
            elseif items[i] and (items[i].data or items[i].scale or items[i].holdTimingReady) then
                retire(items[i])
            end
        end
    end
    local function draw()
        if ready then
            local ok,err=pcall(update)
            if not ok then ready=false;resetPool(); Game:Log('KeyBridge lane layout: '..tostring(err)) end
        end
    end
    local function detach()
        if listener then
            pcall(function()
                cameraListener('onPreCull',listener,false)
            end)
            listener=nil
        end
    end
    function Init()
        if prevInit then prevInit() end
        local okVar,vStr=pcall(function() return Module:GetString('投机取巧缩短 (px, 0=关闭)') end)
        if okVar and vStr and vStr~='' then
            local nv=tonumber(vStr)
            if nv then lnCutPx=math.max(0,math.min(300,nv)) end
        end
        detach();resetPool()
        local ok,result=pcall(setup); ready=ok and result
        if not ready then Game:Log('KeyBridge lane layout: '..tostring(result)); return end
        legacyNoteGeometry=function(i,note)
            local item=ready and items[i]
            if item and item.note==note and item.geometry then
                return item.first,item.last,item.map,item.visible,plane,item.owner
            end
        end
        -- The canvas updates child transforms after ObjectLayer.onAfterUpdate.
        -- Write the final geometry just before the track camera culls its sprites.
        local registered,err=pcall(function()
            local function callback(c)
                if c==camera then draw()
                elseif camera:Equals(nil) then detach() end
            end
            cameraListener('onPreCull',callback,true)
            listener=callback
        end)
        if not registered then Game:Log('KeyBridge camera hook: '..tostring(err)) end
    end
    function OnInput(...)
        if prevInput then prevInput(...) end
        if (not ready) or lnCutPx<=0.5 or not items then return end
        local ev=Game:InputEvent()
        if not ev then return end
        local typ,col=ev:Type(),ev:HitX()
        if not col or not holdRel.lanes[col] then return end
        if typ==1 then
            local nowMs=Game:Time()
            -- One key-down cannot own every upcoming LN on this lane.
            local candidate
            for item in pairs(holdRel.lanes[col]) do
                if not item.vanished and nowMs>=item.holdStartMs-200 and nowMs<=item.holdEndMs
                    and (not candidate or item.holdStartMs<candidate.holdStartMs) then
                    candidate=item
                end
            end
            if candidate then candidate.wasHeld,candidate.everHeld=true,true end
        elseif typ==3 and holdRel then
            holdRel.pending[col]=Game:Time()
            holdRel.dirty=true
        end
    end
    function Update()
        if prevUpdate then prevUpdate() end
        if holdRel and holdRel.dirty then
            holdRel.dirty=false
            local fn=_kbOsuHoldInfo
            for col,relMs in pairs(holdRel.pending) do
                holdRel.pending[col]=nil
                if items then
                    for item in pairs(holdRel.lanes[col]) do
                        if (not item.vanished) and (item.wasHeld or (item.everHeld and fn)) then
                            local dismiss=fn and fn(col,item.holdStartMs,item.holdEndMs,relMs,false)
                            if dismiss==nil then dismiss=(item.holdEndMs-relMs)<=240*holdSpeed end
                            -- Never remove an approaching head on an early key-up.
                            -- The native view still owns its end event.
                            if dismiss and relMs>=item.holdStartMs then item.vanished=true end
                            item.wasHeld=false
                        end
                    end
                end
            end
        end
        if not listener then draw() end
    end
    local prevRetry=OnRetry
    function OnRetry(...)
        resetPool()
        if holdRel then holdRel.pending,holdRel.dirty={},false end
        if prevRetry then return prevRetry(...) end
    end
    function OnFinish(...)
        detach()
        resetPool()
        notePool.items,notePool.root=nil,nil
        legacyNoteGeometry=nil
        visibleNotes,visibleCount,projectivePoint={},0,nil
        ready=false
        root,camera,widget,layer,fields,items=nil,nil,nil,nil,nil,nil
        if prevFinish then return prevFinish(...) end
    end
end
