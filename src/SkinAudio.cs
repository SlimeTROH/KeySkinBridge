using System;
using System.Collections.Generic;
using System.IO;

namespace KeySkin
{
    internal static class SkinAudio
    {
        public static Dictionary<string,string> Build(Mui doc,Skin skin)
        {
            // 4.3.7 ModeLayerKeyUIS::0x5ad390 selects the chart sample first,
            // then best/cool/good. A native V Judge trigger cannot make that distinction.
            var levels=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase) {
                {"best",1},{"cool",2},{"good",3}
            };
            var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var item in doc.Sounds)
            {
                if(!levels.TryGetValue(item.Key,out var level))
                { doc.Warn("@"+item.Key+" 没有对应的普通 Key 判定音事件。"); continue; }
                if(!files.TryGetValue(item.Value,out var file))
                {
                    file="judge-audio-"+(files.Count+1)+Path.GetExtension(item.Value).ToLowerInvariant();
                    files.Add(item.Value,file);
                }
                string name="kb.audio."+item.Key;
                skin.AudioGrades.Add("["+level+"]='"+name+"'");
                skin.Modules.Add(new Module { Name=name, Kind=(Kind)5006,Slot=13,
                    Content=new Pb().Str(1,file).Int(3,100).Int(4,1) });
            }
            skin.AudioHoldEnd=doc.SoundEnd;
            if(doc.SoundEnd)
            {
                // 0x511140 maps indices 41+ to hit-1, ...; 0x5aa150..0x5aa238
                // retains a lane object only for exactly three contiguous frame groups.
                // The 0x5ac9a3 null check guards the soundend call as well as its image.
                for(int lane=1;lane<=skin.Keys;lane++)
                    if(doc.Parts.TryGetValue("hit-"+lane,out var hit) && hit.Props.ContainsKey("frame")
                       && hit.Props.ContainsKey("frame2") && hit.Props.ContainsKey("frame3") && !hit.Props.ContainsKey("frame4"))
                        skin.AudioHoldLanes.Add("["+lane+"]=true");
                doc.Warn("@apply soundend：按旧版仅在有三组打击动画的轨道重播皮肤尾音；谱面采样及玩家全局敲击音由 V 播放。");
            }
            return files;
        }
    }
}
