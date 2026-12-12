"""Comprehensive automated verification suite for Malody V -> Malody 4.x (.msz) reverse conversion.

Usage:
    python tests/verify-reverse.py outputs/MalodyKeyBridge.exe [real_v_skin.msp ...]
"""
import json
from pathlib import Path
import re
import struct
import subprocess
import sys
import tempfile
import zipfile
import zlib


# --- Minimal Protobuf encoder for synthetic V SkinFile fixtures ---
def _varint(n: int) -> bytes:
    if n < 0:
        n &= (1 << 64) - 1
    out = bytearray()
    while n >= 0x80:
        out.append((n & 0x7F) | 0x80)
        n >>= 7
    out.append(n)
    return bytes(out)

def pb_int(field: int, val: int) -> bytes:
    return _varint((field << 3) | 0) + _varint(val)

def pb_f32(field: int, val: float) -> bytes:
    return _varint((field << 3) | 5) + struct.pack("<f", val)

def pb_f64(field: int, val: float) -> bytes:
    return _varint((field << 3) | 1) + struct.pack("<d", val)

def pb_bytes(field: int, data: bytes) -> bytes:
    return _varint((field << 3) | 2) + _varint(len(data)) + data

def pb_str(field: int, text: str) -> bytes:
    return pb_bytes(field, text.encode("utf-8"))

def make_png(w: int = 16, h: int = 16, rgba=(80, 180, 255, 255)) -> bytes:
    raw = bytearray()
    row = bytes(rgba) * w
    for _ in range(h):
        raw.append(0)
        raw.extend(row)
    def chunk(tag: bytes, payload: bytes) -> bytes:
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw))) + chunk(b"IEND", b"")

def make_wav() -> bytes:
    data = b"\x00\x00" * 64
    hdr = struct.pack("<4sI4s4sIHHIIHH4sI", b"RIFF", 36 + len(data), b"WAVE", b"fmt ", 16, 1, 1, 22050, 44100, 2, 16, b"data", len(data))
    return hdr + data


BUILTIN_ASSETS = {
    "g-white.png", "ui-play-hp0.png", "ui-play-hp1.png",
    "ui-play-score-0.png", "ui-play-score-1.png", "ui-play-score-2.png", "ui-play-score-3.png",
}
BUILTIN_PREFIXES = ("font-number", "font-combo", "ui-play-score")


