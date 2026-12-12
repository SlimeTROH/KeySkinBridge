"""Check exported resources and isolate failures across key counts. Python 3; optional Pillow for atlas oracle."""
import argparse
import io
import json
import re
import runpy
import struct
import subprocess
import tempfile
import zipfile
from pathlib import Path

helpers=runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
message,png=helpers['message'],helpers['png']

def check(pack):
    with zipfile.ZipFile(pack) as z:
        assert z.testzip() is None,pack
        names=set(z.namelist())
        assert len({n.lower() for n in names})==len(z.infolist())
        assert all('/' not in n and '\\' not in n for n in names)
        for name in names:
            if name.lower().endswith('.png'):
                b=z.read(name)
                assert b[:8]==b'\x89PNG\r\n\x1a\n' and all(struct.unpack_from('>2I',b,16)),name
        p=message(z.read('info.asm'));info=json.loads(z.read('info.json'));meta=message(p[1][0]);k=message(meta[7][0])[4][0]
        assert k==info['key'] and 3<=k<=10 and info['mode']==0
        for field,key in ((1,'title'),(2,'desc'),(3,'creator'),(4,'cover')):
            assert meta.get(field,[b''])[0].decode()==info[key],key
        assert meta[24][0]==info['version'] and meta[25][0]==info['feature']
        if info['cover']: assert info['cover'] in names
        if 23 in meta: assert meta[23][0].decode() in names
        def file(b): assert b.decode() in names,(pack.name,b)
        def visual(data):
            d=message(data)
            if 1 in d: file(d[1][0])
            if 11 in d:
                first=d.get(12,[0])[0]
                for n in range(first,first+d.get(3,[0])[0]): file(d[11][0]+str(n).encode()+b'.png')
        for raw in p[3]:
            m=message(raw)
            if 4 in m: assert 1<=message(m[4][0])[3][0]<=k
            if 7 in m: visual(m[7][0])
            for fld in (9,11):
                for group in m.get(fld,[]):
                    for v in message(group)[1]: visual(v)
            for num in map(message,m.get(10,[])):
                if 1 in num: file(num[1][0])
                if 5 in num:
                    start=num.get(6,[0])[0]
                    for i in range(start,start+10): file(num[5][0]+str(i).encode()+b'.png')
            for sound in map(message,m.get(13,[])): file(sound[1][0])
        return k,len(p[3]),sum(n.endswith('.png') for n in names)

