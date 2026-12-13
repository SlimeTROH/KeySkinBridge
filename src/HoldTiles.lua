-- Malody 4 type 3 repeats the body at its original aspect ratio.
-- The containing rectangle stays under the game's control while a hold is pressed.
local tiledLanes = {LANES}
local sliceLanes = {HOLD_SLICES}
local legacyBodies = {LEGACY_HOLD_BODIES}
local legacyLaneBody
local keys = KEYCOUNT
local straight = STRAIGHT
local screen, vector, baseScale, lastWidth, lastHeight, lastTrack, trackCheckTick
local root, rendererType, rectType, tiled, sliced, tmpV2, tmpV3, staticBounds
local pool, lastChildCount = {}, 0
local sourceSlices = {}
local running = false
local previousInit,previousUpdate,previousFinish=Init,Update,OnFinish
local exactBodies,hiddenBodies,tiles={},{},{}
local exactUnity,exactCamera,exactAfterRender,exactTypes

local function restoreLegacyBodies(safe)
    for i=#hiddenBodies,1,-1 do
        local body=hiddenBodies[i]
        hiddenBodies[i]=nil
        if not safe or not body.source:Equals(nil) then body.source.enabled=true end
        if not safe or not body.renderer:Equals(nil) then body.renderer.enabled=false end
    end
end

local function clearLegacyBodies()
    restoreLegacyBodies(true)
    if exactAfterRender then
        cameraListener('onPostRender',exactAfterRender,false)
        exactAfterRender=nil
    end
    for _,body in pairs(exactBodies) do
        if body.mesh and not body.mesh:Equals(nil) then exactUnity.Object.Destroy(body.mesh) end
        if not body.object:Equals(nil) then exactUnity.Object.Destroy(body.object) end
    end
    -- Native tiling can be present without a projected mesh/camera.
    for _,sprite in pairs(tiles) do CS.UnityEngine.Object.Destroy(sprite) end
    exactBodies,tiles={},{}
    exactCamera,exactTypes=nil,nil
end

local function setupLegacyBodies(unity)
    if not next(legacyBodies) then return end
    local eye=unity.GameObject.Find('RootPlay/Camera')
    if not eye then return end
    exactUnity,exactCamera=unity,eye:GetComponent(typeof(unity.Camera))
    if not exactCamera then return end
    exactTypes={vertex=typeof(unity.Vector3),uv=typeof(unity.Vector2),color=typeof(unity.Color),
        index=typeof(CS.System.Int32),renderer=typeof(unity.MeshRenderer),filter=typeof(unity.MeshFilter)}
    exactAfterRender=function(camera)
        if camera==exactCamera then restoreLegacyBodies() end
    end
    cameraListener('onPostRender',exactAfterRender,true)
end

local function createLegacyBody(note,source)
    local u=exactUnity
    local object=u.GameObject('KeyBridge hold strips')
    object.layer=source.gameObject.layer
    object.transform:SetParent(note,false)
    local renderer=object:AddComponent(exactTypes.renderer)
    renderer.enabled=false
    local mesh=u.Mesh()
    mesh:MarkDynamic()
    if staticBounds then mesh.bounds=staticBounds end
    object:AddComponent(exactTypes.filter).sharedMesh=mesh
    return {object=object,pose=object.transform,mesh=mesh,source=source,renderer=renderer,properties=u.MaterialPropertyBlock()}
end

local function setTexture(body,source,sprite)
    local material=body.mat
    if sprite==body.sprite and material==body.material then return end
    local rect,texture=sprite.textureRect,sprite.texture
    body.u0=rect.x/texture.width
    -- Sampling a tightly packed sprite at the rectangle boundary blends in
    -- the atlas gutter. Keep the repeat seam on the first/last texel centers.
    body.v0=(rect.y+.5)/texture.height
    body.du,body.dv=rect.width/texture.width,math.max(0,rect.height-1)/texture.height
    body.renderer.sharedMaterial=material
    source:GetPropertyBlock(body.properties)
    body.properties:SetTexture('_MainTex',texture)
    body.properties:SetColor('_RendererColor',exactUnity.Color.white)
    body.renderer:SetPropertyBlock(body.properties)
    body.sprite,body.material=sprite,material
end

