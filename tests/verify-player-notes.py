"""Run packaged note and touch handlers against real player types and XLua, without a scene."""
import argparse
import ctypes as ct
import runpy
import subprocess
import tempfile
import zipfile
from pathlib import Path

Reader = runpy.run_path(str(Path(__file__).with_name('verify-player-parser.py')))['NativeSkinReader']

def touch_check(script):
    marker = "-- V's Composer creates a TouchAreaUIRect"
    start = script.find(marker)
    if start < 0:
        return None
    part = script[start:script.index('\nend\n', start)+5]
    return """
        local Init,Update,OnRetry,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        local native,u,play=CS,CS.UnityEngine,CS.Malody.Play
        local v,vec4=u.Vector3,u.Vector4
        local typeBase=typeof(play.TouchAreaBase)
        local flags=native.System.Reflection.BindingFlags.__CastFrom
        local matrixField=assert(typeBase:GetField('<bhv>k__BackingField',flags(36)))
        local registry=assert(typeBase:GetField('activeAreasOrdered',flags(24)))
        local onEnable=assert(typeBase:GetMethod('OnEnable',flags(36)))
        local onDisable=assert(typeBase:GetMethod('OnDisable',flags(36)))
        local noFlags=flags(0)
        local empty=native.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
        local modules,objects={},{}
        -- Stub only the scene graph. AddComponent returns an actual player shape.
        local function newObject(name)
            local index=assert(tonumber(name:match('%d+$')))
            local obj={active=false,Equals=function(self) return self.destroyed==true end,
                       transform={SetParent=function() end}}
            function obj:SetActive(active)
                if active~=self.active and self.area then
                    local callback=active and onEnable or onDisable
                    callback:Invoke(self.area,noFlags,nil,nil,nil)
                end
                self.active=active
            end
            function obj:AddComponent(shapeType)
                self.area=empty(shapeType)
                return self.area
            end
            objects[index]=obj
            return obj
        end
        local CS={System=native.System,Malody=native.Malody, UnityEngine={GameObject=newObject,
            Vector2=u.Vector2,Vector3=v,Object={Destroy=function(obj) obj.destroyed=true end}}}
        local Game={Log=function(_,err) error(err) end}
        local Module={}
        function Module:Find(name)
            local i=assert(tonumber(name:match('%d+$')))
            if modules[i] then return modules[i] end
            local original={enabled=true,SortOrder=i+2,behv=i+2,allowSlide=true,penetrate=false,
                            Equals=function() return false end}
            local box={width=200+i*17,height=150+i*19,xMin=-20*i,yMin=-6*i}
            box.center=v(box.xMin+box.width/2,box.yMin+box.height/2,0)
            modules[i]={original=original,transform={rect=box},
                        gameObject={GetComponent=function() return original end}}
            return modules[i]
        end
    """ + part + """
        Init()
        Update()
        assert(next(objects),'no shape components mounted')
        local active=registry:GetValue(nil)
        local count=0
        for index in pairs(modules) do assert(objects[index],'missing touch area '..index) end
        for index,obj in pairs(objects) do
            local area,transform=obj.area,obj.transform
            assert(obj.active and not modules[index].original.enabled)
            assert(active:Contains(area))
            count=count+1
            assert((area.KeyIndex or area.behu)==index-1 and (area.SortOrder or area.behv)==index+2)
            assert(area.allowSlide and not area.penetrate)
            -- LateUpdate normally supplies this world-to-local transform. Use the
            -- position and scale written by the actual exported skin callback.
            local sx,sy=transform.localScale.x,transform.localScale.y
            local x,y=transform.localPosition.x,transform.localPosition.y
            matrixField:SetValue(area,u.Matrix4x4(vec4(1/sx,0,0,0),vec4(0,1/sy,0,0),
                vec4(0,0,1,0),vec4(-x/sx,-y/sy,0,1)))
            local function hit(px,py)
                local yes,pos=area:RayCast(u.Ray(v(x+px*sx,y+py*sy,-10),v(0,0,1)),false,true)
                assert(math.abs(pos.x-px)<1e-6 and math.abs(pos.y-py)<1e-6)
                return yes
            end
            if typeof(play.TouchAreaCircle):IsInstanceOfType(area) then
                assert(hit(.35,.35) and not hit(.36,.36))
            else
                local p=area.vertices
                local cx,cy=(p[0].x+p[1].x+p[2].x)/3,(p[0].y+p[1].y+p[2].y)/3
                assert(hit(cx,cy) and not hit(p[0].x+(p[0].x-cx)*.14,p[0].y+(p[0].y-cy)*.14))
            end
        end
        assert(active.Count==count)
        local beforeRetry={}
        for index,obj in pairs(objects) do beforeRetry[index]=obj end
        OnRetry()
        Update()
        assert(active.Count==count)
        for index,obj in pairs(objects) do
            assert(obj==beforeRetry[index] and obj.active and not obj.destroyed and not modules[index].original.enabled)
        end
        -- An externally destroyed Unity child has already left the native
        -- registry by the time the next retry callback sees it.
        local index,deleted=next(objects)
        deleted:SetActive(false)
        deleted.destroyed=true
        OnRetry()
        Update()
        assert(active.Count==count and objects[index]~=deleted)
        for i,obj in pairs(objects) do
            assert(obj.active and not modules[i].original.enabled)
        end
        OnFinish()
        assert(active.Count==0)
        for index,obj in pairs(objects) do
            assert(modules[index].original.enabled and not obj.active and obj.destroyed)
        end
        local old=objects
        objects={}
        Init()
        Update()
        for index,obj in pairs(old) do
            assert(objects[index]~=obj and objects[index].active and not modules[index].original.enabled)
        end
        OnFinish()
        assert(active.Count==0)
    """

