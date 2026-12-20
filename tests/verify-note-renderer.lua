local function v(x,y,z,w) return {x=x,y=y,z=z,w=w} end
local root={childCount=2,rect={width=1679.506},localScale=v(1,1,1)}
function root:Equals(x) return self==x end
local storage={}
local function sprite(name)
 if not storage[name] then
    local s={name=name,rect={width=16,height=24},textureRect={x=5,y=2,width=8,height=12},texture={},pixelsPerUnit=100}
    function s:GetInstanceID() return self.name end
    storage[name]=s
 end
 return storage[name]
end
local borders={}
local noteType={IsInstanceOfType=function(_,view) return view.cpx~=nil end}
local modes={None=0,StopOnHit=1}
local callbacks={}
function callbacks:AddListener(f) assert(not self.draw);self.draw=f end
function callbacks:RemoveListener(f) assert(self.draw==f);self.draw=nil end
function root:GetComponent() return {onAfterUpdate=callbacks} end
local unity
unity={SpriteRenderer='sr',Screen={width=1280,height=720},SpriteDrawMode={Tiled=2,Sliced=1},
 Vector2=v,Vector3=v,Vector4=v,Bounds=function(point,size) return {center=point,size=size} end,
 SpriteMeshType={FullRect=0},Object={Destroy=function() end},
 Events={UnityAction=function(f) return f end},
 GameObject={Find=function(name)
    if name=='RootPlay/Camera' then return {GetComponent=function() return unity.Camera end} end
    return {transform=root}
 end},
 Sprite={Create=function(tex,rect,pivot,ppu,extrude,mesh,border)
    assert(rect.width==8 and rect.height==12 and ppu==100 and extrude==0)
    borders[#borders+1]=border;return {name='sliced',rect=rect}
 end}}
unity.Camera={CameraCallback=function(f) return f end}
unity.Object.FindObjectOfType=function() return {} end
local rt={GetSprite=function(_,n,strict) assert(strict==false);return sprite(n) end}
local comp={Malody={Play={NoteLayer={}},Scene={Play={Note={PlayNoteKey=noteType,PlayNoteHoldRuntime={HeadType=modes}},
 Skin={SkinRuntime={instance=rt}}}},UI={UISpriteRect='layout'}}}
CS={UnityEngine=unity,Malody=comp.Malody,System={Reflection={BindingFlags={__CastFrom=function() return 52 end}}}}
CS.System.Delegate={Combine=function(_,f) return f end,Remove=function() return nil end}
CS.Malody.Scene.Play.Widget={WidgetKeyTrack3D={}}
typeof=function(x)return x end;xlua={load_assembly=function() end}
local event
Game={Log=function(_,s) error(s) end,Time=function()return 99 end,HitEvent=function()return event end}
local indicator={Play=function() end}
Module={Find=function()return indicator end}
local function typed(obj)
 function obj:GetType() return {GetField=function(_,key) return {GetValue=function(_,o)
    if key=='cpx' then
        local s=o.cpx
        return {headType=s.headType,headRatio=s.headRatio,isHolding=s.isHolding,
                headDeltaY=s.headDeltaY or 0,headY=s.headY or 0}
    end
    return o[key]
 end,SetValue=function(_,o,v)o[key]=v end} end} end
 return obj
end
local function data(ms,hold) return typed({start=typed({offset=ms}),['end']=hold and typed({offset=ms+700}) or nil}) end
local function child(lane,hold)
 local o={anchorMin={x=(lane-1)/6},gameObject={activeInHierarchy=true},view=typed({szw=data(100,hold)})}
 o.view.cpx={headType=3,headRatio=0,isHolding=false};o.view.holdHeadType=3
 o.view.szu=typed({syb=o.view})
 o.head={sprite=sprite('initial')}
 o.body={sprite=sprite('raw-body'),drawMode=0,Equals=root.Equals}
 o.layout={bamz=1,UpdateSpriteSize=function() end}
 function o:GetComponent(k) return k==noteType and self.view end
 function o:Find(n)
    if n=='Head' then return {GetComponent=function() return self.head end} end
    if n=='Body' then return {gameObject={activeInHierarchy=hold},rect={width=100,height=200},
      GetComponent=function(_,k) return k=='sr' and self.body or self.layout end} end
 end
 return o
end
local a,b=child(2,true),child(3,false)
function root:GetChild(i) return i==0 and a or b end
local function judge(o,lane,kind,grade)
 event=typed({bhs=o.view.szu,HitX=function()return lane end,JudgeResult=function()return grade end,
     NoteType=function()return kind end,Time=function()return 99 end,
     Offset=function()return 1 end,NoteTime=function()return 100 end})
 o.view.cex=true
 OnHit()
end
function Verify(strips)
 local function project(x,y) return x,y end
 local function close(a,b) assert(math.abs(a-b)<.00001,string.format('%f != %f',a,b)) end
 local head,tail={10,12,8,6},{13,17,6,8}
 local tiles=strips({3,8,8,2,1},head,tail,project,0)
 local len=math.sqrt(34)
 assert(#tiles==6)
 close(tiles[1][1][1],6);close(tiles[1][1][2],12)
 close(tiles[1][3][2],12+len-5);close(tiles[6][3][2],12+len)
 close(tiles[6][3][5],1)
 -- Tail-anchored scrolling: shifting tail down (or decreasing unclamped tail[5]) scrolls tiles downward.
 local extraA=strips({3,8,8,2,2},{10,12,8,6},{13,17,6,8,3.2},project,0)
 local extraB=strips({3,8,8,2,2},{10,12,8,6},{13,17,6,8,2.7},project,0)
 close(extraA[#extraA][1][2]-extraB[#extraB][1][2],0.5)
 local cropped=strips({3,8,8,2,1},head,{13,15,6,8},project,0)
 close(cropped[1][1][5],(6-math.sqrt(18))/2);close(cropped[1][3][5],1)
 local gaps=strips({3,8,8,2,3},head,tail,project,0)
 assert(#gaps==2);close(gaps[2][1][2],12+len-2)
 local centered=strips({3,100,128,30,30},{100,97,100,100},{100,415,100,50},project,0)
 close(centered[1][1][2],97);close(centered[#centered][3][2],415)
 local single=strips({1,8,12,3,9,false,false},head,tail,project,0)
 assert(#single==3)
 close(single[1][1][2],10.5);close(single[1][3][2],13.5)
 local sliced=strips({2,8,12,3,9,false,true},head,tail,project,0)
 assert(#sliced==3);close(sliced[2][1][5],1);close(sliced[3][3][5],0)
 -- Depth clipping crosses both length and width of the diagonal middle strip.
 local band={11,17}
 local clipped=strips({2,8,12,3,9,false,false},head,tail,function(x,y)
     if y>=band[1] and y<=band[2] then return x,y end
 end,0,band)
 assert(clipped and #clipped>0,'partially visible diagonal slice must survive clipping')
 local hasEdge,hasCut=false,false
 for _,quad in ipairs(clipped) do
  for _,point in ipairs(quad) do
   local y,u=point[2],point[4]
   assert(y>=band[1] and y<=band[2])
   hasEdge=hasEdge or y==band[1] or y==band[2]
   hasCut=hasCut or (u>0 and u<1)
  end
 end
 assert(hasEdge and hasCut,'clip interpolates texture U at the crossed edge')
 local flipped=strips({2,8,12,3,9,true,false},head,tail,project,0,band)
 assert(#flipped==#clipped)
 for i,quad in ipairs(clipped) do
  for j,p in ipairs(quad) do close(flipped[i][j][4],1-p[4]) end
 end
 assert(#strips({2,8,12,3,9,false,false},head,tail,project,0,{90,95})==0)
 assert(strips({3,8,8,2,1},head,tail,function() return nil end,0)==nil)
 Init();Update()
 assert(callbacks.draw and a.view.holdHeadType==3 and a.view.cpx.headType==3,'preserve V player holdHeadType on multi-part holds')
 local alternate=a.head.sprite
 assert(alternate==b.head.sprite and alternate.name~='initial','two simultaneous heads')
 assert(#borders==0,'complete source paths use the projected body renderer')
 b.gameObject.activeInHierarchy=false
 Update();assert(a.head.sprite==alternate,'held chord after paired tap left pool')
 a.view.szw=data(131,true)
 b.gameObject.activeInHierarchy=true; b.view.szw=data(132,false)
 Update()
 assert(a.head.sprite~=alternate and b.head.sprite~=alternate and a.head.sprite~=b.head.sprite,'restore independent single-tap/hold art')
 assert(#borders==0,'pool reuse must leave the projected body texture unmodified')
 judge(b,3,1,2);assert(b.view.cex==true and indicator.Alpha>0,'early indicator and native tap retirement')
 judge(b,6,1,2);assert(b.view.cex==false,'tap with no hide flag must keep scrolling')
 judge(b,3,1,4);assert(b.view.cex==false,'missed tap must not vanish on input')
 -- With no tail time supplied, fall back to the native view lifetime.
 a.view.cpx.isHolding=false
 judge(a,2,2,1);assert(a.view.cex==true,'preserve V Hold_End immediate retirement')
 a.view.cex=false;a.view.cpx.isHolding=true;a.view.cpx.headRatio=.5
 event=typed({bhs=a.view.szu,HitX=function()return 2 end,JudgeResult=function()return 1 end,
     NoteType=function()return 2 end,Time=function()return 99 end,
     Offset=function()return 1 end,NoteTime=function()return 100 end})
 OnHit();assert(a.view.cex==false,'active hold stays visible while headRatio<1')
 -- Stale event with grade==0 (Hold_End without basic judge bits) must be ignored.
 a.view.cex=true
 judge(a,2,2,0);assert(a.view.cex==true,'grade==0 stale Hold_End leaves cex intact')
 a.view.cex=false;a.view.cpx.headRatio=1;callbacks.draw();assert(a.view.cex,'hide collapsed hold at headRatio>=1')
 a.anchorMin.x=4/6;a.view.szw=data(500,true);a.view.cpx={headType=3,headRatio=0,isHolding=false}
 a.view.holdHeadType=3;callbacks.draw();assert(a.view.cpx.headType==3,'preserve player holdHeadType across lanes')
 a.view.cpx.headRatio=1;judge(a,5,2,6);callbacks.draw();assert(a.view.cex,'completed multi-part hold retires cleanly')
 a.anchorMin.x=0;a.view.szw=data(600,true);a.view.holdHeadType=3;a.view.cpx.headType=3
 callbacks.draw();assert(a.view.cpx.headType==0,'single-body branch ignores the hold stop flag')
 judge(a,1,2,1);assert(a.view.cex,'single-body press hides the whole sprite')
 -- A real short hold ends on a key-up while the head is still approaching.
 local time=940
 Game.Time=function()return time end
 a.anchorMin.x=1/6;a.view.szw=data(1000,true)
 a.view.szw.start.Offset=1000
 a.view.szw['end'].Offset=1040
 a.view.cpx={headType=3,headRatio=0,isHolding=true}
 a.view.holdHeadType=3;a.view.cex=false
 callbacks.draw()
 event=typed({bhs=a.view.szu,HitX=function()return 2 end,JudgeResult=function()return 2 end,
    NoteType=function()return 2 end,Time=function()return 940 end,
    Offset=function()return 60 end,NoteTime=function()return 1000 end})
 OnHit()
 time=960;judge(a,2,2,0)
 assert(not a.view.cex,'early release must not erase the approaching cap')
 time=999;callbacks.draw();assert(not a.view.cex,'early cap left before the line')
 time=1000;callbacks.draw();assert(not a.view.cex,'tail truncated when the head crossed the line')
 time=1039;callbacks.draw();assert(not a.view.cex,'tail ended early')
 time=1040;callbacks.draw();assert(a.view.cex,'early hold did not retire on time')

 -- A Turbo release can have a MISS or a valid grade, but both can close
 -- the native view early. The original hold state must stay untouched.
 local function startHold(at,finish)
    a.view.szw=data(at,true)
    a.view.szw.start.Offset=at; a.view.szw['end'].Offset=finish
    a.view.cex=false
    a.view.cpx={headType=3,headRatio=.25,isHolding=true}
    callbacks.draw()
    time=at
    event=typed({bhs=a.view.szu,HitX=function()return 2 end,JudgeResult=function()return 1 end,
       NoteType=function()return 2 end,Time=function()return at end,
       Offset=function()return 0 end,NoteTime=function()return at end})
    OnHit()
 end
 for _,grade in ipairs({4,2,1,0}) do
    startHold(1500,2400)
    time=grade==4 and 1700 or 2320
    a.view.cpx.isHolding=false
    event=typed({bhs=grade==0 and b.view.szu or a.view.szu,
       HitX=function()return grade==0 and 3 or 2 end,JudgeResult=function()return grade end,
       NoteType=function()return 2 end,Time=function()return time end,
       Offset=function()return 2400-time end,NoteTime=function()return 1500 end})
    a.view.cex=true;b.view.cex=true
    OnHit()
    assert(not a.view.cex and b.view.cex,'early release or stale lane')
    assert(not a.view.cpx.isHolding and a.view.cpx.headRatio==.25,'release touched hold state')
    time=2399;callbacks.draw();assert(not a.view.cex,'lost remaining body')
    time=2400;callbacks.draw();assert(a.view.cex,'tail did not clear')
 end
 -- A pool slot reused before the deadline must not inherit this timer.
 startHold(3000,3800)
 time=3180;judge(a,2,2,4);assert(not a.view.cex)
 a.view.szw=data(3800,true);a.view.cex=false
 time=3800;callbacks.draw();assert(not a.view.cex,'cleared next hold')
 startHold(4000,4450)
 time=4190;judge(a,2,2,0);assert(not a.view.cex)
 OnRetry();time=4450;callbacks.draw();assert(not a.view.cex,'retry kept a release timer')
 startHold(5000,5600)
 time=5600;judge(a,2,2,1);assert(a.view.cex,'late or on-time end was delayed')
 OnRetry();Init();OnFinish();assert(not callbacks.draw,'remove the listener')
end