-- Flat tiled bodies (modes 3 and 4) anchor their pattern at the unclamped tail
-- so chevrons/stripes keep scrolling smoothly downward while the head is held.
-- Cache the rigid mesh while length and tail phase stay constant (unheld notes).
local function updateFlatTiles(body,source,sprite,rule,head,tail,project)
    local mode=rule[1]
    local w=rule[2]
    local hx=mode==4 and head[1]+(w-head[3])*.5 or head[1]
    local hy=head[2]
    local dx,dy=tail[1]-hx,tail[2]-hy
    local length=mode==4 and dy or math.sqrt(dx*dx+dy*dy)
    if length<=.0001 or w<=.0001 then body.visible=false;body.length=nil;return true end
    local x,y=project(hx,hy)
    local endX,endY=project(hx+w,hy+1)
    if not x or not endX then return false end
    local sx,sy=endX-x,endY-y
    local scale=w/rule[3]
    local tile,step=rule[4]*scale,rule[5]*scale
    if tile<=.0001 or step<=.0001 then return false end
    local extra=tail[5] or 0
    local phase=extra>=tile and (tile+extra%step) or extra
    local color=body.tint
    local material=body.mat
    local colorDirty=body.r~=color.r or body.g~=color.g or body.b~=color.b or body.alpha~=color.a
    if body.rule~=rule or body.sprite~=sprite or body.material~=material or
        body.length==nil or math.abs(body.length-length)>.02 or
        math.abs((body.phase or 0)-phase)>.02 or
        math.abs(body.sx-sx)>.005 or math.abs(body.sy-sy)>.005 then
        local anchor=length+extra
        local first=extra>0 and math.max(0,math.floor((extra-tile)/step)+1) or 0
        local last=math.ceil(anchor/step)-1
        local count=last-first+1
        if count<=0 then
            body.visible=false
        else
            if count>4096 then return false end
            setTexture(body,source,sprite)
            local capacity=body.capacity or 0
            local resized=capacity<count
            if resized then
                capacity=4
                while capacity<count do capacity=capacity*2 end
                local array=CS.System.Array.CreateInstance
                body.vertices=array(exactTypes.vertex,capacity*4)
                body.uv=array(exactTypes.uv,capacity*4)
                body.colors=array(exactTypes.color,capacity*4)
                body.indices=array(exactTypes.index,capacity*6)
                for i=0,capacity-1 do
                    local v,k=i*4,i*6
                    body.indices[k],body.indices[k+1],body.indices[k+2]=v,v+2,v+1
                    body.indices[k+3],body.indices[k+4],body.indices[k+5]=v+1,v+2,v+3
                end
            end
            local halfW=sx*.5
            local u0,u1,v0,dv=body.u0,body.u0+body.du,body.v0,body.dv
            local writeColor=resized or colorDirty
            -- For a seamless repeat, translation carries the phase. In this
            -- coordinate system every interior tile has constant geometry and
            -- UVs. Only the first/last tile (and newly exposed tiles) change.
            -- Authored overlaps and gaps retain their original ordering below.
            local sliding=tile==step and count>0
            local shift=sliding and (anchor-last*step-tile) or 0
            if sliding and shift+tile<=.0001 then shift=shift+step end
            local reuse=sliding and body.sliding and not resized and body.length
                and body.rule==rule and body.tileSprite==sprite and body.tileMat==material
                and math.abs(body.sx-sx)<.00001 and math.abs(body.sy-sy)<.000001
            local interiorEnd=reuse and (body.prevQ or 0)-1 or 0
            local q,degY=0,0
            for i=last,first,-1 do
                local top=anchor-i*step
                local bot=top-tile
                local y0,y1=math.max(0,bot),math.min(length,top)
                if y1>y0+.0001 then
                    local py0,py1=(y0-shift)*sy,(y1-shift)*sy
                    local k=q*4
                    if q==0 or q>=interiorEnd or top>=length then
                        local tv0,tv1=v0+dv*(y0-bot)/tile,v0+dv*(y1-bot)/tile
                        tmpV3.x,tmpV3.y,tmpV3.z=-halfW,py0,0; body.vertices[k]=tmpV3
                        tmpV3.x,tmpV3.y,tmpV3.z=halfW,py0,0; body.vertices[k+1]=tmpV3
                        tmpV3.x,tmpV3.y,tmpV3.z=-halfW,py1,0; body.vertices[k+2]=tmpV3
                        tmpV3.x,tmpV3.y,tmpV3.z=halfW,py1,0; body.vertices[k+3]=tmpV3
                        tmpV2.x,tmpV2.y=u0,tv0; body.uv[k]=tmpV2
                        tmpV2.x,tmpV2.y=u1,tv0; body.uv[k+1]=tmpV2
                        tmpV2.x,tmpV2.y=u0,tv1; body.uv[k+2]=tmpV2
                        tmpV2.x,tmpV2.y=u1,tv1; body.uv[k+3]=tmpV2
                    end
                    if writeColor then
                        body.colors[k],body.colors[k+1],body.colors[k+2],body.colors[k+3]=color,color,color,color
                    end
                    degY=py0
                    q=q+1
                end
            end
            if q==0 then
                body.visible=false
            else
                tmpV3.x,tmpV3.y,tmpV3.z=-halfW,degY,0
                tmpV2.x,tmpV2.y=u0,v0
                local clearTo=resized and capacity-1 or math.min(capacity-1,(body.prevQ or capacity)-1)
                for i=q,clearTo do
                    local k=i*4
                    body.vertices[k],body.vertices[k+1],body.vertices[k+2],body.vertices[k+3]=tmpV3,tmpV3,tmpV3,tmpV3
                    body.uv[k],body.uv[k+1],body.uv[k+2],body.uv[k+3]=tmpV2,tmpV2,tmpV2,tmpV2
                    if writeColor then
                        body.colors[k],body.colors[k+1],body.colors[k+2],body.colors[k+3]=color,color,color,color
                    end
                end
                if writeColor and clearTo<capacity-1 then
                    for i=clearTo+1,capacity-1 do
                        local k=i*4
                        body.colors[k],body.colors[k+1],body.colors[k+2],body.colors[k+3]=color,color,color,color
                    end
                end
                body.prevQ=q
                body.shift,body.sliding,body.tileSprite,body.tileMat=shift*sy,sliding,sprite,material
                local mesh=body.mesh
                if resized then mesh:Clear() end
                mesh.vertices=body.vertices
                mesh.uv=body.uv
                if writeColor then mesh.colors=body.colors end
                if resized then mesh.triangles=body.indices;body.capacity=capacity;if staticBounds then mesh.bounds=staticBounds end end
                body.visible=true
            end
        end
        body.sx,body.sy,body.length,body.phase,body.rule=sx,sy,length,phase,rule
        if body.visible then body.r,body.g,body.b,body.alpha=color.r,color.g,color.b,color.a end
    elseif colorDirty and body.visible then
        -- Tint-only changes should not rebuild or upload tile positions and UVs.
        for i=0,body.capacity*4-1 do body.colors[i]=color end
        body.mesh.colors=body.colors
        body.r,body.g,body.b,body.alpha=color.r,color.g,color.b,color.a
    end
    if body.visible then
        y=y+(body.shift or 0)
        if not body.px or math.abs(body.px-x)>.0005 or math.abs(body.py-y)>.0005 then
            tmpV3.x,tmpV3.y,tmpV3.z=x,y,0
            body.pose.localPosition=tmpV3
            body.px,body.py=x,y
        end
        body.renderer.enabled=true
    end
    return true