def check_key3_input(execute, reader, script, find_field, set_field):
    start = script.find('-- This V build imports 3K osu!mania')
    if start < 0:
        return False
    part = script[start:script.index('\nend\n',start)+5]
    play_type = reader.find_class(b'Assembly-CSharp',b'Malody.Play',b'PlayInput')
    play = reader.keep(reader.create(play_type))
    reader.call(play,'.ctor')
    enabled = ct.c_bool(True)
    # Gameplay normally opens both gates before the WinRawKey callback.
    for name in (b'btpo',b'tcg'):
        field = find_field(play_type,name)
        assert field,name
        set_field(play,field,ct.byref(enabled))
    handle = reader.hold(play,False)
    try:
        execute(("""
            local Init,OnRetry,OnFinish
            xlua.load_assembly('Assembly-CSharp')
            xlua.load_assembly('Helper')
            local native,unity=CS,CS.UnityEngine
            local handles=CS.System.Runtime.InteropServices.GCHandle
            local input=handles.FromIntPtr(CS.System.IntPtr(INPUT_HANDLE)).Target
            local flags=CS.System.Reflection.BindingFlags.__CastFrom
            local t=input:GetType()
            local noFlags,all=flags(0),flags(52)
            local keyType=typeof(CS.UnityRawInput.Runtime.RawKey)
            local fields={}
            for _,key in ipairs({'bzs','tbr','btpm','tcf'}) do
                fields[key]=assert(t:GetField(key,all),key)
            end
            local dispatch=assert(t:GetMethod('yhm',all))
            local function get(name)
                return assert(t:GetMethod(name,all)):Invoke(input,noFlags,nil,nil,nil)
            end
            local function raw(key,down)
                local args=native.System.Array.CreateInstance(typeof(native.System.Object),2)
                args[0],args[1]=key,down
                dispatch:Invoke(input,noFlags,nil,args,nil)
            end
            -- A headless MonoBehaviour cannot have a Unity scene handle.
            local CS={System=native.System,Malody=native.Malody,UnityEngine={
                KeyCode=unity.KeyCode,Object={FindObjectOfType=function() return input end}}}
            local Game={Log=function(_,message) error(message) end}
        """ + part.replace('not input:Equals(nil)','input~=nil',1) + """
            local original=get('get_KeyBinding').keyCodes
            local count=get('get_KeyCount')
            local keys={102,32,106}
            local function verifyStates(pressed)
                local lanes=fields.bzs:GetValue(input)
                local keyCodes=fields.tbr:GetValue(input)
                for i=0,2 do
                    assert(lanes[i]==(pressed==i) and keyCodes[keys[i+1]]==(pressed==i))
                end
            end
            local function verifyInput()
                assert(get('get_KeyCount')==3)
                local configured=get('get_KeyBinding')
                verifyStates()
                for lane=0,2 do
                    local key=configured:RawKeyAt(lane)
                    assert(native.System.Convert.ToInt32(configured:KeyCodeAt(lane))==keys[lane+1])
                    raw(key,true)
                    assert(fields.btpm:GetValue(input))
                    verifyStates(lane)
                    raw(key,true)
                    verifyStates(lane)
                    raw(key,false)
                    verifyStates()
                end
                raw(native.System.Enum.ToObject(keyType,65),true)
                verifyStates()
                assert(not fields.tcf:GetValue(input))
            end
            Init()
            verifyInput()
            OnRetry()
            verifyInput()
            OnFinish()
            assert(get('get_KeyCount')==count and get('get_KeyBinding').keyCodes==original)
            assert(fields.bzs:GetValue(input).Length>=count)
        """).replace('INPUT_HANDLE',str(handle)))
    finally:
        reader.release(handle)
    return True


def check_musicbar(execute, exe, workspace):
    fixture = workspace/'musicbar.msz'
    png = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['png']()
    with zipfile.ZipFile(fixture,'w') as z:
        for file in ('note.png','g-white.png','play-start.png','play-end.png','play-seek.png'):
            z.writestr(file,png)
        z.writestr('script-key-4K.mui',
                   'note-[1-4]\n  tex=note.png\n  pos=100$100,720\n  pos2=100$100,90\n'
                   'musicbar\n  count=4\n  size=400,40\n  pos=10,10\n')
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'musicbar - 4K.msp') as z:
        script = z.read('key-skin.lua').decode('utf-8')
    start = script.index('-- The legacy musicbar displays chart density')
    part = script[start:script.index('\nend\n',start)+5]
    execute("""
        local Init,Update,OnHit,OnRetry,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        xlua.load_assembly('UnityEngine.UIModule')
        xlua.load_assembly('UnityEngine.UI')
        local native,u,play=CS,CS.UnityEngine,CS.Malody.Play
        local empty=CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local function field(t,k)
            while t do
                local f=t:GetField(k,flags)
                if f then return f end
                t=t.BaseType
            end
            error(k)
        end
        local layer=empty(typeof(play.NoteLayer))
        local notes=field(layer:GetType(),'bsrb')
        local carrierType=notes.FieldType:GetGenericArguments()[0]
        local data=field(carrierType,'syd')
        local start,finish=field(data.FieldType,'start'),field(data.FieldType,'end')
        local stampType=start.FieldType
        local setOffset=stampType:GetMethod('set_Offset',flags)
        local assembly=typeof(CS.System.Action).Assembly
        local action=assembly:GetType('System.Action`1'):MakeGenericType(typeof(CS.System.Double))
        local listType=assembly:GetType('System.Collections.Generic.List`1'):MakeGenericType(carrierType)
        local list=CS.System.Activator.CreateInstance(listType)
        local function stamp(ms)
            local value=empty(stampType)
            local set=CS.System.Delegate.CreateDelegate(action,value,setOffset)
            set(ms)
            return value
        end
        local function add(head,tail)
            local note=empty(data.FieldType)
            start:SetValue(note,stamp(head))
            if tail then finish:SetValue(note,stamp(tail)) end
            local carrier=empty(carrierType)
            data:SetValue(carrier,note)
            list:Add(carrier)
        end
        add(0)
        add(90)
        add(150,350)
        add(210)
        add(380,580)
        notes:SetValue(layer,list)

        -- Only scene creation, asset loading, clock and hit events need stubs.
        local objects,sprites={},{}
        local function object(name)
            local obj={active=true,layer=2}
            local tr={gameObject=obj,Equals=function() return false end}
            obj.transform=tr
            function tr:SetParent(parent) self.parent=parent end
            function tr:SetAsLastSibling() self.front=true end
            function obj:SetActive(active) self.active=active end
            function obj:AddComponent(t)
                if t==typeof(u.UI.Image) then
                    self.image={rectTransform=tr}
                    return self.image
                end
                assert(t==typeof(u.CanvasGroup))
                self.group={}
                return self.group
            end
            objects[name]=obj
            return obj
        end
        local factory=setmetatable({Find=function(name)
            assert(name:match('/Notes$'))
            return {GetComponent=function(_,t) assert(t==typeof(play.NoteLayer));return layer end}
        end},{__call=function(_,name) return object(name) end})
        local host=object('host')
        local module={Alpha=80,image={rectTransform=host.transform}}
        local Module={Find=function(_,name) assert(name=='musicbar');return module end}
        local time,event=0,nil
        local Game={Time=function() return time end,HitEvent=function() return event end,
                    Log=function(_,msg) error(msg) end}
        local runtime={GetSprite=function(_,name) sprites[#sprites+1]=name;return {} end}
        local CS={System=native.System,
                  UnityEngine={GameObject=factory,RectTransform=u.RectTransform,CanvasGroup=u.CanvasGroup,
                               Vector2=u.Vector2,Color=u.Color,UI=u.UI,
                               Object={Destroy=function(obj) obj.destroyed=true end}},
                  Malody={Play=play,Scene={Play={Skin={SkinRuntime={instance=runtime}}}}}}
    """ + part + """
        local function close(x,y)
            assert(math.abs(x-y)<2e-6,tostring(x)..' ~= '..tostring(y))
        end
        local function hit(ms,grade,noteType,lane)
            event={NoteTime=function() return ms end,JudgeResult=function() return grade end,
                   NoteType=function() return noteType end,HitX=function() return lane end}
            OnHit()
        end
        Init()
        Update()
        local bar=objects['4.x musicbar']
        local cursor=objects.cursor.transform
        assert(bar.transform.parent==host.transform and #sprites==4 and cursor.front)
        local b0,b1,b2=objects['bin 0'],objects['bin 1'],objects['bin 2']
        assert(b0 and b1 and b2 and not objects['bin 3'])
        for i,bin in ipairs({b0,b1,b2}) do
            close(bin.transform.anchorMax.y-bin.transform.anchorMin.y,i==3 and .06 or .12)
            close(bin.image.color.r,.4)
        end
        hit(0,2,1,1)
        close(b0.image.color.r,.96)
        hit(150,3,2,2)
        close(b1.image.color.g,.733)
        hit(150,4,2,2)
        close(b1.image.color.g,.733)
        hit(380,1,2,4)
        close(b2.image.color.r,.937)
        time=290
        module.Alpha=60
        Update()
        close(cursor.anchorMin.x,.11+.78*.99/2)
        close(bar.group.alpha,.6)
        OnRetry()
        for _,bin in ipairs({b0,b1,b2}) do close(bin.image.color.r,.4) end
        close(cursor.anchorMin.x,.11)
        hit(150,1,2,2)
        close(b1.image.color.r,.937)
        OnFinish()
        assert(bar.destroyed and not bar.active)
    """)
    print('Native MusicBar chart timing, density, grades, cursor, and lifecycle passed.')


