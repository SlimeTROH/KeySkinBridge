"""Use a synthetic skin to check CLI layout, touch regions and judgement defaults."""
import re
import runpy
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path

helpers = runpy.run_path(str(Path(__file__).with_name("verify-runtime.py")))
msg = helpers["message"]
exe = Path(sys.argv[1]).resolve()


def skin(name, touch=False, offset=0):
    path = root / (name + ".msz")
    lines = ["@unit 720", "note-[1-4]", "  type=2", "  anchor=4", "  size=90,36",
             "  tex=cap.png", "  tex2=cap.png", "  tex3=cap.png"]
    for i, x in enumerate((490, 590, 690, 790), start=1):
        lines.extend([f"note-{i}", f"  pos={x+offset},740", f"  pos2={x},80",
                      f"key-{i}", "  anchor=4", "  tex=cap.png", f"  pos={x},77", "  size=100,48"])
    if touch:
        lines.extend(["touch", "  type=1"] + [f"  rect{i+1}={320*i},0,320,200" for i in range(4)])
    with zipfile.ZipFile(path, "w") as z:
        z.writestr("cap.png", helpers["png"](width=8, height=8))
        z.writestr("script-key-4K.mui", "\n".join(lines))
    return path


def export(source, name, *flags, target="v", reject=False):
    dest = root/name
    run = subprocess.run([str(exe), "--convert", "--out", str(dest), "--to", target, *flags,
                          str(source)], capture_output=True, timeout=30)
    files = list(dest.glob("*.osk" if target=="osu" else "*.ms*"))
    if reject:
        assert run.returncode and not files, (name, run.stdout)
        return
    assert run.returncode == 0 and len(files) == 1, (name, run.stdout, run.stderr)
    return files[0]


def get(row, field, default=0):
    return row.get(field, [default])[-1]


def check(path, center, width, custom=False, hud=None, hands=False):
    with zipfile.ZipFile(path) as z:
        model = msg(z.read("info.asm"))
        lua = z.read(get(msg(get(model, 1)), 23).decode()).decode()
    assert lua.count("KeyBridge-Track-Begin") == 1
    assert "PlayNoteKeySkin in charge" in lua
    assert f"local center,width={center/100:g},{width/100:g}" in lua
    assert "baseScale.x*ratio" not in lua
    assert (b"\x14" in b"".join(model[2]))
    regions, keys, flags = {}, {}, {}
    for item in model[3]:
        mod = msg(item)
        name = get(msg(get(mod, 3)), 3, b"").decode()
        if get(mod, 2) == 4702:
            flags[name] = get(msg(get(mod, 12)), 3)
        if get(mod, 1) == 10 or re.match(r"^key-\d+$", name):
            p, img = msg(get(mod, 6)), msg(get(mod, 7))
            pos, w = get(p, 4), get(img, 6)
            if get(mod, 1) == 10:
                lane = get(img, 12)
                assert lane not in regions
                regions[lane] = pos
                assert abs(get(img, 7)-(200/7.2 if custom else 100)) < .001
                assert abs(w-width/4) < .001
            else:
                keys[int(name[4:])] = pos+(.5-get(p, 2)%3*.5)*w
    for lane in range(1, 5):
        left = center-width/2+(lane-1)*width/4
        assert abs(regions[lane]-left) < .001, regions
        assert abs(keys[lane]-left-width/8) < .001, keys
    names = ("Osu 6档判定显示", "显示 Malody 原判定图", "Osu 连击替换原连击")
    actual = tuple(next((v for k,v in flags.items() if k.startswith(prefix)), None) for prefix in names)
    assert actual == (hud or (None,)*3), actual
    if hands:
        assert lua.count("KeyBridge-SmallHands-Begin") == 1
        assert lua.index("KeyBridge-Track-Begin") < lua.index("KeyBridge-SmallHands-Begin")
        assert re.search(r"""\[['"]touch-1['"]\]=10(?:[,.}])""", lua)


with tempfile.TemporaryDirectory() as temp:
    root = Path(temp)
    original = skin("plain")
    edited = export(original, "placed", "--track", "65,40", "--small-hands", "70", "--osu-sim")
    check(edited, 65, 40, hud=(0, 0, 0), hands=True)
    installed = root/"installed"
    with zipfile.ZipFile(edited) as z:
        z.extractall(installed)
    prior = (installed/"info.asm").read_bytes()
    again = export(installed, "again", "--track", "25,40", "--osu-judge6", "--osu-combo")
    check(again, 25, 40, hud=(1, 0, 1), hands=True)
    assert prior == (installed/"info.asm").read_bytes()
    authored = export(skin("touch", True), "replace", "--track", "50,60", "--malody-judge")
    check(authored, 50, 60, custom=True, hud=(0, 1, 0))
    old = export(original, "legacy", "--track", "30,40", target="4x")
    restored = export(old, "restored")
    check(restored, 30, 40)
    back = export(restored, "reverse", target="4x")
    with zipfile.ZipFile(back) as z:
        mui = z.read("script-key-4K.mui").decode("utf-8-sig")
        for i,x in enumerate((192, 320, 448, 576), start=1):
            match = re.search(rf"(?m)^note-{i}\s*\n(?:[ \t]+.*\n)*?[ \t]+pos2=([0-9.]+),",mui)
            assert match and abs(float(match[1])-x)<.1, mui[:1900]
    # Locked (field 1) is independent from Use3D (field 3).
    v = runpy.run_path(str(Path(__file__).with_name("verify-reverse.py")))
    for angled in (False, True):
        src = root/("locked-" + str(angled) + ".msp")
        model = v["build_synthetic_v_skin"](4, use3d=angled, angle=30, include_lua=False)
        v["write_zip"](src,model)
        result = export(src,"v-locked-"+str(angled),"--track","65,36","--osu-sim",reject=angled)
        if not angled:
            with zipfile.ZipFile(result) as z:
                root_msg = msg(z.read("info.asm"))
                meta = msg(get(root_msg,1))
                assert get(msg(get(meta,7)),1)==1 and get(msg(get(meta,7)),3)==0
                assert b"local center,width=0.65,0.36" in z.read(get(meta,23).decode())
    osu = runpy.run_path(str(Path(__file__).with_name("verify-osu.py")))
    raw = root / "input.osk"
    osu["build_synthetic_osu_skin"](raw, keys_list=(4,6), duplicate_4k=False)
    for file in [export(raw, "same-osu", "--track", "70,40", target="osu"),
                 export(original, "new-osu", "--track", "70,40", target="osu")]:
        with zipfile.ZipFile(file) as z:
            ini = z.read(next(n for n in z.namelist() if n.endswith("skin.ini"))).decode("utf-8-sig")
            sections = osu["parse_ini_mania"](ini)
            assert len(sections) == (2 if "same-osu" in file.parts else 1)
            for props in sections.values():
                assert int(props["ColumnStart"]) == 427, props
                assert sum(sum(map(int,props[k].split(","))) for k in ("ColumnWidth","ColumnSpacing")) == 341
    export(skin("sloped", offset=52), "sloped-out", "--track", "50,40", reject=True)
    export(original, "outside", "--track", "10,40", reject=True)
    print("Tracks OK: native notes, touch, defaults, installed V, viewport, re-edit, 4.x round-trip, rejection.")