end

local function setStripMesh(body,quads,color)
    local capacity=body.capacity or 0
    if capacity<#quads then
        capacity=4
        while capacity<#quads do capacity=capacity*2 end
        local array=CS.System.Array.CreateInstance
        body.vertices=array(exactTypes.vertex,capacity*4)
        body.uv=array(exactTypes.uv,capacity*4)
        body.colors=array(exactTypes.color,capacity*4)
        body.indices=array(exactTypes.index,capacity*6)
        for i=0,capacity-1 do
            local v,k=i*4,i*6
            body.indices[k],body.indices[k+1],body.indices[k+2]=v,v+2,v+1
            body.indices[k+3],body.indices[k+4],body.indices[k+5]=v+1,v+2,v+3
        end
    end
    local resized=body.capacity~=capacity
    local writeColor=resized or body.r~=color.r or body.g~=color.g or body.b~=color.b or body.alpha~=color.a
    local count=#quads
    -- Unused capacity stays degenerate. Clear only the live range that shrank.
    local clearTo=resized and capacity or math.max(count,body.prevQ or capacity)
    for i=0,count-1 do
        local quad=quads[i+1]
        for j=0,3 do
            local p=quad[j+1]
            local k=i*4+j
            tmpV3.x,tmpV3.y,tmpV3.z=p[1],p[2],p[3]; body.vertices[k]=tmpV3
            tmpV2.x,tmpV2.y=body.u0+body.du*p[4],body.v0+body.dv*p[5]; body.uv[k]=tmpV2
        end
    end
    tmpV3.x,tmpV3.y,tmpV3.z=0,0,0
    for i=count*4,clearTo*4-1 do body.vertices[i]=tmpV3 end
    if writeColor then
        for i=0,capacity*4-1 do body.colors[i]=color end
        body.r,body.g,body.b,body.alpha=color.r,color.g,color.b,color.a
    end
    body.prevQ=count
    local mesh=body.mesh
    if resized then mesh:Clear() end
    mesh.vertices=body.vertices
    mesh.uv=body.uv
    if writeColor then mesh.colors=body.colors end
    if resized then
        mesh.triangles=body.indices
        body.capacity=capacity
        if staticBounds then mesh.bounds=staticBounds end
    end
