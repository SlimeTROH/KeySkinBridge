-- Mock only the Unity calls used by the generated script. The immutable
-- carrier and mutable child rectangles match the KeySkin prefab anchors.
local function vec(x,y,z) return {x=x,y=y,z=z or 0} end
local function copyVec(v) return vec(v.x,v.y,v.z) end
local function part()
 -- Unity value types are copied in both directions. In a Lua table mock,
 -- retaining the shared scratch vector would alias head, body and tail.
 local srSize=vec(3,1)
 local renderer=setmetatable({drawMode=1,sprite={rect={width=48,height=48},pixelsPerUnit=100}},{
  __index=function(_,k) if k=='size' then return copyVec(srSize) end end,
  __newindex=function(t,k,v) if k=='size' then srSize=copyVec(v) else rawset(t,k,v) end end})
 local r={width=300,height=100}; local state={rect=r,sizeDelta=vec(0,0),localScale=vec(100,100,1),gameObject={activeInHierarchy=true},
     renderer=renderer,GetComponent=function(_,t) if t==CS.UnityEngine.SpriteRenderer then return renderer end end}
 return setmetatable({},{__index=function(_,k)
  if k=='sizeDelta' or k=='localScale' then return copyVec(state[k]) end
  return state[k]
 end,__newindex=function(_,k,v)
  if k=='sizeDelta' then r.width=r.width+v.x-state[k].x; r.height=r.height+v.y-state[k].y end
  state[k]=copyVec(v)
 end})
end
local screen={width=1280,height=720}
local camera={}
function camera:Equals(other) return self==other end
function camera:WorldToViewportPoint(_) return vec(.5,.125,500) end
function camera:ViewportToWorldPoint(v) return v end
local root={childCount=1,rect={width=1679.506},localScale=vec(1,1,1),position=vec(0,0,0)}
function root:InverseTransformPoint(v) return vec((v.x-.5)*screen.width,(v.y-.125)*screen.height,0) end
local head,tail,body=part(),part(),part()
local note={localPosition=vec(-425,20,0),offsetMin=vec(0,0),offsetMax=vec(0,0),anchorMin=vec(0,0),gameObject={activeInHierarchy=true}}
function root:GetComponent() return nil end
local view={ces=false}
function view:GetType()
 return {GetField=function(_,key) return {GetValue=function(_,obj) return obj[key] end} end}
end
function note:GetComponent() return view end
function note:Find(n) return ({Head=head,Tail=tail,Body=body})[n] end
function root:GetChild(_) return note end
local travel=905
local widget={GetNoteDistanceFromDeltaY=function(_,dy,scaled) assert(dy==632.5 and scaled);return travel end}
local function combine(a,b) if not a then return b end;return function(c) a(c);b(c) end end
CS={System={Delegate={Combine=combine,Remove=function() end},Reflection={BindingFlags={__CastFrom=function()return 52 end}}},
 UnityEngine={Bounds=function(a,b) return {center=a,size=b} end,SpriteDrawMode={Simple=0,Tiled=2,Sliced=1},Vector3=vec,Vector2=vec,Screen=screen,Camera={CameraCallback=function(fn) return fn end},SpriteRenderer={},
 Object={FindObjectOfType=function() return widget end,op_Equality=function(a,b) return a==b end},
 Quaternion={Euler=function(x,y,z) return vec(x,y,z) end},
 GameObject={Find=function(n) return n=='RootPlay/Camera' and {GetComponent=function() return camera end} or {transform=root} end}},
 Malody={Play={NoteLayer={}},UI={UISpriteRect={}},Scene={Play={Note={PlayNoteKey={},PlayNoteHoldRuntime={HeadType={}}},
    Widget={WidgetKeyTrack3D={}}}}}}
typeof=function(t) return t end
xlua={load_assembly=function() end}
Game={Log=function(self,s) error(s) end}
function verifyPaths()
 Init()
 local ex={.1,.35,.65,.9};local ey={.4,.15,.15,.4}
 for _,w in ipairs({960,1280,1680}) do
  screen.width=w
  for lane=1,4 do
   note.anchorMin=vec((lane-1)/4,0)
   for _,t in ipairs({1.6,-.25,.12,.5,.85,1}) do
    note.offsetMin.y=travel*t; note.offsetMax.y=travel*(t+.20)
    Update()
    CS.UnityEngine.Camera.onPreCull(camera)
    local function close(a,b) assert(math.abs(a-b)<.001,a..' != '..b) end
    for i,h in ipairs({head,tail}) do
     local raw=t+.2*(i-1);local s=math.min(1,raw);local y=ey[lane]+(.8-ey[lane])*s; local x=ex[lane]+(.5-ex[lane])*s
     if t<=1 then
      close(.5+(note.localPosition.x+h.anchoredPosition.x)/w,x)
      close(.125+(raw*travel+h.anchoredPosition.y)/720,y)
     end
     close(h.rect.width,t<=1 and w/1280*(64-49*s) or 0)
     close(h.rect.height,t<=1 and 64-49*s or 0)
     close(h.renderer.size.x*h.localScale.x,h.rect.width)
     close(h.renderer.size.y*h.localScale.y,h.rect.height)
    end
    local amount=math.min(1,t+.2)-math.min(1,t)
    local dx=(.5-ex[lane])*amount*w;local dy=(.8-ey[lane])*amount*720
    close(body.rect.height,math.sqrt(dx*dx+dy*dy))
    close(body.renderer.size.y*body.localScale.y,body.rect.height)
    if amount>0 then close(body.localRotation.z,-math.deg(math.atan(dx,dy))) end
   end
  end
 end
