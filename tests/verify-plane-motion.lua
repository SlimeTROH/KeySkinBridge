local function v(x,y,z) return {x=x,y=y,z=z or 0} end
local function color(r,g,b,a) return {r=r,g=g,b=b,a=a} end
local function array(...)
    local a={Length=select('#',...)}
    for i=1,a.Length do a[i-1]=select(i,...) end
    return a
end
local function equals(self,other) return self==other end
local viewport={rect={x=0,y=0,width=1280,height=720},TransformPoint=function(_,p)return p end,
    InverseTransformPoint=function(_,p)return p end}
local tr={x=550,y=400,angle=0,width=280,height=140}
function tr:TransformPoint(p)
    local c,s=math.cos(self.angle),math.sin(self.angle)
    return v(self.x+c*p.x-s*p.y,self.y+s*p.x+c*p.y)
end
function tr:InverseTransformPoint(p)
    local x,y=p.x-self.x,p.y-self.y;local c,s=math.cos(self.angle),math.sin(self.angle)
    return v(c*x+s*y,-s*x+c*y)
end
local graph={rectTransform=tr,enabled=true,Equals=equals,canvasRenderer={cull=false},alpha=170,dirtyCount=0}
function graph.canvasRenderer:SetMesh(m) self.mesh=m end
function graph:RegisterDirtyVerticesCallback(f) self.callback=f end
function graph:UnregisterDirtyVerticesCallback(f) assert(self.callback==f);self.callback=nil end
function graph:SetVerticesDirty() self.dirtyCount=self.dirtyCount+1 end
function graph:GetInstanceID() return 17 end
local source={triangles=array(0,1,2,0,2,3)}
function source:GetUVs(ch,list)
    list.Count=4
    local points={v(.2,.1),v(.8,.1),v(.8,.9),v(.2,.9)}
    for i=0,3 do list[i]=ch==0 and points[i+1] or v(.33,.75) end
end
local invoke={Invoke=function(_,g,flags)
    assert(g==graph and flags==0)
    local w,h=tr.width/2,tr.height/2
    source.vertices=array(v(-w,-h),v(w,-h),v(w,h),v(-w,h))
    local c=color(88,130,210,graph.alpha);source.colors32=array(c,c,c,c)
end}
local graphic={GetMethod=function(_,name) assert(name=='UpdateGeometry');return invoke end,
    GetField=function(_,name) assert(name=='s_Mesh');return {GetValue=function() return source end} end}
local cameraCanvas={renderMode=0}
function viewport:GetComponent() return cameraCanvas end
local mod={Equals=equals,transform={parent=viewport,childCount=0,gameObject={activeInHierarchy=true},
    GetComponent=function(_,t) assert(t==graphic);return graph end}}
local callback,mesh
local function newMesh()
    mesh={MarkDynamic=function() end,Clear=function() end,RecalculateBounds=function() end,Equals=equals}
    return mesh
end
local meshType={GetMethod=function(_,name)
    assert(name=='GetUVs');return {GetParameters=function() return {[1]={ParameterType='list'}} end}
end}
local tmp={IsInstanceOfType=function()return false end}
local u={Vector2=v,Vector3=v,Vector4={zero=v(0,0)},Color32=color,Mesh=newMesh,UI={Graphic=graphic},
    Canvas={WillRenderCanvases=function(f)return f end,GetEvent=function(_,name,flags)
        assert(name=='willRenderCanvases' and flags==24)
        return {GetAddMethod=function() return {Invoke=function(_,obj,mode,_,args)
            assert(not callback and not obj and mode==0);callback=args[0]
        end} end,GetRemoveMethod=function() return {Invoke=function(_,obj,mode,_,args)
            assert(callback==args[0] and not obj and mode==0);callback=nil
        end} end}
    end},Events={UnityAction=function(f)return f end},Object={Destroy=function(o)o.dead=true end},
    RectTransformUtility={ScreenPointToLocalPointInRectangle=function(_,p) return true,p end,
        WorldToScreenPoint=function(_,p) return p end}}
CS={UnityEngine=u,TMPro={TMP_Text=tmp,TMP_SubMeshUI=tmp},
    System={Int32='int',Convert={ToInt32=function(n)return n end},
        Activator={CreateInstance=function(t)assert(t=='list');return {} end},
        Array={CreateInstance=function(_,n) return {Length=n} end},
        Reflection={BindingFlags={__CastFrom=function(n) return n end}}}}
typeof=function(t) return t==newMesh and meshType or t end
xlua={load_assembly=function() end}
Module={Find=function(_,name) if name=='_moving' then return mod end end}
Game={Log=function(_,msg) error(msg) end}
local function near(a,b) assert(math.abs(a-b)<.0001,string.format('%.7f != %.7f',a,b)) end
-- Independent pinhole camera in the 4.x 1280-by-720 design coordinate system.
local angle=math.pi/6
local focal=720/1.1566
local stretch=math.cos(math.atan(360/focal))/math.cos(math.atan(360/focal)+angle)
local function project(p)
    local y=p.y*stretch
    local scale=focal/(focal+y*math.sin(angle))
    return v(640+(p.x-640)*scale,360+(y*math.cos(angle)-360)*scale)
end
function verifyPlane(pointer)
    Init()
    for _,datum in ipairs({{550,400,0,280,140},{-40,60,.65,900,410},{920,700,-.4,500,180}}) do
        tr.x,tr.y,tr.angle,tr.width,tr.height=table.unpack(datum)
        if graph.callback then graph.alpha=110;graph.callback() end
        callback()
        assert(mesh.vertices.Length>6 and mesh.vertices.Length==mesh.triangles.Length)
        for i=0,mesh.vertices.Length-1 do
            local p,uv=tr:TransformPoint(mesh.vertices[i]),mesh.uv[i]
            local raw=tr:TransformPoint(v(((uv.x-.2)/.6-.5)*tr.width,((uv.y-.1)/.8-.5)*tr.height))
            local expected=project(raw)
            near(p.x,expected.x);near(p.y,expected.y)
            assert(p.x>=-.001 and p.x<=1280.001 and p.y>=-.001 and p.y<=720.001)
            near(mesh.uv2[i].y,.75);assert(mesh.colors32[i].a==graph.alpha)
        end
        local p=project(v(tr.x,tr.y));local recovered=pointer('_moving',p)
        near(recovered.x,tr.x);near(recovered.y,tr.y)
    end
    tr.x,tr.y=-2000,-2000;callback()
    assert(mesh.vertices.Length==0 and graph.canvasRenderer.cull)
    OnRetry();tr.x,tr.y=400,300;callback();assert(not graph.canvasRenderer.cull)
    OnFinish();assert(not callback and not graph.callback and mesh.dead and graph.dirtyCount==1)
end
