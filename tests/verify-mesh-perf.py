"""Compare legacy tile geometry and post-warmup Lua heap growth without launching a game.
Usage: python tests/verify-mesh-perf.py PATH_TO_xlua.dll [a5efdf5]
"""
import argparse
from pathlib import Path
import runpy
import subprocess

root = Path(__file__).resolve().parents[1]
cli = argparse.ArgumentParser(description=__doc__)
cli.add_argument("dll", type=Path)
cli.add_argument("baseline", nargs="?", default="a5efdf5")
args = cli.parse_args()
run = runpy.run_path(str(root / "tests/verify-runtime.py"))["run_lua"]
dll = args.dll.resolve()


def source(name):
    return (root / "src" / (name + ".lua")).read_text(encoding="utf-8")


def geometry(text):
    marker = "local function clipStripY" if "local function clipStripY" in text else "local function vertex(buf"
    return text[text.index(marker):text.index("legacyLaneBody=function(")]


harness = (root / "tests/verify-hold-quads.lua").read_text(encoding="utf-8")
hooks = harness + "\n" + source("UnityListeners") + "\n"
quad = source("HoldQuads").replace("KEYCOUNT", "4").replace(
    "STRETCHED_HOLDS", ",".join(f"[{k+1}]={{{k%3},1,1,1}}" for k in range(4))
)
run(dll, hooks + quad + "\nverifyHoldQuads()")
run(dll, hooks + source("ProjectedCaps") + "\nverifyProjectedCaps()")
tiles = source("HoldTiles").replace("KEYCOUNT","4").replace("SOURCE_WIDTH","1280").replace(
    "STRAIGHT","true").replace("LANES","").replace("HOLD_SLICES","").replace(
    "LEGACY_HOLD_BODIES","[1]={3,120,128,30,30}")
run(dll, hooks + tiles + "\nverifyStripReuse(legacyLaneBody)")
print("Hold body and projected cap texture, visibility, reuse and cleanup OK")

old = geometry(subprocess.check_output(
    ["git", "show", "--end-of-options", args.baseline + ":src/HoldTiles.lua"], cwd=root
).decode("utf-8"))
new = geometry(source("HoldTiles"))
run(dll, 'local old,new,buffer\ndo\n' + old + '\nold=buildStrips\nend\ndo\n' + new +
    '\nnew=buildStrips;buffer=scratch\nend\n' + r'''
local function project(x,y) return x+(y/10),y-.5 end
local function same(a,b)
 assert(#a==#b)
 for i=1,#a do
 for j=1,4 do
 for k=1,5 do
 assert(math.abs(a[i][j][k]-b[i][j][k])<1e-7)
 end end end
end
local a,b={30,0,50,22},{90,1,42,27,56}
local band={-20,515}
local n=0
for m=1,4 do
 for i=1,350 do
 local rule={m,60,128,16,35,i%2==0,i%3==0}
 a[2]=i%46-30
 b[2]=i*2-100
 b[5]=i%95
 local one=old(rule,a,b,project,2,band)
 local two=new(rule,a,b,project,2,band,buffer)
 same(one,two)
 n=n+1
 end
end
print('legacy/reference equality',n)
local rule={3,120,128,30,30}
a[2]=78 b[2]=706
local before
for _,fn in ipairs({old,new}) do
 for i=1,32 do fn(rule,a,b,project,1,band,buffer) end
 collectgarbage('collect')
 collectgarbage('stop')
 local pre=collectgarbage('count')
 local t=os.clock()
 for i=1,1000 do
   b[5]=(i%33)*2
   fn(rule,a,b,project,1,band,buffer)
 end
 local delta=collectgarbage('count')-pre
 print('1000 x type3 clipped',fn==old and 'before' or 'after',delta,'KiB',os.clock()-t,'s')
 if fn==old then before=delta else assert(delta<before*.05,'unexpected allocation in pooled strip loop') end
 collectgarbage('restart')
end
''')
