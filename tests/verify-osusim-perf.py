"""Offline xLua checks, no game required. Optional argument 2 = baseline git commit."""
from pathlib import Path
import runpy
import subprocess
import sys

root = Path(__file__).resolve().parent.parent
run = runpy.run_path(str(root / "tests/verify-runtime.py"))["run_lua"]
dll = Path(sys.argv[1]).resolve()
baseline = sys.argv[2] if len(sys.argv) > 2 else None


def read(name, rev=None):
    if rev:
        return subprocess.check_output(["git", "show", f"{rev}:src/{name}.lua"], cwd=root).decode("utf-8-sig")
    return (root / f"src/{name}.lua").read_text(encoding="utf-8-sig")


def inject(script, check):
    return script.rstrip().rsplit("\nend", 1)[0] + "\n" + check + "\nend\ninstallKeyBridgeOsuSim()\n"


engine = r"""
    function bench(mode,tail,n)
        active=true; use_independent_engine=true
        has_tail_judge=tail; is_score_v2=mode~=1; is_lazer=mode==3
        acc_weights[1]=is_score_v2 and 305 or 300
        W=build_windows(8,is_score_v2,1.2)
        W_OKP=-(W.ok+1)
        chart_notes={}
        for i=1,n do
            local st=math.floor((i-1)/6)*800+500
            chart_notes[i]={col=1+(i-1)%6,st=st,en=st+500,hold=true}
        end
        collectgarbage("collect");collectgarbage("stop")
        local before=collectgarbage("count")
        reset_state()
        local loaded=collectgarbage("count")
        reset_state()
        local retry=collectgarbage("count")
        -- Simulate dense mixed chords, drops, regrips, misses and overholds.
        local function advance(t) now=t;ind_advance(t) end
        for j=1,n,6 do
            local t=chart_notes[j].st
            advance(t-25)
            for c=1,6 do if c~=6 then ind_press(c,t-25) end end
            advance(t+75);ind_release(1,t+75);ind_release(2,t+75)
            advance(t+210);ind_press(1,t+210)
            advance(t+325);ind_release(3,t+325)
            advance(t+498);ind_release(1,t+498);ind_release(4,t+498)
            advance(t+780);ind_release(5,t+780)
        end
        advance(n*800+5000)
        local played=collectgarbage("count")
        collectgarbage("restart")
        local total=0
        for i=1,6 do total=total+counts[i] end
        assert(total==(mode==1 and n or 2*n) and dl_ptr==dl_len+1)
        return string.format("%s %.12f %.12f %d %d",table.concat(counts,","),score_num,
            last_acc_val,max_osu_combo,osu_combo), loaded-before,retry-loaded,played-retry
    end
    function chord()
        local writes=0
        local proxy=setmetatable({}, {__newindex=function() writes=writes+1 end})
        CS=nil; use_independent_engine=false; active=true
        reset_state()
        node_score,node_acc,node_combo=proxy,proxy,proxy
        hb.modMode=true; hb.mTicks={}; hb.mAvg=proxy
        local cap=HIT_HISTORY or 20
        for i=1,cap do hb.mTicks[i]={mod=proxy,la=0} end
        for j=1,100 do
            now=j*60
            for c=1,6 do apply_grade(1,false);push_hit_bar(0,1) end
            Update()
        end
        assert(counts[1]==600 and hb.activeCount==cap and hb.avgCount==cap and hb.normSum==0)
        return writes
    end
"""
script = "now=0;Game={Time=function() return now end,ChartInfo=function() return 6 end};CS={}\n"
if baseline:
    script += inject(read("OsuSim", baseline), engine)
    script += "old,prevChord,previousUpdate=bench,chord,Update;Update=nil;OnHit=nil;OnInput=nil;OnFinish=nil;Init=nil;OnRetry=nil\n"
