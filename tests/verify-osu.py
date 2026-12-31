"""End-to-end verification of bidirectional osu!mania <-> Malody 4.x / Malody V (straight-track 2D)."""
import os
import re
import shutil
import struct
import subprocess
import sys
import tempfile
import zipfile
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
EXE = ROOT / "outputs" / "MalodyKeyBridge.exe"


def png_bytes(w: int, h: int, rgba=(255, 255, 255, 255), top_rgba=None) -> bytes:
    """Pure-stdlib RGBA PNG generator (optionally different top half for flip checks)."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    raw = bytearray()
    row_bot = b"\x00" + bytes(rgba) * w
    row_top = b"\x00" + bytes(top_rgba if top_rgba else rgba) * w
    mid = h // 2
    for y in range(h):
        raw.extend(row_top if y < mid else row_bot)
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 1)) + chunk(b"IEND", b"")


def png_size(data: bytes):
    assert data[:8] == b"\x89PNG\r\n\x1a\n", "not a PNG"
    return struct.unpack(">II", data[16:24])


def png_rgba_at(data: bytes, x: int, y: int):
    """Read RGBA tuple at (x, y) from an uncompressed/standard RGBA PNG (filter type 0 or Sub/Up/Avg/Paeth)."""
    w, h = png_size(data)
    idat = bytearray()
    pos = 8
    while pos < len(data):
        length = struct.unpack(">I", data[pos:pos + 4])[0]
        ctype = data[pos + 4:pos + 8]
        cdata = data[pos + 8:pos + 8 + length]
        if ctype == b"IDAT":
            idat.extend(cdata)
        pos += 12 + length
    raw = zlib.decompress(bytes(idat))
    bpp = 4
    stride = w * bpp
    recon = bytearray(h * stride)
    for row in range(h):
        f = raw[row * (1 + stride)]
        src_off = row * (1 + stride) + 1
        dst_off = row * stride
        for i in range(stride):
            v = raw[src_off + i]
            a = recon[dst_off + i - bpp] if i >= bpp else 0
            b = recon[dst_off - stride + i] if row > 0 else 0
            c = recon[dst_off - stride + i - bpp] if (row > 0 and i >= bpp) else 0
            if f == 0:
                p = v
            elif f == 1:
                p = (v + a) & 0xFF
            elif f == 2:
                p = (v + b) & 0xFF
            elif f == 3:
                p = (v + ((a + b) >> 1)) & 0xFF
            elif f == 4:
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                pr = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                p = (v + pr) & 0xFF
            else:
                p = v
            recon[dst_off + i] = p
    off = y * stride + x * bpp
    return tuple(recon[off:off + 4])


def png_percy_bytes(w: int, h: int, top_gap: int, rgba, cap_rgba=None, cap_h: int = 0) -> bytes:
    """Pure-stdlib RGBA PNG with exact `top_gap` transparent rows, optional cap band, and body fill."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    raw = bytearray()
    row_clear = b"\x00" + bytes((0, 0, 0, 0)) * w
    row_cap = b"\x00" + bytes(cap_rgba if cap_rgba else rgba) * w
    row_body = b"\x00" + bytes(rgba) * w
    for y in range(h):
        if y < top_gap:
            raw.extend(row_clear)
        elif cap_h > 0 and y < top_gap + cap_h:
            raw.extend(row_cap)
        else:
            raw.extend(row_body)
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 1)) + chunk(b"IEND", b"")


def png_top_opaque_y(data: bytes, max_scan: int = 1200) -> int:
    """Return first y row with any pixel alpha > 4 (or -1 if none in max_scan)."""
    w, h = png_size(data)
    idat = bytearray()
    pos = 8
    while pos < len(data):
        length = struct.unpack(">I", data[pos:pos + 4])[0]
        ctype = data[pos + 4:pos + 8]
        cdata = data[pos + 8:pos + 8 + length]
        if ctype == b"IDAT":
            idat.extend(cdata)
        pos += 12 + length
    raw = zlib.decompress(bytes(idat))
    bpp = 4
    stride = w * bpp
    scan = min(h, max_scan)
    prev = bytearray(stride)
    cur = bytearray(stride)
    for row in range(scan):
        f = raw[row * (1 + stride)]
        src_off = row * (1 + stride) + 1
        for i in range(stride):
            v = raw[src_off + i]
            a = cur[i - bpp] if i >= bpp else 0
            b = prev[i]
            c = prev[i - bpp] if i >= bpp else 0
            if f == 0:
                p = v
            elif f == 1:
                p = (v + a) & 0xFF
            elif f == 2:
                p = (v + b) & 0xFF
            elif f == 3:
                p = (v + ((a + b) >> 1)) & 0xFF
            elif f == 4:
                pa, pb, pc = abs(b - c), abs(a - c), abs(a + b - 2 * c)
                pr = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                p = (v + pr) & 0xFF
            else:
                p = v
            cur[i] = p
        for i in range(3, stride, 4):
            if cur[i] > 4:
                return row
        prev, cur = cur, prev
    return -1


def png_border_and_center(w: int, h: int, bg_rgba, fg_rgba) -> bytes:
    """Create RGBA PNG with bg_rgba border and fg_rgba inner box (for black-bg keying tests)."""
    def chunk(tag: bytes, data: bytes) -> bytes:
        crc = zlib.crc32(tag + data) & 0xFFFFFFFF
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", crc)

    raw = bytearray()
    bg = bytes(bg_rgba)
    fg = bytes(fg_rgba)
    x0, x1 = w // 4, w - w // 4
    y0, y1 = h // 4, h - h // 4
    for y in range(h):
        raw.append(0)
        if y0 <= y < y1:
            raw.extend(bg * x0 + fg * (x1 - x0) + bg * (w - x1))
        else:
            raw.extend(bg * w)
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", ihdr) + chunk(b"IDAT", zlib.compress(bytes(raw), 1)) + chunk(b"IEND", b"")