def check_gauges(execute, exe, workspace):
    fixture = workspace/'gauges.msz'
    png = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['png']()
    with zipfile.ZipFile(fixture,'w') as z:
        for file in ('note.png','gauge-0.png','gauge-1.png'):
            z.writestr(file,png)
        z.writestr('script-key-4K.mui','''note-[1-4]
  tex=note.png
  pos=100$100,720
  pos2=100$100,90
hp-1
  type=0
  tex=note.png
  size=200,20
hp-2
  type=1
  frame=gauge/0-1
  count=4
  size=200,20
progress
  type=0
  tex=note.png
  size=200,20
''')
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'gauges - 4K.msp') as z:
        script = z.read('key-skin.lua').decode('utf-8')
    start = script.index('-- The 4.x gauge starts with current HP')
    part = script[start:script.index('\nend\n',start)+5]
    execute("""
        local Init,Update,OnRetry
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        local native=CS
        local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime()
        local trigger=CS.Malody.Composer.SkinModuleTrigger
        local hp=runtime:WatchForDouble(trigger.HP)
        local progressTarget=runtime:WatchForDouble(trigger.Progress)
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local method=assert(hp:GetType():GetMethod('set_Value',flags))
        local assembly=typeof(CS.System.Action).Assembly
        local action=assembly:GetType('System.Action`1'):MakeGenericType(typeof(CS.System.Double))
        local setHP=CS.System.Delegate.CreateDelegate(action,hp,method)
        local setProgress=CS.System.Delegate.CreateDelegate(action,progressTarget,method)
        local CS={Malody={Composer=native.Malody.Composer,
            Scene={Play={Skin={SkinRuntime={instance=runtime}}}}}}
        local mods={}
        local Module={}
        function Module:Find(name)
            if not mods[name] then
                -- Value follows the rendered image, just as SkinRuntimeFill.get_Value does.
                mods[name]=setmetatable({image={fillAmount=.01}, Alpha=75, X=0,Y=0,
                    Rotate=0,ScaleX=1,ScaleY=1,Width=20,Height=2},
                    {__index=function(m,key)
                        assert(key=='Value' or key=='transform',key)
                        if key=='Value' then return math.floor(m.image.fillAmount*100) end
                    end})
            end
            return mods[name]
        end
        local now=0
        local Game={Time=function() return now end,Log=function(_,err) error(err) end}
    """ + part + """
        local function near(x,y)
            assert(math.abs(x-y)<1e-6,tostring(x)..' ~= '..tostring(y))
        end
        Init()
        local fill=mods['hp-1'].image
        local progress=mods.progress.image
        Update()
        near(fill.fillAmount,.01) -- native observer has not published yet
        setHP(76.125)
        setProgress(40.25)
        Update()
        near(fill.fillAmount,.76125)
        near(progress.fillAmount,0)
        assert(mods['kb.dot.hp-2.on1'].Alpha==0 and mods['kb.dot.hp-2.on2'].Alpha==75)
        setHP(17.125)
        now=500
        Update()
        near(fill.fillAmount,.56125)
        near(progress.fillAmount,.2)
        now=1250
        Update()
        near(fill.fillAmount,.26125)
        near(progress.fillAmount,.4025)
        now=1500
        Update()
        near(fill.fillAmount,.17125)
        near(hp.Value,17.125) -- the target did not change when rendered fill changed
        assert(mods['kb.dot.hp-2.on4'].Alpha==0)
        setHP(90.125)
        setProgress(0)
        now=0
        OnRetry()
        Update()
        near(fill.fillAmount,.90125)
        near(progress.fillAmount,.4025)
        now=500
        Update()
        near(progress.fillAmount,.2025)
    """)
    print('Native HP and progress watchers drive independent sliding fill and dot gauges.')