end

-- Source-space Sutherland-Hodgman clip. Reuse the two polygon
-- buffers for all strips, including boundary intersections.
local function vertex(buf,i,x,y,u,v)
    local p=buf[i]
    if not p then p={};buf[i]=p end
    p[1],p[2],p[3],p[4]=x,y,u,v
end
local function clipY(points,n,bound,sign,out)
    if n==0 then return 0 end
    local a=points[n]
    local da=(a[2]-bound)*sign
    local count=0
    for i=1,n do
        local b=points[i]
        local db=(b[2]-bound)*sign
        if (da>=0)~=(db>=0) then
            local t=da/(da-db)
            count=count+1
            vertex(out,count,a[1]+(b[1]-a[1])*t,bound,a[3]+(b[3]-a[3])*t,a[4]+(b[4]-a[4])*t)
        end
        if db>=0 then
            count=count+1
            vertex(out,count,b[1],b[2],b[3],b[4])
        end
        a,da=b,db
    end
    return count
end
-- Production callers stream one strip at a time to the same scratch space.
-- Direct geometry queries without a scratchpad still get independent tables.
local function emitQuad(ctx,a,b,c,d)
    local n=ctx.n+1
    ctx.n=n
    local q=ctx.pool[n]
    if not q then q={{},{},{},{}}; ctx.pool[n]=q end
    for i=1,4 do
        local p=i==1 and a or i==2 and b or i==3 and c or d
        local dest=q[i]
        dest[1],dest[2],dest[3]=p[1],p[2],ctx.z
        dest[4],dest[5]=ctx.flipX and 1-p[3] or p[3],ctx.flipY and 1-p[4] or p[4]
    end
    ctx.out[n]=q
end
local function strip(ctx,y0,y1,v0,v1)
    if math.abs(y1-y0)<.0001 then return true end
    local p,band=ctx.p,ctx.band
    local clipped=false
    -- Input vertices in perimeter order. Convert to strip order only on output.
    for j=1,4 do
        local side=j>=3 and 1 or 0
        local across=(side-.5)*ctx.w
        local low=j==1 or j==4
        local along=low and y0 or y1
        local x,y=ctx.x+along*ctx.ax+across*ctx.ay,ctx.y+along*ctx.ay-across*ctx.ax
        vertex(p,j,x,y,side,low and v0 or v1)
        clipped=clipped or (band and (y<band[1] or y>band[2]))
    end
    local n=4
    if clipped then
        n=clipY(p,n,band[1],1,ctx.buf)
        n=clipY(ctx.buf,n,band[2],-1,p)
        if n<3 then return true end
    end
    for j=1,n do
        local point=p[j]
        local x,y=ctx.project(point[1],point[2])
        if not x then return false end
        point[1],point[2]=x,y
    end
    if clipped then
        for j=2,n-1 do emitQuad(ctx,p[1],p[j+1],p[j],p[j+1]) end
    else
        emitQuad(ctx,p[1],p[4],p[2],p[3])
    end
    return true
end

local function workspace()
    return {p={},buf={},pool={},out={}}
end
local scratch=workspace()

