"""Run classic fixtures. Usage: verify-classic.py EXE [skin.dll] [xlua.dll]."""
import hashlib
import json
import struct
import math
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import zipfile
import zlib

helpers=runpy.run_path(str(Path(__file__).with_name("verify-runtime.py")))
message,png=helpers["message"],helpers["png"]
check_package=runpy.run_path(str(Path(__file__).with_name("verify-packages.py")))["check"]


def contents(path):
    with zipfile.ZipFile(path) as z:
        model=message(z.read("info.asm"))
        rows=[message(raw) for raw in model[3]]
        return ({message(row[3][0])[3][0].decode():row for row in rows},
                z.read("key-skin.lua").decode(), set(z.namelist()))


def field(row,n):
    return message(row[n][0])


def convert(exe,src,out,*flags):
    proc=subprocess.run([str(exe),"--convert","--out",str(out),*map(str,flags),str(src)],capture_output=True,timeout=180)
    assert proc.returncode==0,(proc.stdout+proc.stderr).decode("gbk",errors="replace")
    packages=list(out.glob("*.msp"))
    assert sorted(check_package(p)[0] for p in packages)==list(range(3,11))
    return next(p for p in packages if p.name.endswith("4K.msp"))


def stock_entry(path,name):
    key=hashlib.sha1(name.encode()).hexdigest().encode()
    with path.open("rb") as f:
        f.seek(12)
        count,=struct.unpack("<I",f.read(4))
        for _ in range(count):
            f.seek(12,1)
            digest=f.read(40)
            size,encoding,flags=struct.unpack("<III",f.read(12))
            assert encoding==1 and flags==32
            if digest==key:
                return f.read(size)
            f.seek(size,1)
    raise KeyError(name)


