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

local function restoreLegacyBodies()
    for i=#hiddenBodies,1,-1 do
        local body=hiddenBodies[i]
        hiddenBodies[i]=nil
        if not body.source:Equals(nil) then body.source.enabled=true end
        if not body.renderer:Equals(nil) then body.renderer.enabled=false end
    end
end

local function clearLegacyBodies()
    restoreLegacyBodies()
    if exactAfterRender then
        cameraListener('onPostRender',exactAfterRender,false)
        exactAfterRender=nil
    end
    for _,body in pairs(exactBodies) do
        if body.mesh and not body.mesh:Equals(nil) then exactUnity.Object.Destroy(body.mesh) end
        if not body.object:Equals(nil) then exactUnity.Object.Destroy(body.object) end
    end
    for _,sprite in pairs(tiles) do exactUnity.Object.Destroy(sprite) end
    exactBodies,tiles={},{}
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
    return {object=object,mesh=mesh,source=source,renderer=renderer,properties=u.MaterialPropertyBlock()}
end

local function setTexture(body,source,sprite)
    local material=source.sharedMaterial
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
    if length<=.0001 or w<=.0001 then body.visible=false;return true end
    local x,y=project(hx,hy)
    local endX,endY=project(hx+w,hy+1)
    if not x or not endX then return false end
    local sx,sy=endX-x,endY-y
    local scale=w/rule[3]
    local tile,step=rule[4]*scale,rule[5]*scale
    if tile<=.0001 or step<=.0001 then return false end
    local extra=tail[5] or 0
    local phase=extra>=tile and (tile+extra%step) or extra
    local color=source.color
    local material=source.sharedMaterial
    local colorDirty=body.r~=color.r or body.g~=color.g or body.b~=color.b or body.alpha~=color.a
    if body.rule~=rule or body.sprite~=sprite or body.material~=material or
        body.length==nil or math.abs(body.length-length)>.02 or
        math.abs((body.phase or 0)-phase)>.02 or
        math.abs(body.sx-sx)>.005 or math.abs(body.sy-sy)>.005 or colorDirty then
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
            local q,degY=0,0
            for i=last,first,-1 do
                local top=anchor-i*step
                local bot=top-tile
                local y0,y1=math.max(0,bot),math.min(length,top)
                if y1>y0+.0001 then
                    local py0,py1=y0*sy,y1*sy
                    local tv0,tv1=v0+dv*(y0-bot)/tile,v0+dv*(y1-bot)/tile
                    local k=q*4
                    tmpV3.x,tmpV3.y,tmpV3.z=-halfW,py0,0; body.vertices[k]=tmpV3
                    tmpV3.x,tmpV3.y,tmpV3.z=halfW,py0,0; body.vertices[k+1]=tmpV3
                    tmpV3.x,tmpV3.y,tmpV3.z=-halfW,py1,0; body.vertices[k+2]=tmpV3
                    tmpV3.x,tmpV3.y,tmpV3.z=halfW,py1,0; body.vertices[k+3]=tmpV3
                    tmpV2.x,tmpV2.y=u0,tv0; body.uv[k]=tmpV2
                    tmpV2.x,tmpV2.y=u1,tv0; body.uv[k+1]=tmpV2
                    tmpV2.x,tmpV2.y=u0,tv1; body.uv[k+2]=tmpV2
                    tmpV2.x,tmpV2.y=u1,tv1; body.uv[k+3]=tmpV2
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
        body.r,body.g,body.b,body.alpha=color.r,color.g,color.b,color.a
    end
    if body.visible then
        if body.layerId~=source.sortingLayerID then
            body.renderer.sortingLayerID=source.sortingLayerID;body.layerId=source.sortingLayerID
        end
        if body.order~=source.sortingOrder then
            body.renderer.sortingOrder=source.sortingOrder;body.order=source.sortingOrder
        end
        if body.px~=x or body.py~=y then
            tmpV3.x,tmpV3.y,tmpV3.z=x,y,0
            body.object.transform.localPosition=tmpV3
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
    local last=quads[#quads]
    for i=0,capacity-1 do
        local quad=quads[i+1]
        for j=0,3 do
            local p=quad and quad[j+1] or last[1]
            local k=i*4+j
            tmpV3.x,tmpV3.y,tmpV3.z=p[1],p[2],p[3]; body.vertices[k]=tmpV3
            tmpV2.x,tmpV2.y=body.u0+body.du*p[4],body.v0+body.dv*p[5]; body.uv[k]=tmpV2
            body.colors[k]=color
        end
    end
    local mesh=body.mesh
    if body.capacity~=capacity then mesh:Clear() end
    -- Lua may store the last property first. Unity needs the new vertex
    -- count before either attribute array, including the first rendered frame.
    mesh.vertices=body.vertices
    mesh.uv=body.uv
    mesh.colors=body.colors
    if body.capacity~=capacity then mesh.triangles=body.indices;body.capacity=capacity;if staticBounds then mesh.bounds=staticBounds end end
end

-- Source-space edge clipping also used by NoteSpritePart3. Interpolate
-- texture coordinates before reprojecting the new vertex.
local function clipStripY(points,bound,sign)
    local out={}
    local a=points[#points]
    if not a then return out end
    local da=(a[2]-bound)*sign
    for _,b in ipairs(points) do
        local db=(b[2]-bound)*sign
        if (da>=0)~=(db>=0) then
            local t=da/(da-db)
            out[#out+1]={a[1]+(b[1]-a[1])*t,bound,a[3]+(b[3]-a[3])*t,a[4]+(b[4]-a[4])*t}
        end
        if db>=0 then out[#out+1]=b end
        a,da=b,db
    end
    return out
end

-- All coordinates in these formulas are in the old physical screen plane.
-- Reproject each corner to the V track, including the cropped final tile.
local function buildStrips(rule,head,tail,project,z,depthBand)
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
    if length<=.0001 or w<=.0001 then return {} end
    local quads={}
    local function strip(y0,y1,v0,v1)
        if math.abs(y1-y0)<.0001 then return true end
        local points={}
        local clipped=false
        for j=0,3 do
            local side=j%2
            local across=(side-.5)*w
            local along=j<2 and y0 or y1
            local x,y=hx+along*ax+across*ay,hy+along*ay-across*ax
            points[j+1]={x,y,side,j<2 and v0 or v1}
            clipped=clipped or (depthBand and (y<depthBand[1] or y>depthBand[2]))
        end
        if clipped then
            points=clipStripY(clipStripY({points[1],points[3],points[4],points[2]},depthBand[1],1),depthBand[2],-1)
            if #points<3 then return true end
        end
        for j,p in ipairs(points) do
            local x,y=project(p[1],p[2])
            if not x then return false end
            points[j]={x,y,z,p[3],p[4]}
        end
        if not clipped then
            quads[#quads+1]=points
        else
            -- The mesh stores fixed-size quads. Fan triangles retain their
            -- winding and leave the second triangle of each quad degenerate.
            for j=2,#points-1 do
                quads[#quads+1]={points[1],points[j+1],points[j],points[j+1]}
            end
        end
        return true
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
                if not strip(y0,y1,(y0-bot)/tile,(y1-bot)/tile) then return nil end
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
        if not (strip(bottom,length-top,vBottom,vTop)
            and strip(0,bottom,0,vBottom)
            and strip(length-top,length,vTop,1)) then return nil end
        if rule[6] or rule[7] then
            for _,quad in ipairs(quads) do
                -- The clipped fan can reuse a vertex in several triangles.
                for n,p in ipairs(quad) do
                    quad[n]={p[1],p[2],p[3],rule[6] and 1-p[4] or p[4],rule[7] and 1-p[5] or p[5]}
                end
            end
        end
    end
    return quads
end

legacyLaneBody=function(note,lane,head,tail,project,visible,depthBand,part)
    local rule=legacyBodies[lane]
    if not rule or not exactAfterRender then return end
    local transform=part and part.rect or note:Find('Body')
    if not transform or not part and not transform.gameObject.activeInHierarchy then return end
    local source=part and part.renderer or transform:GetComponent(rendererType)
    if not source or not source.enabled then return end
    local sprite=source.sprite
    if not sprite or not source.sharedMaterial then return end
    local body=exactBodies[note]
    if not body then body=createLegacyBody(note,source);exactBodies[note]=body end
    if visible and (rule[1]==3 or rule[1]==4) and not depthBand then
        if not updateFlatTiles(body,source,sprite,rule,head,tail,project) then return end
    elseif visible then
        local quads=buildStrips(rule,head,tail,project,note:InverseTransformPoint(transform.position).z,depthBand)
        if not quads then return end
        body.length=nil
        body.object.transform.localPosition=exactUnity.Vector3(0,0,0)
        if #quads>0 then
            setTexture(body,source,sprite)
            setStripMesh(body,quads,source.color)
            body.renderer.sortingLayerID=source.sortingLayerID
            body.renderer.sortingOrder=source.sortingOrder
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
        staticBounds = unity.Bounds(vector(0, 0, 0), vector(1e5, 1e5, 1e5))
        local original=root.localScale
        baseScale=vector(original.x,original.y,original.z)
        lastWidth, lastHeight, lastTrack, trackCheckTick = nil, nil, nil, 0
        lastChildCount = 0
        setupLegacyBodies(unity)
    end
end

local function clearLayout()
    running=false
    clearLegacyBodies()
    if root and not root:Equals(nil) then
        root.localScale=baseScale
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
    root,pool=nil,{}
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
    if count < lastChildCount then pool = {} end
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
            if sliceLanes[lane] and sprite and item.body.rect.height>0 then
                local width=item.body.rect.width
                if width>0 and (item.sprite~=sprite or item.width~=width or item.lane~=lane) then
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
                    sr.sprite=result
                    sr.drawMode=sliced
                    item.layout[item.property]=width/source.rect.width
                    item.layout:UpdateSpriteSize()
                    item.sprite,item.width,item.lane,item.unsliced=result,width,lane,source
                end
            elseif tiledLanes[lane] and sprite and item.body.rect.height > 0 then
                local width = item.body.rect.width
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
