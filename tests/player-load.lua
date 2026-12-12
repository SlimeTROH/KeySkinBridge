-- Development probe ONLY. Appended to a disposable test skin; never shipped in an MSP.
-- PACKAGE_PATHS is expanded to Lua string literals for the fixed test corpus.
do
 local previous=Update
 local paths={PACKAGE_PATHS}
 local waiting,skin,manager,nextIndex,finished,step
 local out={}
 local function log(line)
  out[#out+1]=line
  Game:WriteFile('keybridge-load-results.txt',table.concat(out,'\n'))
 end
 local function tick()
  if finished then return end
  if not manager then
   xlua.load_assembly('Assembly-CSharp')
   manager=CS.Malody.Skin.bji()
   nextIndex=1;step='import';log('BEGIN '..#paths)
  end
  if waiting then
   if not waiting.IsCompleted then return end
   local result=waiting:GetResult()
   local sprites=skin.Sprites or skin.euf
   assert(sprites and sprites.Count>0,'loaded skin has no sprites')
   log('LOAD '..paths[nextIndex]..' status='..tostring(result)..' sprites='..tostring(sprites.Count))
   skin:UnloadSkin(); waiting=nil; skin=nil; nextIndex=nextIndex+1;step='import'
  elseif paths[nextIndex] then
   step='import';skin=manager:ImportFromFile(paths[nextIndex])
   if not skin then error('ImportFromFile returned nil') end
   if not skin:LoadASM() then error('LoadASM returned nil') end
   log('IMPORT '..paths[nextIndex])
   step='load'; waiting=skin:LoadSkin():GetAwaiter()
  else log('END '..#paths);finished=true end
 end
 function Update()
  if previous then previous() end
  if finished then return end
  local ok,err=pcall(tick)
  if not ok then log('FAIL '..tostring(step)..' '..tostring(nextIndex)..' '..tostring(err));finished=true end
 end
end