-- All coordinates in these formulas are in the old physical screen plane.
-- Reproject each corner to the V track, including the cropped final tile.
local function buildStrips(rule,head,tail,project,z,depthBand,ctx)
    local mode=rule[1]
    local hx,hy,w=head[1],head[2]-head[4]*.5,head[3]
    local tx,ty=tail[1],tail[2]-tail[4]*.5
    local length=math.sqrt((tx-hx)^2+(ty-hy)^2)
    local ax,ay=0,1
    if mode==1 then
        -- NoteSpriteScale3 follows the same position and size path as a tap.
        length=head[4]
    elseif mode==2 then
        ty=ty+tail[4]
        local dx,dy=tx-hx,ty-hy
        local direction=math.sqrt(dx*dx+dy*dy)
        if direction>0 then ax,ay=dx/direction,dy/direction end
        length=dy
    elseif mode==4 then
        -- Classic HitSpriteKeyHold starts half a cap above its bottom,
        -- and ends half a cap below the tail's top (0x4DBE97/0x4DBEB8).
        hx=head[1]+(rule[2]-head[3])*.5
        hy,length,w=head[2],tail[2]-head[2],rule[2]
    else
        -- NoteSpriteTile3 (0x4F22AC) adds half the bounding-box size to
        -- BOTH origins. The body starts and ends at the two cap centers.
        hy,ty=head[2],tail[2]
        length=math.sqrt((tx-hx)^2+(ty-hy)^2)
        w=rule[2]
    end
    ctx=ctx or workspace()
    local quads=ctx.out
    ctx.n=0
    ctx.x,ctx.y,ctx.w,ctx.ax,ctx.ay=hx,hy,w,ax,ay
    ctx.project,ctx.z,ctx.band=project,z,depthBand
    ctx.flipX,ctx.flipY=mode<3 and rule[6],mode<3 and rule[7]
    if length<=.0001 or w<=.0001 then
        for i=#quads,1,-1 do quads[i]=nil end
        return quads
    end
    if mode>=3 then
        local scale=w/rule[3]
        local tile,step=rule[4]*scale,rule[5]*scale
        if tile<=.0001 or step<=.0001 then return nil end
        local extra=tail[5] or 0
        local anchor=length+extra
        local first=extra>0 and math.max(0,math.floor((extra-tile)/step)+1) or 0
        local last=math.ceil(anchor/step)-1
        if last-first+1>4096 then return nil end
        for i=last,first,-1 do
            local top=anchor-i*step
            local bot=top-tile
            local y0,y1=math.max(0,bot),math.min(length,top)
            if y1>y0+.0001 then
                if not strip(ctx,y0,y1,(y0-bot)/tile,(y1-bot)/tile) then return nil end
            end
        end
    else
        local height,first,last=rule[3],rule[4],rule[5]
        local vBottom,vTop=1-last/height,1-first/height
        if rule[7] then vBottom,vTop=1-vTop,1-vBottom end
        local scale=w/rule[2]
        local bottom,top=vBottom*height*scale,(1-vTop)*height*scale
        if mode==1 then
            bottom,top=vBottom*length,(1-vTop)*length
        end
        -- The middle is inserted before both caps, which can overlap on a
        -- short hold. Preserve that order in the native sprite material.
        if not (strip(ctx,bottom,length-top,vBottom,vTop)
            and strip(ctx,0,bottom,0,vBottom)
            and strip(ctx,length-top,length,vTop,1)) then return nil end
    end
    for i=#quads,ctx.n+1,-1 do quads[i]=nil end
    return quads
end