end

-- Use an actual generated lane script with the layer event, an unchanged
-- pool, replacement at the same index, resizing and retry. The earlier fan
-- cases intentionally have no NoteLayer and cover the independent fallback.
function verifyPool()
 local scans=0
 local list={_version=1,GetType=view.GetType}
 local callbacks={AddListener=function(self,f)self.callback=f end,RemoveListener=function(self,f)
    assert(self.callback==f);self.callback=nil end}
 local layer={GetType=view.GetType,tai=list,onAfterUpdate=callbacks,
    CalculateDeltaY=function(_,y,hs,clamp)return y*hs end}
 function root:GetComponent()return layer end
 function root:Equals(o)return o==self end
 function root:GetChild(i)scans=scans+1;return note end
 function widget:GetNoteDistanceFromDeltaY(dy,scaled)return travel*dy/632.5 end
 function note:Equals(o)return o==self end
 CS.UnityEngine.Events={UnityAction=function(f)return f end}
 note.localScale=vec(1,1,1)
 note.localPosition=vec(-425,travel*3,0)
 note.anchorMin.x=0
 view.szu={GetType=view.GetType,gea={displayY=632.5*3},sya=1}
 view.szw={GetType=view.GetType}
 Init()
 local function frame()
    callbacks.callback()
    CS.UnityEngine.Camera.onPreCull(camera)
 end
 frame()
 assert(note.localScale.x==0 and note.localScale.y==0,'future tap')
 local original=scans
 frame()
 assert(scans==original,'unchanged pool was rescanned')
 list._version=2
 note.localPosition=vec(120,.5*travel,0)
 note.anchorMin.x=.5
 view.szu.gea.displayY=632.5*.5
 view.szw={GetType=view.GetType}
 frame()
 assert(scans==original and note.localScale.x==1,'reused tap was rescanned or not restored')
 local x=note.localPosition.x+head.anchoredPosition.x
 assert(math.abs(x-screen.width*.075)<.001,'reused lane 3')
 screen.width=960
 frame()
 assert(math.abs(head.rect.width-(64-49*.5)*.75)<.001,'resize')
 list._version=3
 note.localPosition.y=travel*4
 view.szw={GetType=view.GetType}
 view.szu.gea.displayY=632.5*4
 frame();assert(note.localScale.x==0)
 -- Replacing the entire active list with a different list of the same
 -- version and count must also invalidate the transform cache.
 layer.tai={_version=3,GetType=view.GetType}
 note.localPosition.y=travel*.4
 view.szw={GetType=view.GetType}
 view.szu.gea.displayY=632.5*.4
 frame();assert(note.localScale.x==1,'replaced list was ignored')
 -- The pool can grow between onAfterUpdate and onPreCull. No frame may
 -- leave the newly allocated future note visible or the previous slot stale.
 local other={localScale=vec(1,1,1),gameObject={activeInHierarchy=true},anchorMin=vec(0,0),
   Equals=note.Equals,Find=note.Find,GetComponent=note.GetComponent,localPosition=vec(0,travel*4)}
 local otherView={GetType=view.GetType,szw={GetType=view.GetType},szu={gea={displayY=632.5*4},sya=1}}
 function other:GetComponent() return otherView end
 function root:GetChild(i) scans=scans+1;return (root.childCount==1 or i==1) and other or note end
 root.childCount=2
 CS.UnityEngine.Camera.onPreCull(camera)
 assert(other.localScale.x==0,'growth between update and cull')
 root.childCount=1
 frame()
 assert(other.localScale.x==0 and note.localScale.x==1,'shrink shifted index zero')
 note=other
 OnRetry();assert(note.localScale.x==1)
 frame();assert(note.localScale.x==0)
 OnFinish();assert(note.localScale.x==1 and not callbacks.callback)
end

function verifyClassicPath(geometry,strips,rules)
 Init()
 local function close(a,b) assert(math.abs(a-b)<.001,a..' != '..b) end
 note.anchorMin=vec(.25,0)
 note.offsetMin.y=0;note.offsetMax.y=0
 CS.UnityEngine.Camera.onPreCull(camera)
 close(.125*720+head.anchoredPosition.y,80+23/3)
 close(head.rect.width,180)
 close(head.rect.height,46/3)

 view.ces=true;note.offsetMax.y=travel*.25
 CS.UnityEngine.Camera.onPreCull(camera)
 local h,t=geometry(0,note)
 close(h[1],640);close(h[2],80+23/3)
 close(t[1],640);close(t[2],80+632.5/4-23/3)
 local quads=strips(rules[2],h,t,function(x,y)return x,y end,0)
 assert(#quads==2)
 close(quads[1][1][1],550)
 close(quads[1][2][1],640)
 close(quads[1][1][2],h[2]);close(quads[2][3][2],t[2])
 close(quads[1][1][5],(180-(t[2]-h[2]))/90);close(quads[2][3][5],1)
end
