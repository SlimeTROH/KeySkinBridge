-- NoteSpritePart3 (4.3.7): stretch the body between two independently sized caps.
do
    local rules={STRETCHED_HOLDS}
    local previousInit,previousFinish=Init,OnFinish
    local u,v2,v3,tmpV2,tmpV3,staticBounds,root,camera,pre,post,types,canBatchSprite,frameTick
    local entries,hidden,hiddenCount,bodySprites={},{},0,{}

    -- The first endpoint of each edge corresponds to the left edge of the PNG.
    -- type2=2 intentionally uses the head height at BOTH ends (0x4F1951).
    local function edges(mode,dx,dy,hw,hh,tw)
        if mode==1 then return hw*.5,0,tw*.5,0 end
        if mode==2 then return 0,hh*.5,0,hh*.5 end
        local len=math.sqrt(dx*dx+dy*dy)
        if len<.00001 then return 0,0,0,0 end
        local x,y=-dy/(2*len),dx/(2*len)
        return x*hw,y*hw,x*tw,y*tw
    end

    local function cap(note,part)
        local sr=part.renderer
        local sprite=sr.sprite
        if not sprite then return end
        if part.sprite~=sprite then
            local rect,pivot=sprite.rect,sprite.pivot
            part.sprite,part.w,part.h=sprite,rect.width/sprite.pixelsPerUnit,rect.height/sprite.pixelsPerUnit
            part.ox,part.oy=.5-pivot.x/rect.width,.5-pivot.y/rect.height
        end
        local w,h=part.w,part.h
        if sr.drawMode~=u.SpriteDrawMode.Simple then local size=sr.size; w,h=size.x,size.y end
        local tr=part.transform
        tmpV3.x,tmpV3.y,tmpV3.z=w*part.ox,h*part.oy,0
        local center=note:InverseTransformPoint(tr:TransformPoint(tmpV3))
        -- All three parts are direct children of the note prefab. Its own scale
        -- and the perspective camera are applied after this local geometry.
        local scale=tr.localScale
        return center,math.abs(w*scale.x),math.abs(h*scale.y)
    end

    local function surface(note,name)
        local tr=note:Find(name)
        local sr=tr and tr:GetComponent(types.sprite)
        if sr then return {transform=tr,renderer=sr} end
    end

    local function array(t,n) return CS.System.Array.CreateInstance(t,n) end
    local function allocate(e,rows)
        local count=(rows+1)*2
        e.vertices=array(types.vector3,count)
        e.uv=array(types.vector2,count)
        e.colors=array(types.color,count)
        e.indices=array(types.int,rows*6)
        for i=0,rows-1 do
            local v,k=2*i,6*i
            e.indices[k],e.indices[k+1],e.indices[k+2]=v,v+2,v+1
            e.indices[k+3],e.indices[k+4],e.indices[k+5]=v+1,v+2,v+3
        end
        e.mesh:Clear()
        if staticBounds then e.mesh.bounds=staticBounds end
        e.rows,e.r=rows,nil
    end
    local function create(e)
        -- Parent the geometry to the note so V's native pooling and camera
        -- transforms also apply to it, independently of the Body rect's scale.
        e.go=u.GameObject('KeyBridge Hold Body')
        e.go.layer=e.body.transform.gameObject.layer
        e.go.transform:SetParent(e.note,false)
        e.renderer=e.go:AddComponent(types.renderer)
        e.renderer.enabled=false
        local filter=e.go:AddComponent(types.filter)
        e.mesh=u.Mesh()
        e.mesh:MarkDynamic()
        if staticBounds then e.mesh.bounds=staticBounds end
        filter.sharedMesh=e.mesh
        e.properties=u.MaterialPropertyBlock()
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
    local polygon,clipBuffer,points={},{},{}
    local function drawClipped(e,h,dx,dy,ax,ay,bx,by,ratio,rows,map,depth,color,band)
        local count=0
        local x0,y0,x1,y1=h.x+ax,h.y+ay,h.x-ax,h.y-ay
        local from=e.y0
        for i=1,rows do
            local f=i/rows
            local s=math.abs(ratio-1)<.00001 and f or (ratio^f-1)/(ratio-1)
            local cx,cy=h.x+dx*s,h.y+dy*s
            local vx,vy=ax+(bx-ax)*s,ay+(by-ay)*s
            local v=e.y0+(e.y1-e.y0)*s*ratio/(1+(ratio-1)*s)
            vertex(polygon,1,x0,y0,e.x0,from)
            vertex(polygon,2,cx+vx,cy+vy,e.x0,v)
            vertex(polygon,3,cx-vx,cy-vy,e.x1,v)
            vertex(polygon,4,x1,y1,e.x1,from)
            local n=clipY(polygon,4,band[1],1,clipBuffer)
            n=clipY(clipBuffer,n,band[2],-1,polygon)
            for j=2,n-1 do
                for k=0,2 do
                    local p=polygon[k==0 and 1 or j+k-1]
                    count=count+1
                    vertex(points,count,p[1],p[2],p[3],p[4])
                end
            end
            x0,y0,x1,y1,from=cx+vx,cy+vy,cx-vx,cy-vy,v
        end
        if count==0 then return false end
        local resized=e.rows or e.clippedCount~=count
        if resized then
            e.vertices=array(types.vector3,count)
            e.colors=array(types.color,count)
            e.uv=array(types.vector2,count)
            e.indices=array(types.int,count)
            for i=0,count-1 do e.indices[i]=i end
            e.mesh:Clear()
            e.rows,e.clippedCount=nil,count
            e.clippedPending=true
        end
        local tintDirty=e.clippedPending or e.r~=color.r or e.g~=color.g or e.b~=color.b or e.a~=color.a
        for i=1,count do
            local p=points[i]
            local x,y=map(p[1],p[2])
            if not x then return false end
            tmpV3.x,tmpV3.y,tmpV3.z=x,y,depth
            tmpV2.x,tmpV2.y=p[3],p[4]
            e.vertices[i-1],e.uv[i-1]=tmpV3,tmpV2
            if tintDirty then e.colors[i-1]=color end
        end
        e.mesh.vertices=e.vertices
        e.mesh.uv=e.uv
        if tintDirty then
            e.mesh.colors=e.colors
            e.r,e.g,e.b,e.a=color.r,color.g,color.b,color.a
        end
        if e.clippedPending then
            e.mesh.triangles=e.indices; if staticBounds then e.mesh.bounds=staticBounds end
            e.clippedPending=false
        end
        return true
    end

    local function draw(e,rule,index,item)
        local body=e.body.renderer
        local h,t,hw,hh,tw,map,tilted
        local sourceHead,sourceTail,project,visible,plane,owner
        if legacyNoteGeometry then sourceHead,sourceTail,project,visible,plane,owner=legacyNoteGeometry(index,e.note) end
        if sourceHead then
            if not visible then return true end
            h,t=sourceHead,sourceTail
            h.x,h.y,t.x,t.y=h[1],h[2],t[1],t[2]
            hw,hh,tw=sourceHead[3],sourceHead[4],sourceTail[3]
            map,tilted=project,plane
        else
            h,hw,hh=cap(e.note,e.head)
            t,tw=cap(e.note,e.tail)
            if not h or not t then return end
            hw,hh,tw=hw*rule[2],hh*rule[3],tw*rule[4]
        end
        local dx,dy=t.x-h.x,t.y-h.y
        local ax,ay,bx,by=edges(rule[1],dx,dy,hw,hh,tw)
        local near=math.sqrt(ax*ax+ay*ay)
        local far=math.sqrt(bx*bx+by*by)
        if near+far<.00001 or math.abs(dx*(ay+by)-dy*(ax+bx))<.00001 then
            -- The old quad also has zero area here, including unspawned notes.
            return true
        end
        local ratio=math.max(far,.00001)/math.max(near,.00001)
        local band=tilted and legacyDepthBand
        if band then
            local minY=math.min(h.y-math.abs(ay),t.y-math.abs(by))
            local maxY=math.max(h.y+math.abs(ay),t.y+math.abs(by))
            if maxY<=band[1] or minY>=band[2] then return true end
            if minY>=band[1] and maxY<=band[2] then band=nil end
        end
        local noteId=item and item.data
        -- The same pooled transform can switch between fast and mesh paths.
        -- Invalidate that path's state if it didn't render the previous frame.
        local sameNote=noteId~=nil and e.noteId==noteId and e.tick==frameTick-1
        e.tick=frameTick
        local nearHit=(not item) or (item.t==nil) or (item.t<=0.25)
        -- Fast batched SpriteRenderer path for flat, un-tapered vertical 2D hold bodies:
        -- avoids per-frame Mesh vertex uploads, RecalculateBounds(), and MaterialPropertyBlock batch breaks.
        if canBatchSprite and not tilted and not band and rule[1]~=2 and math.abs(ratio-1)<.0005 and math.abs(dx)<.05 and dy>0 then
            sameNote=sameNote and e.wasFast
            e.wasFast=true
            local bs=e.fastBs
            if not sameNote or not bs or e.fastSrc~=body.sprite then
                local sprite,material=body.sprite,body.sharedMaterial
                if not sprite or not material then return end
                bs=bodySprites[sprite]
                if not bs then
                    local r,tex,ppu=sprite.textureRect,sprite.texture,sprite.pixelsPerUnit
                    local inset=r.height>1 and .5 or 0
                    local sub=u.Sprite.Create(tex,u.Rect(r.x,r.y+inset,r.width,math.max(1,r.height-2*inset)),
                        v2(.5,0),ppu,0,u.SpriteMeshType.FullRect)
                    bs={sprite=sub,fx=ppu/math.max(1,r.width),fy=ppu/math.max(1,r.height-2*inset)}
                    bodySprites[sprite]=bs
                end
                if not e.fastSr then
                    local go=u.GameObject('KeyBridge Hold Sprite')
                    go.layer=e.body.transform.gameObject.layer
                    e.fastTr=go.transform
                    e.fastTr:SetParent(e.note,false)
                    e.fastSr=go:AddComponent(types.sprite)
                    e.fastSr.enabled=false
                end
                local fsr=e.fastSr
                if e.fastSrc~=sprite then fsr.sprite=bs.sprite;e.fastSrc=sprite end
                if e.fastMat~=material then fsr.sharedMaterial=material;e.fastMat=material end
                local layerId,order=body.sortingLayerID,body.sortingOrder
                if e.fastLayer~=layerId then fsr.sortingLayerID=layerId;e.fastLayer=layerId end
                if e.fastOrder~=order then fsr.sortingOrder=order;e.fastOrder=order end
                e.fastBs=bs
                sameNote=false
            end
            local fsr,ftr=e.fastSr,e.fastTr
            local bx0,by0=h.x,h.y
            local tx0,ty0=t.x,t.y
            local lx,ly,rx,ry
            if map then
                lx,ly=map(bx0-math.abs(ax),by0)
                rx,ry=map(bx0+math.abs(ax),ty0)
                if not lx or not rx then return true end
            else
                lx,ly,rx,ry=bx0-math.abs(ax),by0,bx0+math.abs(ax),ty0
            end
            local wUnits,hUnits=math.abs(rx-lx),math.abs(ry-ly)
            if wUnits<.0001 or hUnits<.0001 then return true end
            local cx,cy=(lx+rx)*.5,math.min(ly,ry)
            local sx,sy=wUnits*bs.fx,hUnits*bs.fy
            if not e.fsx or math.abs(e.fsx-sx)>.0005 or math.abs(e.fsy-sy)>.0005 then
                tmpV3.x,tmpV3.y,tmpV3.z=sx,sy,1
                ftr.localScale=tmpV3
                e.fsx,e.fsy=sx,sy
            end
            local depth=owner and 0 or e.note:InverseTransformPoint(e.body.transform.position).z
            if not e.fcx or math.abs(e.fcx-cx)>.0005 or math.abs(e.fcy-cy)>.0005 or e.fcz~=depth then
                tmpV3.x,tmpV3.y,tmpV3.z=cx,cy,depth
                ftr.localPosition=tmpV3
                e.fcx,e.fcy,e.fcz=cx,cy,depth
            end
            -- Only read body.color (boxes UnityEngine.Color) on spawn or when near/at hit line
            if (not sameNote) or (not e.hasFastCol) or (nearHit and ((frameTick+index)%3==0)) then
                local col=body.color
                if not e.hasFastCol or e.fr~=col.r or e.fg~=col.g or e.fb~=col.b or e.fa~=col.a then
                    fsr.color=col
                    e.fr,e.fg,e.fb,e.fa,e.hasFastCol=col.r,col.g,col.b,col.a,true
                end
            end
            e.noteId=noteId
            e.activeRend=fsr
            fsr.enabled=true
            return true
        end
        sameNote=sameNote and not e.wasFast
        e.wasFast=false
        if not e.mesh then create(e) end
        local fresh=false
        if not sameNote or not e.material or e.sprite~=body.sprite then
            local sprite,material=body.sprite,body.sharedMaterial
            if not sprite or not material then return end
            fresh=sprite~=e.sprite or material~=e.material
            if fresh then
                local rect,texture=sprite.textureRect,sprite.texture
                e.x0,e.x1=rect.x/texture.width,(rect.x+rect.width)/texture.width
                -- The atlas gutter otherwise bleeds into a stretched cap joint.
                e.y0,e.y1=(rect.y+.5)/texture.height,(rect.y+rect.height-.5)/texture.height
                e.renderer.sharedMaterial=material
                body:GetPropertyBlock(e.properties)
                e.properties:SetTexture('_MainTex',texture)
                e.properties:SetColor('_RendererColor',u.Color.white)
                e.renderer:SetPropertyBlock(e.properties)
                e.sprite,e.material=sprite,material
                e.uvDirty=true
            end
            local layerId,order=body.sortingLayerID,body.sortingOrder
            if e.layerId~=layerId then e.renderer.sortingLayerID=layerId;e.layerId=layerId end
            if e.order~=order then e.renderer.sortingOrder=order;e.order=order end
        end
        local weighted=projectivePoint and owner and ratio>.025 and ratio<40 and (tilted or math.abs(ratio-1)>.00001)
        local rows=weighted and 1 or math.min(16,math.max(1,math.ceil(math.abs(math.log(ratio))/math.log(1.18))))
        if tilted and not weighted then rows=math.max(rows,8) end
        local depth=owner and 0 or e.note:InverseTransformPoint(e.body.transform.position).z
        local color=e.lastColor
        if fresh or (not sameNote) or (not color) or (nearHit and ((frameTick+index)%3==0)) then
            color=body.color
            e.lastColor=color
        end
        e.noteId=noteId
        -- The camera clips all four edges at the viewport automatically.
        -- For extreme angles, clip a horizontal strip in source space first.
        local first,last=0,1
        if weighted and band and ay==0 and by==0 and math.abs(dy)>1e-8 then
            local s0,s1=(band[1]-h.y)/dy,(band[2]-h.y)/dy
            first,last=math.max(0,math.min(s0,s1)),math.min(1,math.max(s0,s1))
            if first>=last then return true end
            band=nil
        end
        if band then
            -- The two edges can cross different clip boundaries on a
            -- diagonal. Keep the subdivided fallback for that case.
            if weighted then rows=math.max(8,rows) end
            if not drawClipped(e,h,dx,dy,ax,ay,bx,by,ratio,rows,map,depth,color,band) then return true end
        else
            local resized=e.rows~=rows
            if resized then allocate(e,rows);e.pending=true end
            local updateUV=e.uvDirty or resized or e.first~=first or e.last~=last or
                ((not weighted or first~=0 or last~=1) and e.ratio~=ratio)
            local updateColor=e.r~=color.r or e.g~=color.g or e.b~=color.b or e.a~=color.a
            for row=0,rows do
                local f=row/rows
                local s=weighted and (row==0 and first or last) or (math.abs(ratio-1)<.00001 and f or (ratio^f-1)/(ratio-1))
                local cx,cy=h.x+dx*s,h.y+dy*s
                local vx,vy=ax+(bx-ax)*s,ay+(by-ay)*s
                local k=row*2
                local lx,ly,rx,ry=cx+vx,cy+vy,cx-vx,cy-vy
                local lz,rz=depth,depth
                if weighted then
                    local q=(1+(ratio-1)*s)/math.max(1,ratio)
                    lx,ly,lz=projectivePoint(owner,lx,ly,q)
                    rx,ry,rz=projectivePoint(owner,rx,ry,q)
                    if not lx or not rx then return true end
                elseif map then
                    lx,ly=map(lx,ly)
                    rx,ry=map(rx,ry)
                    if not lx or not rx then return true end
                end
                tmpV3.x,tmpV3.y,tmpV3.z=lx,ly,lz; e.vertices[k]=tmpV3
                tmpV3.x,tmpV3.y,tmpV3.z=rx,ry,rz; e.vertices[k+1]=tmpV3
                if updateUV then
                    local v=e.y0+(e.y1-e.y0)*s*ratio/(1+(ratio-1)*s)
                    tmpV2.x,tmpV2.y=e.x0,v; e.uv[k]=tmpV2
                    tmpV2.x,tmpV2.y=e.x1,v; e.uv[k+1]=tmpV2
                end
                if updateColor then e.colors[k],e.colors[k+1]=color,color end
            end
            e.mesh.vertices=e.vertices
            if updateUV then e.mesh.uv=e.uv; e.uvDirty=false; e.ratio,e.first,e.last=ratio,first,last end
            if updateColor then
                e.mesh.colors=e.colors
                e.r,e.g,e.b,e.a=color.r,color.g,color.b,color.a
            end
            if e.pending then e.mesh.triangles=e.indices; if staticBounds then e.mesh.bounds=staticBounds end; e.pending=false end
        end
        e.activeRend=e.renderer
        e.renderer.enabled=true
        return true
    end

    local function restore(safe)
        if hiddenCount==0 then return end
        for i=hiddenCount,1,-1 do
            local e=hidden[i];hidden[i]=nil
            local sr=e.body.renderer
            if not safe or not sr:Equals(nil) then sr.enabled=true end
            local ar=e.activeRend
            if ar and (not safe or not ar:Equals(nil)) then ar.enabled=false end
            e.activeRend=nil
        end
        hiddenCount=0
    end
    local function dispose(e)
        if e.fastSr and not e.fastSr:Equals(nil) then u.Object.Destroy(e.fastSr.gameObject) end
        if e.mesh and not e.mesh:Equals(nil) then u.Object.Destroy(e.mesh) end
        if e.go and not e.go:Equals(nil) then u.Object.Destroy(e.go) end
    end
    local function render()
        frameTick=(frameTick or 0)+1
        local useList=visibleNotes and legacyNoteGeometry
        local count=useList and visibleCount or root.childCount
        for j=1,count do
            local item=useList and visibleNotes[j]
            local i=j-1
            if item then i=item.index end
            local note=item and item.note or root:GetChild(i)
            local e=entries[i]
            if e and e.note~=note then dispose(e);entries[i]=nil;e=nil end
            if (not item and note.gameObject.activeInHierarchy) or (item and item.isHold and item.body and item.bodyEnabled) then
                local rule=rules[item and item.lane or math.floor(note.anchorMin.x*KEYCOUNT+.5)+1]
                if rule then
                    if not e then
                        e={note=note,body=surface(note,'Body'),head=surface(note,'Head'),tail=surface(note,'Tail')}
                        entries[i]=e
                    end
                    local b=e.body
                    local okBody=b and e.head and e.tail and (item and item.bodyEnabled or (b.renderer.enabled and b.transform.gameObject.activeInHierarchy))
                    if okBody and (e.fastSrc or e.sprite or b.renderer.sprite) then
                        if draw(e,rule,i,item) then
                            hiddenCount=hiddenCount+1
                            hidden[hiddenCount]=e
                            b.renderer.enabled=false
                        end
                    end
                end
            end
        end
    end
    local function stop()
        if visibleNotes then projectBody=nil end
        if pre then cameraListener('onPreCull',pre,false);pre=nil end
        if post then cameraListener('onPostRender',post,false);post=nil end
        pcall(restore,true)
        for _,e in pairs(entries) do dispose(e) end
        for _,bs in pairs(bodySprites) do if bs.sprite and not bs.sprite:Equals(nil) then u.Object.Destroy(bs.sprite) end end
        entries,bodySprites={},{}
    end
    local function setup()
        u=CS.UnityEngine
        v2,v3=u.Vector2,u.Vector3
        tmpV2,tmpV3=v2(0,0),v3(0,0,0)
        staticBounds=u.Bounds and u.Bounds(v3(0,0,0),v3(1e5,1e5,1e5))
        frameTick=0
        canBatchSprite=(u.Sprite~=nil and u.Sprite.Create~=nil and u.Rect~=nil and u.SpriteMeshType~=nil)
        local go=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
        local eye=u.GameObject.Find('RootPlay/Camera')
        if not go or not eye then return end
        root,camera=go.transform,eye:GetComponent(typeof(u.Camera))
        if not camera then return end
        if visibleNotes then projectBody=rules end
        types={sprite=typeof(u.SpriteRenderer),renderer=typeof(u.MeshRenderer),filter=typeof(u.MeshFilter),
            vector2=typeof(u.Vector2),vector3=typeof(u.Vector3),color=typeof(u.Color),int=typeof(CS.System.Int32)}
        pre=function(c)
            if camera:Equals(nil) then stop();return end
            if c~=camera then return end
            if hiddenCount>0 then restore(false) end
            local ok,err=pcall(render)
            if not ok then stop();Game:Log('KeyBridge hold body: '..tostring(err)) end
        end
        post=function(c) if c==camera and hiddenCount>0 then restore(false) end end
        cameraListener('onPreCull',pre,true)
        cameraListener('onPostRender',post,true)
    end
    function Init()
        if previousInit then previousInit() end
        stop()
        local ok,err=pcall(setup)
        if not ok then stop();Game:Log('KeyBridge hold setup: '..tostring(err)) end
    end
    function OnFinish(...)
        stop()
        camera,root=nil,nil
        if previousFinish then return previousFinish(...) end
    end
end
