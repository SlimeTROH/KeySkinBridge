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
    # Switching a generated panel from animated art to a static preset must
    # resize the four fallback grades without accumulating old frame files.
    art = folder / "anim.osk"
    with zipfile.ZipFile(art, "w") as z:
        z.writestr("skin.ini", "[Mania]\\nKeys: 4")
        for i in range(3):
            z.writestr(f"mania-hit300g-{i}.png", helpers["png"](width=40, height=32))
    convert(folder/"anim", "--to", "lncut", "--osu-judge-source", art, before)
    animated = next((folder/"anim").glob("*.msp"))
    with zipfile.ZipFile(animated) as z:
        assert "kb_osu_j1-2.png" in z.namelist()
    convert(folder/"static", "--to", "lncut", "--osu-judge-preset", "otya", animated)
    msg = helpers["message"]
    def modules(z):
        return [msg(b) for b in msg(z.read("info.asm"))[3]]
    def name(m):
        return msg(m[3][0]).get(3,[b""])[0].decode()
    with zipfile.ZipFile(next((folder/"static").glob("*.msp"))) as z:
        assert not any(n.startswith("kb_osu_j1-") for n in z.namelist())
        mods = modules(z)
        tick_names = [name(m) for m in mods if name(m).startswith("kb_hb_t")]
        assert len(tick_names)==60 and set(tick_names)=={f"kb_hb_t{i}" for i in range(1,61)}
        fallback, = [m for m in mods if name(m)=="kb_native_judge"]
        images = msg(fallback[9][0])[1]
        assert len(images)==4
        for raw, idx in zip(images,(1,3,4,6)):
            image = msg(raw)
            assert image[3]==[1] and image[12]==[idx]
            assert image[11][0]+str(idx).encode()+b".png"==image[1][0]
            assert image[1][0].decode() in z.namelist()
            node, = [m for m in mods if name(m)==f"kb_osu_j{idx}"]
            for field in (6,7):
                assert msg(raw)[field]==msg(node[7][0])[field]

    # Add native panels with missing metadata, duplicate names and an
    # occupied generated name. Unknown fields must round-trip as well.
    def blob(field,data):
        assert len(data)<128
        return bytes([field*8+2,len(data)])+data
    def panel(label):
        import struct
        meta = blob(3,blob(3,label)) if label else b""
        layout = bytes([37])+struct.pack("<f",30)+bytes([45])+struct.pack("<f",70)
        grade = bytes([53])+struct.pack("<f",20)+bytes([61])+struct.pack("<f",10)
        return blob(3,bytes([8,7,16,192,37])+meta+blob(6,layout)+blob(9,blob(1,grade))+bytes([120,42]))
    convert(folder/"bare",src)
    bare = next((folder/"bare").glob("*.msp"))
    for count in (1,4):
        fixture = folder/f"panel{count}.msp"
        with zipfile.ZipFile(bare) as srczip, zipfile.ZipFile(fixture,"w") as z:
            for n in srczip.namelist():
                b=srczip.read(n)
                if n=="info.asm":
                    b+=b"".join(panel(t) for t in [b"",b"dup",b"dup",b"kb_orig_judge_1"][:count])
                z.writestr(n,b)
        dest=folder/f"native{count}"
        convert(dest,"--to","lncut","--osu-judge6",fixture)
        pack=next(dest.glob("*.msp"))
        with zipfile.ZipFile(pack) as z:
            mods=modules(z)
            if count==1:
                target, = [m for m in mods if name(m)=="kb_osu_j1"]
                layout=msg(target[6][0])
                assert (layout[4][0],layout[5][0])==(40,65)
            native=[m for m in mods if m.get(15)==[42]]
            names=[name(m) for m in native]
            assert len(set(names))==count and all(names)
            assert all("'"+n+"'" in script(pack).split("nativeNames = {",1)[1].split("}",1)[0] for n in names)
    print("Fallback grade dimensions, obsolete frames and native judge aliases OK")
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