def run(exe,stock,dll=None):
    with tempfile.TemporaryDirectory() as workspace:
        root=Path(workspace)
        src=root/"fixture.msz"
        with zipfile.ZipFile(src,"w") as z:
            z.writestr("skin/layout-basic.json",json.dumps({"Key_Note_W":-120,"Key_Judge_H":60}))
            z.writestr("skin/layout-h720.json",json.dumps({"Key_Note_W":100,"Key_Judge_H":80}))
            z.writestr("skin/layout-phone.json",json.dumps({"Key_Judge_H":500}))
            z.writestr("skin/layout.json",json.dumps({"Key_Note_W":90}))
            z.writestr("skin/script_global.mui","@unit 720\n+hp\nhp\n    tex=custom_health.png\n    size=92,32\n    anchor=6\n    pos=20,40\nhpbar\n    type=0\n    tex=custom_health.png\n    size=21,22\n    pos=50%,33\n")
            for file in ["ui-key-note0","ui-key-note3","ui-key-key0","ui-key-key1",
                         "ui-key-line0","ui-key-line1","ui-key-light","custom_health"]+["ui-key-light-"+str(i) for i in range(13)]:
                z.writestr("skin/"+file+".png",png())
            # The stock scales come from note0. The inner lanes use the twice
            # wider replacement note1 but still have a 90-pixel hold body.
            def chunk(tag,data):
                return struct.pack('>I',len(data))+tag+data+struct.pack('>I',zlib.crc32(tag+data))
            z.writestr("skin/ui-key-note1.png",b'\x89PNG\r\n\x1a\n'
                       +chunk(b'IHDR',struct.pack('>2I5B',4,2,8,6,0,0,0))
                       +chunk(b'IDAT',zlib.compress((b'\0'+b'\xff'*16)*2))+chunk(b'IEND',b''))
        m,lua,names=contents(convert(exe,src,root/"out"))
        # Native 4K palette 0,1,1,0. A missing note4 creates an ordinary sprite
        # for the two inner lanes, so there must not be any visible V default body.
        for i in (1,4):
            slots=message(m["hold "+str(i)][11][0])[1]
            assert field(m["tap "+str(i)],11)[1][0]==slots[0]
            assert slots[0]==slots[2] and "hud_clear.png" not in str(message(slots[1]))
        for i in (2,3):
            slots=message(m["hold "+str(i)][11][0])[1]
            assert message(slots[1])[1][0]==message(slots[2])[1][0]==b"hud_clear.png"
        assert "local legacyBodies = {[1]={4,90,2,2,2},[4]={4,90,2,2,2}}" in lua
        if dll:
            geometry=root/"geometry.msz"
            with zipfile.ZipFile(src) as original, zipfile.ZipFile(geometry,"w") as altered:
                for info in original.infolist(): altered.writestr(info,original.read(info))
                altered.writestr("skin/ui-key-note4.png",png())
            _,script,_=contents(convert(exe,geometry,root/"geometry"))
            lane_end=script.index('legacyNoteGeometry=nil',script.index('-- Each lane'))
            script=script[:script.index('\nend\n',lane_end)+5]
            harness=Path(__file__).with_name("verify-lanes.lua").read_text(encoding='utf8')
            helpers["run_lua"](dll,harness+'\n'+script+'\nverifyClassicPath(function(...) return legacyNoteGeometry(...) end,buildStrips,legacyBodies)')

        for name,count,start,fps,trigger in [("hit-1 frame",13,0,60,1),("hitl-1 frame",4,1,30,2),("hit-1 frame3",8,5,60,4)]:
            v=field(m[name],7)
            assert (v[3][0],v.get(12,[0])[0],v[4][0],field(m[name],5)[3][0])==(count,start,fps,trigger)
        assert field(m["press-1 frame"],5)[1]==[7]
        assert math.isclose(field(m["key-1"],6)[5][0],80/720*100,rel_tol=1e-6)
        assert math.isclose(field(m["key-1"],7)[6][0],90/1280*100,rel_tol=1e-6)
        assert math.isclose(field(m["touch-1"],7)[6][0],135/1280*100,rel_tol=1e-6)
        assert math.isclose(field(m["touch-2"],7)[6][0],90/1280*100,rel_tol=1e-6)
        assert field(m["_stock_hp_back"],7)[1][0].startswith(b"custom_health_")
        assert math.isclose(field(m["hp-1"],7)[7][0],22/720*100,rel_tol=1e-6)
        assert field(m["_stock_edge_0_0"],6)[7]==[4] and field(m["press-1 frame"],6)[7]==[1]
        assert "hit-fast" not in m
        mixed=root/"mixed.msz"
        with zipfile.ZipFile(mixed,"w") as z:
            z.writestr("ui-key-note0.png",png());z.writestr("ui-key-note1.png",png())
            z.writestr("script-key-5K.mui","_mui_marker\n    size=20,20\n    tex=custom.png\n")
            z.writestr("custom.png",png())
        mixOut=root/"mix"
        mix4,lua,names=contents(convert(exe,mixed,mixOut))
        mix5,lua,names=contents(next(mixOut.glob("*5K.msp")))
        assert "tap 4" in mix4 and "_mui_marker" not in mix4
        assert "_mui_marker" in mix5 and "tap 4" not in mix5
        if stock:
            partial=root/"overlay.msz"
            with zipfile.ZipFile(partial,"w") as z:
                z.writestr("ui-key-note0.png",png())
                z.writestr("ui-play-scorelate.png",png())
            m,lua,names=contents(convert(exe,partial,root/"stock","--stock",stock))
            assert {"judge-1","hit-fast","hit-slow","pause","score-combo","score-acc","score-score","hp-1"} <= m.keys()
            assert b"font-combo" in field(m["score-combo"],10)[1][0]
            assert len(field(m["judge-1"],9)[1])==4
            assert field(m["hit-slow"],7)[9]==[1]
            assert "local legacyBodies = {[1]={4," in lua and "[4]={4," in lua
            # PNG-only reskins reuse the stock plist. A stand-alone popup/score atlas
            # is sufficient to enter this branch even if there is no play-key sheet.
            overlay=root/"sheet-only.msz"
            with zipfile.ZipFile(overlay,"w") as z:
                z.writestr("play1080-0.png",stock_entry(stock,"play1080-0.png"))
            m,lua,names=contents(convert(exe,overlay,root/"sheets","--stock",stock))
            assert "hit-fast" in m and "hit-slow" in m
            err=subprocess.run([str(exe),"--convert","--out",str(root/"missing"),str(overlay)],capture_output=True,timeout=60)
            assert err.returncode==1 and b"skin.dll" in err.stdout+err.stderr
            overlay=root/"layout-only.msz"
            with zipfile.ZipFile(overlay,"w") as z:
                z.writestr("layout.json",json.dumps({"Key_Note_W":90}))
            m,lua,names=contents(convert(exe,overlay,root/"layout","--stock",stock))
            assert "hit-fast" not in m and "hit-slow" not in m and "judge-1" in m
    print("Classic Key passed",40 if stock else 16,"packages")


if __name__=="__main__":
    run(Path(sys.argv[1]).resolve(),Path(sys.argv[2]).resolve() if len(sys.argv)>2 else None,
        Path(sys.argv[3]).resolve() if len(sys.argv)>3 else None)