def failure_isolation(exe,stock):
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp);out=root/'out';src=root/'mixed.msz'
        def convert(src,out,args=()):
            return subprocess.run([str(exe),'--convert','--out',str(out),*args,str(src)],capture_output=True,timeout=180)
        installed=root/'Installed Skin v2.1'
        sub=installed/'layout'
        sub.mkdir(parents=True)
        (installed/'tap.png').write_bytes(png())
        (installed/'script-key-4K.mui').write_text('@include layout/key.mui2\n',encoding='utf-8')
        (sub/'key.mui2').write_text('_nested\n  tex=..\\tap.png\n  size=10,10\n',encoding='utf-8')
        packed=root/'installed.msz'
        with zipfile.ZipFile(packed,'w') as z:
            for file in installed.rglob('*'):
                if file.is_file(): z.write(file,file.relative_to(installed).as_posix())
        installed_result=convert(str(installed)+'\\',root/'from-folder')
        packed_result=convert(packed,root/'from-package')
        assert installed_result.returncode==packed_result.returncode==0,(installed_result.stdout,installed_result.stderr,packed_result.stderr)
        folder_pack,= (root/'from-folder').glob('*.msp')
        archive_pack,= (root/'from-package').glob('*.msp')
        assert folder_pack.name=='Installed Skin v2.1 - 4K.msp'
        assert check(folder_pack)==check(archive_pack)
        with zipfile.ZipFile(folder_pack) as a,zipfile.ZipFile(archive_pack) as b:
            assert a.read('key-skin.lua')==b.read('key-skin.lua')
            assert sorted(a.read(n) for n in a.namelist() if n.endswith('.png'))==[png()]
        with zipfile.ZipFile(src,'w') as z:
            z.writestr('preview.json',b'{broken')
            z.writestr('script-key-4K.mui','_custom\n    tex=custom.png\n    size=10,10\n')
            z.writestr('custom.png',png())
            z.writestr('script-key-5K.mui','@include script-key-5K.mui')
            z.writestr('script-key-6K.mui','_custom\n    tex=custom.png\n    size=10,10\n')
        r=convert(src,out)
        assert r.returncode==1 and sorted(check(p)[0] for p in out.glob('*.msp'))==[4,6],(r.stdout,r.stderr)
        assert not list(out.glob('*.tmp'))
        # Never mistake a backup script for another skin. A genuinely ambiguous
        # key count must not prevent the independent 4K and 6K entries exporting.
        duplicates=root/'duplicates.msz'
        valid='_custom\n    tex=custom.png\n    size=10,10\n'
        with zipfile.ZipFile(duplicates,'w') as z:
            z.writestr('wrap/custom.png',png())
            z.writestr('wrap/old/script-key-4K.mui','@include script-key-4K.mui')
            z.writestr('wrap/key-4K.mui','@include key-4K.mui')
            z.writestr('wrap/SCRIPT-KEY-4k.mui',valid)
            z.writestr('wrap/one/script-key-5K.mui',valid)
            z.writestr('wrap/two/script-key-5K.mui',valid)
            z.writestr('wrap/script-key-6K.mui',valid)
        dest=root/'duplicates'
        r=convert(duplicates,dest)
        assert r.returncode==1 and sorted(check(p)[0] for p in dest.glob('*.msp'))==[4,6],(r.stdout,r.stderr)
        with zipfile.ZipFile(duplicates,'w') as z:
            z.writestr('custom.png',png())
            z.writestr('script-key.mui','@if 4K\n@include bad.mui\n@endif\n@if 5K\nnote-[1-5]\n    tex=custom.png\n@endif')
            z.writestr('bad.mui','@include bad.mui')
            z.writestr('script-key-7K.mui',valid)
        dest=root/'conditional'
        r=convert(duplicates,dest)
        assert r.returncode==1 and sorted(check(p)[0] for p in dest.glob('*.msp'))==[5,7],(r.stdout,r.stderr)
        # Both layouts in a mixed MSZ must export, even with opposing travel directions.
        multi=root/'mixed-directions.msz'
        with zipfile.ZipFile(multi,'w') as z:
            z.writestr('custom.png',png())
            z.writestr('script-key-3K.mui','note-[1-3]\n  tex=custom.png\n  pos=100$100,720\n  pos2=100$100,90')
            z.writestr('script-key-4K.mui','note-[1-4]\n  tex=custom.png\n  pos=100$100,720\n  pos2=100$100,90')
            z.writestr('script-key-6K.mui','note-[1-6]\n  tex=custom.png\n  pos=640,360\n  pos2=640,45\nnote-2\n  pos2=940,360\nnote-3\n  pos2=340,360')
        dest=root/'directions';r=convert(multi,dest)
        assert r.returncode==0 and sorted(check(p)[0] for p in dest.glob('*.msp'))==[3,4,6],r.stdout
        assert 'F、空格、J' in r.stdout.decode('utf-8')
        with zipfile.ZipFile(next(dest.glob('*3K.msp'))) as three_key:
            assert b'local binding=CS.Malody.Utils.dsj.BindingConfig(keys)' in three_key.read('key-skin.lua')
        with zipfile.ZipFile(next(dest.glob('*6K.msp'))) as radial:
            assert b'local paths={{0.5,0.0625,0.5,0.5' in radial.read('key-skin.lua')
        mixed=root/'mixed-touch.msz'
        with zipfile.ZipFile(mixed,'w') as z:
            z.writestr('custom.png',png())
            z.writestr('script-key-4K.mui','''@unit 720
@define edge 120
_custom
  tex=custom.png
touch
  type=10
  array=1,0,0,{edge},100
  array2=2,300,100,50,0
  array3=3,420,0,620,0,520,120
  array4=1,620,0,100,100
''')
        mixed_out=root/'mixed-touch'
        r=convert(mixed,mixed_out)
        assert r.returncode==0,(r.stdout,r.stderr)
        with zipfile.ZipFile(next(mixed_out.glob('*.msp'))) as pack:
            script=pack.read('key-skin.lua')
            assert b'local shapes = {{lane=2,circle=true},\n{lane=3,vertices={0,0,1,0,0.5,1}}}' in script
            info=message(pack.read('info.asm'))
            rows={}
            for raw in info[3]:
                mod=message(raw)
                if mod[2]==[4500]:
                    props=message(mod[7][0])
                    rows[props[12][0]]=props
            assert set(rows)=={1,2,3,4} and 20 in info[2][0]
            assert abs(rows[1][6][0]-120/1280*100)<1e-4
        partial_mixed=root/'partial-mixed.msz'
        with zipfile.ZipFile(partial_mixed,'w') as z:
            with zipfile.ZipFile(mixed) as source:
                z.writestr('custom.png',source.read('custom.png'))
                z.writestr('script-key-4K.mui',source.read('script-key-4K.mui')
                           .replace(b'  array2=2,300,100,50,0\n',b''))
        partial_out=root/'partial-mixed'
        r=convert(partial_mixed,partial_out)
        assert r.returncode==0,(r.stdout,r.stderr)
        assert '跳过缺号' in r.stdout.decode('utf-8')
        with zipfile.ZipFile(next(partial_out.glob('*.msp'))) as pack:
            script=pack.read('key-skin.lua')
            assert b'local shapes = {{lane=2,vertices={0,0,1,0,0.5,1}}}' in script
            info=message(pack.read('info.asm'))
            rows={}
            for raw in info[3]:
                mod=message(raw)
                if mod[2]==[4500]:
                    props=message(mod[7][0])
                    rows[props[12][0]]=message(mod[6][0]).get(4,[0])[0]
            assert set(rows)=={1,2,3} and 20 in info[2][0]
            assert abs(rows[2]-420/1280*100)<1e-4
            assert abs(rows[3]-620/1280*100)<1e-4
        pruned=root/'pruned.msz'
        payload=png()
        with zipfile.ZipFile(pruned,'w') as z:
            for name in ['cover', 'idle', 'press', 'tap', 'chord', 'tinted',
                         'g-white', 'play-start', 'play-end', 'play-seek']:
                z.writestr(name+'.png',payload)
            z.writestr('preview.json','{"cover":"cover.png"}')
            z.writestr('script-key-4K.mui','''@unit 720
_tinted
  tex=tinted.png
  color=#FFA000
  size=100,40
note-1
  tex=tap.png
  tex4=chord.png
  pos=450,670
  pos2=450,90
key-1
  tex=idle.png
  tex2=press.png
  size=100,40
musicbar
  size=100,20
  count=4
''')
        pruned_out=root/'pruned'
        r=convert(pruned,pruned_out)
        assert r.returncode==0,(r.stdout,r.stderr)
        pack,=pruned_out.glob('*.msp')
        check(pack)
        with zipfile.ZipFile(pack) as z:
            names=set(z.namelist())
            assert not any(n.startswith('tinted_') for n in names), names
            assert any(n.startswith('rgb_') for n in names), names
            for prefix in ('cover_', 'idle_', 'press_', 'g-white_', 'play-start_', 'play-end_', 'play-seek_'):
                assert any(n.startswith(prefix) for n in names), (prefix,names)
            script=z.read('key-skin.lua').decode()
            for marker in ('local named={', 'local rows={', 'local count,margin,leftWidth'):
                assert marker in script, marker
            for line in script.splitlines():
                if line.startswith(('    local named={','    local rows={','    local count,margin,leftWidth')):
                    for file in re.findall(r"""['"]([^'"]+\.png)['"]""",line):
                        assert file in names,(file,names)
        if stock:
            src=root/'classic.msz';payload=png()
            with zipfile.ZipFile(src,'w') as z: z.writestr('ui-key-note0.png',payload)
            dest=root/'classic';r=convert(src,dest,['--stock',str(stock)])
            assert r.returncode==0 and sorted(check(p)[0] for p in dest.glob('*.msp'))==list(range(3,11)),(r.stdout,r.stderr)
            with zipfile.ZipFile(next(dest.glob('*4K.msp'))) as z:
                assert any(z.read(n)==payload for n in z.namelist() if re.fullmatch(r'ui-key-note0_\d+\.png',n)),z.namelist()

