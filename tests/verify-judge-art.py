"""Converter regressions for per-key, transparent and missing osu! judgments.
Run python tests/verify-judge-art.py [path/to/xlua.dll] after building.
"""
import runpy
import sys
import tempfile
from pathlib import Path
from zipfile import ZipFile

here = Path(__file__).resolve().parent
helpers = runpy.run_path(str(here / "verify-osu.py"))
runtime = runpy.run_path(str(here / "verify-runtime.py"))
message = runtime["message"]
png = helpers["png_bytes"]


def convert(src, dest, *args, target="v"):
    code, output, err = helpers["run_cli"]("--convert", "--to", target, "--out", str(dest),
                                           "--osu-sim", "--osu-judge6", *args, str(src))
    assert code == 0, (output, err)
    packs = {}
    for pack in dest.glob("*.msp"):
        with ZipFile(pack) as z:
            model = message(z.read("info.asm"))
            assert any(8 in field for field in model[2])
            modules = {}
            for raw in model[3]:
                m = message(raw)
                name = message(m[3][0])[3][0].decode()
                if name.startswith("kb_osu_j"):
                    assert name not in modules
                modules[name] = m
            assert sum(m[1][0] == 7 for m in modules.values()) == 1
            k = message(message(model[1][0])[7][0])[4][0]
            assert k not in packs
            packs[k] = (pack, modules)
            lua = z.read("key-skin.lua").decode()
            assert lua.count("KeyBridge-OsuSim-Begin") == 1
            assert "KBPROF" not in lua
            if len(sys.argv) > 1:
                runtime["run_lua"](Path(sys.argv[1]), lua)
    return packs


with tempfile.TemporaryDirectory() as temp:
    d = Path(temp)
    original = d / "source.osk"
    helpers["build_synthetic_osu_skin"](original, keys_list=(4, 6), duplicate_4k=False)
    with ZipFile(original) as z:
        assets = {n: z.read(n) for n in z.namelist() if not n.startswith("mania-hit")}
    standard = png(40, 10, (111, 222, 130, 255))
    assets["hit300g-0.png"] = standard
    missing = d / "missing.osk"
    with ZipFile(missing, "w") as z:
        for n, data in assets.items():
            z.writestr(n, data)
    source = d / "art.osk"
    blank = png(1, 1, (0, 0, 0, 0))
    first = png(80, 30, (200, 210, 220, 255))
    second = png(80, 30, (100, 180, 230, 255))
    six = png(96, 40, (40, 120, 200, 255))
    assets["skin.ini"] = (assets["skin.ini"]
        .replace(b"Keys: 4", b"Keys: 4\r\nHit300g: custom/first\r\nHit300: _blank")
        .replace(b"Keys: 6", b"Keys: 6\r\nHit300g: custom/six\r\nHit200: removed"))
    assets.update({"custom/first-0@2x.png": first, "custom/first-1@2x.png": second,
                   "custom/first.png": blank, "custom/six.png": six,
                   "mania-hit200-0.png": second, "mania-hit300.png": first})
    with ZipFile(source, "w") as z:
        for n, data in assets.items():
            z.writestr(n, data)
    auto = convert(source, d / "auto")
    assert sorted(auto) == [4, 6]
    for packs in (auto, convert(missing, d / "custom", "--osu-judge-source", str(source))):
        for k, (pack, modules) in packs.items():
            with ZipFile(pack) as z:
                assert z.read("kb_osu_j1.png") == (first if k == 4 else six)
                assert z.read("kb_osu_j3.png") == second
                if k == 4:
                    assert z.read("kb_osu_j1-1.png") == second
                    assert modules["kb_osu_j1"][2] == [5002]
                    assert message(modules["kb_osu_j1"][7][0])[4] == [60]
                    assert helpers["png_top_opaque_y"](z.read("kb_osu_j2.png")) == -1
                else:
                    assert z.read("kb_osu_j2.png") == first
                j = message(modules["kb_osu_j1"][6][0])
                if "judge-1" in modules:
                    native = message(modules["judge-1"][6][0])
                    assert (j[4], j[5]) == (native[4], native[5])
    fallback = convert(missing, d / "missing")
    universal = convert(source, d / "universal", "--judge", "universal")
    for k in (4, 6):
        with ZipFile(fallback[k][0]) as z, ZipFile(universal[k][0]) as u:
            for i in range(1, 7):
                name = f"kb_osu_j{i}.png"
                assert z.read(name) == u.read(name) and z.read(name) != standard
    revised = convert(auto[4][0], d / "update", target="lncut")
    with ZipFile(revised[4][0]) as z:
        assert z.read("kb_osu_j1-1.png") == second
        assert revised[4][1]["kb_osu_j1"][2] == [5002]
    hidden = convert(source, d / "hidden", "--judge", "hide300g", "--osu-judge-preset", "otya")
    with ZipFile(hidden[6][0]) as z:
        assert helpers["png_top_opaque_y"](z.read("kb_osu_j1.png")) == -1
    print("Per-key judgment art, animation, blank override, missing art, default, hide and re-export OK")
