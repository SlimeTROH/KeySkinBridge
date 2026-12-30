"""Run the production judgement engine on synthetic inputs. Pass the path to xlua.dll."""
from pathlib import Path
import runpy
import sys


root = Path(__file__).resolve().parents[1]
run = runpy.run_path(str(root / "tests/verify-runtime.py"))["run_lua"]
lua = (root / "src/OsuSim.lua").read_text(encoding="utf-8-sig")
checks = r"""
    local clock = 0
    Game = {Time=function() return clock end, ChartInfo=function() return 4 end}
    active, use_independent_engine, key_count = true, true, 4
    local hold = {{st=1000, en=2000, col=1, hold=true}}
    local tap = {{st=1000, en=1000, col=1, hold=false}}
    local function start(mode, notes, tail, od)
        clock = 0
        is_score_v2, is_lazer, has_tail_judge = mode~=1, mode==3, tail
        acc_weights[1] = is_score_v2 and 305 or 300
        chart_notes = notes
        W = build_windows(od or 7, is_score_v2, 1)
        W_OKP = -(W.ok+1)
        reset_state()
    end
    local function send(t, key)
        clock = t
        ind_advance(t)
        if key>0 then ind_press(key,t) else ind_release(-key,t) end
    end
    local function expect(want)
        ind_advance(5000)
        local got = table.concat(counts,",")
        assert(got==want, got.." expected "..want)
    end
    -- One judgement per V1 hold. Integer PF extension is 19 and sum is 38.
    start(1,hold,true)
    assert(judge_v1_ln(19,-19,true)==1)
    assert(judge_v1_ln(19,-20,true)==2)
    assert(judge_v1_ln(20,0,true)==2)
    assert(judge_v1_ln(47,-47,true)==2)
    assert(judge_v1_ln(48,0,true)==3)
    send(919,1); send(959,-1); send(1029,1); send(2027,-1)
    expect("0,0,1,0,0,0")
    reset_state()
    send(1000,1); send(2000,-1); expect("1,0,0,0,0,0")
    start(1,hold,true,8)
    send(1023,1); expect("0,0,0,1,0,0")
    start(1,{{st=1000,en=1000,col=1},{st=1096,en=1096,col=1}},true,8)
    send(1101,1); expect("0,0,0,1,0,1")
    start(1,tap,true)
    send(1106,1); expect("0,0,0,0,0,1")
    -- A premature tap blocks a second input until its nominal start, not beyond.
    for _,t in ipairs({999,1000}) do
        start(1,{{st=1000,en=1000,col=1},{st=1100,en=1100,col=1}},true,8)
        send(950,1); send(970,-1); send(t,1)
        expect(t==999 and "0,0,1,0,0,1" or "0,0,1,1,0,0")
    end
    -- At OD8 the late OK equality expires taps but still accepts a hold head.
    for _,t in ipairs({1102,1103,1104}) do
        start(1,tap,true,8)
        send(t,1); expect(t<1103 and "0,0,0,1,0,0" or "0,0,0,0,0,1")
        start(1,hold,true,8)
        send(t,1); send(2000,-1)
        expect(t<=1103 and "0,0,0,1,0,0" or "0,0,0,0,1,0")
    end
    -- A short hold can still accept a late head past its nominal end.
    start(1,{{st=1000,en=1069,col=1,hold=true}},true,8.5)
    send(1101,1); send(1109,-1); expect("0,0,0,1,0,0")
    -- Report #250, translated to a 1 s start. One key-down cannot both
    -- recover the old tail and consume the next note.
    start(1,{{st=1000,en=1117,col=1,hold=true},{st=1235,en=1235,col=1}},true)
    send(1115,1); assert(obj_active_seq[1] and not obj_head_seq[2])
    send(1165,-1); send(1275,1); expect("0,1,0,0,1,0")
    local pair={{st=1000,en=1190,col=1,hold=true},{st=1230,en=1230,col=1}}
    for _,t in ipairs({1126,1127,1128}) do
        start(1,pair,true,8)
        send(t,1); send(1150,-1); send(1230,1)
        expect(t<=1127 and "1,0,0,0,1,0" or "0,0,0,1,0,1")
    end
    -- A real early press (even a miss) has a sequence and remains distinct
    -- from a timeout. An early MEH on the next note still locks the old one.
    start(1,pair,true,8)
    send(840,1); send(930,-1); send(1126,1)
    expect("0,0,0,0,1,1")
    start(1,hold,true,8)
    send(1000,1); send(1060,-1); send(1940,1); send(2000,-1)
    expect("0,0,0,0,1,0")
    -- Stable V2 scales integer windows, lazer scales the full half-ms window.
    for _,off in ipairs({-65,-64,-26,-25,25,26,64,65}) do
        local a=math.abs(off)
        for mode=2,3 do
            start(mode,hold,true)
            local pf = mode==2 and 25.5 or 26.25
            local gr = mode==2 and 64.5 or 65.25
            local tier = a<=pf and 1 or a<=gr and 2 or 3
            assert(judge_from_hit_event(1,-off,2,true,1.5)==tier)
            send(1000,1); send(2000+off,-1)
            expect(tier==1 and "2,0,0,0,0,0" or tier==2 and "1,1,0,0,0,0" or "1,0,1,0,0,0")
        end
    end
    start(2,hold,true)
    send(1000,1); send(1855,-1); expect("1,0,0,0,1,0")
    start(2,{hold[1],{st=1500,en=1500,col=2},{st=1650,en=1650,col=2}},true)
    send(1000,1); send(1425,-1)
    send(1500,2); send(1510,-2); send(1650,2); send(1660,-2)
    send(1800,1); send(2000,-1)
    expect("3,0,0,0,1,0")
    assert(osu_combo==3)
    start(2,tap,true)
    send(1110,1); expect("0,0,0,0,0,1")
    is_lazer=true
    reset_state() -- Same chart and OD. Deadline must still be rebuilt.
    send(1110,1); expect("0,0,0,0,1,0")
    start(3,hold,true)
    send(1000,1); send(2195,-1); expect("1,0,0,0,1,0")
    start(3,hold,true)
    send(1300,1); send(2000,-1); expect("0,0,0,0,1,1")
    for mode=1,3 do
        start(mode,hold,false)
        send(1000,1)
        expect(mode==1 and "1,0,0,0,0,0" or "2,0,0,0,0,0")
    end
"""
standalone = lua.rstrip().rsplit("\nend", 1)[0] + checks + "\nend\ninstallKeyBridgeOsuSim()\n"
run(Path(sys.argv[1]).resolve(), standalone)
print("OsuSim timing, re-grabs, mode changes and head-only holds OK")
