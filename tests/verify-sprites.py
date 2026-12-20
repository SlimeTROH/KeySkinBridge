"""Inspect slice boundaries in the PNGs actually referenced by a converted V skin. Requires Pillow."""
from io import BytesIO
import math
from pathlib import Path
import plistlib
import runpy
import subprocess
import sys
import tempfile
import zipfile

from PIL import Image

message=runpy.run_path(str(Path(__file__).with_name("verify-runtime.py")))["message"]


def paint(x,y):
    return (25 if x<6 else 120 if x<18 else 220, 25 if y<3 else 120 if y<8 else 220, 0, 255)


def run(exe):
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp)
        src=Image.new("RGBA",(24,12))
        src.putdata([paint(x,y) for y in range(12) for x in range(24)])
        data=BytesIO()
        src.save(data,format="PNG")
        archive=root/"sliced.msz"
        with zipfile.ZipFile(archive,"w") as z:
            z.writestr("colors.png",data.getvalue())
            frame={"frame":"{{0,0},{6,4}}","sourceSize":"{6,4}","offset":"{0,0}"}
            z.writestr("colors.plist",plistlib.dumps({"frames":{"light-2.png":frame,"atlas-only.png":frame},
                "metadata":{"textureFileName":"colors.png"}}))
            z.writestr("nested/colors.png",data.getvalue())
            z.writestr("nested/colors.plist",plistlib.dumps({"frames":{"light-2.png":frame},
                "metadata":{"textureFileName":"colors.png"}}))
            z.writestr("nested/script.mui","@texpack colors\n_nested\n  tex=light-2.png\n")
            for frame in (2,3):
                sample=Image.new("RGBA",(6,4),(160,64*frame,64,40*frame))
                buffer=BytesIO()
                sample.save(buffer,format="PNG")
                z.writestr(f"light-{frame}.png",buffer.getvalue())
            nodes=[
                ("_normal",4,0,"60,24","part=6,18",""),
                ("_vertical",4,1,"48,60","part=3px,8px",""),
                ("_middle",4,2,"60,24","part=6,18",""),
                ("_vmiddle",4,3,"48,60","part=3px,8px",""),
                ("_size2",4,0,"4,4","part=6,18","size2=60,24"),
                ("_nine",5,0,"60,40","rect=6px,3px,12px,5px",""),
                ("_scalednine",5,0,"60,40","rect=6px,3px,12px,5px","size2=0,360px"),
            ]
            lines=["@unit 720","@texpack colors","@include nested/script.mui"]
            for name,kind,mode,size,slices,secondary in nodes:
                props=["type="+str(kind),"type2="+str(mode),"size="+size,"tex=colors.png",slices]
                if secondary: props.append(secondary)
                lines += [name]+["  "+prop for prop in props]
            lines += ["_track","tex=light-2.png","pos=50%,50%","color=#4080ff",
                      "_stripe","tex=light-2.png","anchor=0","color=#ff4040",
                      "_atlasonly","tex=atlas-only.png",
                      "_animated","type=3","frame=light/2-3","color=#4080ff",
                      "_changes","tex=light-2.png","color=#4080ff","motion=colors",
                      ":colors","name=tint,from=fill,to=#00ff00,time=200"]
            z.writestr("script-key-4K.mui","\n".join(lines))
        output=root/"result"
        proc=subprocess.run([str(exe),"--convert","--out",str(output),str(archive)],capture_output=True,timeout=60)
        assert proc.returncode==0,proc.stdout+proc.stderr
        with zipfile.ZipFile(next(output.glob("*.msp"))) as skin:
            records=[message(d) for d in message(skin.read("info.asm"))[3]]
            nodes={message(r[3][0])[3][0].decode():message(r[7][0]) for r in records if 7 in r}
            layouts={message(r[3][0])[3][0].decode():message(r[6][0]) for r in records}
            assert layouts["_track"][2]==[4] and layouts["_stripe"].get(2,[0])==[0]
            def pixel(path):
                return Image.open(BytesIO(skin.read(path.decode()))).convert("RGBA").getpixel((2,2))
            assert pixel(nodes["_track"][1][0])==(40,64,64,80)
            assert pixel(nodes["_stripe"][1][0])==(160,32,16,80)
            assert pixel(nodes["_nested"][1][0])==(160,128,64,80)
            assert pixel(nodes["_atlasonly"][1][0])==paint(2,2)
            frames=nodes["_animated"]
            assert [pixel(frames[11][0]+str(i).encode()+b".png") for i in (2,3)]==[(40,64,64,80),(40,96,64,120)]
            # Animated tint replaces its starting RGB. Baking that color into
            # this PNG as well would multiply it twice on the first frame.
            assert pixel(nodes["_changes"][1][0])==(160,128,64,80)
            assert "{'_changes',64,128,255}" in skin.read("key-skin.lua").decode()
            # Bounds are measured at pixel centers as distinct RGB bands. Test both
            # axes for nine-slice and all four Scale3Sprite layouts independently.
            for name,w,h,cols,rows in [
                ("_normal",60,24,(12,48),None),("_vertical",48,60,None,(6,52)),
                ("_middle",60,24,(18,42),None),("_vmiddle",48,60,None,(25,35)),
                ("_size2",60,24,(6,54),None),("_nine",60,40,(6,54),(3,36)),
                ("_scalednine",60,40,(12,48),(6,32)),
            ]:
                v=nodes[name]
                pic=Image.open(BytesIO(skin.read(v[1][0].decode()))).convert("RGBA")
                displayW,displayH=(4,4) if name=="_size2" else (w,h)
                assert pic.size==(w,h) and math.isclose(v[6][0],100*displayW/1280,abs_tol=1e-5)
                assert math.isclose(v[7][0],100*displayH/720,abs_tol=1e-5)
                for i,edges in enumerate([cols,rows]):
                    if edges is None: continue
                    for pos,color in [(edges[0]-2,25),(edges[0]+2,120),(edges[1]-2,120),(edges[1]+1,220)]:
                        pixel=pic.getpixel((pos,h//2) if i==0 else (w//2,pos))
                        # Filtering across source texels is visible inside stretched spans.
                        nearest=min((25,120,220),key=lambda band:abs(pixel[i]-band))
                        assert nearest==color and pixel[3]==255,(name,i,pos,pixel,color)
    print("Verified sprite origins, tint, transparency, replaceable animated colors, and sliced geometry.")


def check_rotated_skew(exe,sheet_size,projected=False):
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp)
        colors=[((240,30,20,255),(10,10,18,18)),((25,220,40,255),(30,12,38,20)),
                ((25,60,235,255),(22,24,30,30))]
        sheet=Image.new("RGBA",sheet_size)
        for color,box in colors:
            sheet.paste(color,box)
        encoded=BytesIO()
        sheet.save(encoded,format="PNG")
        archive=root/"skew.msz"
        with zipfile.ZipFile(archive,"w") as z:
            z.writestr("skew.png",encoded.getvalue())
            z.writestr("skew.plist",plistlib.dumps({
                "frames":{"cropped.png":{"frame":"{{0,0},{48,34}}","sourceSize":"{40,30}",
                                         "offset":"{3,-4}"}},
                "metadata":{"format":2,"textureFileName":"skew.png"}}))
            script='''@unit 720
@texpack skew
_cropped
  tex=cropped.png
  pos=50%,50%
  size=120,60
  anchor=8px,5px
  rotate=90
  skew=30,-15
'''
            if projected:
                script="@apply 3d\n@angle 30\n"+script+"  zindex=12\n"
            z.writestr("script-key-4K.mui",script)
        output=root/"result"
        aspect=["--aspect","4:3"] if projected else []
        proc=subprocess.run([str(exe),"--convert","--out",str(output),*aspect,str(archive)],
                            capture_output=True,timeout=60)
        assert proc.returncode==0,proc.stdout+proc.stderr
        with zipfile.ZipFile(next(output.glob("*.msp"))) as skin:
            mod,=[message(d) for d in message(skin.read("info.asm"))[3]]
            visual=message(mod[7][0])
            layout=message(mod[6][0])
            image=Image.open(BytesIO(skin.read(visual[1][0].decode()))).convert("RGBA")
            pivot=layout.get(2,[0])[0]
            rotation=layout.get(3,[0])[0]
            if rotation>=2**63: rotation-=2**64
            angle=math.radians(rotation)
            left=layout[4][0]*1280/100
            bottom=layout[5][0]*720/100
            sx=visual[6][0]*1280/(100*image.width)
            sy=visual[7][0]*720/(100*image.height)
            for color,(u0,t0,u1,t1) in colors:
                # Use the colored blocks' fully opaque interiors as physical
                # witnesses. Inferred world position includes the module pivot.
                marks=[(x+.5,y+.5) for y in range(image.height) for x in range(image.width)
                       if image.getpixel((x,y))==color]
                assert marks,color
                dx=(sum(x for x,_ in marks)/len(marks)-image.width*(pivot%3)/2)*sx
                dy=(image.height*(pivot//3)/2-sum(y for _,y in marks)/len(marks))*sy
                observed=(left+math.cos(angle)*dx-math.sin(angle)*dy,
                          bottom+math.sin(angle)*dx+math.cos(angle)*dy)
                # Old crop top-left is (-1,2) in a 40x30 logical image.
                # Scale unequally, skew about its separate pixel pivot,
                # then rotate clockwise by the authored 90 degrees.
                x=3*((u0+u1)/2-1-8)
                y=2*(30-2-(t0+t1)/2-5)
                sheared_x=x+math.tan(math.radians(30))*y
                sheared_y=y+math.tan(math.radians(-15))*x
                expected=(640+sheared_y,360-sheared_x)
                if projected:
                    # Same Cocos camera geometry as verify-projection.py.
                    # Its 1280-wide plane receives physical X from a 960-wide
                    # 4:3 source only after the sprite has been rotated.
                    theta=math.radians(30)
                    depth=1.1566*math.sin(theta)/(720*(math.cos(theta)-.5783*math.sin(theta)))
                    world_y=expected[1]
                    q=1+world_y*depth
                    expected=(640+sheared_y*(1280/960)/q,world_y*(1+720*depth)/q)
                assert math.dist(observed,expected)<2.1,(color,observed,expected)
    mode="4:3 projected" if projected else "flat"
    print(f"Verified {mode} rotated skew around the legacy anchor on an overscanning atlas sprite.")



def check_image_signatures(exe):
    # Malody 4.x permits a static WebP under a PNG filename, including
    # loose animation frames and TexturePacker sheets shared by several K.
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp)
        colors=Image.new("RGBA",(12,8))
        colors.putdata([(30+2*x,170-y*11,73+x*4,(0,1,31,80,128,210,254,255)[y])
                        for y in range(8) for x in range(12)])
        def webp(lossless):
            out=BytesIO()
            colors.save(out,format="WEBP",lossless=lossless,quality=92,exact=True)
            return out.getvalue()
        loose,sheet=webp(False),webp(True)
        archive=root/"mixed.msz"
        with zipfile.ZipFile(archive,"w") as z:
            z.writestr("art.png",loose)
            z.writestr("pack.png",sheet)
            z.writestr("fx-1.png",sheet)
            z.writestr("fx-2.png",loose)
            z.writestr("pack.plist",plistlib.dumps({
                "frames":{"item.png":{"frame":"{{0,0},{12,8}}","sourceSize":"{12,8}","offset":"{0,0}"}},
                "metadata":{"textureFileName":"pack.png"}}))
            z.writestr("base.mui","@unit 720\n@texpack pack\n_loose\n  tex=art.png\n_atlas\n  tex=item.png\n_anim\n  type=3\n  frame=fx/1-2\n")
            for k in (4,5,6):z.writestr(f"script-key-{k}K.mui","@include base.mui\n")
        result=root/"output"
        def convert(src):
            return subprocess.run([str(exe),"--convert","--to","v","--out",str(result),str(src)],
                                  capture_output=True,timeout=60)
        proc=convert(archive)
        assert proc.returncode==0,(proc.stdout+proc.stderr).decode("utf8","replace")
        files=list(result.glob("*.msp"))
        assert len(files)==3
        for file in files:
            with zipfile.ZipFile(file) as z:
                mods=[message(m) for m in message(z.read("info.asm"))[3]]
                refs={message(m[3][0])[3][0].decode():message(m[7][0]) for m in mods if 7 in m}
                prefix=refs["_anim"][11][0].decode()
                for path,original in [(refs["_loose"][1][0].decode(),loose),
                                      (refs["_atlas"][1][0].decode(),sheet),
                                      (prefix+"1.png",sheet),(prefix+"2.png",loose)]:
                    before=Image.open(BytesIO(original)).convert("RGBA")
                    after=Image.open(BytesIO(z.read(path)))
                    assert after.format=="PNG" and after.size==before.size
                    assert after.convert("RGBA").tobytes()==before.tobytes(),path
        for label,payload in (("broken-webp",loose[:30]),("broken-png",b"bad image")):
            broken=root/(label+".msz")
            with zipfile.ZipFile(broken,"w") as z:
                z.writestr("broken.png",payload)
                z.writestr("script-key-4K.mui","@unit 720\n_loose\n  tex=broken.png\n")
            proc=convert(broken)
            assert proc.returncode!=0 and b"broken.png" in proc.stdout+proc.stderr
        print("WebP aliases, alpha, atlases, numbered frames, multiple key counts and named decode errors passed.")

if __name__=="__main__":
    exe=Path(sys.argv[1]).resolve()
    run(exe)
    check_image_signatures(exe)
    check_rotated_skew(exe,(48,34))
    check_rotated_skew(exe,(52,38))
    check_rotated_skew(exe,(52,38),projected=True)
