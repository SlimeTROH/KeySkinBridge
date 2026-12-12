-- Optional probe for tests/geometry-fixture.py, appended to its disposable skin only.
do
 local run=Update
 local recorded={}
 function Update()
  run()
  if #recorded>=24 then return end
  local u=CS.UnityEngine
  local cam=u.GameObject.Find('RootPlay/Camera'):GetComponent(typeof(u.Camera))
  local root=u.GameObject.Find('RootPlay/Track 3D/Track Scale/Track Rect/Track Anchor/Track/Content/Notes').transform
  for i=0,root.childCount-1 do
   local n=root:GetChild(i)
   if n.gameObject.activeInHierarchy then
    local h=n:Find('Head')
    local view=cam:WorldToViewportPoint(h.position)
    local widget=u.Object.FindObjectOfType(typeof(CS.Malody.Scene.Play.Widget.WidgetKeyTrack3D))
    local t=n.offsetMin.y/widget:GetNoteDistanceFromDeltaY(632.5,true)
    if t>0 and t<0.98 then
     local l=math.floor(n.anchorMin.x*4+.5)+1
     local ex,ey=({.1,.35,.65,.9})[l],({.4,.15,.15,.4})[l]
     ex,ey=ex+(.5-ex)*t,ey+(.8-ey)*t
     recorded[#recorded+1]=string.format('%d %f %f %f %f %f',l,t,view.x,view.y,ex,ey)
     Game:WriteFile('geometry-player.txt',table.concat(recorded,'\n'))
     break
    end
   end
  end
 end
end