def check_scores(execute, exe, workspace):
    fixture = workspace/'scores.msz'
    helpers = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
    png, message = helpers['png'](), helpers['message']
    with zipfile.ZipFile(fixture,'w') as z:
        for i in range(12):
            z.writestr(f'digit-{i}.png',png)
        z.writestr('script-key-4K.mui','''@unit 720
score-score
  frame=digit/0-11
  fsize=13.9
  interval=210
score-combo
  frame=digit/0-11
  interval=20
score-maxcombo
  frame=digit/0-11
score-acc
  frame=digit/0-11
  interval=20
''')
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'scores - 4K.msp') as z:
        script = z.read('key-skin.lua').decode('utf-8')
        modules = {}
        for raw in message(z.read('info.asm'))[3]:
            module = message(raw)
            name = message(module[3][0])[3][0].decode()
            modules[name] = module
        for name, initial in [('score-score',b'0'),('score-combo',b'0'),
                              ('score-maxcombo',b'0'),('score-acc',b'0.00%')]:
            number = message(modules[name][10][0])
            assert number[2] == [initial], name
            if name == 'score-score':
                assert abs(number[3][0]*7.2-13)<1e-5
    start = script.index('-- 4.3.7 score numbers advance')
    part = script[start:script.index('\nend\n',start)+5]
    assert 'CS.UnityEngine.Time.deltaTime' in part
    part = part.replace('CS.UnityEngine.Time.deltaTime','frameSeconds')
    execute("""
        local Init,Update,OnRetry,OnHit,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        local skin=CS.Malody.Scene.Play.Skin
        local trigger=CS.Malody.Composer.SkinModuleTrigger
        local runtime=skin.SkinRuntime()
        local emitter=skin.TriggerSource()
        skin.SkinRuntime.instance=runtime
        local mods={}
        local Module={Find=function(_,name)
            local scale=name=='score-combo' and 0.8 or 1
            mods[name]=mods[name] or {ScaleX=scale,ScaleY=scale}
            return mods[name]
        end}
        local now,frameSeconds,grade=0,0,1
        local Game={Log=function(_,err) error(err) end,Time=function() return now end,
                    HitEvent=function() return {JudgeResult=function() return grade end} end}
        local function publish(score,combo,maxcombo,acc)
            local update=CS.Malody.Play.cbq.ScoreUpdate()
            update.score,update.combo,update.maxcombo,update.acc=score,combo,maxcombo,acc
            emitter:OnUpdateScore(update)
        end
        local function tick(ms)
            now,frameSeconds=now+ms,ms/1000
            Update()
        end
        local function shown(name,value)
            assert(mods[name].Text==value, name..': '..tostring(mods[name].Text)..' ~= '..value)
        end
        local function scaled(name,x,y)
            local mod=mods[name]
            assert(math.abs(mod.ScaleX-x)<1e-6 and math.abs(mod.ScaleY-y)<1e-6,
                   name..': scale '..tostring(mod.ScaleX)..', '..tostring(mod.ScaleY)..' ~= '..x..', '..y)
        end
    """ + part + """
        Init()
        publish(0,0,0,100)
        tick(43)
        shown('score-score','0')
        shown('score-combo','0')
        shown('score-maxcombo','0')
        shown('score-acc','0.00%')

        publish(1000,20,30,96.75)
        OnHit()
        tick(41)
        shown('score-score','0')
        tick(1)
        shown('score-score','0')
        tick(1)
        shown('score-score','200')
        shown('score-combo','20')
        shown('score-maxcombo','30')
        shown('score-acc','96.75%')
        for _,target in ipairs({'400','600','800','1000'}) do
            tick(43)
            shown('score-score',target)
        end
        assert(runtime:WatchForInt(trigger.Score).Value==1000)
        assert(runtime:WatchForInt(trigger.Combo).Value==20)
        assert(runtime:WatchForInt(trigger.MaxCombo).Value==30)
        assert(runtime:WatchForDouble(trigger.Acc).Value==96.75)

        publish(1100,0,30,89.5)
        grade=4
        OnHit()
        tick(43)
        shown('score-combo','0')
        shown('score-maxcombo','30')
        shown('score-acc','89.50%')
        now=0
        OnRetry()
        tick(43)
        shown('score-score','0')
        shown('score-combo','0')
        shown('score-maxcombo','0')
        shown('score-acc','0.00%')
        publish(0,0,0,100)
        tick(43)
        shown('score-acc','0.00%')
        grade=1
        OnHit()
        publish(500,3,3,100)
        tick(43)
        shown('score-score','100')
        shown('score-combo','3')
        shown('score-maxcombo','3')
        shown('score-acc','100.00%')

        tick(160)
        scaled('score-combo',0.8,0.8)
        publish(600,4,4,99)
        tick(0)
        scaled('score-combo',0.8*1.1,0.8)
        scaled('score-score',1,1)
        scaled('score-maxcombo',1,1)
        scaled('score-acc',1,1)
        tick(80)
        local live=0.8*(1.1+1)/2
        scaled('score-combo',live,0.8)
        publish(700,4,4,97)
        OnHit()
        tick(0)
        scaled('score-combo',live,0.8)
        publish(800,5,5,96)
        OnHit()
        tick(0)
        scaled('score-combo',0.8*1.1,0.8)
        tick(160)
        scaled('score-combo',0.8,0.8)
        publish(900,0,5,95)
        tick(0)
        scaled('score-combo',0.8*1.1,0.8)
        OnRetry()
        scaled('score-combo',0.8,0.8)
        skin.SkinRuntime.instance=nil
    """)
    print('Native ScoreUpdate drives score, combo, max combo and accuracy, including combo pulses.')