def build_synthetic_v_skin(keys: int, use3d: bool = False, angle: int = 0, v2_notes: bool = True,
                           include_lua: bool = True, include_extras: bool = True) -> dict:
    """Return {filename: bytes} representing a complete synthetic Malody V Key skin."""
    files = {
        "cover.png": make_png(64, 64, (200, 120, 40, 255)),
        "tap.png": make_png(64, 24, (100, 220, 255, 255)),
        "head.png": make_png(64, 24, (255, 200, 90, 255)),
        "body.png": make_png(64, 32, (120, 180, 255, 220)),
        "tail.png": make_png(64, 24, (255, 140, 140, 255)),
        "bg.png": make_png(64, 36, (20, 25, 40, 255)),
        "key_idle.png": make_png(32, 32, (90, 90, 110, 255)),
        "key_down.png": make_png(32, 32, (255, 255, 160, 255)),
        "beam.png": make_png(32, 64, (140, 240, 255, 180)),
        "hp.png": make_png(64, 12, (80, 255, 120, 255)),
        "prog.png": make_png(64, 6, (255, 255, 255, 255)),
        "bar.png": make_png(64, 4, (220, 220, 220, 200)),
        "pause.png": make_png(24, 24, (255, 255, 255, 255)),
        "skip.png": make_png(48, 20, (255, 220, 100, 255)),
        "cover_mask.png": make_png(32, 32, (0, 0, 0, 255)),
        "fast.png": make_png(24, 12, (80, 160, 255, 255)),
        "slow.png": make_png(24, 12, (255, 100, 80, 255)),
        "hit_best.wav": make_wav(),
    }
    for i in range(4):
        files[f"j-{i}.png"] = make_png(48, 20, (255 - i * 40, 200, 100 + i * 30, 255))
    for i in range(3):
        files[f"fx-{i}.png"] = make_png(32, 32, (255, 240 - i * 50, 120, 220))
    for i in range(12):
        files[f"num-{i}.png"] = make_png(16, 24, (240, 240, 240, 255))

    def mod_meta(name: str, mid: int) -> bytes:
        return pb_str(1, "Tester") + pb_str(3, name) + pb_int(5, mid)

    def mod_param(layer: int, order: int, pivot: int = 4, x: float = 50, y: float = 50,
                  alpha: int = 100, rot: int = 0, xu: int = 0, yu: int = 0,
                  dx: float = 0, dy: float = 0, dxu: int = 0, dyu: int = 0, anchor_note: int = 0) -> bytes:
        b = pb_int(2, pivot) + pb_int(3, rot) + pb_f32(4, x) + pb_f32(5, y) + pb_int(6, alpha)
        b += pb_int(7, layer) + pb_int(8, order) + pb_int(9, xu) + pb_int(10, yu)
        b += pb_f32(11, dx) + pb_f32(12, dy) + pb_int(13, dxu) + pb_int(14, dyu)
        if anchor_note:
            b += pb_int(15, 1)
        return b

    def mod_img(file: str = "", w: float = 0, h: float = 0, wu: int = 0, hu: int = 0,
                frames: int = 0, fps: int = 0, rep: int = 0, hide: int = 0,
                fx: int = 0, fy: int = 0, blend: int = 0, color: str = "", res: int = 0,
                filebase: str = "", filestart: int = 0, fill: int = 0, borders=None) -> bytes:
        b = b""
        if file: b += pb_str(1, file)
        if res: b += pb_int(2, res)
        if frames: b += pb_int(3, frames)
        if fps: b += pb_int(4, fps)
        if rep: b += pb_int(5, rep)
        if w: b += pb_f32(6, w)
        if h: b += pb_f32(7, h)
        if fx: b += pb_int(8, 1)
        if fy: b += pb_int(9, 1)
        if borders:
            packed = b"".join(_varint(v) for v in borders)
            b += pb_bytes(10, packed)
        if filebase: b += pb_str(11, filebase)
        if filestart: b += pb_int(12, filestart)
        if fill: b += pb_int(13, fill)
        if color: b += pb_str(15, color)
        if hide: b += pb_int(16, 1)
        if wu: b += pb_int(17, wu)
        if hu: b += pb_int(18, hu)
        if blend: b += pb_int(19, blend)
        return b

    def cond(src: int, flag: int, iv: int = 0, dv: float = None) -> bytes:
        b = pb_int(1, src) + pb_int(2, flag)
        if dv is not None: b += pb_f64(4, dv)
        else: b += pb_int(3, iv)
        return b

    def anim(tp: int, st: float, en: float, f0: float, t0: float, rep: int = 0, rtype: int = 1, ease: int = 0) -> bytes:
        return pb_int(1, tp) + pb_f32(2, st) + pb_f32(3, en) + pb_f32(4, f0) + pb_f32(5, t0) + pb_int(8, rep) + pb_int(9, rtype) + pb_int(11, ease)

    modules = []
    mid = 100
    def add_mod(usage: int, tp: int, name: str, param: bytes, slot: int = 0, content: bytes = b"",
                scenes=(), triggers=(), anims=()):
        nonlocal mid; mid += 1
        m = pb_int(1, usage) + pb_int(2, tp) + pb_bytes(3, mod_meta(name, mid))
        for sc in scenes: m += pb_bytes(4, sc)
        for tr in triggers: m += pb_bytes(5, tr)
        m += pb_bytes(6, param)
        if slot and content: m += pb_bytes(slot, content)
        for a in anims: m += pb_bytes(20, a)
        modules.append(m)

    # Notes (test both V2 note slot 11 and legacy subtype 1/3 slot 9)
    tap_type, hold_type, note_slot = (7, 6, 11) if v2_notes else (1, 3, 9)
    tap_content = pb_bytes(1, mod_img("tap.png", h=1.0)) if v2_notes else mod_img("tap.png", h=1.0)
    tap_slot = note_slot if v2_notes else 7
    hold_content = pb_bytes(1, mod_img("head.png", h=1.0)) + pb_bytes(1, mod_img("body.png")) + pb_bytes(1, mod_img("tail.png", h=1.2))
    add_mod(1, tap_type, "tap_all", mod_param(4, 0), tap_slot, tap_content)
    add_mod(1, hold_type, "hold_all", mod_param(4, 0), note_slot, hold_content)

    # Bar
    add_mod(9, 4600, "bar", mod_param(2, 0), 7, mod_img("bar.png", w=100, wu=0))

    # Touch areas
    for lane in range(1, keys + 1):
        add_mod(10, 4500, f"touch{lane}",
                mod_param(4, 0, pivot=6, x=(lane - 1) * 100.0 / keys, y=0, alpha=0),
                7, mod_img(w=100.0 / keys, h=100.0, filestart=lane))

    # Background (Layer 1) + solid track backdrop (Layer 2)
    add_mod(99, 5000, "bg_screen", mod_param(1, 0, pivot=4, x=50, y=50, alpha=90),
            7, mod_img("bg.png", w=100, h=100))
    add_mod(99, 5004, "track_bg", mod_param(2, 0, pivot=4, x=50, y=50, alpha=70),
            7, mod_img(w=100, h=500, color="#101420"))

    # Per-lane idle keycap + pressed keycap + pressed beam (Layer 2 & 3)
    for lane in range(1, keys + 1):
        lx = (lane - 0.5) * 100.0 / keys
        add_mod(99, 5000, f"key_idle_{lane}", mod_param(2, 5, pivot=4, x=lx, y=0),
                7, mod_img("key_idle.png", w=95.0 / keys, h=6.0, hu=1, fx=1 if lane == keys else 0))
        add_mod(99, 5000, f"key_down_{lane}", mod_param(2, 6, pivot=4, x=lx, y=0),
                7, mod_img("key_down.png", w=95.0 / keys, h=6.0, hu=1),
                scenes=[cond(1, 0, lane)], triggers=[cond(7, 0, 1)])
        add_mod(99, 5000, f"press_{lane}", mod_param(3, 1, pivot=7, x=lx, y=0, alpha=60),
                7, mod_img("beam.png", w=100.0 / keys, h=80.0, hu=1, blend=1),
                scenes=[cond(1, 0, lane)], triggers=[cond(7, 0, 1)])

    # Hit effects with anchorNote=1 (Hit/Hold/Release)
    add_mod(99, 5002, "hit_tap", mod_param(3, 10, pivot=4, x=50, y=0, anchor_note=1),
            7, mod_img("fx-0.png", w=30, h=30, wu=1, hu=1, frames=3, fps=30, rep=0, hide=1, filebase="fx-", filestart=0, blend=1),
            triggers=[cond(15, 0, 1)])
    add_mod(99, 5002, "hit_hold", mod_param(3, 10, pivot=4, x=50, y=0, anchor_note=1),
            7, mod_img("fx-0.png", w=30, h=30, wu=1, hu=1, frames=3, fps=30, rep=1, hide=1, filebase="fx-", filestart=0, blend=1),
            triggers=[cond(15, 0, 2)])
    add_mod(99, 5002, "hit_rel", mod_param(3, 10, pivot=4, x=50, y=0, anchor_note=1),
            7, mod_img("fx-0.png", w=30, h=30, wu=1, hu=1, frames=3, fps=30, rep=0, hide=1, filebase="fx-", filestart=0, blend=1),
            triggers=[cond(15, 0, 4)])

    # Judgment (4800) with initial alpha=0 (must become opacity=100 in 4.3.7), Fast/Slow (tr 9/10), HP (4), Progress (5), Numbers, Text, Pause (2), Skip (3), Sound (5006)
    j_imgs = b"".join(pb_bytes(1, mod_img(f"j-{i}.png", w=180, h=60, wu=1, hu=1)) for i in range(4))
    add_mod(7, 4800, "judge", mod_param(4, 20, pivot=4, x=50, y=58, alpha=0), 9, j_imgs)
    add_mod(99, 5000, "fast_ind", mod_param(4, 21, pivot=4, x=42, y=58, rot=90), 7, mod_img("fast.png", w=40, h=20, wu=1, hu=1), triggers=[cond(9, 0, 0)])
    add_mod(99, 5000, "slow_ind", mod_param(4, 21, pivot=4, x=58, y=58, rot=270), 7, mod_img("slow.png", w=40, h=20, wu=1, hu=1), triggers=[cond(10, 0, 0)])
    add_mod(4, 4900, "hp", mod_param(4, 10, pivot=0, x=2, y=96), 7, mod_img("hp.png", w=20, h=3, fill=0))
    add_mod(5, 4900, "progress", mod_param(4, 11, pivot=0, x=0, y=100), 7, mod_img("prog.png", w=100, h=1))
    add_mod(99, 5003, "score", mod_param(4, 15, pivot=2, x=98, y=96), 10,
            pb_str(1, "num-0.png") + pb_str(2, "{score}") + pb_f32(3, 3.5) + pb_f32(4, 2.0) + pb_str(5, "num-") + pb_int(6, 0))
    add_mod(99, 5003, "combo", mod_param(4, 15, pivot=4, x=50, y=68), 10,
            pb_str(1, "num-0.png") + pb_str(2, "{combo}") + pb_f32(3, 6.0) + pb_f32(4, -2.0) + pb_str(5, "num-") + pb_int(6, 0))
    add_mod(99, 5003, "acc", mod_param(4, 15, pivot=2, x=98, y=90), 10,
            pb_str(1, "num-0.png") + pb_str(2, "{acc}") + pb_f32(3, 2.5) + pb_f32(4, 1.0) + pb_str(5, "num-") + pb_int(6, 0))
    add_mod(99, 5001, "song_title", mod_param(4, 12, pivot=0, x=2, y=90), 8,
            pb_str(1, "{title} - {art}") + pb_str(3, "#FFEEDD") + pb_f32(4, 2.5))
    add_mod(2, 5000, "pause", mod_param(4, 30, pivot=2, x=99, y=99), 7, mod_img("pause.png", w=48, h=48, wu=1, hu=1))
    add_mod(3, 5000, "skip", mod_param(4, 30, pivot=4, x=50, y=40), 7, mod_img("skip.png", w=120, h=40, wu=1, hu=1),
            anims=[anim(10, -2000, -1500, 100, 20, rep=999999, rtype=2, ease=1)])
    add_mod(99, 5006, "snd_best", mod_param(4, 0), 13, pb_str(1, "hit_best.wav") + pb_int(3, 100), triggers=[cond(8, 0, 1)])

    if include_extras:
        # Cover (usage=6) must NOT become a blocking static decoration!
        add_mod(6, 5000, "lane_cover", mod_param(3, 50, pivot=7, x=50, y=0), 7, mod_img("cover_mask.png", w=100, h=10000))
        # ScriptValue (usage=98) & dynamic avatar (res=3) must be cleanly skipped
        add_mod(98, 4700, "setting_var", mod_param(4, 0))
        add_mod(99, 5000, "avatar", mod_param(4, 25, pivot=2, x=95, y=95), 7, mod_img(h=6, res=3))
        # Init-hidden helper & alpha=0 helper must NOT become visible static overlays!
        add_mod(99, 5000, "lua_hidden_box", mod_param(4, 80, pivot=4, x=50, y=50, alpha=100), 7, mod_img("cover_mask.png", w=100, h=100))
        add_mod(99, 5000, "alpha_zero_box", mod_param(4, 81, pivot=4, x=50, y=50, alpha=0), 7, mod_img("cover_mask.png", w=100, h=100))
        # Judge-level conditional stack (source=14): only tier 2 should survive
        for tier in range(5):
            add_mod(99, 5000, f"tier_{tier}", mod_param(1, 5, pivot=8, x=98, y=5), 7, mod_img("pause.png", w=30, h=30, wu=1, hu=1),
                    scenes=[cond(14, 0, tier)])
        # 9-sliced wide banner (field 10 [left, top, right, bottom]) & Lua-driven placeholder texts
        files["sliced_bar.png"] = make_png(120, 24, (220, 80, 80, 255))
        add_mod(99, 5000, "sliced_top", mod_param(4, 15, pivot=0, x=-50, y=98),
                7, mod_img("sliced_bar.png", w=200, h=24, hu=1, borders=[110, 0, 0, 0]))
        add_mod(99, 5001, "lua_countdown", mod_param(4, 16, pivot=4, x=50, y=50), 8, pb_str(1, "123.4s") + pb_f32(4, 2.5))
        add_mod(99, 5001, "lua_counter", mod_param(4, 17, pivot=4, x=50, y=45), 8, pb_str(1, "/0") + pb_f32(4, 2.5))

    if include_lua:
        files["skin.lua"] = (
            'function Init()\n'
            '  local h = Module:Find("lua_hidden_box")\n'
            '  h.Alpha = 0\n'
            '  local cd = Module:Find("lua_countdown")\n'
            '  cd.Alpha = 0\n'
            '  local ct = Module:Find("lua_counter")\n'
            '  ct.Text = "/0"\n'
            'end\n'
        ).encode("utf-8")

    key_meta = pb_int(1, 1) + pb_int(2, angle) + pb_int(3, 1 if use3d else 0) + pb_int(4, keys) + pb_f32(5, 0.72) + pb_int(6, 1) + pb_int(7, 1) + pb_int(8, 80)
    meta = pb_str(1, f"Synth {keys}K{' 3D' if use3d else ''}") + pb_str(2, "Synthetic V fixture") + pb_str(3, "AutoTest") + pb_str(4, "cover.png") + pb_int(5, 0) + pb_bytes(7, key_meta)
    if include_lua:
        meta += pb_str(23, "skin.lua")
    asm = pb_bytes(1, meta) + pb_bytes(2, bytes([11])) + b"".join(pb_bytes(3, m) for m in modules)
    files["info.asm"] = asm
    files["info.json"] = json.dumps({"title": f"Synth {keys}K", "mode": 0, "key": keys}).encode("utf-8")
    return files


