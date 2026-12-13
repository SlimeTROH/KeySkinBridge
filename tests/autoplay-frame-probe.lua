-- Test-only Unity scene runner for the isolated V fixture. Uses composer autoplay.
xlua.load_assembly('Assembly-CSharp')
xlua.load_assembly('UnityEngine.CoreModule')
xlua.load_assembly('UnityEngine.UI')
xlua.load_assembly('UnityEngine.UIModule')
xlua.load_assembly('Framework')
xlua.load_assembly('Helper')
xlua.load_assembly('UniTask')
local unity = CS.UnityEngine
local play = CS.Malody.Play
local manager = CS.Malody.Skin.bji()
local loops = CS.Cysharp.Threading.Tasks
local scenes = unity.SceneManagement.SceneManager
local file = CS.System.IO.File
local encoding=CS.System.Text.Encoding.UTF8
local packPath,chartName,tag=PACK_PATH,CHART_NAME,PROBE_TAG
local root=unity.Application.dataPath:gsub('/Malody V_Data$','')
local state,startFrame,teardownFrame='locate',unity.Time.frameCount
local player,skin,scriptHost
local output=''
local function record(text)
    output=output..text..'\n'
    file.WriteAllText('probe-'..tag..'.log',output,encoding)
end
local continuation
local reflection=CS.System.Reflection.BindingFlags.__CastFrom(60)
local noop=CS.System.Reflection.BindingFlags.__CastFrom(0)
local function call(type,object,name,args)
    local method=assert(type:GetMethod(name,reflection),name)
    return method:Invoke(object,noop,nil,args,nil)
end
local timeMethod=assert(typeof(play.bmp):GetMethod('get_JudgeTime',reflection))
local skinType=typeof(CS.Malody.Scene.Play.Skin.SkinRuntime)
local skinValid=assert(skinType:GetMethod('get_Valid',reflection))
local validSkin=assert(skinType:GetMethod('get_ValidSkin',reflection))
local playing=assert(typeof(play.ChartPlayer):GetMethod('get_IsPlaying',reflection))
local function leave()
    local scene=assert(unity.Object.FindObjectOfType(typeof(CS.Malody.Scene.ScenePlay)),'ScenePlay')
    local a=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
    a[0]=false
    call(typeof(CS.Malody.Scene.ScenePlay),scene,'dps',a)
    state='pause'
    teardownFrame=unity.Time.frameCount
end
local function sceneSetup(song,chart)
    local info=play.bmf()
    assert(info)
    local bt=typeof(play.bmf)
    local args=CS.System.Array.CreateInstance(typeof(CS.System.Object),1)
    args[0]=song
    call(bt,info,'set_Song',args)
    args[0]=chart
    call(bt,info,'set_Chart',args)
    info.kjo=play.PlayByType.Marlo
    info.thz=play.PlayFrom.Composer
    info.tie=true
    if file.Exists('auto-play.flag') then
        args[0]=play.ModMask.Auto
        call(bt,info,'set_Mod',args)
        call(bt,info,'edo',args)
        record('AUTO '..tostring(call(bt,info,'get_IsAuto',nil)))
    end
    local config=CS.Malody.Manager.boy.IntentPlay()
    config.assignSkin=skin
    config.throwSkinError=true
    args[0]=config
    call(typeof(CS.Malody.Manager.boy),nil,'set_Value',args)
    args[0]=info
    call(bt,nil,'set_InUse',args)
    scenes.LoadScene('ScenePlay')
end