def check_key_sprites(execute, exe, workspace):
    fixture = workspace/'keys.msz'
    helpers = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
    png, message = helpers['png'], helpers['message']
    with zipfile.ZipFile(fixture,'w') as z:
        z.writestr('idle.png',png(width=40,height=20))
        z.writestr('down.png',png(b'\x10\x80\xc0\xff',width=60,height=30))
        z.writestr('script-key-4K.mui','''@unit 720
key-[1-4]
  tex=idle.png
  tex2=down.png
  size=80,40
  anchor=8,4
  pos=180$160,90
''')
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'keys - 4K.msp') as z:
        layout = message(z.read('info.asm'))
        assert 13 in layout[2][0]
        modules = [message(raw) for raw in layout[3]]
        names = [message(m[3][0])[3][0].decode() for m in modules]
        assert sorted(names) == ['key-1','key-2','key-3','key-4']
        for module in modules:
            assert module[2] == [5000] and 5 not in module
            assert message(module[7][0])[1][0].decode() in z.namelist()
        script = z.read('key-skin.lua').decode('utf-8')
    start = script.index('-- 4.3.7 swaps the frame of the key')
    part = script[start:script.index('\nend\n',start)+5]
    execute("""
        local Init,OnInput,OnRetry,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        xlua.load_assembly('UnityEngine.CoreModule')
        local native,u,play=CS,CS.UnityEngine,CS.Malody.Play
        local skin=CS.Malody.Scene.Play.Skin
        local indexed=skin.Mode.SkinModeHandlerKey()
        local event=skin.bgk()
        local modules,idle,down={},{},{}
        local function equal()
            return false
        end
        local function module(name)
            local m=modules[name]
            if not m then
                m={Width=80,Height=40,image={sprite=idle},Equals=equal,
                   transform={anchorMin=u.Vector2(.2,.3),anchorMax=u.Vector2(.4,.5)}}
                modules[name]=m
            end
            return m
        end
        local mockRuntime={GetSprite=function(_,name,required)
            assert(name:match('^down_') and not required,name)
            return down
        end}
        local CS={UnityEngine=u,Malody={Scene={Play={Skin={SkinRuntime={instance=mockRuntime}}}}}}
        local Game={InputEvent=function()return event end,Log=function(_,err)error(err)end}
        local Module={Find=function(_,name)return module(name)end}
        local function press(lane,isDown)
            assert(indexed:ConvertInputEvent(event,lane-1,isDown,456))
            assert(event:HitX()==lane and event:Type()==(isDown and 1 or 3))
            OnInput()
        end
        local function check(lane,pressed)
            local m=module('key-'..lane)
            local dx=pressed and -.00625 or 0
            local dy=pressed and -4/720 or 0
            assert(m.image.sprite==(pressed and down or idle),lane)
            assert(math.abs(m.Width-(pressed and 120 or 80))<1e-6 and
                   math.abs(m.Height-(pressed and 60 or 40))<1e-6,
                   lane..': '..m.Width..' x '..m.Height)
            assert(math.abs(m.transform.anchorMin.x-(.2+dx))<1e-6)
            assert(math.abs(m.transform.anchorMin.y-(.3+dy))<1e-6)
            assert(math.abs(m.transform.anchorMax.x-(.4+dx))<1e-6)
            assert(math.abs(m.transform.anchorMax.y-(.5+dy))<1e-6)
        end
    """ + part + """
        Init()
        press(1,true)
        press(1,true)
        check(1,true)
        check(2,false)
        press(2,true)
        press(1,false)
        press(1,false)
        check(1,false)
        check(2,true)
        OnRetry()
        check(2,false)
        press(3,true)
        press(4,true)
        OnFinish()
        check(3,false)
        check(4,false)

        -- Use the camera-independent part of PlayInput's real touch route.
        Init()
        local flags=native.System.Reflection.BindingFlags.__CastFrom
        local empty=native.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
        local input=play.PlayInput()
        local ty=input:GetType()
        local matrix=assert(typeof(play.TouchAreaBase):GetField('<bhv>k__BackingField',flags(36)))
        local areas=assert(ty:GetField('tcb',flags(36))):GetValue(input)
        local route=assert(ty:GetMethod('bwd',flags(36)))
        for lane=1,2 do
            local circle=empty(typeof(play.TouchAreaCircle))
            circle.KeyIndex=lane-1
            circle.allowSlide=true
            circle.penetrate=false
            circle.radius=.45
            local vec=u.Vector4
            matrix:SetValue(circle,u.Matrix4x4(vec(1,0,0,0),vec(0,1,0,0),
                vec(0,0,1,0),vec(1-lane,0,0,1)))
            areas:Add(circle)
        end
        local fingers=play.PlayInput.buz(10)
        local finger=fingers:GetFinger(0,play.PlayInput.FingerPhase.Down)
        local arg=native.System.Array.CreateInstance(typeof(native.System.Object),3)
        arg[0]=finger
        local bits=native.Malody.Utils.Algorithm.BitStates
        local function routeAt(x,expected)
            finger.bzk=u.Ray(u.Vector3(x,0,-1),u.Vector3(0,0,1))
            arg[1],arg[2]=bits(),bits()
            route:Invoke(input,flags(0),nil,arg,nil)
            assert(arg[1].state==expected and arg[2].state==0,'unexpected touch route')
        end
        routeAt(0,1)
        press(1,true)
        routeAt(1,2)
        press(1,false)
        press(2,true)
        check(1,false)
        check(2,true)
        routeAt(3,0)
        press(2,false)
        check(2,false)

        local baseType=typeof(play.TouchAreaBase)
        local registry=assert(baseType:GetField('activeAreasOrdered',flags(24))):GetValue(nil)
        local enable=assert(baseType:GetMethod('OnEnable',flags(36)))
        local disable=assert(baseType:GetMethod('OnDisable',flags(36)))
        areas:Clear()
        local registered={}
        for _,row in ipairs({{2,5},{0,5},{3,2},{1,5}}) do
            local hit=empty(typeof(play.TouchAreaCircle))
            hit.KeyIndex,hit.SortOrder,hit.allowSlide=row[1],row[2],true
            hit.radius=10
            matrix:SetValue(hit,u.Matrix4x4.identity)
            enable:Invoke(hit,flags(0),nil,nil,nil)
            registered[#registered+1]=hit
        end
        for i,lane in ipairs({3,0,1,2}) do
            assert(registry[i-1].KeyIndex==lane)
            areas:Add(registry[i-1])
        end
        routeAt(0,8)
        areas[0].penetrate=true
        routeAt(0,9)
        areas[1].penetrate=true
        routeAt(0,11)
        for _,hit in ipairs(registered) do disable:Invoke(hit,flags(0),nil,nil,nil) end
        assert(registry.Count==0)
        OnFinish()
    """)
    print('Native Key events, first-hit touch order and key frame geometry passed.')


def check_mixed_touch(execute, exe, workspace):
    fixture=workspace/'mixed-priority.msz'
    png=runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['png']()
    with zipfile.ZipFile(fixture,'w') as z:
        z.writestr('script-key-4K.mui','''@unit 720
_backdrop
  tex=texture.png
touch
  type=10
  array=1,0,0,100,100
  array2=2,50,50,50,0
  array3=3,0,0,100,0,50,100
  array4=1,60,0,100,100
''')
        z.writestr('texture.png',png)
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'mixed-priority - 4K.msp') as z:
        script=z.read('key-skin.lua').decode('utf-8')
    start=script.index('-- For a new touch, give the earliest eligible lane')
    part=script[start:script.index('\nend\n',start)+5]
    harness=Path(__file__).with_name('verify-mixed-touch.lua').read_text(encoding='utf-8')
    execute(harness.replace('-- PACKAGE_HANDLERS',part))
    print('Mixed touch scheduled priority passed V native RayCast, note state and retry checks.')


