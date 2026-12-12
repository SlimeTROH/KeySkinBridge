-- Project moving source-space graphics after V has updated their native UI meshes.
local legacyPlanePointer
do
    local names={PLANE_MODULES}
    local fixedRows={FIXED_PLANE_ROWS}
    local previousInit,previousRetry,previousFinish=Init,OnRetry,OnFinish
    local angle=math.rad(PLANE_ANGLE)
    local eye=720/1.1566
    local halfView=math.atan(360/eye)
    local vertical=math.cos(halfView)/math.cos(halfView+angle)
    local depth=720*vertical*math.sin(angle)/eye
    local slope=vertical*math.cos(angle)+depth*.5
    local qNear,qFar=10/eye,1+4*720/eye
    local unity,types,generate,worker,uvListType,listener,defaultFlags,canvasEvent
    local modules,graphics={},{}

    local function mix(a,b,t)
        local c={}
        for i=1,10 do c[i]=a[i]+(b[i]-a[i])*t end
        return c
    end
    local function distance(p,side,value)
        local q=1+depth*p[2]
        if side==0 then return q-qNear end
        if side==1 then return p[1]+.5*(q-1) end
        if side==2 then return .5*(q+1)-p[1] end
        if side==3 then return slope*p[2] end
        if side==4 then return q-slope*p[2] end
        if side==5 then return q-value end
        if side==7 then return qFar-q end
        return value-q
    end
    local function clip(points,side,value)
        local result={}
        local a=points[#points]
        if not a then return result end
        local da=distance(a,side,value)
        for _,b in ipairs(points) do
            local db=distance(b,side,value)
            if (da>=0)~=(db>=0) then result[#result+1]=mix(a,b,da/(da-db)) end
            if db>=0 then result[#result+1]=b end
            a,da=b,db
        end
        return result
    end

    local function refresh(entry)
        local graph=entry.graph
        local source
        if types.text:IsInstanceOfType(graph) then
            graph:ForceMeshUpdate(false,true)
            source=graph.mesh
        elseif types.subtext:IsInstanceOfType(graph) then
            source=graph.mesh
        else
            -- Invoke the original geometry generator, including its native
            -- sprite/fill/font logic. The shared worker is copied immediately.
            generate:Invoke(graph,defaultFlags,nil,nil,nil)
            source=worker:GetValue(nil)
        end
        if not source then return false end
        entry.points,entry.triangles,entry.colors=source.vertices,source.triangles,source.colors32
        source:GetUVs(0,entry.uv)
        source:GetUVs(1,entry.uv2)
        entry.dirty=false
        return true
    end

    local function paint(entry)
        local graph,viewport=entry.graph,entry.viewport
        local rect=viewport.rect
        if rect.width<=0 or rect.height<=0 then return end
        local transform=graph.rectTransform
        local origin=viewport:InverseTransformPoint(transform:TransformPoint(unity.Vector3(0,0,0)))
        local across=viewport:InverseTransformPoint(transform:TransformPoint(unity.Vector3(100,0,0)))
        local up=viewport:InverseTransformPoint(transform:TransformPoint(unity.Vector3(0,100,0)))
        local a,b=(across.x-origin.x)/100,(up.x-origin.x)/100
        local c,d=(across.y-origin.y)/100,(up.y-origin.y)/100
        local det=a*d-b*c
        if math.abs(det)<.00000001 then graph.canvasRenderer.cull=true;entry.pose=nil;return end
        local pose={origin.x,origin.y,a,b,c,d,rect.x,rect.y,rect.width,rect.height}
        if entry.pose and not entry.dirty then
            local same=true
            for i,n in ipairs(pose) do if math.abs(entry.pose[i]-n)>.000001 then same=false;break end end
            if same then
                graph.canvasRenderer:SetMesh(entry.mesh)
                graph.canvasRenderer.cull=entry.count==0
                return
            end
        end
        if entry.dirty and not refresh(entry) then return end
        local points={}
        for i=0,entry.points.Length-1 do
            local p=entry.points[i]
            local x=(origin.x+a*p.x+b*p.y-rect.x)/rect.width
            local y=(origin.y+c*p.x+d*p.y-rect.y)/rect.height
            local uv=i<entry.uv.Count and entry.uv[i] or unity.Vector4.zero
            local uv2=i<entry.uv2.Count and entry.uv2[i] or unity.Vector4.zero
            local c=i<entry.colors.Length and entry.colors[i] or unity.Color32(255,255,255,255)
            points[i]={x,y,uv.x,uv.y,c.r,c.g,c.b,c.a,uv2.x,uv2.y}
        end
        local out={}
        local triangles=entry.triangles
        -- Keep the UI's 16-bit mesh index limit even for unusually long text.
        local budget=math.max(1,math.min(64,math.floor(60000/math.max(1,triangles.Length*10))))
        for i=0,triangles.Length-1,3 do
            local polygon={points[triangles[i]],points[triangles[i+1]],points[triangles[i+2]]}
            polygon=clip(polygon,7)
            for side=0,4 do polygon=clip(polygon,side) end
            if #polygon>=3 then
                local low,high=math.huge,-math.huge
                for _,p in ipairs(polygon) do
                    local q=1+depth*p[2]
                    low,high=math.min(low,q),math.max(high,q)
                end
                local bands=math.min(budget,math.max(1,math.ceil(math.log(high/low)/math.log(1.04))))
                for j=1,bands do
                    local section=polygon
                    if bands>1 then
                        section=clip(section,5,low*(high/low)^((j-1)/bands))
                        section=clip(section,6,low*(high/low)^(j/bands))
                    end
                    for k=2,#section-1 do
                        out[#out+1],out[#out+2],out[#out+3]=section[1],section[k],section[k+1]
                    end
                end
            end
        end
        local count=#out
        assert(count<=65000,'projected UI mesh exceeds 65000 vertices')
        local resized=count~=entry.count
        if resized then
            local array=CS.System.Array.CreateInstance
            entry.vertices=array(types.vector3,count)
            entry.texture=array(types.vector2,count)
            entry.texture2=array(types.vector2,count)
            entry.color=array(types.color32,count)
            entry.indices=array(types.int,count)
            for i=0,count-1 do entry.indices[i]=i end
            entry.mesh:Clear()
            entry.count=count
        end
        for i,p in ipairs(out) do
            local q=1+depth*p[2]
            local x,y=.5+(p[1]-.5)/q,slope*p[2]/q
            local lx,ly=rect.x+x*rect.width-origin.x,rect.y+y*rect.height-origin.y
            local k=i-1
            entry.vertices[k]=unity.Vector3((d*lx-b*ly)/det,(a*ly-c*lx)/det,0)
            entry.texture[k],entry.texture2[k]=unity.Vector2(p[3],p[4]),unity.Vector2(p[9],p[10])
            entry.color[k]=unity.Color32(math.floor(p[5]+.5),math.floor(p[6]+.5),math.floor(p[7]+.5),math.floor(p[8]+.5))
        end
        entry.mesh.vertices=entry.vertices
        entry.mesh.uv,entry.mesh.uv2,entry.mesh.colors32=entry.texture,entry.texture2,entry.color
        if resized then entry.mesh.triangles=entry.indices end
        entry.mesh:RecalculateBounds()
        graph.canvasRenderer:SetMesh(entry.mesh)
        -- Native RectMask2D culling uses the unprojected rectangle. The mesh
        -- above has already been clipped against the projected viewport.
        graph.canvasRenderer.cull=count==0
        entry.pose=pose
    end

    local function capture(graph,m)
        local e={graph=graph,viewport=m.viewport,owner=m,dirty=true,mesh=unity.Mesh(),
            nativeCull=graph.canvasRenderer.cull,uv=CS.System.Activator.CreateInstance(uvListType),
            uv2=CS.System.Activator.CreateInstance(uvListType)}
        e.mesh:MarkDynamic()
        -- The delegate is held by XLua until its Lua wrapper is collected.
        -- Capture only the lookup key, never a table owning that same delegate.
        local id=graph:GetInstanceID()
        e.callback=function()
            local item=graphics[id]
            if item then item.dirty=true;item.owner.dirty=true end
        end
        graph:RegisterDirtyVerticesCallback(e.callback)
        return e
    end
    local function visit(m,tr)
        if not tr.gameObject.activeInHierarchy then return end
        local graph=tr:GetComponent(types.graphic)
        if graph and graph.enabled then
            local id=graph:GetInstanceID()
            local e=graphics[id]
            if not e then e=capture(graph,m);graphics[id]=e end
            if not e.failed then
                local ok,err=pcall(paint,e)
                if not ok then
                    e.failed=true
                    graph.canvasRenderer.cull=e.nativeCull
                    graph:SetVerticesDirty()
                    Game:Log('KeyBridge plane '..m.name..': '..tostring(err))
                end
            end
        end
        -- A live shear can create a child Image after Init. Sprite-font glyphs
        -- also have separate graphics. V retains the non-generic GetComponent.
        for i=0,tr.childCount-1 do visit(m,tr:GetChild(i)) end
    end
    local function detachGraphic(e)
        local callback=e.callback
        e.callback=nil
        if not callback then return end
        -- Destroyed graphics can still have a managed vertex listener.
        -- Only the managed event can be accessed once the native object is gone.
        if e.graph:Equals(nil) then
            pcall(function() e.graph:UnregisterDirtyVerticesCallback(callback) end)
        else
            e.graph:UnregisterDirtyVerticesCallback(callback)
        end
    end
    local function render()
        for _,m in pairs(modules) do
            if not m.mod:Equals(nil) then
                local version=fixedRows[m.name] and scoreVersions and scoreVersions[m.name]
                if not version or m.dirty or m.version~=version or
                    m.width~=unity.Screen.width or m.height~=unity.Screen.height then
                    if version then
                        m.dirty,m.version,m.width,m.height=false,version,unity.Screen.width,unity.Screen.height
                    end
                    visit(m,m.mod.transform)
                end
            end
        end
        for id,e in pairs(graphics) do
            if e.graph:Equals(nil) then
                detachGraphic(e)
                unity.Object.Destroy(e.mesh)
                graphics[id]=nil
            end
        end
    end
    local function subscribe(add)
        -- V's XLua event wrapper can retain its last delegate argument.
        -- Call the actual event accessors with a short-lived argument array.
        local method=add and canvasEvent:GetAddMethod() or canvasEvent:GetRemoveMethod()
        local args=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
        local action=unity.Canvas.WillRenderCanvases(listener)
        args[0]=action
        method:Invoke(nil,defaultFlags,nil,args,nil)
        args[0]=nil
        if xlua.release then xlua.release(action) end
    end
    local function clear()
        if listener then subscribe(false);listener=nil end
        for _,e in pairs(graphics) do
            detachGraphic(e)
            if not e.graph:Equals(nil) then
                e.graph.canvasRenderer.cull=e.nativeCull
                e.graph:SetVerticesDirty()
            end
            if not e.mesh:Equals(nil) then unity.Object.Destroy(e.mesh) end
        end
        modules,graphics={},{}
    end
    local function setup()
        xlua.load_assembly('UnityEngine.UIModule')
        xlua.load_assembly('UnityEngine.UI')
        xlua.load_assembly('Unity.TextMeshPro')
        unity=CS.UnityEngine
        local flags=CS.System.Reflection.BindingFlags.__CastFrom
        defaultFlags=flags(0)
        canvasEvent=assert(typeof(unity.Canvas):GetEvent('willRenderCanvases',flags(24)))
        types={graphic=typeof(unity.UI.Graphic),text=typeof(CS.TMPro.TMP_Text),subtext=typeof(CS.TMPro.TMP_SubMeshUI),vector2=typeof(unity.Vector2),
            vector3=typeof(unity.Vector3),color32=typeof(unity.Color32),int=typeof(CS.System.Int32)}
        generate=assert(types.graphic:GetMethod('UpdateGeometry',flags(52)))
        worker=assert(types.graphic:GetField('s_Mesh',flags(40)))
        uvListType=typeof(unity.Mesh):GetMethod('GetUVs',flags(20)):GetParameters()[1].ParameterType
        for _,name in ipairs(names) do
            local mod=Module:Find(name)
            if mod then
                local tr,canvas=mod.transform.parent,nil
                while tr and not canvas do canvas=tr:GetComponent(typeof(unity.Canvas));tr=tr.parent end
                modules[name]={mod=mod,name=name,viewport=mod.transform.parent,canvas=canvas}
            end
        end
        listener=function()
            local ok,err=pcall(render)
            if not ok then clear();Game:Log('KeyBridge plane rendering: '..tostring(err)) end
        end
        subscribe(true)
    end
    legacyPlanePointer=function(name,point)
        local m=modules[name]
        if not m or not m.canvas then return point end
        local camera=m.canvas.worldCamera
        if CS.System.Convert.ToInt32(m.canvas.renderMode)==0 then camera=nil end
        local ok,p=unity.RectTransformUtility.ScreenPointToLocalPointInRectangle(m.viewport,point,camera)
        if not ok then return point end
        local rect=m.viewport.rect
        local x,y=(p.x-rect.x)/rect.width,(p.y-rect.y)/rect.height
        local denominator=slope-depth*y
        if math.abs(denominator)<.00001 then return unity.Vector2(-100000,-100000) end
        y=y/denominator
        local q=1+depth*y
        if q<qNear or q>qFar then return unity.Vector2(-100000,-100000) end
        x=.5+(x-.5)*q
        local world=m.viewport:TransformPoint(unity.Vector3(rect.x+x*rect.width,rect.y+y*rect.height,0))
        return unity.RectTransformUtility.WorldToScreenPoint(camera,world)
    end
    function Init()
        if previousInit then previousInit() end
        clear()
        local ok,err=pcall(setup)
        if not ok then clear();Game:Log('KeyBridge plane setup: '..tostring(err)) end
    end
    function OnRetry(...)
        if previousRetry then previousRetry(...) end
        for _,e in pairs(graphics) do e.dirty=true;e.failed=false;e.owner.dirty=true end
    end
    function OnFinish(...)
        clear()
        if previousFinish then return previousFinish(...) end
    end
end
