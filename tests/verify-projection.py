"""Exercise MSZ -> EXE -> projected PNG and V model. Usage:
python tests/verify-projection.py outputs/MalodyKeyBridge.exe [DJMAX.msz]
Requires Pillow for measurements (not a dependency of the converter).
"""
import argparse
import io
import math
import runpy
import subprocess
import tempfile
import zipfile
from pathlib import Path

from PIL import Image

read = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))['message']


def run(exe, src, out, aspect):
    result = subprocess.run([str(exe), '--convert', '--out', str(out), '--aspect', aspect, str(src)],
                            capture_output=True, timeout=180)
    assert result.returncode == 0, result.stdout + result.stderr
    archive, = out.glob('*.msp')
    return zipfile.ZipFile(archive)


def modules(z):
    return {read(read(v)[3][0])[3][0].decode(): read(v) for v in read(z.read('info.asm'))[3]}


def image(z, module):
    pos, desc = read(module[6][0]), read(module[7][0])
    bmp = Image.open(io.BytesIO(z.read(desc[1][0].decode()))).convert('RGBA')
    return bmp, (pos.get(4, [0])[0]*12.8, pos.get(5, [0])[0]*7.2,
                 desc[6][0]*12.8, desc[7][0]*7.2)


def leftedge(sprite, row):
    bmp, (x, y, w, h) = sprite
    j = math.floor((y-row)/h*bmp.height)
    alpha = bmp.getchannel('A').crop((0, j, bmp.width, j+1)).point(lambda a: 255 if a >= 32 else 0)
    return x+alpha.getbbox()[0]*w/bmp.width


def old(angle, row):
    theta, half = math.radians(angle), math.atan(.5783)
    stretch = math.cos(half)/math.cos(half+theta)
    depth = stretch*math.sin(theta)/(720/1.1566)
    rawy = row/(stretch*math.cos(theta) - (row-360)*depth)
    return rawy, 1/(1+depth*rawy)


def build(tmp, angle, reverse_plane=False, animated=False):
    path = tmp/('plane'+str(angle)+'.msz')
    buf = io.BytesIO()
    Image.new('RGBA',(240,720),(20,190,250,255)).save(buf, format='PNG')
    blocks=['@apply 3d', '@angle '+str(angle), '@unit 720']
    if reverse_plane:
        for name, bottom in [('_front',-200),('_rear',20)]:
            blocks.extend([name,'  anchor=6',f'  pos=512,{bottom}','  size=256,180',
                           '  tex=quad.png','  zindex=1'])
        blocks.extend(['_far_clip','  anchor=6','  pos=512,-1000','  size=256,600',
                       '  tex=quad.png','  zindex=1'])
        if animated:
            blocks.extend(['_moving','  anchor=6','  pos=512,-700','  size=256,600',
                           '  tex=quad.png','  zindex=2','  motion=travel',':travel',
                           '  n=my,f=-800,to=-300,t=1000'])
    else:
        for name, z in [('_quad',1),('_same',98),('_hud',99),('_zero',0)]:
            blocks.extend([name,'  anchor=6','  pos=10%,0','  size=240,720',
                           '  tex=quad.png','  zindex='+str(z)])
        blocks.extend(['_auto','  pos=50%,50%', '  size=240,0','  tex=quad.png','  zindex=120'])
    with zipfile.ZipFile(path,'w') as src:
        src.writestr('script-key-4K.mui','\n'.join(blocks))
        src.writestr('quad.png',buf.getvalue())
    return path


def verify_reverse_plane(z):
    fixtures = modules(z)
    front, rear = image(z,fixtures['_front']), image(z,fixtures['_rear'])
    # With the stretch used by Cocos, projection is invariant at screen Y=720.
    # At 70° its front side reverses vertically and the positive source quad
    # extends below the viewport or behind the eye.
    theta = math.radians(70)
    depth = 1.1566*math.sin(theta)/(720*(math.cos(theta)-.5783*math.sin(theta)))
    def project_y(y):
        return y*(1+720*depth)/(1+y*depth)
    assert abs(front[1][1]-project_y(-200))<2
    assert abs(front[1][1]-front[1][3]-project_y(-20))<2
    for y in (-180,-100,-40):
        expected = 640+(512-640)/(1+y*depth)
        assert abs(leftedge(front,project_y(y))-expected)<3.1,(y,expected)
    rear_bitmap,(x,y,w,h)=rear
    assert rear_bitmap.getchannel('A').getbbox() is None or x+w<=0 or y<=0 or x>=1280 or y-h>=720
    distant, (x,y,w,h) = image(z,fixtures['_far_clip'])
    furthest_source = (4*1.1566)/depth
    alpha = distant.getchannel('A').getbbox()
    assert alpha
    top = y-alpha[1]*h/distant.height
    assert abs(top-project_y(furthest_source))<4,(top,project_y(furthest_source))
    print('70° front-side geometry and near/far visibility passed.')