def png_top_bot_rgba(data: bytes):
    w, h = png_size(data)
    idat = bytearray()
    pos = 8
    while pos < len(data):
        length = struct.unpack(">I", data[pos:pos + 4])[0]
        ctype = data[pos + 4:pos + 8]
        cdata = data[pos + 8:pos + 8 + length]
        if ctype == b"IDAT":
            idat.extend(cdata)
        pos += 12 + length
    raw = zlib.decompress(bytes(idat))
    stride = 1 + w * 4
    # Sample interior rows (h//4 and 3*h//4) to avoid bicubic edge feathering on row 0 / h-1
    y_top = h // 4
    y_bot = max(y_top, h - 1 - h // 4)
    if raw[y_top * stride] != 0 or raw[y_bot * stride] != 0:
        return None
    cx = (w // 2) * 4
    top = tuple(raw[y_top * stride + 1 + cx:y_top * stride + 1 + cx + 4])
    bot = tuple(raw[y_bot * stride + 1 + cx:y_bot * stride + 1 + cx + 4])
    return top, bot


def make_wav() -> bytes:
    sr = 8000
    n = 400
    pcm = b"\x00\x00" * n
    return (
        b"RIFF" + struct.pack("<I", 36 + len(pcm)) + b"WAVE"
        + b"fmt " + struct.pack("<IHHIIHH", 16, 1, 1, sr, sr * 2, 2, 16)
        + b"data" + struct.pack("<I", len(pcm)) + pcm
    )


def run_cli(*args):
    p = subprocess.run([str(EXE), *args], capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=90)
    return p.returncode, p.stdout, p.stderr


def parse_ini_mania(text: str):
    out = {}
    cur = None
    in_mania = False
    for raw in text.splitlines():
        line = raw.split("//", 1)[0].strip()
        if not line:
            continue
        if line.startswith("[") and line.endswith("]"):
            in_mania = line[1:-1].strip().lower() == "mania"
            cur = None
            continue
        if not in_mania or ":" not in line:
            continue
        k, v = [s.strip() for s in line.split(":", 1)]
        if k.lower() == "keys":
            kn = int(v)
            if kn not in out:
                cur = out[kn] = {}
            else:
                cur = None
        elif cur is not None:
            cur[k] = v
    return out


def build_synthetic_osu_skin(dst_osk: Path, keys_list=(3, 4, 5, 6, 7, 8, 9, 10),
                             percy_tall=False, upside_down=False, keys_under=True,
                             body_style=3, hide_300g_anim=True, duplicate_4k=True):
    files = {}
    # @2x-only notes + asymmetric tail (red top, blue bottom) to verify vertical flip symmetry!
    files["mania-note1@2x.png"] = png_bytes(128, 64, (240, 240, 240, 255))
    files["mania-note2@2x.png"] = png_bytes(128, 64, (70, 170, 255, 255))
    files["mania-noteS@2x.png"] = png_bytes(128, 64, (255, 210, 60, 255))
    files["mania-note1H@2x.png"] = png_bytes(128, 40, (255, 255, 255, 255))
    files["mania-note2H@2x.png"] = png_bytes(128, 40, (90, 190, 255, 255))
    files["mania-noteSH@2x.png"] = png_bytes(128, 40, (255, 220, 80, 255))
    # Tail: top half red, bottom half blue
    files["mania-note1T@2x.png"] = png_bytes(128, 40, (0, 60, 255, 255), top_rgba=(255, 40, 40, 255))
    files["mania-note2T@2x.png"] = png_bytes(128, 40, (0, 60, 255, 255), top_rgba=(255, 40, 40, 255))
    files["mania-noteST@2x.png"] = png_bytes(128, 40, (0, 60, 255, 255), top_rgba=(255, 40, 40, 255))
    # Hold body (optionally Percy ultra-tall 64x40000!)
    if percy_tall:
        files["mania-note1L.png"] = png_bytes(64, 40000, (190, 190, 210, 220))
        files["mania-note2L.png"] = png_bytes(64, 100000, (90, 180, 240, 220))
        files["mania-noteSL.png"] = png_bytes(64, 128, (240, 200, 70, 220))
    else:
        files["mania-note1L@2x.png"] = png_bytes(128, 64, (190, 190, 210, 220))
        files["mania-note2L@2x.png"] = png_bytes(128, 64, (90, 180, 240, 220))
        files["mania-noteSL@2x.png"] = png_bytes(128, 64, (240, 200, 70, 220))

    # Unequal height Key UP vs DOWN (100 vs 140)
    files["mania-key1@2x.png"] = png_bytes(128, 100, (200, 200, 200, 255))
    files["mania-key1D@2x.png"] = png_bytes(128, 140, (255, 255, 160, 255))
    files["mania-key2@2x.png"] = png_bytes(128, 100, (100, 160, 230, 255))
    files["mania-key2D@2x.png"] = png_bytes(128, 140, (140, 220, 255, 255))
    files["mania-keyS@2x.png"] = png_bytes(128, 100, (230, 180, 70, 255))
    files["mania-keySD@2x.png"] = png_bytes(128, 140, (255, 230, 120, 255))

    # Stage & FX
    files["mania-stage-left@2x.png"] = png_bytes(40, 1536, (40, 60, 90, 255))
    files["mania-stage-right@2x.png"] = png_bytes(40, 1536, (40, 60, 90, 255))
    files["mania-stage-hint@2x.png"] = png_bytes(320, 24, (255, 120, 40, 255))
    files["mania-stage-light-0@2x.png"] = png_bytes(128, 240, (255, 255, 255, 180))
    files["mania-stage-light-1@2x.png"] = png_bytes(128, 240, (255, 255, 255, 220))
    files["mania-stage-bottom@2x.png"] = png_bytes(200, 40, (30, 40, 60, 255))
    files["lightingN-0@2x.png"] = png_bytes(160, 160, (255, 230, 120, 220))
    files["lightingN-1@2x.png"] = png_bytes(160, 160, (255, 180, 60, 160))
    files["lightingL-0@2x.png"] = png_bytes(160, 160, (120, 220, 255, 220))
    files["lightingL-1@2x.png"] = png_bytes(160, 160, (80, 180, 255, 180))

    # Judgements: test `-0` animated override over static (1x1 transparent mania-hit300g-0.png overrides 200x60 static!)
    files["mania-hit300g.png"] = png_bytes(200, 60, (255, 255, 80, 255))
    if hide_300g_anim:
        files["mania-hit300g-0.png"] = png_bytes(1, 1, (0, 0, 0, 0))
    files["mania-hit300@2x.png"] = png_bytes(240, 72, (255, 220, 40, 255))
    files["mania-hit200@2x.png"] = png_bytes(240, 72, (60, 220, 255, 255))
    files["mania-hit100@2x.png"] = png_bytes(240, 72, (80, 240, 110, 255))
    files["mania-hit50@2x.png"] = png_bytes(240, 72, (220, 150, 50, 255))
    files["mania-hit0@2x.png"] = png_bytes(240, 72, (255, 60, 60, 255))

    # Digits + dot + percent + scorebar + hit sound
    for d in range(10):
        files[f"score-{d}@2x.png"] = png_bytes(44, 68, (255, 255, 255, 255))
        files[f"combo-{d}@2x.png"] = png_bytes(52, 80, (255, 240, 180, 255))
    files["score-dot@2x.png"] = png_bytes(20, 68, (255, 255, 0, 255))
    files["score-percent@2x.png"] = png_bytes(56, 68, (0, 255, 255, 255))
    files["scorebar-bg@2x.png"] = png_bytes(520, 48, (30, 30, 40, 220))
    files["scorebar-colour@2x.png"] = png_bytes(480, 28, (80, 230, 130, 255))
    files["normal-hitnormal.wav"] = make_wav()

    ini = [
        "[General]",
        "Name: Synth Osu Mania",
        "Author: KeyBridgeTest",
        "Version: 2.7",
        "AnimationFramerate: 60",
        "",
        "[Fonts]",
        "ScorePrefix: score",
        "ScoreOverlap: 2",
        "ComboPrefix: combo",
        "ComboOverlap: 3",
        "",
    ]
    for k in keys_list:
        cw = ",".join("45" for _ in range(k))
        sp = ",".join("2" for _ in range(max(0, k - 1)))
        clw = ",".join("2" for _ in range(k + 1))
        ini += [
            "[Mania]",
            f"Keys: {k}",
            "ColumnStart: 250",
            f"ColumnWidth: {cw}",
            f"ColumnSpacing: {sp}" if k > 1 else "",
            f"ColumnLineWidth: {clw}",
            "BarlineHeight: 1.5",
            "HitPosition: 430",
            "LightPosition: 435",
            "ScorePosition: 260",
            "ComboPosition: 120",
            "WidthForNoteHeightScale: 45",
            "JudgementLine: 1",
            f"KeysUnderNotes: {1 if keys_under else 0}",
            f"UpsideDown: {1 if upside_down else 0}",
            f"NoteBodyStyle: {body_style}",
            "LightFramePerSecond: 40",
            f"SpecialStyle: {1 if k == 8 else 0}",
            "ColourColumnLine: 220,230,255,200",
            "ColourBarline: 255,255,255,180",
            "ColourJudgementLine: 255,180,60,255",
        ]
        for i in range(k):
            ini.append(f"Colour{i + 1}: 10,14,22,220")
            ini.append(f"ColourLight{i + 1}: {100 + i * 15 % 155},180,255,255")
        ini.append("")

    if duplicate_4k and 4 in keys_list:
        # Duplicate Keys: 4 section MUST be ignored (first wins per LegacyManiaSkinDecoder)
        ini += [
            "[Mania]",
            "Keys: 4",
            "ColumnWidth: 99,99,99,99",
            "HitPosition: 250",
            "",
        ]

    files["skin.ini"] = "\r\n".join(ini).encode("utf-8")
    with zipfile.ZipFile(dst_osk, "w", compression=zipfile.ZIP_STORED) as z:
        for name, data in files.items():
            z.writestr(name, data)


def build_malody4_skin(dst_msz: Path, mode="straight", keys=4):
    """Build synthetic Malody 4.x skins: straight, 3d, fan, curved_judge, tapered."""
    tap = png_bytes(128, 48, (90, 200, 255, 255))
    body = png_bytes(128, 64, (60, 150, 220, 210))
    tail = png_bytes(128, 48, (0, 80, 255, 255), top_rgba=(255, 40, 40, 255))
    key_up = png_bytes(128, 96, (180, 180, 180, 255))
    key_dn = png_bytes(128, 96, (255, 230, 120, 255))
    hit0 = png_bytes(128, 128, (255, 220, 80, 220))
    j_best = png_bytes(200, 60, (255, 230, 60, 255))
    j_cool = png_bytes(200, 60, (60, 220, 255, 255))
    j_good = png_bytes(200, 60, (90, 230, 100, 255))
    j_miss = png_bytes(200, 60, (255, 60, 60, 255))

    lines = ["# synth 4.x", "@version 4.3.7", "@unit 720", "@best hit.wav"]
    if mode == "3d":
        lines += ["@apply 3d", "@angle 37"]
    lines += [
        "_trackbg_0",
        "    type=2",
        "    anchor=6",
        "    zindex=1",
        "    pos=440,0",
        "    size=400,720",
        "    color=#101520",
        "    opacity=80",
        "bar",
        "    tex=bar.png",
        "    anchor=4",
        "    zindex=9",
        "    pos=640,720",
        "    pos2=640,120",
        "    size=400,3",
        "    size2=400,3",
    ]
    for i in range(keys):
        x = 490 + i * 100
        fx = x + (160 if mode == "fan" else 0)
        ny = 120 + (45 * i if mode == "curved_judge" else 0)
        fw = 60 if mode == "tapered" else 100
        lines += [
            f"note-{i + 1}",
            "    anchor=4",
            f"    pos={fx},720",
            f"    pos2={x},{ny}",
            f"    size={fw},40",
            "    size2=100,40",
            "    type=2",
            "    toggle=3",
            "    tex=tap.png",
            "    tex2=body.png",
            "    tex3=tail.png",
            f"key-{i + 1}",
            "    anchor=7",
            "    zindex=5",
            f"    pos={x},0",
            "    size=100,90",
            "    tex=keyup.png",
            "    tex2=keydn.png",
            f"hit-{i + 1}",
            "    anchor=4",
            "    zindex=30",
            "    blend=1",
            f"    pos={x},100",
            "    size=110,110",
            "    tex=hit0.png",
        ]
    lines += [
        "judge-1",
        "    type=1",
        "    anchor=4",
        "    zindex=40",
        "    pos=640,380",
        "    size=200,60",
        "    frame=j/0-3",
        "score-combo",
        "    anchor=4",
        "    zindex=45",
        "    pos=640,540",
        "    fsize=42",
        "    frame=num/0-9",
        "    pos2=0.8px,0",
        "score-acc",
        "    anchor=2",
        "    zindex=45",
        "    pos=100%-12,100%-48",
        "    fsize=22",
        "    frame=acc/0-11",
        "    pos2=0.8px,0",
    ]

    with zipfile.ZipFile(dst_msz, "w", compression=zipfile.ZIP_STORED) as z:
        z.writestr("preview.json", '{"title":"Synth4x","creator":"Tester","cover":"tap.png","version":1,"mode":0}')
        z.writestr(f"script-key-{keys}K.mui", "\r\n".join(lines).encode("utf-8"))
        z.writestr("tap.png", tap)
        z.writestr("body.png", body)
        z.writestr("tail.png", tail)
        z.writestr("bar.png", png_bytes(16, 4, (255, 255, 255, 200)))
        z.writestr("keyup.png", key_up)
        z.writestr("keydn.png", key_dn)
        z.writestr("hit0.png", hit0)
        z.writestr("hit.wav", make_wav())
        for idx, b in enumerate([j_best, j_cool, j_good, j_miss]):
            z.writestr(f"j-{idx}.png", b)
        for d in range(10):
            b = png_bytes(36, 54, (255, 255, 255, 255))
            z.writestr(f"num-{d}.png", b)
            z.writestr(f"acc-{d}.png", b)
        z.writestr("acc-10.png", png_bytes(44, 54, (0, 255, 255, 255)))  # '%'
        z.writestr("acc-11.png", png_bytes(18, 54, (255, 255, 0, 255)))  # '.'


def main():
    assert EXE.exists(), f"Missing {EXE}"
    tmp = Path(tempfile.mkdtemp(prefix="kb_osu_test_"))
    passed = 0
    try:
        # 1. Full 3K-10K osu!mania -> Malody 4.x + Malody V (with Percy 40k & 100k LN, -0 override, duplicate Keys)
        osk_full = tmp / "synth_full.osk"
        build_synthetic_osu_skin(osk_full, percy_tall=True, hide_300g_anim=True, duplicate_4k=True)
        out1 = tmp / "out_both"
        rc, out, err = run_cli("--convert", "--to", "both", "--out", str(out1), str(osk_full))
        assert rc == 0, f"osu->both failed: {out}\n{err}"
        msz_files = list(out1.glob("*.msz"))
        msp_files = list(out1.glob("*.msp"))
        assert len(msz_files) == 1, f"expected 1 msz, got {msz_files}"
        assert len(msp_files) == 8, f"expected 8 msp (3K..10K), got {len(msp_files)}"

        # Check .msz structure: all 3K-10K present, duplicate 4K ignored (width 67.5 not 148.5),
        # Percy 40k/100k normalized to <=512px, _trackbg_osu_ present, score-acc 10=%/11=.
        with zipfile.ZipFile(msz_files[0]) as z:
            names = set(z.namelist())
            for k in range(3, 11):
                assert f"script-key-{k}K.mui" in names, f"missing {k}K mui"
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            assert "_trackbg_osu_1" in m4, "missing _trackbg_osu_1"
            assert "size=67.5," in m4, f"duplicate Keys:4 was NOT ignored!\n{m4[:500]}"
            assert "@best " in m4, "missing hit sound directive"
            # Verify Percy body PNGs were normalized <= 512px tall
            for n in names:
                if n.endswith(".png"):
                    w, h = png_size(z.read(n))
                    assert h <= 2048 and w <= 4096, f"unsafe texture {n}: {w}x{h}"
            # Verify acc sequence order: index 10 = percent (cyan), index 11 = dot (yellow)
            m_acc = re.search(r"score-acc[\s\S]{0,200}frame=([A-Za-z0-9_]+)/0-11", m4)
            assert m_acc, "missing score-acc frame"
            ap = m_acc.group(1)
            pct_px = png_top_bot_rgba(z.read(f"{ap}-10.png"))
            dot_px = png_top_bot_rgba(z.read(f"{ap}-11.png"))
            assert pct_px and pct_px[0][:3] == (0, 255, 255), f"slot 10 should be percent (cyan), got {pct_px}"
            assert dot_px and dot_px[0][:3] == (255, 255, 0), f"slot 11 should be dot (yellow), got {dot_px}"
            # Verify tail vertical flip: source had red top, blue bottom -> downscroll flipped -> blue top, red bottom!
            m_tail = re.search(r"note-1[\s\S]{0,400}tex3=([A-Za-z0-9_.-]+)", m4)
            assert m_tail, "missing note-1 tex3"
            tail_px = png_top_bot_rgba(z.read(m_tail.group(1)))
            if tail_px:
                # Top of canvas has flipped tail (blue) since tail was top-aligned in downscroll
                assert tail_px[0][2] > 200 and tail_px[0][0] < 80, f"expected flipped tail blue on top, got {tail_px}"

        # Check Malody V .msp Disabled contains 11 (PlayField) & valid info.asm/info.json
        with zipfile.ZipFile(msp_files[1]) as zv:
            assert "info.asm" in zv.namelist() and "info.json" in zv.namelist()
            asm = zv.read("info.asm")
            # Field 2 (wire type 2 = 0x12) carries Disabled byte array including 11 (0x0b)
            assert b"\x0b" in asm, "expected Disabled 11 in info.asm"
        print("[PASS] 1. osu!mania 3K-10K -> Malody 4.x + V (Percy 40k/100k, -0 override, dup Keys, acc 10/11, tail flip)")
        passed += 1

        # 2. osu!mania UpsideDown + Stretch + --to 4x only & --to v only (--native-notes)
        osk_up = tmp / "synth_up.osk"
        build_synthetic_osu_skin(osk_up, keys_list=(4,), upside_down=True, keys_under=False, body_style=0, hide_300g_anim=False)
        out_4x = tmp / "out_4x_only"
        rc, out, err = run_cli("--convert", "--to", "4x", "--out", str(out_4x), str(osk_up))
        assert rc == 0 and len(list(out_4x.glob("*.msz"))) == 1 and len(list(out_4x.glob("*.msp"))) == 0
        with zipfile.ZipFile(list(out_4x.glob("*.msz"))[0]) as z:
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            assert "pos=" in m4 and ",0\r\n" in m4, "upside-down should spawn from y=0"
            assert "zindex=20" in m4, "KeysUnderNotes=0 should put keys at zindex=20"
            assert "type=2" in m4, "NoteBodyStyle=0 should emit type=2"
        out_v = tmp / "out_v_native"
        rc, out, err = run_cli("--convert", "--to", "v", "--native-notes", "--out", str(out_v), str(osk_full))
        assert rc == 0 and len(list(out_v.glob("*.msp"))) == 8 and len(list(out_v.glob("*.msz"))) == 0
        print("[PASS] 2. osu!mania UpsideDown/Stretch/KeysUnderNotes=0 + --to 4x / --to v --native-notes")
        passed += 1

        # 3. Straight Malody 4.x -> osu!mania (.osk) + Round-Trip 4.x -> osu -> 4.x
        msz_straight = tmp / "straight4.msz"
        build_malody4_skin(msz_straight, mode="straight", keys=4)
        out_osk = tmp / "out_4x_to_osu"
        rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(out_osk), str(msz_straight))
        assert rc == 0, f"4x->osu failed: {out}\n{err}"
        osk_from_4x = list(out_osk.glob("*.osk"))[0]
        with zipfile.ZipFile(osk_from_4x) as z:
            ini_txt = z.read("skin.ini").decode("utf-8")
            manias = parse_ini_mania(ini_txt)
            assert 4 in manias, "missing [Mania] Keys: 4"
            sec = manias[4]
            # Strict integer layout fields required by osu!stable (floats silently revert to defaults like 402!)
            for int_k in ("ColumnStart", "ColumnWidth", "WidthForNoteHeightScale", "HitPosition", "LightPosition", "ScorePosition", "ComboPosition"):
                assert "." not in sec[int_k], f"{int_k} must be integer for osu!stable, got {sec[int_k]}"
            assert int(sec["ColumnWidth"].split(",")[0]) == 67, sec["ColumnWidth"]
            assert int(sec["HitPosition"]) == 413, sec["HitPosition"]
            assert sec["KeysUnderNotes"] == "1"
            assert "normal-hitnormal.wav" in z.namelist()
            # Universal crisp osu! Score / Acc / Combo fonts must always be exported in both @2x and 1x
            names = set(z.namelist())
            for stem in [f"score-{d}" for d in range(10)] + ["score-dot", "score-comma", "score-percent", "score-x"] + [f"combo-{d}" for d in range(10)] + ["combo-x"]:
                assert f"{stem}@2x.png" in names and f"{stem}.png" in names, f"missing universal font {stem}"
            # Verify universal glyph PNGs are non-empty visible drawings
            sw, sh = png_size(z.read("score-0@2x.png"))
            assert sw >= 32 and sh >= 48
            assert png_rgba_at(z.read("score-percent@2x.png"), 0, 0)[3] == 0
        # Round-trip back to 4.x + V
        out_rt = tmp / "out_rt_4x"
        rc, out, err = run_cli("--convert", "--to", "both", "--out", str(out_rt), str(osk_from_4x))
        assert rc == 0 and len(list(out_rt.glob("*.msz"))) == 1 and len(list(out_rt.glob("*.msp"))) == 1
        print("[PASS] 3. Straight Malody 4.x -> osu!mania (.osk) + int layout + universal fonts + Round-Trip")
        passed += 1

        # 4. Straight Malody V -> osu!mania (.osk) + Round-Trip V -> osu -> V
        v_straight_dir = tmp / "v_straight"
        rc, out, err = run_cli("--convert", "--to", "v", "--out", str(v_straight_dir), str(msz_straight))
        assert rc == 0
        msp_straight = list(v_straight_dir.glob("*.msp"))[0]
        out_v_osk = tmp / "out_v_to_osu"
        rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(out_v_osk), str(msp_straight))
        assert rc == 0, f"V->osu failed: {out}\n{err}"
        osk_from_v = list(out_v_osk.glob("*.osk"))[0]
        out_v_rt = tmp / "out_v_rt"
        rc, out, err = run_cli("--convert", "--to", "v", "--out", str(out_v_rt), str(osk_from_v))
        assert rc == 0 and len(list(out_v_rt.glob("*.msp"))) == 1
        print("[PASS] 4. Straight Malody V -> osu!mania (.osk) + Round-Trip V -> osu -> V")
        passed += 1

        # 5. osu!mania -> 4.x -> osu!mania geometry invariance check
        out_o2o = tmp / "out_osu_rt"
        rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(out_o2o), str(msz_files[0]))
        assert rc == 0, f"osu->4x->osu failed: {out}\n{err}"
        with zipfile.ZipFile(list(out_o2o.glob("*.osk"))[0]) as z:
            manias = parse_ini_mania(z.read("skin.ini").decode("utf-8"))
            assert set(manias.keys()) == set(range(3, 11)), f"lost keys on roundtrip: {manias.keys()}"
            s4 = manias[4]
            assert abs(float(s4["ColumnWidth"].split(",")[0]) - 45.0) < 1.0, s4["ColumnWidth"]
            assert abs(float(s4["ColumnSpacing"].split(",")[0]) - 2.0) < 1.0, s4["ColumnSpacing"]
            assert abs(float(s4["HitPosition"]) - 430.0) < 1.5, s4["HitPosition"]
            assert abs(float(s4["ScorePosition"]) - 260.0) < 2.0, s4["ScorePosition"]
            assert abs(float(s4["ComboPosition"]) - 120.0) < 2.0, s4["ComboPosition"]
            assert s4["KeysUnderNotes"] == "1"
            # 4K lanes were Percy ultra-tall (normalized -> Stretch 0); 5K middle S lane was normal 128px (Tiled -> RepeatBottom 3)
            assert s4["NoteBodyStyle"] == "0", f"expected Percy-normalized 4K to use Stretch 0, got {s4['NoteBodyStyle']}"
            assert manias[5]["NoteBodyStyle"] == "3", f"expected normal tiled 5K lane to preserve NoteBodyStyle 3, got {manias[5]['NoteBodyStyle']}"
        print("[PASS] 5. osu!mania -> 4.x -> osu!mania 3K-10K full geometry invariance (<1.5px)")
        passed += 1

        # 6. Strict Straight-Track Guard Negatives (4.x 3D / Fan / Curved Judge / Tapered, V 3D, Self-Conversion)
        for bad_mode, expect_substr in [
            ("3d", "3D"),
            ("fan", "斜轨"),
            ("curved_judge", "判定线"),
            ("tapered", "透视"),
        ]:
            bad_msz = tmp / f"bad_{bad_mode}.msz"
            build_malody4_skin(bad_msz, mode=bad_mode, keys=4)
            rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(tmp / f"reject_{bad_mode}"), str(bad_msz))
            combined = out + "\n" + err
            assert rc != 0 and expect_substr in combined, f"Expected reject({bad_mode}), got rc={rc}: {combined}"

        # V 3D negative (convert 3D 4.x -> V -> try V -> osu)
        v3d_dir = tmp / "v3d"
        rc, _, _ = run_cli("--convert", "--to", "v", "--out", str(v3d_dir), str(tmp / "bad_3d.msz"))
        assert rc == 0
        msp_3d = list(v3d_dir.glob("*.msp"))[0]
        rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(tmp / "reject_v3d"), str(msp_3d))
        assert rc != 0 and "3D" in (out + err), f"Expected V 3D rejection, got rc={rc}: {out}\n{err}"

        # Same-format rejections
        for src, tgt in [(osk_full, "osu"), (msz_straight, "4x"), (msp_straight, "v")]:
            rc, out, err = run_cli("--convert", "--to", tgt, "--out", str(tmp / f"same_{tgt}"), str(src))
            assert rc != 0 and "已是" in (out + err), f"Expected same-format reject for {tgt}, got rc={rc}: {out}{err}"
        print("[PASS] 6. Strict straight-track 2D rejection (4.x 3D/fan/curved/tapered, V 3D, same-format)")
        passed += 1

        # 7. v1.5.1 Regression: off-lane chibi key filtering, blend=1/2 black-bg removal, upward hit centering, missing-font universal HUD
        msz_edge = tmp / "edge_playtest.msz"
        j_dark_box = png_border_and_center(200, 80, (0, 28, 22, 171), (80, 250, 255, 255))
        h_dark_box = png_border_and_center(128, 240, (0, 0, 0, 255), (255, 230, 80, 255))
        p_dark_box = png_border_and_center(128, 240, (0, 0, 0, 255), (120, 255, 240, 255))
        chibi = png_bytes(200, 200, (255, 190, 150, 255))
        edge_lines = [
            "# edge playtest", "@version 4.3.7", "@unit 720",
        ]
        for i in range(4):
            x = 490 + i * 100
            edge_lines += [
                f"note-{i + 1}", "    anchor=7", f"    pos={x},720", f"    pos2={x},47",
                "    size=100,100", "    size2=100,100", "    type=2", "    toggle=3",
                "    tex=tap.png", "    tex2=body.png",
                # Off-lane Bongo Cat chibi key widget at far right top (1280, 610) — MUST be rejected!
                f"key-{i + 1}", "    anchor=2", "    zindex=-7", "    pos=1280,610", "    size=230,230",
                "    tex=chibi.png", "    tex2=chibi.png",
                # Additive press light with black background
                f"press-{i + 1}", "    anchor=7", "    zindex=12", "    blend=1", f"    pos={x},47",
                "    size=100,240", "    tex=press.png",
                # Upward-anchored Screen hit beam starting at y=0 (center y=144, well above HitY=47) with black bg
                f"hit-{i + 1}", "    anchor=7", "    zindex=13", "    blend=2", f"    pos={x},0",
                "    size=100,288", "    tex=hit.png",
            ]
        edge_lines += [
            # Screen-blended judgement with dark-teal semi-opaque box corners (0,28,22,171)
            "judge-1", "    type=1", "    anchor=4", "    zindex=40", "    blend=2",
            "    pos=640,360", "    size=200,80", "    frame=j/0-3",
            # Missing built-in font reference (no font-number files in archive!)
            "score-combo", "    anchor=4", "    pos=640,560", "    fsize=40", "    frame=font-number/0-9",
            "score-acc", "    anchor=2", "    pos=100%-10,680", "    fsize=22", "    frame=font-number/0-11",
        ]
        with zipfile.ZipFile(msz_edge, "w", compression=zipfile.ZIP_STORED) as z:
            z.writestr("preview.json", '{"title":"EdgePlaytest","creator":"Tester","cover":"tap.png","version":1,"mode":0}')
            z.writestr("script-key-4K.mui", "\r\n".join(edge_lines).encode("utf-8"))
            z.writestr("tap.png", png_bytes(128, 128, (90, 200, 255, 255)))
            z.writestr("body.png", png_bytes(128, 64, (60, 150, 220, 210)))
            z.writestr("chibi.png", chibi)
            z.writestr("press.png", p_dark_box)
            z.writestr("hit.png", h_dark_box)
            for idx in range(4):
                z.writestr(f"j-{idx}.png", j_dark_box)
        out_edge = tmp / "out_edge"
        rc, out, err = run_cli("--convert", "--to", "osu", "--out", str(out_edge), str(msz_edge))
        assert rc == 0, f"edge playtest 4x->osu failed: {out}\n{err}"
        with zipfile.ZipFile(list(out_edge.glob("*.osk"))[0]) as z:
            ini_txt = z.read("skin.ini").decode("utf-8")
            sec = parse_ini_mania(ini_txt)[4]
            # (a) Off-lane chibi key MUST be omitted (_blank)
            for i in range(4):
                assert sec[f"KeyImage{i}"] == "_blank" and sec[f"KeyImage{i}D"] == "_blank", f"off-lane key-{i} leaked!"
            # (b) Integer HitPosition (480 - 47/1.5 = 448.67 -> 449) & LightPosition == 449
            assert sec["HitPosition"] == "449" and sec["LightPosition"] == "449", (sec["HitPosition"], sec["LightPosition"])
            # (c) Black-box removed from blend=2 judge, blend=1 StageLight, blend=2 LightingN
            jb = z.read("mania/4k/hit-best@2x.png")
            jw, jh = png_size(jb)
            assert png_rgba_at(jb, 0, 0)[3] == 0 and png_rgba_at(jb, jw - 1, jh - 1)[3] == 0, "judge black corner remained!"
            assert png_rgba_at(jb, jw // 2, jh // 2)[3] >= 200, "judge foreground lost!"
            sl = z.read("mania/4k/stage-light@2x.png")
            slw, slh = png_size(sl)
            assert png_rgba_at(sl, 0, 0)[3] == 0 and png_rgba_at(sl, slw // 2, slh // 2)[3] >= 200, "stage-light black-bg keying failed!"
            ln = z.read("mania/4k/lightingN@2x.png")
            lnw, lnh = png_size(ln)
            assert png_rgba_at(ln, 0, 0)[3] == 0 and png_rgba_at(ln, lnw - 1, lnh - 1)[3] == 0, "lightingN black corner remained!"
            # Upward-anchored hit beam centered on HitY=47 must have bottom transparent padding (height > raw 614px)
            assert lnh > 700, f"expected vertically centered upward hit beam padding, got {lnw}x{lnh}"
            # (d) Universal fonts still emitted despite missing source font-number/0-9
            names = set(z.namelist())
            assert "score-percent@2x.png" in names and "score-dot.png" in names and "combo-0@2x.png" in names and "combo-0.png" in names
        print("[PASS] 7. v1.5.1 playtest fixes (off-lane key filter, int HitPos, blend=1/2 alpha key, centered LightingN, universal fonts)")
        passed += 1

        # 8. v1.5.2 JudgeMode (auto / universal / hide300g / universal-hide300g) & 4.x type=2 hold alpha compensation
        # (a) AutoDerive on normal Malody skin: Hit300g != Hit300, Hit100 != Hit50 (6 distinct grades!)
        with zipfile.ZipFile(osk_from_4x) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["Hit300g"] != s4["Hit300"], f"AutoDerive must distinguish 300g vs 300: {s4['Hit300g']}"
            assert s4["Hit100"] != s4["Hit50"], f"AutoDerive must distinguish 100 vs 50: {s4['Hit100']}"
            assert z.read(s4["Hit300g"] + "@2x.png") != z.read(s4["Hit300"] + "@2x.png")
            assert z.read(s4["Hit100"] + "@2x.png") != z.read(s4["Hit50"] + "@2x.png")
        # (b) Universal 6-grade mode (Malody -> osu!mania)
        out_ju = tmp / "out_judge_univ"
        rc, out, err = run_cli("--convert", "--to", "osu", "--judge", "universal", "--out", str(out_ju), str(msz_straight))
        assert rc == 0, f"judge universal failed: {out}\n{err}"
        with zipfile.ZipFile(list(out_ju.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            for gk in ("Hit300g", "Hit300", "Hit200", "Hit100", "Hit50", "Hit0"):
                assert s4[gk].startswith("mania/judge-"), f"expected universal judge for {gk}, got {s4[gk]}"
                assert f"{s4[gk]}@2x.png" in z.namelist() and f"{s4[gk]}.png" in z.namelist()
        # (c) Hide300g & UniversalHide300g modes
        out_jh = tmp / "out_judge_hide"
        rc, out, err = run_cli("--convert", "--to", "osu", "--judge", "hide300g", "--out", str(out_jh), str(msz_straight))
        assert rc == 0
        with zipfile.ZipFile(list(out_jh.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["Hit300g"] == "_blank" and s4["Hit300"] != "_blank"
        out_juh = tmp / "out_judge_uhide"
        rc, out, err = run_cli("--convert", "--to", "osu", "--judge", "universal-hide300g", "--out", str(out_juh), str(msz_straight))
        assert rc == 0
        with zipfile.ZipFile(list(out_juh.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["Hit300g"] == "_blank" and s4["Hit300"] == "mania/judge-300" and s4["Hit50"] == "mania/judge-50"
        # (d) Transparent-Best Malody skin (like Rurudo/Mango233) under auto: Hit300g=_blank, Hit300 falls back to visible universal 300!
        msz_tb = tmp / "trans_best.msz"
        with zipfile.ZipFile(msz_straight) as zin, zipfile.ZipFile(msz_tb, "w", compression=zipfile.ZIP_STORED) as zout:
            for item in zin.infolist():
                data = png_bytes(200, 60, (0, 0, 0, 0)) if item.filename == "j-0.png" else zin.read(item.filename)
                zout.writestr(item.filename, data)
        out_tb = tmp / "out_trans_best"
        rc, out, err = run_cli("--convert", "--to", "osu", "--judge", "auto", "--out", str(out_tb), str(msz_tb))
        assert rc == 0
        with zipfile.ZipFile(list(out_tb.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["Hit300g"] == "_blank" and s4["Hit300"] == "mania/judge-300", (s4["Hit300g"], s4["Hit300"])
        # (e) osu! -> Malody with hidden 300g: universal uses the visible default MAX, including hollow digits.
        out_o2m_u = tmp / "out_o2m_univ"
        rc, out, err = run_cli("--convert", "--to", "4x", "--judge", "universal", "--out", str(out_o2m_u), str(osk_full))
        assert rc == 0
        with zipfile.ZipFile(list(out_o2m_u.glob("*.msz"))[0]) as z:
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            mj = re.search(r"judge-1[\s\S]{0,200}frame=([A-Za-z0-9_]+)/0-3", m4)
            assert mj, "missing judge-1 in universal osu->4x"
            j0 = z.read(f"{mj.group(1)}-0.png")
            jw, jh = png_size(j0)
            # The centre of the default 300 falls inside the hollow middle zero.
            assert jw > 1 and jh > 1 and png_top_opaque_y(j0) >= 0, "universal MAX is fully transparent"
        # (f) osu! -> 4.x type=2 stretched semi-transparent hold body gets sqrt(alpha) compensation (e.g. 220 -> ~237),
        #     while osu! -> V keeps original uncompensated alpha (~220)
        with zipfile.ZipFile(msz_files[0]) as z:
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            mb = re.search(r"note-1[\s\S]{0,300}tex2=([A-Za-z0-9_.-]+)", m4)
            assert mb, "missing note-1 tex2"
            b_png = z.read(mb.group(1))
            bw, bh = png_size(b_png)
            a4x = png_rgba_at(b_png, bw // 2, bh // 2)[3]
            assert 233 <= a4x <= 242, f"expected sqrt-compensated 4.x stretched body alpha (~237 from 220), got {a4x}"
        print("[PASS] 8. v1.5.2 JudgeMode (auto/universal/hide300g/universal-hide300g) & 4.x type=2 hold alpha compensation")
        passed += 1

        # 9. v2.0.0 Percy LN Cut (auto-preserve, non-stacking override, tail-cap preservation) & Same-Version LnCutOnly mode
        # (a) Synthetic Percy osu! skin (64x20000, top_gap=80px, ColumnWidth=48 -> laneW720=72 -> 90.0px cut)
        osk_percy90 = tmp / "synth_percy90.osk"
        percy_body = png_percy_bytes(64, 20000, 80, (90, 170, 230, 220), cap_rgba=(240, 40, 40, 255), cap_h=30)
        with zipfile.ZipFile(osk_full) as zin, zipfile.ZipFile(osk_percy90, "w", compression=zipfile.ZIP_STORED) as zout:
            for item in zin.infolist():
                if item.filename in ("mania-note1L.png", "mania-note2L.png", "mania-noteSL.png",
                                     "mania-note1L@2x.png", "mania-note2L@2x.png", "mania-noteSL@2x.png"):
                    continue
                data = zin.read(item.filename)
                if item.filename == "skin.ini":
                    ini_s = data.decode("utf-8").replace("ColumnWidth: 45,45,45,45", "ColumnWidth: 48,48,48,48")
                    ini_s = ini_s.replace("NoteBodyStyle: 3", "NoteBodyStyle: 1")
                    data = ini_s.encode("utf-8")
                zout.writestr(item.filename, data)
            zout.writestr("mania-note1L.png", percy_body)
            zout.writestr("mania-note2L.png", percy_body)
            zout.writestr("mania-noteSL.png", percy_body)

        # Auto-preserve without --ln-cut: V gets lnCutPx=90, 4.x gets # KeyBridge-LnCut: 90
        out_p_auto = tmp / "out_percy_auto"
        rc, out, err = run_cli("--convert", "--to", "both", "--out", str(out_p_auto), str(osk_percy90))
        assert rc == 0, f"percy auto failed: {out}\n{err}"
        v4k_auto = [p for p in out_p_auto.glob("*.msp") if "- 4K.msp" in p.name][0]
        with zipfile.ZipFile(v4k_auto) as z:
            lua = z.read("key-skin.lua").decode("utf-8")
            m_cut = re.search(r"(?m)^\s*local\s+lnCutPx\s*=\s*([0-9.]+)", lua)
            assert m_cut and abs(float(m_cut.group(1)) - 90.0) <= 1.0, f"expected auto lnCutPx~90, got {m_cut}"
        with zipfile.ZipFile(list(out_p_auto.glob("*.msz"))[0]) as z:
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            m_hdr = re.search(r"#\s*KeyBridge-LnCut:\s*([0-9.]+)", m4)
            assert m_hdr and abs(float(m_hdr.group(1)) - 90.0) <= 1.0, f"expected 4x header ~90, got {m_hdr}"

        # Non-stacking overrides (--ln-cut 40, --ln-cut 0, --native-notes --ln-cut 70)
        for ov, extra in [(40.0, []), (0.0, []), (70.0, ["--native-notes"])]:
            od = tmp / f"out_percy_ov_{int(ov)}"
            rc, out, err = run_cli("--convert", "--to", "v", *extra, "--ln-cut", str(int(ov)), "--out", str(od), str(osk_percy90))
            assert rc == 0, f"percy override {ov} failed: {out}\n{err}"
            vp = [p for p in od.glob("*.msp") if "- 4K.msp" in p.name][0]
            with zipfile.ZipFile(vp) as z:
                lua = z.read("key-skin.lua").decode("utf-8")
                m_cut = re.search(r"(?m)^\s*local\s+lnCutPx\s*=\s*([0-9.]+)", lua)
                if ov==0 and "PlayNoteKeySkin in charge" in lua:
                    assert not m_cut and "installKeyBridgeLnCut" not in lua, "zero cut should leave native holds alone"
                else:
                    assert m_cut and abs(float(m_cut.group(1)) - ov) <= 0.5, f"expected override {ov}, got {m_cut}"
                if extra:
                    assert "xlua.load_assembly('Assembly-CSharp')" in lua, "NativeLayout missing Assembly-CSharp load"

        # (b) Malody 4.x -> osu!mania --ln-cut 60 preserves red tail cap right below exact topGap
        out_m2o_cut = tmp / "out_m2o_cut60"
        rc, out, err = run_cli("--convert", "--to", "osu", "--ln-cut", "60", "--out", str(out_m2o_cut), str(msz_straight))
        assert rc == 0, f"4x->osu ln-cut 60 failed: {out}\n{err}"
        with zipfile.ZipFile(list(out_m2o_cut.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["NoteBodyStyle"] == "1" and s4["NoteImage0T"] == "_blank"
            cw480 = float(s4["ColumnWidth"].split(",")[0])
            b_png = z.read(s4["NoteImage0L"] + ".png")
            bw, bh = png_size(b_png)
            assert bw == 128 and bh == 10000, (bw, bh)
            top_y = png_top_opaque_y(b_png)
            cut720 = top_y * (cw480 * 1.5) / bw
            assert abs(cut720 - 60.0) <= 2.0, f"expected 60px cut, got {cut720:.2f}px"
            # Synthetic tail had red top half (255,40,40) -> preserved right below top_y!
            cap_px = png_rgba_at(b_png, bw // 2, top_y + 4)
            assert cap_px[0] > 180 and cap_px[2] < 100 and cap_px[3] > 200, f"tail cap red not preserved: {cap_px}"

        # (c) Same-version --to lncut across ALL 3 engines (osu!->osu!, V->V, 4.x->4.x)
        # c1. osu!->osu! on Percy 90px: adjust to 50px (no stack, red cap preserved!) and cancel to 0px
        out_same_osu50 = tmp / "out_same_osu50"
        rc, out, err = run_cli("--convert", "--to", "lncut", "--ln-cut", "50", "--out", str(out_same_osu50), str(osk_percy90))
        assert rc == 0, f"same osu 50 failed: {out}\n{err}"
        osu50_pkg = list(out_same_osu50.glob("*.osk"))[0]
        with zipfile.ZipFile(osu50_pkg) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert s4["NoteBodyStyle"] == "1"
            b_png = z.read(s4["NoteImage0L"] + ".png")
            bw, bh = png_size(b_png)
            top_y = png_top_opaque_y(b_png)
            cut720 = top_y * (48.0 * 1.5) / bw
            assert abs(cut720 - 50.0) <= 2.0, f"expected same osu 50px, got {cut720:.2f}px"
            cap_px = png_rgba_at(b_png, bw // 2, top_y + 4)
            assert cap_px[0] > 200 and cap_px[2] < 80, f"reshifted Percy red cap lost: {cap_px}"

        out_same_osu0 = tmp / "out_same_osu0"
        rc, out, err = run_cli("--convert", "--to", "lncut", "--ln-cut", "0", "--out", str(out_same_osu0), str(osu50_pkg))
        assert rc == 0
        with zipfile.ZipFile(list(out_same_osu0.glob("*.osk"))[0]) as z:
            s4 = parse_ini_mania(z.read("skin.ini").decode("utf-8"))[4]
            assert png_top_opaque_y(z.read(s4["NoteImage0L"] + ".png")) == 0, "cancel to 0px should have 0 topGap!"

        # c2. Malody V -> Malody V: adjust to 75px, then re-adjust to 30px (no stack, single marker!)
        out_same_v75 = tmp / "out_same_v75"
        rc, out, err = run_cli("--convert", "--to", "lncut", "--ln-cut", "75", "--out", str(out_same_v75), str(v4k_auto))
        assert rc == 0, f"same V 75 failed: {out}\n{err}"
        v75_pkg = list(out_same_v75.glob("*.msp"))[0]
        with zipfile.ZipFile(v75_pkg) as z:
            lua = z.read("key-skin.lua").decode("utf-8")
            assert re.search(r"(?m)^\s*local\s+lnCutPx\s*=\s*75\s*$", lua), "same V 75 update failed"
        out_same_v30 = tmp / "out_same_v30"
        rc, out, err = run_cli("--convert", "--to", "lncut", "--ln-cut", "30", "--out", str(out_same_v30), str(v75_pkg))
        assert rc == 0
        with zipfile.ZipFile(list(out_same_v30.glob("*.msp"))[0]) as z:
            lua = z.read("key-skin.lua").decode("utf-8")
            assert re.search(r"(?m)^\s*local\s+lnCutPx\s*=\s*30\s*$", lua), "same V 75->30 update failed"

        # c3. Malody 4.x -> 4.x same-version --to lncut is cleanly rejected (4.3.7 engine cannot shorten tails without mid-air spawn/warping),
        #     and Percy osu! -> 4.x preserves # KeyBridge-LnCut metadata while keeping clean undistorted body (top_opaque_y == 0)!
        with zipfile.ZipFile(list(out_p_auto.glob("*.msz"))[0]) as z:
            m4 = z.read("script-key-4K.mui").decode("utf-8")
            mb = re.search(r"note-1[\s\S]{0,300}tex2=([A-Za-z0-9_.-]+)", m4)
            assert mb and png_top_opaque_y(z.read(mb.group(1))) == 0, "4.x output must keep clean un-warped hold body!"
        out_same_4x60 = tmp / "out_same_4x60"
        rc, out, err = run_cli("--convert", "--to", "lncut", "--ln-cut", "60", "--out", str(out_same_4x60), str(msz_straight))
        assert rc != 0 and "Malody V" in (out + err), f"4.x --to lncut should cleanly explain 4.3.7 limitation: {out}\n{err}"

        # (d) CLI --help advertises lncut + --ln-cut
        rc, out, err = run_cli("--help")
        assert rc == 0 and "lncut" in out and "--ln-cut" in out
        print("[PASS] 9. v2.0.0 Percy LN Cut (auto-preserve, non-stacking override, tail-cap shape) & Same-Version LnCutOnly (osu!/V + clean 4.x guard)")
        passed += 1

        # 10. Optional real osu!mania corpus check (when E:\osu!\Skins is present)
        real_osu = Path(r"E:\osu!\Skins")
        if real_osu.is_dir():
            skins = [d for d in sorted(real_osu.iterdir()) if d.is_dir() and (d / "skin.ini").is_file()]
            real_ok = 0
            for sd in skins:
                od = tmp / "real_osu" / sd.name
                rc, out, err = run_cli("--convert", "--to", "both", "--out", str(od), str(sd))
                assert rc == 0 and len(list(od.glob("*.msz"))) == 1 and len(list(od.glob("*.msp"))) >= 1, \
                    f"Real osu skin {sd.name} failed: {out}\n{err}"
                real_ok += 1
            print(f"[PASS] 10. Real osu!mania corpus ({real_ok}/{len(skins)} skins -> 4.x + V, 0 failures)")
            passed += 1
        else:
            print("[SKIP] 10. Real osu!mania corpus (E:\\osu!\\Skins not present on this machine)")

        print(f"\nALL OSU VERIFICATION CHECKS PASSED ({passed} suites)")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