script += inject(read("OsuSim"), engine)
script += r"""
for mode=1,3 do
    for _,tail in ipairs({false,true}) do
        local result,loaded,retry,played=bench(mode,tail,3000)
        if old then
            local ref,l0,r0,p0=old(mode,tail,3000)
            assert(result==ref,ref.." vs "..result)
            print(string.format("mode %d tail %s | Lua KiB before/after init %.0f/%.0f retry %.0f/%.0f play %.0f/%.0f",
                                  mode,tostring(tail),l0,loaded,r0,retry,p0,played))
        end
        assert(retry<20 and played<1024)
    end
end
local writes=chord()
if prevChord then
    -- Each engine must flush its own HUD. The new global Update delegates
    -- to a different set of upvalues than the baseline's Update.
    local current = Update
    Update = previousUpdate
    local previous = prevChord()
    Update = current
    print("600 mobile hits, property writes before/after",previous,writes)
end
assert(writes<4000)
"""
run(dll, script)
run(dll, inject(read("OsuSim"), r"""
    local clock, plays = 0, 0
    local native = { Alpha=100, X=0, Y=0 }
    local mods = {}
    for i=1,6 do
        mods[i]={Alpha=0, X=0, Y=0, Play=function() plays=plays+1 end}
    end
    Game={Time=function() return clock end, ChartInfo=function() return 6 end}
    Module={Find=function(_,key) if key=='judge-1' then return native end end}
    active=true; use_osu_judge6=true; use_osu_combo=false; hb.show=false
    mob.jMods=mods; mob.ready=true; mob.animated[1]=true
    reset_state();setup_visual_hooks()
    assert(_kbSixActive and native.X==-5000)
    for i=1,6 do apply_grade(1,false) end
    assert(counts[1]==6 and plays==0)
    Update()
    assert(plays==1 and mods[1].Alpha==100)
    clock=310; Update()
    assert(mods[1].Alpha>0 and mods[1].Alpha<100 and mods[1].Alpha%1==0)
    apply_grade(3,false);apply_grade(6,false);Update()
    assert(mods[1].Alpha==0 and mods[3].Alpha==0 and mods[6].Alpha==100)
    assert(counts[3]==1 and counts[6]==1)
    apply_grade(1,false); OnRetry(); Update()
    assert(plays==1 and mods[6].Alpha==0 and native.X==-5000)
    detach_visual_hooks()
    assert(not _kbSixActive and native.X==0 and native.Alpha==100)
    use_osu_judge6=false; mob.nativeJudge=false; setup_visual_hooks()
    assert(_kbSixActive and not mob.judgeMode and native.X==-5000)
    local before=plays
    apply_grade(1,false); Update()
    assert(plays==before and mods[1].Alpha==0)
    native.X=0; OnRetry()
    assert(native.X==-5000 and not mob.judgeMode)
    mob.nativeJudge=true; setup_visual_hooks()
    assert(not _kbSixActive and not mob.judgeMode and native.X==0 and native.Alpha==100)
    detach_visual_hooks()
    print("six tiers: exclusive and hidden modes, native restore, retry and teardown OK")
"""))
run(dll, inject(read("OsuSim"), r"""
    -- Unity copies assigned Vector2 values. Mock that behavior explicitly.
    local writes=0
    local function target()
        return setmetatable({}, {__newindex=function(t,k,v)
            if k=="anchoredPosition" then
                writes=writes+1
                rawset(t,"x",v.x); rawset(t,"y",v.y)
            else rawset(t,k,v) end
        end})
    end
    CS={}; hb.rootGo={}; hb.halfSpan=160
    hb.ticks={}; hb.gradeCol={1,2,3,4,5,6}
    hb.avgRt=target(); hb.avgCg={}; hb.posVec={x=0,y=0}; hb.avgVec={x=0,y=12.5}
    for i=1,HIT_HISTORY do
        hb.ticks[i]={rt=target(),img={},cg={}}
    end
    for j=1,100 do
        for i=1,HIT_HISTORY do push_hit_bar(i%2==0 and 40 or -40,1) end
        flush_hit_bar(j*20,false)
    end
    assert(HIT_HISTORY==60 and writes==61 and hb.avgRt.x==0 and hb.avgRt.y==12.5)
    assert(hb.ticks[1].rt.x==40 and hb.ticks[2].rt.x==-40)
    reset_hit_bar()
    push_hit_bar(40,3);flush_hit_bar(1,false)
    assert(hb.avgRt.x==-40 and hb.ticks[1].img.color==3)
    for i=1,HIT_HISTORY do push_hit_bar(0,6) end
    flush_hit_bar(20,false)
    assert(hb.avgCount==1 and hb.avgRt.x==-40 and hb.activeCount==1)
    reset_hit_bar()
    hb.halfSpan=127.5
    local seen={}
    for i=1,HIT_HISTORY do
        local ms=(i-30.5)/4
        push_hit_bar(ms,1)
        local px=hb.ticks[i].rt.x
        assert(not seen[px] and math.abs(px+ms/127.5*160)<1e-6)
        seen[px]=true
    end
    flush_hit_bar(500,true)
    assert(hb.activeCount==60 and hb.avgCount==60 and math.abs(hb.avgRt.x)<1e-6)
    local oldest=hb.ticks[1].la
    assert(oldest>0 and oldest<hb.ticks[30].la and hb.ticks[30].la<hb.ticks[60].la)
    flush_hit_bar(60000,true)
    assert(not hb.dirty and hb.ticks[1].la==oldest and hb.ticks[60].la==1 and hb.activeCount==60)
    local first=hb.ticks[1].norm
    push_hit_bar(-63.75,1);flush_hit_bar(60010,true)
    assert(hb.activeCount==60 and hb.avgCount==60 and hb.head==2 and hb.lastIdx==1)
    assert(hb.ticks[1].la==1 and hb.ticks[1].norm==.5 and hb.ticks[2].la==oldest)
    assert(math.abs(hb.avgRt.x-(.5-first)/60*160)<1e-6)
    reset_hit_bar()
    assert(hb.avgCount==0 and hb.activeCount==0 and hb.avgCg.alpha==0)
    for i=1,60 do assert(not hb.ticks[i].alive and hb.ticks[i].la==0) end
    local event={Type=function()return 1 end,HitX=function()return 1 end,Time=function()return 664 end}
    Game={Time=function()return 676 end,InputEvent=function()return event end}
    active,use_independent_engine=true,true
    mob.pressRaw={}; mob.clockBias=0
    ind_advance=function()end
    local eventTime
    ind_press=function(col,now) eventTime=now end
    OnInput();assert(eventTime==664 and mob.pressRaw[1]==664)
    event.Time=nil;OnInput();assert(eventTime==676)
    event.Time=function()return 0 end;OnInput();assert(eventTime==676)
    print("event clock, 60 fractional offsets, rollover, rest and reset OK")
"""))


