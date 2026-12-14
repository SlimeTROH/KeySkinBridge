-- Paint all four corners of 4.x's tap and hold cap sprites on the V track
-- plane. A width/height fit loses the shear along the outer lanes.
do
    local priorInit,priorFinish=Init,OnFinish
    local unity,tmpV2,tmpV3,staticBounds,root,camera,before,after,types,frameTick
    local views,hidden={},{}

    local function restore(safe)
        for i=#hidden,1,-1 do
            local part=hidden[i]
            hidden[i]=nil
            if not safe or not part.native:Equals(nil) then part.native.enabled=true end
            if part.active and (not safe or not part.active:Equals(nil)) then part.active.enabled=false end
            part.active=nil
        end
    end
    local function destroy(part)
        if part and part.copy and not part.copy:Equals(nil) then unity.Object.Destroy(part.copy.gameObject) end
        if part and part.mesh then
            if not part.mesh:Equals(nil) then unity.Object.Destroy(part.mesh) end
            if part.renderer and not part.renderer:Equals(nil) then unity.Object.Destroy(part.renderer.gameObject) end
            part.mesh,part.renderer=nil,nil
        end
    end
    local function unmount()
        projectCaps=nil
        restore(true)
        if before then
            cameraListener('onPreCull',before,false)
            before=nil
        end
        if after then
            cameraListener('onPostRender',after,false)
            after=nil
        end
        for _,view in pairs(views) do destroy(view.head);destroy(view.tail) end
        views={}
    end
    local function surface(note,name)
        local tr=note:Find(name)
        local sprite=tr and tr:GetComponent(types.sprite)
        if sprite then return {native=sprite,transform=tr,go=tr.gameObject} end
    end
    local function mountMesh(note,part)
        local object=unity.GameObject('4.x projected cap')
        object.layer=part.transform.gameObject.layer
        object.transform:SetParent(note,false)
        part.renderer=object:AddComponent(types.renderer)
        part.renderer.enabled=false
        local filter=object:AddComponent(types.filter)
        part.mesh=unity.Mesh()
        part.mesh:MarkDynamic()
        if staticBounds then part.mesh.bounds=staticBounds end
        filter.sharedMesh=part.mesh
        part.block=unity.MaterialPropertyBlock()
        local array=CS.System.Array.CreateInstance
        part.vertices=array(types.vector3,4)
        part.uv=array(types.vector2,4)
        part.colors=array(types.color,4)
        part.indices=array(types.int,6)
        part.indices[0],part.indices[1],part.indices[2]=0,2,1
        part.indices[3],part.indices[4],part.indices[5]=1,2,3
    end
    local function placeSprite(note,part,cap,owner,order,sprite,material,sameNote,nearHit,idx)
        -- A rectangle in the old source plane is still a rectangle in
        -- world space. Let SpriteRenderer generate the corners and let
        -- the track camera handle perspective and viewport clipping.
        local a=sourceAxes
        if part.nonCentered==sprite then return false end
        if part.art~=sprite then
            local rect,pivot=sprite.rect,sprite.pivot
            if math.abs(pivot.x-rect.width*.5)+math.abs(pivot.y-rect.height*.5)>.01 then
                part.nonCentered=sprite
                return false
            end
            if not part.copy then
                local obj=unity.GameObject('4.x cap')
                obj.layer=part.go.layer
                part.pose=obj.transform
                part.pose:SetParent(note,false)
                part.copy=obj:AddComponent(types.sprite)
                part.copy.enabled=false
            end
            local ppu=sprite.pixelsPerUnit
            part.factorX,part.factorY=ppu/rect.width,ppu/rect.height
            part.copy.sprite=sprite
            part.art=sprite
        end
        local tr,sr=part.pose,part.copy
        if part.layer2~=part.layer then sr.sortingLayerID=part.layer;part.layer2=part.layer end
        if part.material2~=material then sr.sharedMaterial=material;part.material2=material end
        if part.angle~=a.angle then tr.localRotation=a.rotation;part.angle=a.angle end
        if part.order2~=order then sr.sortingOrder=order;part.order2=order end
        local w,h=a.sx*cap[3]*part.factorX,a.unitY*cap[4]*part.factorY
        if not part.sx or math.abs(part.sx-w)>.0005 or math.abs(part.sy-h)>.0005 then
            tmpV3.x,tmpV3.y,tmpV3.z=w,h,1
            tr.localScale=tmpV3
            part.sx,part.sy=w,h
        end
        local px,py,pz=a.x+a.sx*cap[1]-owner.x,a.y+a.sy*cap[2]-owner.y,a.z+a.sz*cap[2]-owner.z
        if not part.px or math.abs(part.px-px)>.0005 or math.abs(part.py-py)>.0005 or math.abs(part.pz-pz)>.0005 then
            tmpV3.x,tmpV3.y,tmpV3.z=px,py,pz
            tr.localPosition=tmpV3
            part.px,part.py,part.pz=px,py,pz
        end
        if (not sameNote) or (not part.hasCol2) or (nearHit and ((frameTick+idx)%3==0)) then
            local c=part.native.color
            if not part.hasCol2 or part.cr2~=c.r or part.cg2~=c.g or part.cb2~=c.b or part.ca2~=c.a then
                sr.color=c
                part.cr2,part.cg2,part.cb2,part.ca2,part.hasCol2=c.r,c.g,c.b,c.a,true
            end
        end
        part.active=sr
        sr.enabled=true
        return true
    end
    local function drawCap(note,part,cap,point,owner,order,sameNote,nearHit,idx)
        if not part then return end
        local native=part.native
        -- A hidden tail may have skipped the spawn frame of its new owner.
        -- The head sprite can also change later when a chord mate appears.
        sameNote=sameNote and part.tick==frameTick-1
        if not native.enabled or ((not sameNote or nearHit) and not part.go.activeInHierarchy) then return end
        if cap[3]<=0 or cap[4]<=0 then
            native.enabled=false
            hidden[#hidden+1]=part
            return
        end
        local sprite=native.sprite
        if not sprite then return end
        sameNote=sameNote and part.cachedSprite==sprite
        if not sameNote then
            part.cachedSprite,part.cachedMat=sprite,native.sharedMaterial
            part.layer=native.sortingLayerID
            part.cachedOrder=nil
            part.hasCol2,part.lastTint=false,nil
        end
        local material=part.cachedMat
        if not material then return end
        part.tick=frameTick
        native.enabled=false
        hidden[#hidden+1]=part
        local left,right=cap[1]-cap[3]*.5,cap[1]+cap[3]*.5
        local bottom=cap[2]-cap[4]*.5
        local lower,upper=bottom,bottom+cap[4]
        if legacyDepthBand then
            lower=math.max(lower,legacyDepthBand[1]);upper=math.min(upper,legacyDepthBand[2])
        end
        if upper<=lower then return end
        if not order then
            if sameNote and part.cachedOrder then order=part.cachedOrder
            else order=native.sortingOrder; part.cachedOrder=order end
        end
        if sourceAxes and (lower==bottom and upper==bottom+cap[4] or
            legacyDepthBand and legacyDepthBand[1]==0 and legacyDepthBand[2]>=719.999) and
            placeSprite(note,part,cap,owner,order,sprite,material,sameNote,nearHit,idx) then return end
        if not part.mesh then mountMesh(note,part) end
        local newSprite=sprite~=part.sprite or material~=part.material
        if newSprite then
            local tex,rect=sprite.texture,sprite.textureRect
            part.u0,part.u1=rect.x/tex.width,(rect.x+rect.width)/tex.width
            part.v0,part.v1=rect.y/tex.height,(rect.y+rect.height)/tex.height
            part.renderer.sharedMaterial=material
            native:GetPropertyBlock(part.block)
            part.block:SetTexture('_MainTex',tex)
            part.block:SetColor('_RendererColor',unity.Color.white)
            part.renderer:SetPropertyBlock(part.block)
            part.sprite,part.material=sprite,material
            part.uvDirty=true
        end
        local tint=part.lastTint
        if (not sameNote) or (not tint) or (nearHit and ((frameTick+idx)%3==0)) then
            tint=native.color
            part.lastTint=tint
        end
        local dirty=part.r~=tint.r or part.g~=tint.g or part.b~=tint.b or part.a~=tint.a
        local clipped=lower>bottom or upper<bottom+cap[4]
        local updateUV=part.uvDirty or clipped or part.clipped
        for row=0,1 do
            local y=row==0 and lower or upper
            local lx,ly,lz,rx,ry,rz
            if projectivePoint then
                lx,ly,lz=projectivePoint(owner,left,y,1)
                rx,ry,rz=projectivePoint(owner,right,y,1)
            else
                lx,ly=point(left,y)
                rx,ry=point(right,y)
            end
            if not lx or not rx then return end
            local k=2*row
            tmpV3.x,tmpV3.y,tmpV3.z=lx,ly,lz or 0; part.vertices[k]=tmpV3
            tmpV3.x,tmpV3.y,tmpV3.z=rx,ry,rz or 0; part.vertices[k+1]=tmpV3
            if updateUV then
                local v=part.v0+(part.v1-part.v0)*(y-bottom)/cap[4]
                tmpV2.x,tmpV2.y=part.u0,v; part.uv[k]=tmpV2
                tmpV2.x,tmpV2.y=part.u1,v; part.uv[k+1]=tmpV2
            end
            if dirty then part.colors[k],part.colors[k+1]=tint,tint end
        end
        local mesh=part.mesh
        mesh.vertices=part.vertices
        if not part.initialized then mesh.triangles=part.indices;if staticBounds then mesh.bounds=staticBounds end;part.initialized=true end
        if updateUV then
            mesh.uv=part.uv
            part.clipped=clipped
            part.uvDirty=false
        end
        if dirty then mesh.colors=part.colors;part.r,part.g,part.b,part.a=tint.r,tint.g,tint.b,tint.a end
        if part.meshLayer~=part.layer then part.renderer.sortingLayerID=part.layer;part.meshLayer=part.layer end
        if part.order~=order then part.renderer.sortingOrder=order;part.order=order end
        part.active=part.renderer
        part.renderer.enabled=true
    end
    local function render()
        if not legacyNoteGeometry then return end
        frameTick=(frameTick or 0)+1
        for j=1,visibleCount do
            local item=visibleNotes[j]
            local i,note=item.index,item.note
            local view=views[i]
            if view and view.note~=note then
                destroy(view.head);destroy(view.tail)
                views[i],view=nil,nil
            end
            do
                local head,tail,point,visible,_,owner=legacyNoteGeometry(i,note)
                if head and visible then
                    if not view then
                        view={note=note,head=surface(note,'Head'),tail=surface(note,'Tail')}
                        views[i]=view
                    end
                    local noteId=item.data
                    local sameNote=noteId~=nil and view.noteId==noteId and view.tick==frameTick-1 and view.hold==item.isHold
                    local nearHit=(item.t==nil) or (item.t<=0.25)
                    local hold=item.isHold
                    local a,b
                    if hold and view.tail and view.head then
                        if sameNote and view.ordA then
                            a,b=view.ordA,view.ordB
                        else
                            a,b=view.head.native.sortingOrder,view.tail.native.sortingOrder
                            if a>b then a,b=b,a end
                            view.ordA,view.ordB=a,b
                        end
                    end
                    drawCap(note,view.head,head,point,owner,a,sameNote,nearHit,i)
                    if hold then drawCap(note,view.tail,tail,point,owner,b,sameNote,nearHit,i) end
                    view.noteId,view.tick,view.hold=noteId,frameTick,hold
                end
            end
        end
    end
    local function mount()
        unity=CS.UnityEngine
        tmpV2,tmpV3=unity.Vector2(0,0),unity.Vector3(0,0,0)
        staticBounds=unity.Bounds and unity.Bounds(unity.Vector3(0,0,0),unity.Vector3(1e5,1e5,1e5))
        frameTick=0
        local go=unity.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')
        local eye=unity.GameObject.Find('RootPlay/Camera')
        if not go or not eye then return end
        root,camera=go.transform,eye:GetComponent(typeof(unity.Camera))
        if not camera then return end
        types={sprite=typeof(unity.SpriteRenderer),renderer=typeof(unity.MeshRenderer),filter=typeof(unity.MeshFilter),
               vector3=typeof(unity.Vector3),vector2=typeof(unity.Vector2),color=typeof(unity.Color),int=typeof(CS.System.Int32)}
        before=function(cam)
            if cam~=camera then return end
            restore()
            local ok,err=pcall(render)
            if not ok then projectCaps=nil;unmount();Game:Log('KeyBridge projected caps: '..tostring(err)) end
        end
        after=function(cam) if cam==camera then restore() end end
        cameraListener('onPreCull',before,true)
        cameraListener('onPostRender',after,true)
        projectCaps=true
    end
    function Init()
        if priorInit then priorInit() end
        unmount()
        local ok,err=pcall(mount)
        if not ok then unmount();Game:Log('KeyBridge projected caps: '..tostring(err)) end
    end
    function OnFinish(...)
        projectCaps=nil
        unmount()
        camera,root=nil,nil
        if priorFinish then return priorFinish(...) end
    end
end