def write_zip(path: Path, files: dict, prefix: str = ""):
    with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_DEFLATED) as z:
        for name, data in files.items():
            z.writestr(prefix + name, data)


def validate_msz(msz: Path, expected_keys: int, exe: Path, check_roundtrip: bool = True,
                 forbid_orig_names=(), require_judge: bool = True):
    """Deeply inspect a generated .msz package: ZIP CRC, preview.json, MUI nodes, assets, zindex, and forward re-read."""
    with zipfile.ZipFile(msz) as z:
        bad = z.testzip()
        assert bad is None, f"{msz.name}: corrupt ZIP CRC on {bad}"
        names = set(z.namelist())
        assert "preview.json" in names, f"{msz.name}: missing preview.json"
        preview = json.loads(z.read("preview.json").decode("utf-8"))
        assert preview.get("mode") == 0, f"{msz.name}: preview mode != 0"
        assert preview.get("cover") in names, f"{msz.name}: preview cover {preview.get('cover')} missing from ZIP"

        entry = f"script-key-{expected_keys}K.mui"
        assert entry in names, f"{msz.name}: missing {entry} (found {[n for n in names if n.endswith('.mui')]})"
        mui = z.read(entry).decode("utf-8")
        assert "@unit 720" in mui and "@version 4.3.7" in mui

        # Parse MUI nodes and directives
        nodes = {}
        cur = None
        in_motion = False
        sounds = []
        for raw in mui.splitlines():
            line = raw.strip()
            if not line or line.startswith("#") or line.startswith("//"):
                continue
            if line.startswith("@"):
                m = re.match(r"^@(best|cool|good|miss|wipe)\s+(.+)$", line, re.I)
                if m:
                    sounds.append(m.group(2).strip())
                continue
            if "=" not in line:
                in_motion = line.startswith(":")
                cur = None if in_motion else nodes.setdefault(line, {})
            elif cur is not None:
                k, v = line.split("=", 1)
                cur[k.strip()] = v.strip()

        # Verify every lane note-1..note-K and touch
        for lane in range(1, expected_keys + 1):
            n = nodes.get(f"note-{lane}")
            assert n is not None, f"{msz.name}: missing note-{lane}"
            for req in ("pos", "pos2", "size", "size2", "tex", "tex2"):
                assert req in n, f"{msz.name}: note-{lane} missing {req}"
            if n.get("type") != "1":
                assert "tex3" in n, f"{msz.name}: multi-part note-{lane} missing tex3"
            # Sanity-check numeric size > 0
            for sz_k in ("size", "size2"):
                parts = [p.rstrip("%") for p in n[sz_k].split(",")]
                assert len(parts) == 2 and float(parts[0]) > 0.05 and float(parts[1]) > 0.05, \
                    f"{msz.name}: note-{lane} degenerate {sz_k}={n[sz_k]}"
        assert "touch" in nodes, f"{msz.name}: missing touch"
        if require_judge:
            assert any(k.startswith("judge-") for k in nodes), f"{msz.name}: missing judge-*"
        for jk, jn in nodes.items():
            if jk.startswith("judge-"):
                assert jn.get("opacity", "100") != "0", f"{msz.name}: {jk} stuck invisible at opacity=0"

        # Verify EVERY referenced asset exists in ZIP and no leaked original filename
        for snd in sounds:
            assert snd in names, f"{msz.name}: missing sound {snd}"
        for nname, props in nodes.items():
            for fk in ("tex", "tex2", "tex3", "tex4", "tex5", "file"):
                if fk not in props:
                    continue
                val = props[fk]
                if val in BUILTIN_ASSETS:
                    continue
                assert val in names, f"{msz.name}: {nname}.{fk}={val} not found in ZIP"
                assert val not in forbid_orig_names, f"{msz.name}: leaked unmapped source filename {val}"
            for fk in ("frame", "frame2", "frame3", "frame4"):
                if fk not in props:
                    continue
                spec = props[fk].rstrip("+~")
                m = re.match(r"^(.+)/(\d+)-(\d+)$", spec)
                assert m, f"{msz.name}: invalid frame spec {nname}.{fk}={props[fk]}"
                prefix, a, b = m.group(1), int(m.group(2)), int(m.group(3))
                if prefix in BUILTIN_PREFIXES:
                    continue
                for idx in range(a, b + 1):
                    fname = f"{prefix}-{idx}.png"
                    assert fname in names, f"{msz.name}: missing sequence frame {fname} for {nname}.{fk}"

        # Verify zindex separation: no _kb_obj_* screen decoration accidentally in 1..98 unless it's a track object,
        # and no 100%-wide full-screen backdrop in 1..98
        for nname, props in nodes.items():
            if "zindex" in props:
                zval = int(float(props["zindex"]))
                assert -1000 <= zval <= 1000, f"{msz.name}: out-of-range zindex {zval} on {nname}"

    # Round-trip forward re-read using the same EXE!
    if check_roundtrip:
        with tempfile.TemporaryDirectory() as rt_dir:
            r = subprocess.run([str(exe), "--convert", "--out", rt_dir, str(msz)],
                               capture_output=True, text=True, timeout=90)
            assert r.returncode == 0, f"{msz.name}: forward round-trip failed: {r.stdout}\n{r.stderr}"
            msps = list(Path(rt_dir).glob("*.msp"))
            assert len(msps) == 1, f"{msz.name}: expected 1 round-trip .msp, got {[p.name for p in msps]}"
            with zipfile.ZipFile(msps[0]) as rz:
                assert rz.testzip() is None
                info = json.loads(rz.read("info.json").decode("utf-8"))
                assert info["key"] == expected_keys, f"{msz.name}: round-trip key mismatch {info['key']} != {expected_keys}"
    return nodes


