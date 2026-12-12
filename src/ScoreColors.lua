-- Set initial UI colors before motion captures them. SetColor also covers new digits.
do
    local prevInit,prevRetry=Init,OnRetry
    local colors={MODULE_COLORS}
    local function apply()
        for _,c in ipairs(colors) do
            local m=Module:Find(c[1])
            if m then m:SetColor(c[2],c[3],c[4]) end
        end
    end
    function Init() if prevInit then prevInit() end;apply() end
    function OnRetry() if prevRetry then prevRetry() end;apply() end
end
