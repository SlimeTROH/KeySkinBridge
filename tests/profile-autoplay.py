"""Time KeyBridge skins in an isolated Malody V player using composer autoplay.
Uses the local Unity smoke host and its chart fixture. Never installs a test pack
into the normal game. See docs/judgment-and-frame-probe.md.
"""
import argparse
import json
import re
import subprocess
import sys
import tempfile
import uuid
import zipfile
from pathlib import Path

here = Path(__file__).resolve().parent


def instrument(src,name,independent):
    src=(here/'skin-frame-probe.lua').read_text().replace('TAG',name)+'\n'+src
    def patch(a,b,exact=True):
        nonlocal src
        if exact: assert src.count(a)==1,(a,src.count(a))
        src=src.replace(a,b)
    patch('for i=1,#current do current[i](view) end',"""for i=1,#current do
                local start=KB.t()
                current[i](view)
                KB.add(field=='onPreCull' and i or 3,start)
            end""")
    patch('local ok,err=pcall(allocated)','local kt=KB.t();local ok,err=pcall(allocated);KB.add(4,kt)',False)
    if 'installKeyBridgeOsuSim' in src:
        i=src.index('local function installKeyBridgeOsuSim()')
        prefix=src[:i]
        src=src[i:]
        patch('if prevUpdate then prevUpdate(...) end','local kbt=KB.t();if prevUpdate then prevUpdate(...) end;KB.add(5,kbt)',False)
        patch('if prevHit then prevHit(...) end','local kbt=KB.t();if prevHit then prevHit(...) end;KB.add(12,kbt)',False)
        patch('local function apply_grade(jr, is_auto_tail, skip_v1_combo_inc)','local function apply_grade(jr, is_auto_tail, skip_v1_combo_inc)\n        KB.cnt=KB.cnt+1;local kt=KB.t()')
        patch('hud_dirty = true\n        tail_early_bad = false','hud_dirty=true;KB.add(11,kt)\n        tail_early_bad = false')
        patch('if combo_dirty or hud_dirty then flush_hud(false, now_real) end','local tt=KB.t(); if combo_dirty or hud_dirty then flush_hud(false, now_real) end;KB.add(6,tt);tt=KB.t()')
        patch('if hb.dirty then flush_hit_bar(now_real, false) end','if hb.dirty then flush_hit_bar(now_real, false) end;KB.add(14,tt);tt=KB.t()')
        patch('tick_visual_anim(now_real, false) end','tick_visual_anim(now_real, false) end;KB.add(7,tt)')
        src=prefix+src
    for step in (12, 32):
        call = f"collectgarbage('step',{step})"
        patch(f"                {call}", f"                local tt=KB.t();{call};KB.add(10,tt)", False)
    for period, step in ((8, 16), (16, 8)):
        call = f"collectgarbage('step',{step})"
        patch(f"if gcTick>={period} then gcTick=0; {call} end",
              f"if gcTick>={period} then gcTick=0; local tt=KB.t();{call};KB.add(10,tt) end", False)
    patch('            update(...)\n            if notePool','            KB.begin(); local tt=KB.t(); update(...); KB.add(8,tt)\n            if notePool')
    patch('if not finished then return hit(...) end','if not finished then KB.hits=KB.hits+1;local t=KB.t();hit(...);KB.add(9,t) end')
    patch('if not finished then return input(...) end','if not finished then local t=KB.t();input(...);KB.add(13,t) end')
    patch('        unsubscribe()\n        if finish then','        kbFinish();unsubscribe()\n        if finish then')
    if independent:
        # Marlo normally bypasses the input engine. Keep the game's automatic
        # input but opt this instrumented copy into the human score path.
        patch('if is_auto or skip_notes then return end',
              'if skip_notes then return end;is_auto=false')
        hook = 'use_independent_engine = (not is_auto) and (chart_notes ~= nil) and (#chart_notes > 0)'
        patch(hook,hook + '\n        Game:Log("KBPROF '+name+' engine="..tostring(use_independent_engine).." n="..tostring(chart_notes and #chart_notes))')
    return src


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('player', type=Path, help='isolated test player directory')
    parser.add_argument('pack', type=Path, help='converter-generated MSP')
    parser.add_argument('chart', help='fixture filename under chart/SkinCheck/0')
    parser.add_argument('--host', type=Path, default=here.parent/'work/unity-smoke-host.py')
    parser.add_argument('--seconds', type=float, default=39.7)
    parser.add_argument('--fps', type=int, default=10000)
    parser.add_argument('--independent', action='store_true')
    parser.add_argument('--raw', action='store_true', help='run the original package unchanged')
    args = parser.parse_args()
    player = args.player.resolve()
    base = player/'chart/SkinCheck/0'
    if not all((player/f).is_file() for f in ('draw-camera.flag','auto-play.flag')) or not args.host.is_file():
        parser.error('the isolated player and the camera-enabled test host are required')
    if Path(args.chart).name != args.chart or not (base/args.chart).is_file():
        parser.error('expected a chart filename from the local SkinCheck fixture')
    if args.raw and args.independent:
        parser.error('forcing the independent engine requires an instrumented test copy')
    if not (3 <= args.seconds <= 155 and 30 <= args.fps <= 10000):
        parser.error('duration must be 3..155 s, frame limit 30..10000')
    tag = 'kb'+uuid.uuid4().hex[:10]
    pack = args.pack.resolve()
    with tempfile.TemporaryDirectory() as d:
        scratch = Path(d)
        if not args.raw:
            copy = scratch/(tag+'.msp')
            with zipfile.ZipFile(pack) as src, zipfile.ZipFile(copy,'w') as out:
                for n in src.namelist():
                    data = src.read(n)
                    if n == 'key-skin.lua':
                        code = data.decode('utf-8-sig').replace('\r\n','\n')
                        data = instrument(code,tag,args.independent).encode('utf8')
                    out.writestr(n,data)
            pack = copy
        script = (here/'autoplay-frame-probe.lua').read_text(encoding='utf-8')
        values = dict(PACK_PATH=pack.as_posix(),CHART_NAME=args.chart,PROBE_TAG=tag,
                      PROBE_END=int(args.seconds*1000),PROBE_FPS=args.fps)
        script = re.sub(r'\b(?:'+ '|'.join(values)+r')\b',
                        lambda m: json.dumps(values[m[0]],ensure_ascii=False),script)
        runner = scratch/'autoplay.lua'
        runner.write_text(script,encoding='utf8')
        logs = {p:p.stat().st_size for p in (player/'log').glob('*.log')}
        result = subprocess.run([sys.executable,args.host,player,runner],capture_output=True,timeout=225)
        status = player/('probe-'+tag+'.log')
        scene = status.read_text(encoding='utf-8-sig') if status.exists() else ''
        print(scene,end='')
        lines = []
        for log in (player/'log').glob('*.log'):
            delta = log.read_bytes()[logs.get(log,0):].decode('utf8','replace')
            for line in delta.splitlines():
                if 'KBPROF '+tag in line or 'LuaException:' in line:
                    lines.append(line)
        print(*lines,sep='\n')
        if result.returncode or 'PASS' not in scene or 'AUTO true' not in scene or any('LuaException:' in l for l in lines):
            raise SystemExit('autoplay failed: '+(result.stdout+result.stderr).decode('utf8','replace')[-500:])
        if not args.raw and not any('summary n=' in l for l in lines):
            raise SystemExit('probe did not report a summary')
        if args.independent and not any('engine=true' in l for l in lines):
            raise SystemExit('independent engine not active')


if __name__ == '__main__':
    main()
