"""Check the real embedded OsuSim and SceneCleanup callbacks without a Unity process.
Usage: python tests/verify-osusim-end.py PATH_TO_EXE PATH_TO_xlua.dll
"""
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import zipfile

helpers = runpy.run_path(str(Path(__file__).with_name("verify-runtime.py")))
exe, dll = (Path(arg).resolve() for arg in sys.argv[1:3])


def convert(dest, *args, code=0):
    p = subprocess.run([str(exe), "--convert", "--out", str(dest), *args], capture_output=True)
    assert p.returncode == code, (p.stdout, p.stderr)


def script(package):
    with zipfile.ZipFile(package) as z:
        return z.read(next(n for n in z.namelist() if n.endswith(".lua"))).decode("utf-8-sig")


with tempfile.TemporaryDirectory() as d:
    folder = Path(d)
    src = folder / "source.msz"
    with zipfile.ZipFile(src, "w") as z:
        z.writestr("tap.png", helpers["png"]())
        lines = ["@unit 720"]
        for lane in range(1, 5):
            x = 390 + lane * 100
            lines.extend([f"note-{lane}", "  tex=tap.png", "  tex2=tap.png", "  tex3=tap.png",
                          "  anchor=4", "  type=2", f"  pos={x},720", f"  pos2={x},100", "  size=100,50"])
        z.writestr("script-key-4K.mui", "\n".join(lines))
    for flag, value in (("--osu-od", "NaN"), ("--ln-cut", "NaN"), ("--osu-score-pos", "NaN,0"),
                        ("--osu-jcnt-pos", "20,10,13")):
        convert(folder, flag, value, src, code=2)
    convert(folder, "--osu-sim", "--osu-score-pos", "0,0,18", src)
    before = next(folder.glob("*.msp"))
    helpers["run_lua"](dll, script(before))
    convert(folder / "updated", "--to", "lncut", "--osu-sim", before)
    convert(folder / "cut", "--to", "lncut", "--ln-cut", "55", next((folder / "updated").glob("*.msp")))
    lua = script(next((folder / "cut").glob("*.msp")))
    assert lua.count("KeyBridge-OsuSim-Begin") == lua.count("KeyBridge-OsuSim-End") == 1
    helpers["run_lua"](dll, lua)
    sim = lua.split("-- [KeyBridge-OsuSim-Begin]", 1)[1].split("-- [KeyBridge-OsuSim-End]", 1)[0]
    cleanup = lua[lua.index("-- Ordinary Key skips the skin OnFinish binding."):]
    # Supply fake scene events, no game/mod binaries beyond the Lua interpreter.
    # Force a single pending miss, then force a failure partway through overlay creation.
    prelude = r'''
local removed, created, destroyed, completion, disabled = 0, 0, 0
local function nothing() end
local function id(a) return a end
local event = { AddListener=function(_,cb) completion=cb end }
local player = {onFinish=event}
local scene = {destroyCancellationToken={Register=function(_,fn)
    disabled=fn
    return {Dispose=nothing}
end}}
local function removeUnityListener(ev,fn) assert(ev==event and fn==completion); removed=removed+1 end
Game={Time=function() return 1000 end,Log=nothing}
typeof=id
xlua={load_assembly=nothing}
CS={
    Malody={Play={ChartPlayer="player"},Scene={ScenePlay="scene"}},
    System={Array={CreateInstance=function() return {} end},Object={},Reflection={BindingFlags={__CastFrom=id}},
            Type={GetType=function() return {} end}},
    UnityEngine={Events={UnityAction=id},GameObject=setmetatable({Find=nothing},{
        __call=function() created=created+1; return {AddComponent=function() error("mock construction error") end} end}),
        Object={FindObjectOfType=function(t) if t=="scene" then return scene else return player end end,
        DontDestroyOnLoad=nothing,Destroy=function() destroyed=destroyed+1 end}}
}
'''
    # Local test accessors only; leave the callback and engine bodies intact.
    access = r'''
    function Init()
        active=true
        show_result_card=true
        cached_tmp_font={}
        use_independent_engine=true
        chart_notes={{st=1000,en=1000,col=1,hold=false}}
        reset_state()
    end
    function misses() return counts[6] end
    function disable_card() show_result_card=false end
end
installKeyBridgeOsuSim()
'''
    checks = r'''
Init()
assert(misses()==0 and completion and disabled)
completion()
assert(misses()==1,"the final deadline must be scored before building the card")
assert(created==1 and destroyed==1,"failed overlay must not leak")
assert(removed==1)
disabled()
assert(created==1)
Init()
disabled()
assert(misses()==0 and created==1,"pause-menu exits must not show a card")
Init()
disable_card()
completion()
assert(created==1 and removed==3,"disabled overlay or stale listener")
'''
    helpers["run_lua"](dll, prelude + sim.rstrip().rsplit("\nend", 1)[0] + "\n" + access + cleanup + "\n" + checks)
    print("OsuSim CLI validation, reinjection, last miss, stop, disabled card and partial cleanup OK")

