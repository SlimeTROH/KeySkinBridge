"""Headless native chart and exact baked LoveLive 9K lane mapping check.

Uses synthetic tap/hold timing and a stub camera scene. Usage:
python tests/verify-lovelive.py GAME_DIRECTORY "Lovelive - 9K.msp"
"""
import argparse
import ctypes as ct
import json
import runpy
import tempfile
from pathlib import Path
from zipfile import ZipFile

HERE = Path(__file__).resolve().parent
Reader = runpy.run_path(str(HERE/'verify-player-parser.py'))['NativeSkinReader']


def generate_chart(path):
    chart = {
        'meta': {'$ver': 0, 'creator': 'Local test', 'background': '', 'version': '9K Radial Check',
                 'preview': 0, 'mode': 0, 'song': {'title': 'Radial Check', 'artist': 'Local',
                                                  'file': 'silence.wav', 'bpm': 120},
                 'mode_ext': {'column': 9}},
        'time': [{'beat': [0, 0, 1], 'bpm': 120}], 'note': [], 'effect': [],
    }
    for beat in range(4,144,4):
        chart['note'].extend({'beat':[beat,0,1],'column':lane} for lane in range(9))
        for offset in range(1,8):
            note={'beat':[beat+offset//2,offset%2,2],'column':(beat//4+offset)%9}
            if offset in (1,3):
                note['endbeat']=[beat+offset//2+2,offset%2,2]
            chart['note'].append(note)
    path.write_text(json.dumps(chart),encoding='utf-8')


def check(game, pack, tmp):
    chart_path = tmp/'test-9.mc'
    generate_chart(chart_path)
    with ZipFile(pack) as package:
        script=package.read('key-skin.lua').decode('utf-8')
    start=script.index('-- Each lane has independent start and hit points.')
    hooks=script[:script.index('-- Malody 4 type 3')]
    lane=hooks+script[start:script.index('\nend\n',start)+5]
    harness=(HERE/'verify-lanes.lua').read_text(encoding='utf-8').split('function verifyPaths()',1)[0]
    code=r'''
    xlua.load_assembly('Framework')
    xlua.load_assembly('Assembly-CSharp')
    xlua.load_assembly('Helper')
    local parser=CS.System.Runtime.InteropServices.GCHandle.FromIntPtr(CS.System.IntPtr(PARSER_HANDLE)).Target
    local B=CS.System.Reflection.BindingFlags.__CastFrom
    local tf=parser:GetType()
    local flags=B(52)
    local function field(t,k)
     while t do
       local f=t:GetField(k,flags)
       if f then return f end
       t=t.BaseType
     end
     error(k)
    end
    local getter=assert(tf:GetMethod('get_ResultCharts',flags))
    local charts=getter:Invoke(parser,B(0),nil,nil,nil)
    assert(charts.Count==1)
    local loaded=charts[0]
    assert(CS.System.Convert.ToInt32(loaded.bapc)==0)
    local lt=loaded:GetType()
    local notes=assert(field(lt,'zmx'):GetValue(loaded))
    assert(notes.Count==560,'notes '..notes.Count)
    local lanes,holds={},0
    local nativeViews={}
    local viewClass=typeof(CS.Malody.Scene.Play.Note.PlayNoteKeySkin)
    local ctor=CS.System.Runtime.Serialization.FormatterServices.GetUninitializedObject
    local viewCarrier=field(viewClass,'szu')
    local carrierType=viewCarrier.FieldType
    local ces=field(viewClass,'ces')
    local nfield=field(carrierType,'syd')
    local startField=field(nfield.FieldType,'start')
    local endField=field(nfield.FieldType,'end')
    local offset=field(startField.FieldType,'offset')
    for i=0,notes.Count-1 do
      local note=notes[i]
      local getX=assert(note:GetType():GetMethod('get_X',flags))
      local lane=getX:Invoke(note,B(0),nil,nil,nil)
      assert(lane>=0 and lane<9)
      lanes[lane]=true
      local start=offset:GetValue(startField:GetValue(note))
      local finish=endField:GetValue(note)
      if finish then assert(offset:GetValue(finish)>start); holds=holds+1 end
      local t=finish and 'hold' or 'tap'
      if nativeViews[lane]==nil then nativeViews[lane]={} end
      if nativeViews[lane][t]==nil then
        local newCarrier=ctor(carrierType)
        nfield:SetValue(newCarrier,note)
        assert(nfield:GetValue(newCarrier)==note)
        local v=ctor(viewClass)
        viewCarrier:SetValue(v,newCarrier)
        assert(viewCarrier:GetValue(v)==newCarrier)
        ces:SetValue(v,finish~=nil)
        nativeViews[lane][t]={view=v,start=start,finish=finish and offset:GetValue(finish) or start}
      end
    end
    for i=0,8 do assert(lanes[i]) end
    assert(holds==70,'holds '..holds)
    '''
    checks=r'''
    local oldPress={{190,540},{224.3,367.8},{321.8,221.8},{467.8,124.3},{640,90},
                    {812.2,124.3},{958.2,221.8},{1055.7,367.8},{1090,540}}
    local function close(actual,expected)
      assert(math.abs(actual-expected)<=.075,tostring(actual)..' != '..tostring(expected))
    end
    local seen=0
    Init()
    for lane=0,8 do
      note.anchorMin.x=lane/9
      local row=oldPress[lane+1]
      assert(nativeViews[lane].tap and nativeViews[lane].hold)
      for _,kind in ipairs({'tap','hold'}) do
        local state=nativeViews[lane][kind]
        function note:GetComponent() return state.view end
        for _,t in ipairs({-.1,0,.19,.84,1,1.1}) do
          local tailProgress=t+(state.finish-state.start)/2500
          note.offsetMin.y=t*travel
          note.offsetMax.y=tailProgress*travel
          CS.UnityEngine.Camera.onPreCull(camera)
          local ht,tt=math.min(t,1),math.min(tailProgress,1)
          local hx,hy=note.localPosition.x+head.anchoredPosition.x+screen.width*.5,head.anchoredPosition.y+t*travel+.125*screen.height
          local tx,ty=note.localPosition.x+tail.anchoredPosition.x+screen.width*.5,tail.anchoredPosition.y+tailProgress*travel+.125*screen.height
          close(hx,row[1]+(640-row[1])*ht)
          close(hy,row[2]+(540-row[2])*ht)
          close(tx,row[1]+(640-row[1])*tt)
          close(ty,row[2]+(540-row[2])*tt)
          close(head.rect.width,t<=1 and (180-130*ht) or 0)
          close(head.rect.height,t<=1 and (180-130*ht) or 0)
          close(tail.rect.width,t<=1 and (180-130*tt) or 0)
          assert((legacyNoteGeometry(0,note))~=nil)
          seen=seen+1
        end
      end
    end
    assert(seen==108)
    '''
    code=code+'\n'+harness+'\n'+lane+'\n'+checks
    # Only console logging requires Unity internal calls in this headless parse.
    # The parser and its native data types otherwise run unchanged.
    plugin=ct.WinDLL(str(game/'Malody V_Data/Plugins/x86_64/xlua.dll'))
    reader=Reader(game,tmp)
    log=ct.CFUNCTYPE(None,ct.c_int,ct.c_int,ct.c_void_p,ct.c_void_p)(lambda *_: None)
    log_exc=ct.CFUNCTYPE(None,ct.c_void_p,ct.c_void_p)(lambda *_: None)
    icall=reader.library.il2cpp_add_internal_call
    icall.argtypes,icall.restype=[ct.c_char_p,ct.c_void_p],None
    icall(b'UnityEngine.DebugLogHandler::Internal_Log(UnityEngine.LogType,UnityEngine.LogOption,System.String,UnityEngine.Object)',log)
    icall(b'UnityEngine.DebugLogHandler::Internal_LogException(System.Exception,UnityEngine.Object)',log_exc)
    try:
        parser_type=reader.find_class(b'Framework',b'Malody.Chart',b'isf')
        source=reader.keep(reader.string_new(chart_path.as_posix().encode('utf-8')))
        parser=reader.method_call(parser_type,None,'CreateFromFilePath',(source,))
        assert parser
        meta_only=ct.c_bool(False)
        parsed=reader.call(parser,'Parse',ct.addressof(meta_only))
        assert ct.c_bool.from_address(reader.box(parsed)).value
        handle=reader.hold(parser,False)
        try:
            klass=reader.find_class(b'Xlua.Core',b'XLua',b'LuaEnv')
            vm=reader.keep(reader.create(klass))
            reader.call(vm,'.ctor')
            ptr=ct.c_void_p
            def api(name, result, *args):
                fn=getattr(reader.library,'il2cpp_'+name)
                fn.restype,fn.argtypes=result,list(args)
                return fn
            methods=api('class_get_methods',ptr,ptr,ct.POINTER(ptr))
            name=api('method_get_name',ct.c_char_p,ptr)
            param=api('method_get_param',ptr,ptr,ct.c_uint32)
            kind=api('type_get_type',ct.c_int,ptr)
            it=ptr()
            while method:=methods(klass,ct.byref(it)):
                if name(method)==b'DoString' and kind(param(method,0))==14:
                    break
            else:
                raise RuntimeError('LuaEnv.DoString(string, string, LuaTable) unavailable')
            chunk=reader.keep(reader.string_new(code.replace('PARSER_HANDLE',str(handle)).encode('utf-8')))
            label=reader.keep(reader.string_new(b'KeyBridgeLoveliveCheck'))
            reader.invoke_method(method,vm,'LuaEnv.DoString',(chunk,label,None))
            reader.call(vm,'Dispose')
        finally:
            reader.release(handle)
    finally:
        for handle in reversed(reader.handles):
            reader.release(handle)
        reader.shutdown()
    print('Native V parser and carriers: 560 notes, 70 holds, nine lanes.')
    print('Exported LoveLive lane callback: 108 tap/hold positions, cap dimensions and visibility.')


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game',type=Path)
    parser.add_argument('package',type=Path)
    args=parser.parse_args()
    with tempfile.TemporaryDirectory() as folder:
        check(args.game.resolve(),args.package.resolve(),Path(folder))