def pixel_check(src,pack):
    from PIL import Image
    import math
    import plistlib
    with zipfile.ZipFile(src) as original, zipfile.ZipFile(pack) as z:
        layout=message(z.read('info.asm'))
        judges=[message(raw) for raw in layout[3] if message(raw)[2]==[4800]]
        assert len(judges)==4
        for judge in judges:
            assert message(judge[6][0])[2]==[4]
            for visual in map(message,message(judge[9][0])[1]):
                w,h=visual[6][0]/100*1280,visual[7][0]/100*720
                assert math.isclose(w,270,abs_tol=.001)
                assert math.isclose(h,270*205/200,abs_tol=.001),(w,h)
        for code,suffix in [('E',''),('Ec','cool'),('Eg','great'),('Em','miss')]:
            atlas='EffectLight'+suffix
            sheet=Image.open(io.BytesIO(original.read(atlas+'.png'))).convert('RGBA')
            plist=plistlib.loads(original.read(atlas+'.plist'))['frames']
            for i in (0,4,5,9,10,14,18):
                name=next(n for n in z.namelist() if re.fullmatch(code+r'_s\d+-'+str(i)+r'\.png',n))
                actual=Image.open(io.BytesIO(z.read(name))).convert('RGBA')
                assert actual.size==(200,410),(name,actual.size)
                x,y,width,height=map(int,re.findall(r'\d+',plist[f'{code}-{i}.png']['frame']))
                pad=205-height
                for v in range(actual.height):
                    for u in range(actual.width):
                        expected=(0,0,0,0)
                        if pad<=v<pad+2*height:
                            expected=sheet.getpixel((min(x+u,sheet.width-1),min(y+(v-pad)//2,sheet.height-1)))
                        assert actual.getpixel((u,v))==expected,(name,u,v)

if __name__=='__main__':
    cli=argparse.ArgumentParser()
    cli.add_argument('folder',type=Path);cli.add_argument('--exe',type=Path);cli.add_argument('--stock',type=Path)
    cli.add_argument('--dynamite',type=Path);cli.add_argument('--count',type=int)
    args=cli.parse_args();packs=sorted(args.folder.glob('*.msp'));assert packs
    if args.count is not None: assert len(packs)==args.count
    for p in packs: print(p.name, *check(p),sep='\t')
    if args.exe: failure_isolation(args.exe.resolve(),args.stock)
    if args.dynamite: pixel_check(args.dynamite,next(args.folder.glob('Dynamite*4K.msp')))
    print('OK',len(packs))