def check_judgment_rates(execute, exe, workspace):
    fixture=workspace/'judgment-rates.msz'
    png=runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['png']()
    rows='\n'.join(f'judge-{lane}\n  type=3\n  interval={interval}\n  frame=grade/0-1\n'
                   '  frame2=grade/0-1\n  frame3=grade/0-1\n  frame4=grade/0-1'
                   for lane,interval in ((1,16),(2,15)))
    with zipfile.ZipFile(fixture,'w') as z:
        z.writestr('script-key-4K.mui',rows)
        for i in range(2):
            z.writestr(f'grade-{i}.png',png)
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'judgment-rates - 4K.msp') as z:
        script=z.read('key-skin.lua').decode('utf-8')
    start=script.index('-- V rewinds each native judgment')
    part=script[start:script.index('\nend\n',start)+5]
    execute("""
        local Init,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        local skin=CS.Malody.Scene.Play.Skin
        local runtime=skin.SkinRuntime()
        skin.SkinRuntime.instance=runtime
        local watcher=runtime:WatchForInt(CS.Malody.Composer.SkinModuleTrigger.Judge)
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local frameField=typeof(skin.Module.SkinRuntimeMultiFrame):GetField('framePlayer',flags)
        local empty=CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
        local Module,wrapped,players,plays={},{},{},{}
        for i=1,2 do
            players[i]=empty(frameField.FieldType)
            local object,index=players[i],i
            plays[index]=0
            wrapped[i]=setmetatable({
                Play=function() plays[index]=plays[index]+1 end
            },{__index=function(_,key)return object[key]end,
               __newindex=function(_,key,value)object[key]=value end})
        end
        -- The real frame component exposes the FPS fields. Play needs the
        -- live Unity clock, so observe its calls while that dependency is stubbed.
        local field={GetValue=function(_,m)return wrapped[m.index]end}
        local typ={GetField=function(_,n)assert(n=='framePlayer');return field end}
        function Module:Find(name)
            return {index=assert(tonumber(name:match('%d+$'))),GetType=function()return typ end}
        end
        local Game={Log=function(_,err) error(err) end}
        local function grade(value)
            local lane=watcher.Carrier.syf+1
            players[lane].FPS=lane==1 and 62 or 67
            players[lane].IsPlaying=true
        end
        -- Native MultiFrame.Load binds its integer-FPS callback before
        -- the skin callback setup can look up that module.
        local nativeCallback=watcher:Bind(grade,false)
        local emitter=skin.TriggerSource()
        local carrier=empty(typeof(CS.Malody.Play.ChartPlayer.blk))
        local function hit(lane,timing)
            carrier.syf=lane-1
            local update=CS.Malody.Play.cbq.ScoreUpdate()
            update.noteCarrier,update.timing=carrier,timing
            emitter:OnUpdateScore(update)
        end
    """ + part + """
        Init()
        hit(1,CS.Malody.Play.HitTiming.Cool)
        assert(watcher.Value==2 and plays[1]==1 and plays[2]==0)
        assert(players[1].FPS==62.5)
        hit(1,CS.Malody.Play.HitTiming.Cool)
        assert(watcher.Value==2 and plays[1]==2 and plays[2]==0)
        assert(players[1].FPS==62.5)
        hit(2,CS.Malody.Play.HitTiming.Cool)
        assert(plays[1]==2 and plays[2]==1)
        assert(math.abs(players[2].FPS-1000/15)<.0001)
        Init()
        hit(2,CS.Malody.Play.HitTiming.Best)
        assert(plays[1]==2 and plays[2]==2)
        OnFinish()
        hit(2,CS.Malody.Play.HitTiming.Cool)
        assert(plays[2]==2 and players[2].FPS==67)
        nativeCallback:Dispose()
        skin.SkinRuntime.instance=nil
    """)
    print('Native repeated and per-lane judgment watcher dispatch preserves fractional animation rates.')


def check_hit_effects(execute, exe, workspace):
    fixture=workspace/'hit-effects.msz'
    png=runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['png']()
    with zipfile.ZipFile(fixture,'w') as z:
        z.writestr('script-key-4K.mui','''@unit 720
hit-1
  frame=hit/0-1
  frame2=hit/2-3
  frame3=hit/4-5
  interval=16
  size=20,20
  opacity=64
''')
        for i in range(6):
            z.writestr(f'hit-{i}.png',png)
    subprocess.run([str(exe),'--convert','--out',str(workspace),str(fixture)],
                   check=True,capture_output=True,timeout=60)
    with zipfile.ZipFile(workspace/'hit-effects - 4K.msp') as z:
        script=z.read('key-skin.lua').decode('utf-8')
    start=script.index('-- Drive one legacy hit effect per lane.')
    part=script[start:script.index('\nend\n',start)+5]
    execute("""
        local Init,Update,OnInput,OnRetry,OnFinish
        xlua.load_assembly('Assembly-CSharp')
        xlua.load_assembly('Helper')
        local skin,play,chart=CS.Malody.Scene.Play.Skin,CS.Malody.Play,CS.Malody.Chart
        local flags=CS.System.Reflection.BindingFlags.__CastFrom(52)
        local empty=CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
        local runtime=skin.SkinRuntime()
        skin.SkinRuntime.instance=runtime
        local source=skin.TriggerSourceKey()
        assert(source:GetType():GetField('uje',flags)):SetValue(source,runtime)
        local handler=skin.Mode.SkinModeHandlerKey()
        local input=skin.bgk()
        local timing,result=play.HitTiming,play.JudgeLogicBase.NoteHitResult
        local noteClass=typeof(chart.iqy.NoteKey)
        local start,finish=assert(noteClass:GetField('start',flags)),assert(noteClass:GetField('end',flags))
        local kind=assert(noteClass:GetField('noteType',flags))
        local function note(head,tail)
            local carrier=empty(typeof(play.ChartPlayer.blk))
            local key=empty(noteClass)
            local startTime=empty(start.FieldType)
            startTime.Offset=head
            start:SetValue(key,startTime)
            if tail then
                local endTime=empty(finish.FieldType)
                endTime.Offset=tail
                finish:SetValue(key,endTime)
                kind:SetValue(key,CS.System.Enum.ToObject(kind.FieldType,1))
            end
            carrier.syd,carrier.syh=key,play.bnd()
            carrier.syf=0
            return carrier
        end
        local mods={}
        local Module={}
        function Module:Find(name)
            if not mods[name] then
                local m={Alpha=100,rewinds=0,stops=0}
                function m:Play() self.rewinds=self.rewinds+1;self.IsPlaying=true;self.Alpha=100 end
                function m:Stop() self.stops=self.stops+1;self.IsPlaying=false;self.Alpha=0 end
                mods[name]=m
            end
            return mods[name]
        end
        local now=0
        local Game={Time=function()return now end,InputEvent=function()return input end,
                    Log=function(_,err)error(err)end}
        local function playEvent(carrier,at,hitTiming,hitResult,state)
            now=at
            carrier.syh.bjh,carrier.syh.tps=hitTiming,state
            source:OnHitNote(carrier,hitResult,carrier.syf,now,hitTiming)
        end
        local function press(down)
            assert(handler:ConvertInputEvent(input,0,down,now))
            OnInput()
        end
    """ + part + """
        Init()
        local tap,hold,tail=mods['hit-1 frame'],mods['hit-1 frame2'],mods['hit-1 frame3']
        local one,two=note(100),note(200,600)
        assert(tap.Alpha==0 and hold.Alpha==0 and tail.Alpha==0)
        press(true)
        playEvent(one,100,timing.Cool,result.Hit,play.HitState.Hit)
        assert(tap.rewinds==1 and hold.rewinds==0 and tail.rewinds==0)
        assert(tap.Alpha==64)
        local missed=note(150,180)
        playEvent(missed,150,timing.Hold_Start,result.Hit,play.HitState.NotHit)
        assert(hold.rewinds==0)
        local validHead=CS.System.Enum.ToObject(typeof(timing),8388612) -- Hold_Start | Cool
        playEvent(two,200,validHead,result.Hit,play.HitState.NotHit)
        assert(hold.rewinds==1 and hold.Alpha==64 and tap.Alpha==0)
        playEvent(two,250,timing.Hold_Continue,result.Hold,play.HitState.Holding)
        assert(hold.rewinds==1)
        press(false)
        assert(tail.rewinds==1 and hold.Alpha==0)
        playEvent(two,300,timing.Hold_Continue,result.Hold,play.HitState.Holding)
        assert(hold.rewinds==1 and tail.rewinds==1)
        press(true)
        playEvent(two,400,timing.Hold_Continue,result.Hold,play.HitState.Holding)
        assert(hold.rewinds==2 and hold.Alpha==64 and tail.Alpha==0)
        playEvent(two,600,timing.Hold_End,result.Release,play.HitState.HoldCompleted)
        assert(tail.rewinds==2 and hold.Alpha==0)
        playEvent(two,600,timing.Hold_End,result.Release,play.HitState.HoldCompleted)
        press(false)
        Update()
        assert(tail.rewinds==2)

        OnRetry()
        assert(not tail.IsPlaying and tail.Alpha==0)
        local third=note(700,900)
        now=700
        press(true)
        playEvent(third,700,validHead,result.Hit,play.HitState.Holding)
        assert(hold.rewinds==3)
        OnRetry()
        assert(not hold.IsPlaying and hold.Alpha==0)
        now=900
        Update()
        assert(tail.rewinds==2)
        OnFinish()
        skin.SkinRuntime.instance=nil
    """)
    print('Native Key note events drive one hit effect per lane, deduplicated tails and retry cleanup.')


