-- Test-only probe. Aggregate numbers during gameplay. Flush once on exit.
local KB = {n=0, over4=0, over8=0, over16=0, over32=0, max=0, slots=0, gcsteps=0, maxlua=0,
    prev=0, hits=0, cnt=0, totals={}, peaks={}, rows={},cur={},
    tags={'pre1','pre2','post1','pool','before','score','anim','update','hit','step','grade','prevhit','input','bar'}}
function KB.t()
    if not KB.clock then
        xlua.load_assembly('UnityEngine.CoreModule')
        KB.clock=CS.UnityEngine.Time
    end
    return KB.clock.realtimeSinceStartupAsDouble*1000
end
function KB.add(i,t)
    local v=KB.t()-t
    KB.cur[i]=KB.cur[i]+v
    KB.totals[i]=KB.totals[i]+v
    if v>KB.peaks[i] then KB.peaks[i]=v end
end
for i=1,#KB.tags do KB.cur[i]=0; KB.totals[i]=0; KB.peaks[i]=0 end
local function kbFinish()
    if KB.n<1 then return end
    Game:Log(string.format('KBPROF TAG summary n=%d max=%.2f >4=%d >8=%d >16=%d >32=%d gc=%d hits=%d grades=%d luaMax=%.0fKiB',
        KB.n,KB.max,KB.over4,KB.over8,KB.over16,KB.over32,KB.gcsteps,KB.hits,KB.cnt,KB.maxlua))
    for i=1,#KB.tags do
        Game:Log(string.format('KBPROF TAG %s avg=%.5f max=%.3f',KB.tags[i],KB.totals[i]/KB.n,KB.peaks[i]))
    end
    for i=1,KB.slots do Game:Log('KBPROF TAG '..KB.rows[i]) end
end
function KB.begin()
    local t=KB.t()
    local dt=t-KB.prev
    local heap=collectgarbage('count')
    local gc=CS.System.GC.CollectionCount(0)
    local now=Game:Time()
    if KB.prev>0 and now>2000 then
        KB.n=KB.n+1
        if dt>KB.max then KB.max=dt end
        if heap>KB.maxlua then KB.maxlua=heap end
        if gc~=KB.gc then KB.gcsteps=KB.gcsteps+1 end
        if dt>4 then KB.over4=KB.over4+1 end
        if dt>8 then KB.over8=KB.over8+1 end
        if dt>16 then KB.over16=KB.over16+1 end
        if dt>32 then KB.over32=KB.over32+1 end
        if dt>=6 and KB.slots<96 then
            KB.slots=KB.slots+1
            local c=KB.cur
            KB.rows[KB.slots]=string.format('slow t=%d f=%d dt=%.2f gc=%d lua=%.1f d=%.1f hit=%d grade=%d pre=%.2f/%.2f post=%.2f pool=%.2f before=%.2f score=%.2f anim=%.2f update=%.2f hitms=%.2f step=%.2f gradeMs=%.2f prevhit=%.2f input=%.2f bar=%.2f',
                now,KB.n,dt,gc-KB.gc,heap,heap-KB.heap,KB.hits-KB.ph,KB.cnt-KB.pc,c[1],c[2],c[3],c[4],c[5],c[6],c[7],c[8],c[9],c[10],c[11],c[12],c[13],c[14])
        end
    else
        for i=1,#KB.tags do KB.totals[i]=0; KB.peaks[i]=0 end
    end
    KB.prev=t;KB.gc=gc;KB.heap=heap;KB.ph=KB.hits;KB.pc=KB.cnt
    for i=1,#KB.tags do KB.cur[i]=0 end
end
