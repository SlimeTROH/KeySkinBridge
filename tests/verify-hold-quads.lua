-- Test the complete exported component including Unity-style camera and pool lifetimes.
local function v(x,y,z) return {x=x,y=y,z=z or 0} end
local function equals(self,other) return self==other end
local function same(a,b) assert(math.abs(a-b)<.001,string.format('%f != %f',a,b)) end
local tint={r=.25,g=.5,b=.75,a=.4}
local material={}
local texture={width=128,height=128}
local sprite={rect={width=100,height=40},pivot=v(50,20),pixelsPerUnit=100,
    textureRect={x=16,y=24,width=48,height=64},texture=texture}
local note={gameObject={activeInHierarchy=true},anchorMin=v(0,0)}
local legacyNoteGeometry,legacyDepthBand,projectivePoint
function note:InverseTransformPoint(p) return p end
local function part(x,y,w,h)
    local sr={sprite=sprite,color=tint,sharedMaterial=material,enabled=true,size=v(w,h),drawMode=1,
        sortingOrder=7,sortingLayerID=2,GetPropertyBlock=function() end,Equals=equals}
    local tr={localScale=v(1,1,1),position=v(x,y,3),gameObject={activeInHierarchy=true,layer=11}}
    function tr:GetComponent() return sr end
    function tr:TransformPoint(p) return v(self.position.x+p.x,self.position.y+p.y,3) end
    return tr,sr
end
local head,hs=part(10,20,120,40)
local tail,ts=part(50,250,60,18)
local body,bs=part(10,20,90,230)
function note:Find(name) return ({Head=head,Tail=tail,Body=body})[name] end
local root={childCount=1,GetChild=function()return note end}
local camera={Equals=equals}
local go,mesh,render,filter
local unit={SpriteRenderer='sr',MeshRenderer='mr',MeshFilter='mf',Vector2=v,Vector3=v,
    SpriteDrawMode={Simple=0},Color={white={}},Camera={CameraCallback=function(f)return f end}}
unit.Object={Destroy=function(obj) obj.dead=true end}
unit.GameObject=setmetatable({Find=function(name)
    return name=='RootPlay/Camera' and {GetComponent=function() return camera end} or {transform=root}
end},{__call=function(_,name)
    go={Equals=equals,transform={SetParent=function(_,p,keep) assert(p==note and not keep) end}}
    function go:AddComponent(t)
        if t=='mr' then render={Equals=equals,SetPropertyBlock=function(self,p) self.block=p end};return render end
        assert(t=='mf');filter={};return filter
    end
    return go
end})
unit.Mesh=function()
    mesh={MarkDynamic=function()end,Clear=function() end,RecalculateBounds=function()end,Equals=equals}
    return mesh
end
unit.MaterialPropertyBlock=function()
    return {SetTexture=function(self,k,t) self[k]=t end,SetColor=function(self,k,c) self[k]=c end}
end
CS={UnityEngine=unit,System={Int32='int',Array={CreateInstance=function(t,n) return {Length=n} end},
    Delegate={Combine=function(_,f) return f end,Remove=function(a,b) assert(a==b);return nil end}}}