def verify_reverse_motion(z, dll):
    runtime = runpy.run_path(str(Path(__file__).with_name('verify-runtime.py')))
    harness = Path(__file__).with_name('verify-plane-motion.lua').read_text(encoding='utf-8')
    script = z.read('key-skin.lua').decode('utf-8')
    start = script.index('-- Project moving source-space graphics')
    part = script[start:script.index('\nend\n',start)+5]
    runtime['run_lua'](dll,harness+'\n'+part+"""
        Init()
        tr.x,tr.y,tr.width,tr.height=640,85,256,110
        callback()
        assert(mesh.vertices.Length==0 and graph.canvasRenderer.cull)
        tr.y,tr.height=-700,600
        graph.callback()
        callback()
        assert(mesh.vertices.Length>6 and not graph.canvasRenderer.cull)
        local a=math.rad(70)
        local d=1.1566*math.sin(a)/(720*(math.cos(a)-.5783*math.sin(a)))
        local maxY=-math.huge
        for i=0,mesh.vertices.Length-1 do
            local p=tr:TransformPoint(mesh.vertices[i])
            local uv=mesh.uv[i]
            local raw=tr:TransformPoint(v(((uv.x-.2)/.6-.5)*tr.width,((uv.y-.1)/.8-.5)*tr.height))
            local q=1+raw.y*d
            assert(q<=1+4*1.1566+1e-6)
            near(p.x,640+(raw.x-640)/q)
            near(p.y,(1+720*d)*raw.y/q)
            maxY=math.max(maxY,p.y)
        end
        near(maxY,(1+720*d)*(4*1.1566/d)/(1+4*1.1566))
        OnFinish()
        assert(graph.dirtyCount==1 and not callback)
    """)
    print('70° moving graphics use authored projection and clip at the old far plane.')


def main(exe, djmax, dll=None):
    exe=exe.resolve()
    with tempfile.TemporaryDirectory() as folder:
        tmp=Path(folder)
        fixture=build(tmp,30)
        for aspect, ratio in [('4:3',4/3),('16:10',1.6),('16:9',16/9),('21:9',21/9)]:
            with run(exe,fixture,tmp/('x'+aspect.replace(':','-')),aspect) as z:
                mods=modules(z)
                plane=image(z,mods['_quad']);plane2=image(z,mods['_same'])
                for name in ('_hud','_zero'):
                    bmp, rect = image(z,mods[name])
                    assert bmp.size==(240,720) and abs(rect[0]-128)<1e-4 and abs(rect[2]-240*1280/(720*ratio))<.001
                assert abs(image(z,mods['_auto'])[1][3]-720)<.001
                err=0
                for y in (24,120,270,480,680):
                    expected=640+(128-640)*old(30,y)[1]
                    for spr in (plane, plane2):
                        err=max(err,abs(leftedge(spr,y)-expected))
                assert err<3.1, (aspect,err)
                print('z 1/98 projected; 0/99 screen. '+aspect, 'max edge error %.2f /1280'%err)
        source = build(tmp,70,reverse_plane=True,animated=bool(dll))
        with run(exe,source,tmp/'extreme','16:9') as z:
            verify_reverse_plane(z)
            if dll: verify_reverse_motion(z,dll)
        if djmax:
            for aspect in ('16:9','16:10'):
                with run(exe,djmax,tmp/('dj'+aspect.replace(':','-')),aspect) as z:
                    spr=image(z,modules(z)['_trackbg-1'])
                    for y in (90,430,650):
                        raw,mag=old(30,y)
                        u=(raw-52)/(740-52)
                        center=1280*(.1235+(.4133-.1235)*u)
                        width=1280*(.2887+(.0665-.2887)*u)
                        left=640+(center-.5*width-640)*mag
                        got=leftedge(spr,y)
                        assert abs(got-left)<8, (aspect,y,got,left)
                        print('DJMAX',aspect,'row',y,'rail %.2f, note %.2f'%(got,left))


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exe',type=Path)
    parser.add_argument('djmax',type=Path,nargs='?')
    parser.add_argument('--xlua',type=Path,help='also test animated clipping in the installed Lua VM')
    args=parser.parse_args()
    main(args.exe,args.djmax.resolve() if args.djmax else None,args.xlua.resolve() if args.xlua else None)