local bodyTick=0
legacyLaneBody=function(note,lane,head,tail,project,visible,depthBand,part,item)
    local rule=legacyBodies[lane]
    if not rule or not exactAfterRender then return end
    local transform=part and part.rect or note:Find('Body')
    if not transform or not part and not transform.gameObject.activeInHierarchy then return end
    local source=part and part.renderer or transform:GetComponent(rendererType)
    if not source or (item and not item.bodyEnabled) or (not item and not source.enabled) then return end
    local sprite=source.sprite
    if not sprite then return end
    local body=exactBodies[note]
    if not body then body=createLegacyBody(note,source);exactBodies[note]=body end
    local data=item and item.data
    local same=data~=nil and data==body.data and body.sprite==sprite and body.tick==bodyTick-1
    if not same then
        body.layerId,body.order=source.sortingLayerID,source.sortingOrder
        body.renderer.sortingLayerID=body.layerId
        body.renderer.sortingOrder=body.order
        body.mat=source.sharedMaterial
        if not body.mat then return end
    end
    if not same or not body.tint or ((not item.t or item.t<=.25) and (bodyTick+item.index)%3==0) then
        body.tint=source.color
    end
    body.data,body.tick=data,bodyTick
    if visible and (rule[1]==3 or rule[1]==4) and not depthBand then
        if not updateFlatTiles(body,source,sprite,rule,head,tail,project) then return end
    elseif visible then
        if not same or not body.z then body.z=note:InverseTransformPoint(transform.position).z end
        local quads=buildStrips(rule,head,tail,project,body.z,depthBand,scratch)
        if not quads then return end
        if body.px then
            tmpV3.x,tmpV3.y,tmpV3.z=0,0,0
            body.pose.localPosition=tmpV3
            body.px,body.py=nil,nil
        end
        body.length=nil
        if #quads>0 then
            setTexture(body,source,sprite)
            setStripMesh(body,quads,body.tint)
            body.renderer.enabled=true
        end
    end
    hiddenBodies[#hiddenBodies+1]=body
    source.enabled=false
    return true
end

local function setup()
    xlua.load_assembly('UnityEngine.CoreModule')
    xlua.load_assembly('Framework')
    local unity = CS.UnityEngine
    rendererType = typeof(unity.SpriteRenderer)
    rectType = typeof(CS.Malody.UI.UISpriteRect)
    tiled = unity.SpriteDrawMode.Tiled
    sliced = unity.SpriteDrawMode.Sliced
    local go = unity.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
    if go then
        root = go.transform
        vector, screen = unity.Vector3, unity.Screen
        tmpV2, tmpV3 = unity.Vector2(0, 0), vector(0, 0, 0)
        staticBounds = unity.Bounds and unity.Bounds(vector(0, 0, 0), vector(1e5, 1e5, 1e5))
        local original=root.localScale
        baseScale=vector(original.x,original.y,original.z)
        lastWidth, lastHeight, lastTrack, trackCheckTick = nil, nil, nil, 0
        lastChildCount = 0
        setupLegacyBodies(unity)
    end
end

local function restorePool()
    if root and not root:Equals(nil) then
        for _,item in pairs(pool) do
            if item.sprite and item.renderer and not item.renderer:Equals(nil) then
                if item.unsliced and item.renderer.sprite==item.sprite then item.renderer.sprite=item.unsliced end
                if item.body and item.rotation then item.body.localRotation=item.rotation end
                item.renderer.drawMode=item.originalMode
                item.layout[item.property]=item.original
                item.layout:UpdateSpriteSize()
            end
        end
    end
    pool={}
end

local function clearLayout()
    running=false
    restorePool()
    clearLegacyBodies()
    if root and not root:Equals(nil) then root.localScale=baseScale end
    root=nil
    scratch.project,scratch.band=nil,nil
    for _,cache in pairs(sourceSlices) do
        for _,sprite in pairs(cache) do CS.UnityEngine.Object.Destroy(sprite) end
    end
    sourceSlices = {}
end

function Init()
    if previousInit then previousInit() end
    clearLayout()
    local ok, err = pcall(setup)
    running = ok and root ~= nil
    if not running then Game:Log('KeyBridge hold layout: '..tostring(err or 'track unavailable')) end
end

local function updateBodies()
    bodyTick=bodyTick+1
    do
        local w, h = screen.width, screen.height
        local checkTrack = (w ~= lastWidth or h ~= lastHeight or lastTrack == nil)
        if not checkTrack then
            trackCheckTick = (trackCheckTick or 0) + 1
            if trackCheckTick >= 120 then trackCheckTick = 0; checkTrack = true end
        end
        if checkTrack then
            local track = root.rect.width
            if w > 0 and h > 0 and track > 0 and (w ~= lastWidth or h ~= lastHeight or track ~= lastTrack) then
                -- Authored lane offsets are screen-width relative. V sizes the note plane
                -- from its 1080-unit high viewport and caps its width on wide displays.
                local ratio = (w / h) * (720 / SOURCE_WIDTH) * (1679.506 / track)
                -- The 3D plane's vertical scale sets both horizon and judgment Y.
                tmpV3.x, tmpV3.y, tmpV3.z = baseScale.x * ratio, baseScale.y * (straight and ratio or 1), baseScale.z
                root.localScale = tmpV3
                lastWidth, lastHeight, lastTrack = w, h, track
            end
        end
    end
    if not next(tiledLanes) and not next(sliceLanes) then return end
    local count = root.childCount
    if count < lastChildCount then restorePool() end
    lastChildCount = count
    for i = 0, count - 1 do
        local item = pool[i]
        local note
        if item then
            note = item.note
        else
            note = root:GetChild(i)
            local body = note:Find('Body')
            item = {note=note}
            if body then
                item.body = body
                item.bodyGo = body.gameObject
                item.renderer = body:GetComponent(rendererType)
                item.layout = body:GetComponent(rectType)
                if item.layout then
                    item.property = item.layout.PixelsPerUnitMultiplier ~= nil and 'PixelsPerUnitMultiplier' or 'bamz'
                    item.original = item.layout[item.property]
                    item.originalMode = item.renderer and item.renderer.drawMode
                end
            end
            pool[i] = item
        end
        local sr = item.renderer
        if sr and item.layout and item.bodyGo.activeInHierarchy then
            local lane = math.floor(note.anchorMin.x * keys + 0.5) + 1
            local sprite = sr.sprite
            local rect=sprite and (sliceLanes[lane] or tiledLanes[lane]) and item.body.rect
            if sliceLanes[lane] and rect and rect.height>0 then
                local width=rect.width
                if width>0 and (item.sprite~=sprite or item.width~=width or item.lane~=lane or sr.drawMode~=sliced) then
                    local source=(sprite==item.sprite and item.unsliced) or sprite
                    local cut=sliceLanes[lane]
                    local cache=sourceSlices[lane] or {}; sourceSlices[lane]=cache
                    local key=source:GetInstanceID()
                    local result=cache[key]
                    if not result then
                        local u=CS.UnityEngine
                        -- Runtime textures may have been resized/atlased by V.
                        local rect=source.textureRect
                        local scale=rect.height/cut[3]
                        local border=u.Vector4(0,(cut[3]-cut[2])*scale,0,cut[1]*scale)
                        result=u.Sprite.Create(source.texture,rect,u.Vector2(.5,.5),source.pixelsPerUnit,0,u.SpriteMeshType.FullRect,border)
                        cache[key]=result
                    end
                    if item.rotation then item.body.localRotation=item.rotation;item.rotation=nil end
                    sr.sprite=result
                    sr.drawMode=sliced
                    item.layout[item.property]=width/source.rect.width
                    item.layout:UpdateSpriteSize()
                    item.sprite,item.width,item.lane,item.unsliced=result,width,lane,source
                end
            elseif tiledLanes[lane] and rect and rect.height > 0 then
                local width = rect.width
                if width > 0 and (item.sprite ~= sprite or item.width ~= width or sr.drawMode ~= tiled) then
                    local source=(sprite==item.sprite and item.unsliced) or sprite
                    local art=tiles[source]
                    if not art then
                        local u=CS.UnityEngine
                        local r=source.textureRect
                        local inset=r.height>1 and .5 or 0
                        art=u.Sprite.Create(source.texture,u.Rect(r.x,r.y+inset,r.width,r.height-2*inset),
                            u.Vector2(.5,.5),source.pixelsPerUnit,0,u.SpriteMeshType.FullRect)
                        tiles[source]=art
                    end
                    if not item.rotation then item.rotation=item.body.localRotation end
                    item.body.localRotation=CS.UnityEngine.Quaternion.Euler(180,0,0)
                    sr.sprite = art
                    sr.drawMode = tiled
                    item.layout[item.property] = width / art.rect.width
                    item.layout:UpdateSpriteSize()
                    item.sprite, item.width,item.lane,item.unsliced = art, width,lane,source
                end
            elseif item.sprite then
                if sr.sprite==item.sprite and item.unsliced then sr.sprite=item.unsliced end
                if item.rotation then item.body.localRotation=item.rotation;item.rotation=nil end
                sr.drawMode = item.originalMode
                item.layout[item.property] = item.original
                item.layout:UpdateSpriteSize()
                item.sprite,item.unsliced,item.lane = nil,nil,nil
            end
        end
    end
end

function Update()
    if previousUpdate then previousUpdate() end
    if running then
        local ok, err = pcall(updateBodies)
        if not ok then running = false; Game:Log('KeyBridge hold layout: '..tostring(err)) end
    end
end

function OnFinish(...)
    clearLayout()
    if previousFinish then return previousFinish(...) end
end