typeof=function(t) return assert(t) end
Game={Log=function(_,s) error(s) end}
function verifyHoldQuads()
    Init()
    for widthCase,wt in ipairs({60,200,120}) do
        ts.size.x=wt
        for mode=0,2 do
            note.anchorMin.x=mode/4
            unit.Camera.onPreCull(camera)
            assert(filter.sharedMesh==mesh and render.enabled and not bs.enabled and go.layer==11)
            assert(render.sharedMaterial==material and render.block._MainTex==texture and render.sortingOrder==7 and render.sortingLayerID==2)
            local count=mesh.vertices.Length
            local len=math.sqrt(40*40+230*230)
            local ex,ey,tx,ty=-230/len*60,40/len*60,-230/len*wt/2,40/len*wt/2
            if mode==1 then ex,ey,tx,ty=60,0,wt/2,0 elseif mode==2 then ex,ey,tx,ty=0,20,0,20 end
            local ratio=mode==2 and 1 or wt/120
            if ratio==1 then assert(count==4) else assert(count>4) end
            for i=0,count-2,2 do
                local a,b=mesh.vertices[i],mesh.vertices[i+1]
                local f=(.5*(a.y+b.y)-20)/230
                same((a.x+b.x)*.5,10+40*f)
                same(a.x-b.x,2*(ex+(tx-ex)*f));same(a.y-b.y,2*(ey+(ty-ey)*f))
                same(a.z,3);same(mesh.uv[i].x,16/128);same(mesh.uv[i+1].x,64/128)
                same(mesh.uv[i].y,(24.5+63*f*ratio/(1+(ratio-1)*f))/128)
                assert(mesh.colors[i].a==tint.a and mesh.colors[i+1].r==tint.r)
            end
            same((mesh.vertices[0].y+mesh.vertices[1].y)/2,20)
            same((mesh.vertices[count-2].y+mesh.vertices[count-1].y)/2,250)
            unit.Camera.onPostRender(camera);assert(bs.enabled and not render.enabled)
        end
    end
    -- Native visibility, shortened zero-area holds, shortened head position and retry.
    bs.enabled=false;unit.Camera.onPreCull(camera);unit.Camera.onPostRender(camera);assert(not bs.enabled and not render.enabled)
    bs.enabled=true
    tail.position=head.position;unit.Camera.onPreCull(camera);assert(not render.enabled and not bs.enabled)
    unit.Camera.onPostRender(camera);assert(bs.enabled)
    head.position=v(11,50,3);tail.position=v(60,200,3);unit.Camera.onPreCull(camera)
    same((mesh.vertices[0].y+mesh.vertices[1].y)*.5,50)
    unit.Camera.onPostRender(camera)
    -- The two edges cross the clip at different distances along a diagonal
    -- body. Keep the visible wedge and interpolate the texture at the cut.
    note.anchorMin.x=0
    legacyDepthBand={-80,45}
    legacyNoteGeometry=function()
        return {10,50,100,28},{101,-50,69,28},function(x,y)return x,y end,true,70
    end
    unit.Camera.onPreCull(camera)
    local cutWidth={min=math.huge,max=-math.huge}
    for i=0,mesh.vertices.Length-1 do
        local p=mesh.vertices[i]
        assert(p.y>=-80.001 and p.y<=45.001)
        if math.abs(p.y-45)<1e-6 then
            cutWidth.min=math.min(cutWidth.min,p.x)
            cutWidth.max=math.max(cutWidth.max,p.x)
        end
    end
    assert(cutWidth.max-cutWidth.min>45)
    unit.Camera.onPostRender(camera)
    -- A half-width tail uses twice the camera distance, so each triangle
    -- samples the same homogeneous UV. The cropped tail gets the weight
    -- and UV at the cut, including when the same object switches to flat.
    note.anchorMin.x=.25
    local owner,angle=v(7,8,9),37
    legacyNoteGeometry=function()
        return {10,20,120,28},{60,220,60,28},function() error('fallback used') end,true,angle,owner
    end
    projectivePoint=function(o,x,y,q)
        assert(o==owner);return x-o.x,y-o.y,1/q
    end
    for _,clip in ipairs({false,true,false}) do
        legacyDepthBand=clip and {0,120} or nil
        unit.Camera.onPreCull(camera)
        assert(mesh.vertices.Length==4 and mesh.triangles.Length==6)
        same(mesh.vertices[0].z,1)
        same(mesh.vertices[2].z,clip and 4/3 or 2)
        same(mesh.vertices[2].y,clip and 112 or 212)
        same(mesh.uv[2].y,(24.5+63*(clip and 1/3 or 1))/128)
        assert(render.enabled and not bs.enabled)
        unit.Camera.onPostRender(camera)
        if clip then angle=false end
    end
    legacyNoteGeometry,legacyDepthBand,projectivePoint=nil,nil,nil
    OnFinish();assert(go.dead and mesh.dead and bs.enabled and not render.enabled)
    assert(not unit.Camera.onPreCull and not unit.Camera.onPostRender)
    Init();assert(unit.Camera.onPreCull);OnFinish()
end