def run(game, packages, musicbar_exe=None, gauge_exe=None, score_exe=None, key_sprites_exe=None,
        judgment_rates_exe=None, hit_effects_exe=None, mixed_touch_exe=None):
    # The player's native P/Invoke resolver looks for an already loaded xlua.dll.
    plugin = ct.WinDLL(str(game/'Malody V_Data/Plugins/x86_64/xlua.dll'))
    with tempfile.TemporaryDirectory() as scratch:
        reader = Reader(game, Path(scratch))
        find_field = reader.library.il2cpp_class_get_field_from_name
        find_field.argtypes, find_field.restype = [ct.c_void_p,ct.c_char_p],ct.c_void_p
        set_field = reader.library.il2cpp_field_set_value
        set_field.argtypes, set_field.restype = [ct.c_void_p,ct.c_void_p,ct.c_void_p],None
        hit_class = reader.find_class(b'Assembly-CSharp', b'Malody.Scene.Play.Skin', b'bgj')
        hit_object = reader.keep(reader.create(hit_class))
        for key, value in ((b'bbft',1), (b'ebk',1), (b'ebl',2)):
            f = find_field(hit_class,key)
            assert f, key
            set_field(hit_object,f,ct.byref(ct.c_int32(value)))
        klass = reader.find_class(b'Xlua.Core', b'XLua', b'LuaEnv')
        env = reader.keep(reader.create(klass))
        reader.call(env, '.ctor')
        ptr = ct.c_void_p
        def api(name, result, *args):
            fn = getattr(reader.library, 'il2cpp_'+name)
            fn.restype, fn.argtypes = result, list(args)
            return fn
        methods = api('class_get_methods', ptr, ptr, ct.POINTER(ptr))
        name = api('method_get_name', ct.c_char_p, ptr)
        param = api('method_get_param', ptr, ptr, ct.c_uint32)
        kind = api('type_get_type', ct.c_int, ptr)
        iterator = ptr()
        while method := methods(klass, ct.byref(iterator)):
            if name(method) == b'DoString' and kind(param(method, 0)) == 14:  # System.String
                break
        else:
            raise RuntimeError('LuaEnv.DoString(string, string, LuaTable) unavailable')
        def execute(text):
            chunk = reader.keep(reader.string_new(text.encode('utf-8')))
            label = reader.keep(reader.string_new(b'KeyBridgeNoteCheck'))
            reader.invoke_method(method, env, 'LuaEnv.DoString', (chunk, label, None))
        execute("""
            xlua.load_assembly('UnityEngine.CoreModule')
            local u=CS.UnityEngine
            local expected={
                {u.Mesh,'vertices','uv','colors','triangles'},
                {u.Renderer,'enabled','sharedMaterial','sortingLayerID','sortingOrder'},
                {u.SpriteRenderer,'sprite','size','color','drawMode'},
                {u.Sprite,'rect','pivot','pixelsPerUnit','textureRect','texture'},
                {u.MeshFilter,'sharedMesh'},
                {u.Transform,'localScale','position'},
                {u.GameObject,'transform','layer'},
            }
            for _,entry in ipairs(expected) do
                local t=typeof(entry[1])
                for i=2,#entry do assert(t:GetProperty(entry[i]),t.Name..'.'..entry[i]) end
            end
            local all=CS.System.Reflection.BindingFlags.__CastFrom(52)
            xlua.load_assembly('Assembly-CSharp')
            local frames=assert(typeof(CS.Malody.Scene.Play.Skin.Module.SkinRuntimeFrames))
            local frameField=frames:GetField('framePlayer',all)
            local empty=CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
            local fixture=empty(frames)
            local player=empty(assert(frameField).FieldType)
            frameField:SetValue(fixture,player)
            player.FPS=1000/12
            assert(math.abs(frameField:GetValue(fixture).FPS-1000/12)<.0001)
            local flags=CS.System.Reflection.BindingFlags.__CastFrom(24)
            assert(typeof(u.Camera):GetField('onPostRender',flags))
            assert(typeof(u.Camera):GetField('onPreCull',flags))
            local callback=u.Camera.CameraCallback(function() end)
            local before=u.Camera.onPostRender
            u.Camera.onPostRender=CS.System.Delegate.Combine(before,callback)
            u.Camera.onPostRender=CS.System.Delegate.Remove(u.Camera.onPostRender,callback)
            assert(u.Camera.onPostRender==before)
            local vertices=CS.System.Array.CreateInstance(typeof(u.Vector3),2)
            vertices[0]=u.Vector3(1,2,3)
            assert(vertices[0].x==1 and vertices.Length==2)
            local indices=CS.System.Array.CreateInstance(typeof(CS.System.Int32),6)
            indices[0]=2
            assert(indices[0]==2)
            xlua.load_assembly('UnityEngine.UIModule')
            xlua.load_assembly('UnityEngine.UI')
            xlua.load_assembly('Unity.TextMeshPro')
            local mask=CS.System.Reflection.BindingFlags.__CastFrom
            local graphic=typeof(u.UI.Graphic)
            assert(graphic:GetMethod('UpdateGeometry',mask(52)))
            assert(graphic:GetField('s_Mesh',mask(40)))
            local uvType=typeof(u.Mesh):GetMethod('GetUVs',mask(20)):GetParameters()[1].ParameterType
            local uv=CS.System.Activator.CreateInstance(uvType)
            uv:Add(u.Vector4(1,2,3,4))
            assert(uv.Count==1 and uv[0].w==4)
            local evt=typeof(u.Canvas):GetEvent('willRenderCanvases',mask(24))
            assert(evt)
            local eventField=typeof(u.Canvas):GetField('willRenderCanvases',mask(40))
            local beforeEvent=eventField:GetValue(nil)
            local canvasCallback=u.Canvas.WillRenderCanvases(function() end)
            u.Canvas.willRenderCanvases('+',canvasCallback)
            u.Canvas.willRenderCanvases('-',canvasCallback)
            assert(eventField:GetValue(nil)==beforeEvent)
            assert(typeof(CS.TMPro.TMP_Text):GetProperty('mesh'))
            assert(typeof(CS.TMPro.TMP_SubMeshUI):GetProperty('mesh'))
        """)
        # The shipping IL2CPP build strips UnityEvent.RemoveListener. Removing
        # a bridge by Target and Method can silently leave it callable.
        with zipfile.ZipFile(next(packages.glob('*.msp'))) as sample:
            full = sample.read('key-skin.lua').decode()
        if 'local function removeUnityListener' in full:
            start=full.index('local function removeUnityListener')
            helper=full[start:full.index('\nend\n',start)+5]
            execute(helper+"""
                local e=CS.UnityEngine.Events
                local event=e.UnityEvent()
                local counts={0,0,0}
                local listeners={}
                for i=1,3 do
                    listeners[i]=e.UnityAction(function() counts[i]=counts[i]+1 end)
                    event:AddListener(listeners[i])
                end
                event:Invoke()
                removeUnityListener(event,listeners[2])
                event:Invoke()
                assert(table.concat(counts,',')=='2,1,2')
                local other,order,one=e.UnityEvent(),{}
                one=e.UnityAction(function()
                    order[#order+1]=1
                    removeUnityListener(other,one)
                end)
                other:AddListener(one)
                other:AddListener(e.UnityAction(function() order[#order+1]=2 end))
                other:Invoke();other:Invoke()
                assert(table.concat(order,',')=='1,2,2')
                one=nil
                for i=1,3 do listeners[i]=nil end
            """)
            print('Native UnityEvent removal preserves adjacent listeners and in-flight invocation order.')
        # A registered GCHandle exposes the actual hit object to managed Lua.
        handle = reader.hold(hit_object, False)
        try:
            checks = touch_checks = key3_checks = 0
            for pack in sorted(packages.glob('*.msp')):
                with zipfile.ZipFile(pack) as z:
                    script = z.read('key-skin.lua').decode('utf-8')
                if check_key3_input(execute, reader, script, find_field, set_field):
                    key3_checks += 1
                touch = touch_check(script)
                if touch:
                    execute(touch)
                    touch_checks += 1
                marker='-- Legacy input flags belong to each lane.'
                if marker not in script:
                    continue
                # No game objects/GPU needed. Substitute the single scene lookup
                # while using original compiled components, fields and hold math.
                part=script[script.index(marker):]
                part=part[:part.index('\nend\n')+5]
                config = next(line.strip().removeprefix('local lanes=')
                              for line in part.splitlines() if line.strip().startswith('local lanes='))
                lookup=("CS.UnityEngine.GameObject.Find(\n"
                        "                'RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes')")
                assert lookup in part, pack.name
                part=part.replace(lookup,'mockSceneRoot',1)
                harness=Path(__file__).with_name('verify-player-notes.lua').read_text(encoding='utf-8')
                execute(harness.replace('-- PACKAGE_HANDLERS',part).replace('HIT_HANDLE',str(handle))
                        .replace('CONFIG_UNDER_TEST',config))
                checks+=1
            assert checks
            print(f'{checks} generated MUI layouts exercised through the player’s managed XLua and Key hold renderer.')
            if touch_checks:
                print(f'{touch_checks} generated touch layouts exercised through the player’s native RayCast.')
            if key3_checks:
                print(f'{key3_checks} generated 3K layouts exercised through the native WinRawKey callback.')
            if musicbar_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_musicbar(execute, musicbar_exe, Path(fixtures))
            if gauge_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_gauges(execute, gauge_exe, Path(fixtures))
            if score_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_scores(execute, score_exe, Path(fixtures))
            if key_sprites_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_key_sprites(execute, key_sprites_exe, Path(fixtures))
            if judgment_rates_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_judgment_rates(execute, judgment_rates_exe, Path(fixtures))
            if hit_effects_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_hit_effects(execute, hit_effects_exe, Path(fixtures))
            if mixed_touch_exe:
                with tempfile.TemporaryDirectory() as fixtures:
                    check_mixed_touch(execute, mixed_touch_exe, Path(fixtures))
        finally:
            reader.release(handle)
            execute("collectgarbage('collect'); CS.System.GC.Collect(); CS.System.GC.WaitForPendingFinalizers()")
            reader.call(env, 'Tick')
            reader.call(env, 'Dispose')
            for handle in reversed(reader.handles):
                reader.release(handle)
            reader.shutdown()

