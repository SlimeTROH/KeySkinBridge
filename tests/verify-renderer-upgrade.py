"""Test upgrading bridge scripts without touching authored layouts or assets.
Usage: python tests/verify-renderer-upgrade.py EXE [xlua.dll]
Requires a checkout containing the older release commits.
"""
from pathlib import Path
import json
import runpy
import subprocess
import sys
import tempfile
import zipfile

root = Path(__file__).resolve().parents[1]
exe = Path(sys.argv[1]).resolve()
xlua = Path(sys.argv[2]).resolve() if len(sys.argv)>2 else None
helpers = runpy.run_path(str(root/'tests/verify-runtime.py'))


def old(commit, name):
    return subprocess.check_output(['git', 'show', f'{commit}:src/{name}.lua'], cwd=root).decode('utf-8-sig').strip()


def convert(src, out, *args):
    result = subprocess.run([exe, '--convert', '--out', out, *args, src], capture_output=True)
    assert result.returncode == 0, result.stderr
    return next(out.glob('*.msp'))


def read(pack):
    with zipfile.ZipFile(pack) as z:
        return {n: z.read(n) for n in z.namelist()}


with tempfile.TemporaryDirectory() as tmp:
    d = Path(tmp)
    src = d/'test.msz'
    with zipfile.ZipFile(src,'w') as z:
        z.writestr('tap.png', helpers['png']())
        script = ['@unit 720']
        for i in range(1,5):
            x = 290+140*i
            script.extend([f'note-{i}', '  tex=tap.png', '  tex2=tap.png', '  tex3=tap.png',
                           '  type=2', f'  pos={x},720', f'  pos2={x},90', '  size=140,40'])
        z.writestr('script-key-4K.mui','\n'.join(script))
    assets = read(convert(src,d/'base','--to','v'))
    paths = ','.join('{%.4f,0.125,%.4f,1,0.12,0.05,0.12,0.05,0,0}' % (x,x) for x in (.32,.44,.56,.68))
    rules = ','.join('[%d]={1,1,1,1}' % n for n in range(1,5))
    flags = ','.join('[%d]={flags=3,tap=true,hold=true,single=false}' % n for n in range(1,5))
    for commit, ending in [('2c1c0ce','\r\n'),('a5efdf5','\n')]:
        def module(name):
            return old(commit,name).replace('KEYCOUNT','4').replace('GEOMETRY_PATHS',paths).replace(
                'SOURCE_PLANE','false').replace('SOURCE_WIDTH','1280').replace('LN_CUT_PX','80').replace(
                'STRETCHED_HOLDS',rules).replace('NOTE_BEHAVIOR', flags)
        for edited in (False,True):
            label = commit+('-edited' if edited else '')
            lane = module('LanePaths')
            if edited:
                lane = lane.replace('    local listener','    -- authored change\n    local listener',1)
            code = '\n\n'.join((module('UnityListeners'), 'local legacyBodies = {}\nlocal straight = true',
                               lane, module('HoldQuads'), module('NoteBehavior'), module('SceneCleanup')))
            package = d/(label+'.msp')
            with zipfile.ZipFile(package,'w') as z:
                for n,b in assets.items():
                    z.writestr(n, code.replace('\n',ending).encode() if n=='key-skin.lua' else b)
            changed = convert(package,d/label,'--to','lncut','--osu-judge6','--ln-cut','60')
            result = read(changed)
            lua = result['key-skin.lua'].decode().replace('\r\n','\n')
            for n,b in assets.items():
                if n.endswith('.png'): assert result[n] == b
            assert paths in lua and flags in lua and rules in lua and 'local lnCutPx=60' in lua
            assert "collectgarbage('step',12)" in lua
            assert ('-- authored change' in lua)==edited
            assert ('local poolRevision,poolSize,layoutRevision' in lua) != edited
            assert ('liveCount==0' in lua) != edited
            if xlua: helpers['run_lua'](xlua,lua)
            repeated = read(convert(changed,d/(label+'-again'),'--to','lncut','--osu-judge6','--ln-cut','60'))
            after = repeated['key-skin.lua'].decode().replace('\r\n','\n')
            assert after.count('local paths={') == after.count('KeyBridge-OsuSim-Begin') == 1
            assert after.count("collectgarbage('step',12)") == 1
            if xlua: helpers['run_lua'](xlua,after)
            print(label,'OK')

    # Preserve user-authored calls, upgrade the old bridge once and verify
    # that step selection also works across different K in one source.
    multi = d/'mixed.msz'
    with zipfile.ZipFile(multi, 'w') as z:
        z.writestr('tap.png', helpers['png']())
        for k in (6,7,10):
            script = ['@unit 720']
            for i in range(1,k+1):
                x = 640+int((i-(k+1)*.5)*100)
                script.extend([f'note-{i}', '  tex=tap.png', '  tex2=tap.png', '  tex3=tap.png',
                               '  type=2', f'  pos={x},720', f'  pos2={x},90', '  size=100,40'])
            z.writestr(f'script-key-{k}K.mui','\n'.join(script))
    out = d/'mixed'
    convert(multi, out, '--to','v','--osu-judge6')
    versions = {json.loads(read(pack)['info.json'])['key']:read(pack) for pack in out.glob('*.msp')}
    assert set(versions)=={6,7,10}
    for key, data in versions.items():
        step = 32 if key>=7 else 12
        assert data['key-skin.lua'].count(f"collectgarbage('step',{step})".encode())==1
        assert b'CLEANUP_STEP' not in data['key-skin.lua']
    ten = versions[10]
    call = b"collectgarbage('step',12)"
    custom = b"local function authored()\n                " + call + b"\nend\n"
    ten['key-skin.lua'] = custom + ten['key-skin.lua'].replace(b"collectgarbage('step',32)", call)
    old_pack = d/'old10.msp'
    with zipfile.ZipFile(old_pack,'w') as z:
        for n,b in ten.items(): z.writestr(n,b)
    for i in range(2):
        old_pack = convert(old_pack,d/f'adjusted{i}', '--to','lncut','--osu-judge6')
        code = read(old_pack)['key-skin.lua']
        assert custom in code and code.count(call)==1 and code.count(b"collectgarbage('step',32)")==1
        if xlua: helpers['run_lua'](xlua,code.decode('utf-8-sig'))
    print('Per-key cleanup budgets, repeated upgrade and authored GC policy OK')

    # Upgrade a sloped renderer even with no thin cap guard.
    # User-edited Lua outside the renderer, including mixed newlines, is opaque.
    for thin in (False, True):
        saved = "{[1]={35,35,-.5,.5,-.2,.2,-.2,.2}}" if thin else "{}"
        lane = old("bf9855f","LanePaths").replace("GEOMETRY_PATHS",paths).replace(
            "SOURCE_PLANE","37").replace("SOURCE_WIDTH","1280").replace(
            "LN_CUT_PX","60").replace("local shortHolds={}","local shortHolds="+saved)
        behavior = old("bf9855f","NoteBehavior").replace("NOTE_BEHAVIOR",flags).replace("KEYCOUNT","4")
        src = d/f"before-{thin}.msp"
        original = b"-- custom\n-- mixed\r\n" + (lane+"\n"+behavior+"\n").encode()
        with zipfile.ZipFile(src,"w") as z:
            for n,b in assets.items(): z.writestr(n,original if n=="key-skin.lua" else b)
        changed=convert(src,d/f"after-{thin}","--to","lncut","--ln-cut","60")
        out=read(changed)["key-skin.lua"]
        assert out.startswith(b"-- custom\n-- mixed\r\n")
        assert b"DynamicScrollVisual" in out and b"deferEarlyEnd" in out
        assert paths.encode() in out and ("local shortHolds="+saved).encode() in out
        again=convert(changed,d/f"again-{thin}","--to","lncut","--ln-cut","60")
        assert read(again)["key-skin.lua"]==out
    print("2.1.10 sloped scroll, early hold, ink and idempotent upgrade OK")

    # v2.1.13 used a fixed key-up window, even with a visible tail. Upgrade
    # both the projected renderer and the standalone V extension, once only.
    for form in ('lane', 'standalone', 'native', 'edited'):
        behavior = old('9e6f9e6','NoteBehavior').replace('NOTE_BEHAVIOR',flags).replace('KEYCOUNT','4')
        if form=='lane':
            draw = old('9e6f9e6','LanePaths').replace('GEOMETRY_PATHS',paths).replace(
                'SOURCE_PLANE','37').replace('SOURCE_WIDTH','960').replace('LN_CUT_PX','60')
            body = draw+'\n'+behavior
        elif form=='native':
            body = behavior
        else:
            draw = old('9e6f9e6','LnCutStandalone').replace('LN_CUT_PX','60')
            if form=='edited': draw = draw.replace('local shortHolds={}', 'local shortHolds={} -- authored')
            body = '-- [KeyBridge-LnCut-Standalone-Begin]\ndo\n'+draw+'\nend\n-- [KeyBridge-LnCut-Standalone-End]'
        src = d/(form+'.msp')
        original = b'-- preserve\n' + (body+'\n').replace('\n','\r\n').encode()
        with zipfile.ZipFile(src,'w') as z:
            for n,b in assets.items(): z.writestr(n,original if n=='key-skin.lua' else b)
        first=convert(src,d/(form+'-out'),'--to','lncut','--ln-cut','60')
        code=read(first)['key-skin.lua']
        if form=='edited':
            assert code==original
            continue
        assert code.startswith(b'-- preserve\n')
        assert code.count(b'-- Legacy input flags belong to each lane.')==1
        assert b'e.deferred=true' in code and b'_kbOsuHoldInfo' not in code and b'vanished' not in code
        if form=='lane':
            assert paths.encode() in code and b'sourceHeight=960,720' in code
        if xlua: helpers['run_lua'](xlua,code.decode('utf-8-sig'))
        second=convert(first,d/(form+'-repeat'),'--to','lncut','--ln-cut','60')
        assert read(second)['key-skin.lua']==code,form
    print('2.1.13 release behavior, native and standalone upgrade, repeat conversion and custom script preservation OK')