local ticks=unity.Time
local function seconds() return ticks.realtimeSinceStartupAsDouble end
local active,target,previous
local frames={slow=0,big=0,maximum=0,n=0}
local function begin()
    active={}
    local cameras=unity.Object.FindObjectsOfType(typeof(unity.Camera),false)
    for i=0,cameras.Length-1 do
        local camera=cameras[i]
        if camera.enabled and camera.gameObject.name~='CameraBlurSource' then active[#active+1]=camera end
    end
    table.sort(active,function(a,b) return a.depth<b.depth end)
    target=unity.RenderTexture(1920,1080,24)
    assert(target:Create(),'offscreen target')
    previous=nil
    state='capture'
    unity.Application.targetFrameRate=PROBE_FPS
end
local function finishFrame()
    target:Release()
    unity.Object.Destroy(target)
    target,active=nil,nil
    record(string.format('SUMMARY n=%d slow8=%d slow16=%d max=%.3f',frames.n,frames.slow,frames.big,frames.maximum))
    leave()
end
local function bench()
    local now=timeMethod:Invoke(nil,noop,nil,nil,nil)
    local start=seconds()
    unity.Canvas.ForceUpdateCanvases()
    for i,camera in ipairs(active) do
        assert(_drawSkinTestCamera(camera,target,i>1 and camera.clearFlags==unity.CameraClearFlags.SolidColor),
            'could not render '..camera.gameObject.name)
    end
    if now>=2000 and previous then
        local dt=(start-previous)*1000
        frames.n=frames.n+1
        if dt>frames.maximum then frames.maximum=dt end
        if dt>8 then frames.slow=frames.slow+1 end
        if dt>16 then frames.big=frames.big+1 end
    end
    previous=start
    if now>PROBE_END then finishFrame() end
end
local function frame()
    if state=='locate' then
        if not scenes.GetSceneByName('SceneSong').isLoaded then return end
        local chartRoot=root..'/chart/SkinCheck/0/'..chartName
        local parser=assert(CS.Malody.Chart.isf.CreateFromFilePath(chartRoot),'fixture parser')
        assert(parser:Parse(false),'fixture parse')
        local parserType=parser:GetType()
        local song=assert(call(parserType,parser,'get_TargetSong',nil),'fixture song')
        local charts=call(parserType,parser,'get_ResultCharts',nil)
        local chart=assert(charts and charts.Count>0 and charts[0],'fixture chart')
        skin=assert(manager:ImportFromFile(packPath),'import')
        assert(skin:LoadASM(),'layout')
        record('IMPORT '..tag)
        sceneSetup(song,chart)
        state='play'
    elseif state=='play' then
        local runtime=CS.Malody.Scene.Play.Skin.SkinRuntime.instance
        if not player or player:Equals(nil) then player=unity.Object.FindObjectOfType(typeof(play.ChartPlayer)) end
        local now=timeMethod:Invoke(nil,noop,nil,nil,nil)
        local valid=runtime and skinValid:Invoke(runtime,noop,nil,nil,nil)
        local live=player and playing:Invoke(player,noop,nil,nil,nil)
        if not live or not valid then return end
        if now<1000 then return end
        scriptHost=unity.Object.FindObjectOfType(typeof(CS.Malody.Scene.Play.Skin.SkinScriptRuntime))
        assert(scriptHost,'skin script host')
        local loaded=assert(validSkin:Invoke(runtime,noop,nil,nil,nil),'active skin')
        assert(loaded==skin,'the active scene selected another skin')
        local sprites=call(loaded:GetType(),loaded,'get_Sprites',nil)
        assert(sprites and sprites.Count>0,'active skin atlas')
        local sceneName=scenes.GetSceneByName('PlayModeKey').name
        record('PLAY '..sceneName..' time='..now..' sprites='..sprites.Count)
        begin()
    elseif state=='capture' then bench()
    elseif state=='pause' and unity.Time.frameCount-teardownFrame>=45 then
        local pause=unity.Object.FindObjectOfType(typeof(CS.Malody.Scene.Panel.PanelPause))
        if pause then
            record('PANEL quit')
            pause:Quit()
            state='result'
            teardownFrame=unity.Time.frameCount
        end
    elseif state=='result' and unity.Time.frameCount-teardownFrame>=90 and
        not scenes.GetSceneByName('PlayModeKey').isLoaded then
        record('PASS')
        unity.Application.Quit(0)
        return true
    end
end

continuation=CS.System.Action(function()
    local ok,done=pcall(frame)
    if not ok or (state=='play' and unity.Time.frameCount-startFrame>860) or unity.Time.frameCount-startFrame>400000 then
        record('FAIL '..state..' '..tostring(done))
        unity.Application.Quit(1)
    elseif not done then
        loops.PlayerLoopHelper.AddContinuation(loops.PlayerLoopTiming.Update,continuation)
    end
end)
loops.PlayerLoopHelper.AddContinuation(loops.PlayerLoopTiming.Update,continuation)