# Relay real press/release samples through both score paths. A v1 hold
# produces two timing samples but one final grade. A synthetic tail produces none.
run(dll, inject(read("OsuSim"), r"""
    local now,off,r=0,0,1
    local event={HitX=function()return 1 end,NoteType=function()return 2 end,
                 Offset=function()return off end,JudgeResult=function()return r end}
    Game={Time=function()return now end,ChartInfo=function()return 1 end,
          HitEvent=function()return event end,Log=function(_,s)error(s)end}
    hb.modMode=true;hb.mTicks={};hb.mAvg={};hb.mHalfW=160
    for i=1,HIT_HISTORY do hb.mTicks[i]={mod={},la=0} end
    local function start(mode,tail,independent)
        active=true;use_independent_engine=independent
        has_tail_judge=tail; is_score_v2=mode~=1;is_lazer=mode==3
        acc_weights[1]=is_score_v2 and 305 or 300
        W=build_windows(8,is_score_v2,1)
        W_OKP=-(W.ok+1)
        hb.halfSpan=W.meh
        chart_notes={{col=1,st=1000,en=2000,hold=true}}
        now=0;r=1
        reset_state()
    end
    local function hit(typ,offset)
        input_type=typ;off=offset
        now=(typ==1 and 1000 or 2000)-off
        if use_independent_engine then
            ind_advance(now)
            if typ==1 then ind_press(1,now) else ind_release(1,now) end
        else
            OnHit()
        end
        flush_hit_bar(now,true)
    end
    local function total()
        local n=0;for i=1,6 do n=n+counts[i] end;return n
    end
    for mode=1,3 do
        for _,ind in ipairs({true,false}) do
            start(mode,true,ind)
            hit(1,12)
            assert(hb.activeCount==1 and total()==(mode==1 and 0 or 1))
            hit(3,-60)
            assert(hb.activeCount==2 and hb.avgCount==2 and total()==(mode==1 and 1 or 2))
            assert(counts[2]==1 and counts[1]==(mode==1 and 0 or 1))
            local expected=mode==1 and 60 or 40
            assert(math.abs(hb.mTicks[2].norm-expected/W.meh)<1e-6)
            assert(math.abs(hb.normSum-(expected-12)/W.meh)<1e-6)
            flush_hit_bar(2200,true)
            assert(hb.mTicks[1].mod.Alpha==100 and hb.mTicks[2].mod.Alpha==100)
            flush_hit_bar(60000,true)
            assert(hb.mTicks[1].mod.Alpha==100 and hb.mTicks[2].mod.Alpha==100 and hb.avgCount==2)
            assert(math.abs(hb.mAvg.X-160*(expected-12)/W.meh/2)<1e-6)
            for i=1,59 do push_hit_bar(0,1) end
            flush_hit_bar(60020,true)
            assert(hb.activeCount==60 and hb.avgCount==60 and not hb.dirty and hb.mTicks[2].mod.Alpha==16)
            assert(math.abs(hb.mAvg.X-160*expected/W.meh/60)<1e-6)
            OnRetry()
            assert(hb.activeCount==0 and hb.mAvg.Alpha==0)
        end
        start(mode,false,true)
        hit(1,12);hit(3,60)
        assert(hb.activeCount==1 and total()==(mode==1 and 1 or 2))
        start(mode,true,true)
        hit(1,12);ind_advance(2500)
        assert(hb.activeCount==1 and total()==(mode==1 and 1 or 2))
    end
    start(1,true,true)
    hit(1,12);hit(3,500);hit(1,-820);hit(3,60)
    assert(hb.activeCount==2 and counts[5]==1)
    start(1,false,false)
    active=false;hb.barOnly=true;hb.malodyMode=true
    hit(1,12);hit(3,-60)
    assert(hb.activeCount==2 and total()==0)
    r=4;hit(3,-90)
    assert(hb.activeCount==2)
    print("hold press/release ticks and grades: v1, v2, lazer, fallback, regrip and standalone OK")
"""))


