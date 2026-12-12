-- Append only to a disposable geometry fixture. Exercises V's native RayCast,
-- after LateUpdate has had an opportunity to refresh the touch matrices.
do
    local prev=Update
    local count,finished=0,false
    function Update()
        if prev then prev() end
        count=count+1
        if count<30 or finished then return end
        finished=true
        local out={}
        local ok,err=pcall(function()
            xlua.load_assembly('Assembly-CSharp')
            local play,u=CS.Malody.Play,CS.UnityEngine
            for lane=1,4 do
                local m=Module:Find('touch-'..lane)
                local tr=m.transform:Find('KeyBridge Touch '..lane)
                assert(tr,'missing shaped area '..lane)
                local rect=m.gameObject:GetComponent(typeof(play.TouchAreaUIRect))
                local area=tr.gameObject:GetComponent(typeof(play.TouchAreaBase))
                local circ=tr.gameObject:GetComponent(typeof(play.TouchAreaCircle))
                assert(area.enabled and not rect.enabled,'original rect still active')
                local function hit(x,y)
                    local pos=tr:TransformPoint(u.Vector3(x,y,0))
                    local ray=u.Ray(u.Vector3(pos.x,pos.y,pos.z-2),u.Vector3.forward)
                    return area:RayCast(ray,false,true)
                end
                local inside,outside
                if circ then
                    inside,outside=hit(0,0),hit(.49,.49)
                else
                    inside,outside=hit(.25,.25),hit(.9,.9)
                end
                local key=area.KeyIndex or area.behu
                out[#out+1]=string.format('lane=%d key=%s inside=%s outside=%s',lane,tostring(key),tostring(inside),tostring(outside))
                assert(key==lane-1 and inside and not outside,'native hit mismatch')
            end
        end)
        out[#out+1]=ok and 'PASS' or ('FAIL '..tostring(err))
        Game:WriteFile('touch-player.txt',table.concat(out,'\n'))
    end
end