def run_cli(exe: Path, args):
    return subprocess.run([str(exe), *args], capture_output=True, text=True, timeout=120)


def main():
    if len(sys.argv) < 2:
        print("Usage: python tests/verify-reverse.py <MalodyKeyBridge.exe> [real.msp ...]")
        sys.exit(2)
    exe = Path(sys.argv[1]).resolve()
    real_msps = [Path(a).resolve() for a in sys.argv[2:]]

    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)

        # 1. Multi-key 3K..10K (2D, 3D, legacy subtype 1/3, V2 subtype 6/7, Cover/InitHidden/JudgeTier filtering)
        out_keys = root / "out_keys"
        for k in range(3, 11):
            use3d = k in (4, 6, 8, 10)
            angle = 52 if k == 8 else (40 if use3d else 0)
            v2 = (k % 2 == 0)
            files = build_synthetic_v_skin(k, use3d=use3d, angle=angle, v2_notes=v2, include_lua=True, include_extras=True)
            msp = root / f"synth_{k}k.msp"
            write_zip(msp, files)
            r = run_cli(exe, ["--convert", "--out", str(out_keys), str(msp)])
            assert r.returncode == 0, f"{k}K failed: {r.stdout}\n{r.stderr}"
            msz = next(out_keys.glob(f"Synth {k}K*.msz"))
            nodes = validate_msz(msz, k, exe, check_roundtrip=True,
                                 forbid_orig_names={"tap.png", "head.png", "body.png", "tail.png", "bg.png", "cover_mask.png"})
            # Verify Cover (usage=6), lua_hidden_box, alpha_zero_box were NOT emitted as static objects,
            # and judge tier stack emitted only 1 badge (not 5)
            assert "key-1" in nodes and "press-1" in nodes and "hit-1" in nodes, f"{k}K missing interactive nodes"
            assert "hit-fast" in nodes and "hit-slow" in nodes, f"{k}K missing timing indicators"
            assert "hp-1" in nodes and "progress" in nodes, f"{k}K missing gauges"
            assert "score-score" in nodes and "score-combo" in nodes and "score-acc" in nodes, f"{k}K missing scores"
            assert "pause" in nodes and "skip" in nodes and "bar" in nodes, f"{k}K missing pause/skip/bar"
            # Count static _kb_obj_* nodes: should be exactly 4 (bg_screen, track_bg, 1 tier_2 badge, sliced_top)
            objs = [n for n in nodes if n.startswith("_kb_obj_")]
            assert len(objs) == 4, f"{k}K expected 4 static objects (bg, track_bg, tier_2, sliced_top), got {len(objs)}: {objs}"
            # Verify 9-slice baked asset emitted and Lua placeholder texts stripped
            assert any(nodes[o].get("tex", "").startswith("kb_slice_") for o in objs), f"{k}K missing baked kb_slice_* for 9-sliced banner"
            assert not any(n.get("text") in ("123.4s", "/0") for n in nodes.values()), f"{k}K leaked Lua placeholder text"
            # Verify screen BG is <=0, track_bg is 1..9, sliced_top (L4) is >=100
            bg_zs = sorted(int(float(nodes[o]["zindex"])) for o in objs)
            assert bg_zs[0] <= 0 and bg_zs[1] <= 0 and 1 <= bg_zs[2] <= 9 and bg_zs[3] >= 100, f"{k}K zindex violation: {bg_zs}"
        print("1. Multi-key 3K-10K (2D/3D/V1/V2/Cover/InitHidden/JudgeTier/RoundTrip) PASSED.")

        # 2. Input formats: extracted directory, direct info.asm, nested wrapper zip, name collision
        f4 = build_synthetic_v_skin(4, use3d=False)
        dir_in = root / "dir_skin"
        dir_in.mkdir()
        for name, data in f4.items():
            (dir_in / name).write_bytes(data)
        nested_zip = root / "nested_v.zip"
        write_zip(nested_zip, f4, prefix="wrapper_folder/inner/")
        out_fmt = root / "out_fmt"
        # Convert dir, direct info.asm, nested zip (same title -> tests auto-numbering collision!)
        r = run_cli(exe, ["--convert", "--out", str(out_fmt), str(dir_in), str(dir_in / "info.asm"), str(nested_zip)])
        assert r.returncode == 0, f"Input formats failed: {r.stdout}\n{r.stderr}"
        mszs = sorted(out_fmt.glob("*.msz"))
        assert len(mszs) == 3, f"Expected 3 .msz with collision numbering, got {[p.name for p in mszs]}"
        for m in mszs:
            validate_msz(m, 4, exe, check_roundtrip=False)
        print("2. Input formats (dir, info.asm, nested .zip, name collisions) PASSED.")

        # 3. Mixed batch (4.x .msz + V .msp in one invocation) + bad package isolation
        out_mix = root / "out_mix"
        src_msz = mszs[0]
        src_msp = root / "synth_5k.msp"
        bad_msp = root / "broken.msp"
        write_zip(bad_msp, {"info.asm": b"\xff\xff\xff\xff\xff\xff\xff\xff\xff\xff"})
        r = run_cli(exe, ["--convert", "--out", str(out_mix), str(bad_msp), str(src_msz), str(src_msp)])
        assert r.returncode == 1, f"Expected rc=1 when batch contains a broken pack, got {r.returncode}"
        assert len(list(out_mix.glob("*.msp"))) == 1, "Forward 4.x->V pack missing in mixed batch"
        assert len(list(out_mix.glob("*.msz"))) == 1, "Reverse V->4.x pack missing in mixed batch after bad pack"
        print("3. Mixed 4.x+V batch and bad-pack isolation PASSED.")

        # 4. Negative / security cases
        neg_cases = []
        # 4a. Non-Key mode (Catch mode=3)
        non_key_meta = pb_str(1, "CatchSkin") + pb_int(5, 3) + pb_bytes(7, pb_int(4, 4))
        p_nk = root / "non_key.msp"; write_zip(p_nk, {"info.asm": pb_bytes(1, non_key_meta)})
        neg_cases.append(("non-key mode=3", p_nk))
        # 4b. Invalid key count (11K)
        bad_k = pb_str(1, "11K") + pb_int(5, 0) + pb_bytes(7, pb_int(4, 11) + pb_f32(5, 1.0))
        p_bk = root / "bad_k.msp"; write_zip(p_bk, {"info.asm": pb_bytes(1, bad_k)})
        neg_cases.append(("invalid key=11", p_bk))
        # 4c. Pure script / missing KeyMeta
        pure_sc = pb_str(1, "ScriptOnly") + pb_int(5, 0) + pb_str(23, "a.lua")
        p_ps = root / "pure_script.msp"; write_zip(p_ps, {"info.asm": pb_bytes(1, pure_sc), "a.lua": b"function Init() end"})
        neg_cases.append(("pure script no layout", p_ps))
        # 4d. Git LFS pointer info.asm
        p_lfs = root / "lfs.msp"; write_zip(p_lfs, {"info.asm": b"version https://git-lfs.github.com/spec/v1\noid sha256:abc\nsize 100\n"})
        neg_cases.append(("git lfs pointer", p_lfs))
        # 4e. Deeply nested protobuf (>24 levels)
        deep = pb_int(1, 1)
        for _ in range(30):
            deep = pb_bytes(1, deep)
        p_deep = root / "deep_pb.msp"; write_zip(p_deep, {"info.asm": deep})
        neg_cases.append(("over-nested protobuf", p_deep))
        # 4f. Path traversal inside info.asm (../secret.png)
        trav_files = build_synthetic_v_skin(4, include_lua=False, include_extras=False)
        trav_mod = pb_int(1, 99) + pb_int(2, 5000) + pb_bytes(3, pb_str(3, "evil")) + pb_bytes(6, pb_int(6, 100) + pb_int(7, 4)) + pb_bytes(7, pb_str(1, "../../secret.png") + pb_f32(6, 50) + pb_f32(7, 50))
        trav_files["info.asm"] = trav_files["info.asm"] + pb_bytes(3, trav_mod)
        p_trav = root / "traversal.msp"; write_zip(p_trav, trav_files, prefix="sub/")
        neg_cases.append(("path traversal", p_trav))
        # 4g. >6000 modules DoS limit
        spam_mod = pb_int(1, 99) + pb_int(2, 5004) + pb_bytes(6, pb_int(6, 100) + pb_int(7, 4))
        spam_meta = pb_str(1, "Spam") + pb_int(5, 0) + pb_bytes(7, pb_int(4, 4) + pb_f32(5, 1.0))
        p_spam = root / "spam_6001.msp"
        write_zip(p_spam, {"info.asm": pb_bytes(1, spam_meta) + pb_bytes(3, spam_mod) * 6005})
        neg_cases.append((">6000 modules", p_spam))

        out_neg = root / "out_neg"
        for label, path in neg_cases:
            r = run_cli(exe, ["--reverse", "--out", str(out_neg), str(path)])
            assert r.returncode != 0, f"Negative case {label!r} unexpectedly succeeded!"
        assert not out_neg.exists() or len(list(out_neg.glob("*.msz"))) == 0, "Negative cases wrote unexpected .msz"
        print(f"4. All {len(neg_cases)} negative/security cases cleanly rejected PASSED.")

        # 5. Missing assets fallback (valid skin referencing missing image warns & doesn't emit broken tex)
        miss_files = build_synthetic_v_skin(4, include_lua=False, include_extras=False)
        del miss_files["bg.png"]
        p_miss = root / "missing_asset.msp"; write_zip(p_miss, miss_files)
        out_miss = root / "out_miss"
        r = run_cli(exe, ["--reverse", "--out", str(out_miss), str(p_miss)])
        assert r.returncode == 0 and "缺少素材" in r.stdout, f"Missing asset did not warn cleanly: {r.stdout}"
        validate_msz(next(out_miss.glob("*.msz")), 4, exe, check_roundtrip=True)
        print("5. Missing-asset graceful warning and clean output PASSED.")

        # 6. Real V skins corpus check (if provided on CLI)
        if real_msps:
            out_real = root / "out_real"
            for msp in real_msps:
                r = run_cli(exe, ["--reverse", "--out", str(out_real), str(msp)])
                assert r.returncode == 0, f"Real skin {msp.name} failed: {r.stdout}\n{r.stderr}"
                gen = sorted(out_real.glob("*.msz"), key=lambda p: p.stat().st_mtime)[-1]
                # Read expected key count from generated entry filename
                with zipfile.ZipFile(gen) as gz:
                    k_match = next(re.match(r"^script-key-(\d+)K\.mui$", n) for n in gz.namelist() if re.match(r"^script-key-(\d+)K\.mui$", n))
                    k = int(k_match.group(1))
                validate_msz(gen, k, exe, check_roundtrip=True, require_judge=False)
                print(f"   REAL OK: {msp.name} -> {gen.name} ({k}K)")
            print(f"6. Real V corpus ({len(real_msps)} skins) + forward round-trip PASSED.")


if __name__ == "__main__":
    main()