def gauge(rev):
    return read("DotGauges", rev).replace("DOT_GAUGES",
        "{source=4,name='hp',ax=0,ay=0,pitch=1/50,count=50,prefix='hp.'}").replace("FILL_GAUGES","{source=4,name='fill'}")


for rev in ([baseline, None] if baseline else [None]):
    run(dll, "local legacyShearTransforms={}\n"+gauge(rev)+r"""
local now,value,writes=0,100,0
local hp={Width=200,Height=10,X=0,Y=0,Alpha=100,Rotate=0,ScaleX=1,ScaleY=1}
local cell=setmetatable({}, {__newindex=function() writes=writes+1 end})
local watch=setmetatable({}, {__index=function() return value end})
local runtime={WatchForDouble=function() return watch end}
local fill={image={}}
Module={Find=function(_,name) if name=="hp" then return hp elseif name=="fill" then return fill else return cell end end}
Game={Time=function() return now end}
xlua={load_assembly=function() end}
CS={Malody={Scene={Play={Skin={SkinRuntime={instance=runtime}}}},Composer={SkinModuleTrigger={HP=4,Progress=5}}}}
Init();Update();writes=0;value=0
for i=1,2510 do now=i; Update() end
assert(fill.image.fillAmount<0.0005)
print("50-step gauge property writes",writes)
""" + ("" if rev else r"""
assert(writes==100)
fill.image={};OnRetry();Update()
assert(fill.image.fillAmount==0,"retry must update new image")
value=99.99;now=now+2600;Update()
value=100;now=now+5;Update()
assert(fill.image.fillAmount==1,"threshold must not hide full HP")
"""))
print("OsuSim and gauge checks OK")