if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game',type=Path)
    parser.add_argument('packages',type=Path)
    parser.add_argument('--musicbar-exe',type=Path,
                        help='convert a synthetic musicbar and exercise its packaged callback')
    parser.add_argument('--gauge-exe',type=Path,
                        help='convert synthetic gauges and drive them through native target watchers')
    parser.add_argument('--score-exe',type=Path,
                        help='convert synthetic scores and drive them through native ScoreUpdate')
    parser.add_argument('--key-sprites-exe',type=Path,
                        help='convert synthetic keys and drive their frame swaps through native Key input')
    parser.add_argument('--judgment-rates-exe',type=Path,
                        help='exercise the packaged animated judgment rates through native score events')
    parser.add_argument('--hit-effects-exe',type=Path,
                        help='exercise packaged hit effects through native Key note events')
    parser.add_argument('--mixed-touch-exe',type=Path,
                        help='exercise packaged mixed touch priority with native Key carriers and raycast')
    args=parser.parse_args()
    run(args.game.resolve(),args.packages.resolve(),
        args.musicbar_exe.resolve() if args.musicbar_exe else None,
        args.gauge_exe.resolve() if args.gauge_exe else None,
        args.score_exe.resolve() if args.score_exe else None,
        args.key_sprites_exe.resolve() if args.key_sprites_exe else None,
        args.judgment_rates_exe.resolve() if args.judgment_rates_exe else None,
        args.hit_effects_exe.resolve() if args.hit_effects_exe else None,
        args.mixed_touch_exe.resolve() if args.mixed_touch_exe else None)
