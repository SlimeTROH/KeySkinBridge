using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace KeySkin
{
    internal static partial class SmallHands
    {
        internal const int DefaultPercent=80, MinimumPercent=40;
        internal const string Begin="-- [KeyBridge-SmallHands-Begin]", End="-- [KeyBridge-SmallHands-End]";
        const string OwnScene="-- [KeyBridge-Viewport-Lifecycle]";
        const string Lifecycle="-- Ordinary Key skips the skin OnFinish binding.";
        internal static string Num(double n)=>n.ToString("0.########",CultureInfo.InvariantCulture);
        internal static string Title(string title,int? pct)
        {
            if(!pct.HasValue) return title;
            return Regex.Replace(title,@"\s*\[小手手 \d+%\]","").TrimEnd()+(pct<100?" [小手手 "+pct+"%]":"");
        }
        internal static string Remove(string lua)
        {
            int at=lua.IndexOf(Begin,StringComparison.Ordinal);
            if(at<0) return lua;
            int end=lua.IndexOf(End,at,StringComparison.Ordinal);
            if(end<0) throw new InvalidDataException("小手手脚本不完整，已保留源文件。");
            int after=end+End.Length;
            while(after<lua.Length && (lua[after]=='\n' || lua[after]=='\r')) after++;
            lua=lua.Remove(at,after-at);
            int wrap=lua.IndexOf(OwnScene,StringComparison.Ordinal);
            if(wrap>=0)
            {
                int stop=lua.IndexOf(OwnScene+"-End",wrap,StringComparison.Ordinal);
                if(stop<0) throw new InvalidDataException("小手手收尾脚本不完整。");
                lua=lua.Remove(wrap,stop+OwnScene.Length+4-wrap).TrimEnd();
            }
            lua=lua.Replace("(kbSmallAspect or w / h) * (720 / ","(w / h) * (720 / ")
                .Replace("(kbSmallAspect or w/h)*(720/","(w/h)*(720/")
                .Replace("local aspect=kbSmallAspect or u.Screen.width/","local aspect=u.Screen.width/");
            return Regex.Replace(lua,@"(?m)^local kbSmallAspect=[0-9.]+ -- KeyBridge viewport(?:\r?\n|$)","");
        }
        internal static bool ReadViewport(string lua,out int percent,out double aspect)
        {
            percent=100;aspect=0;
            if(!lua.Contains(Begin)) return false;
            var m=Regex.Match(lua,Regex.Escape(Begin)+@"\s+do\s+local scale,aspect=([0-9.]+),([0-9.]+)");
            if(!m.Success || !double.TryParse(m.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double factor)
                || !double.TryParse(m.Groups[2].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out aspect)
                || factor<.4 || factor>=1 || !(aspect>0 && aspect<=16)) throw new InvalidDataException("小手手脚本参数无效。");
            percent=(int)Math.Round(factor*100);
            return true;
        }
        internal static string Install(string lua,VMsg skin,int pct,double aspect,int keys)
        {
            lua=Remove(lua);
            if(pct>=100) return lua;
            var items=new Dictionary<string,double>(StringComparer.Ordinal);
            foreach(var m in skin.All(3))
            {
                int layer=m.M(6).I(7);
                if(layer!=1 && layer!=4) continue;
                string name=m.M(3).S(3);
                if(name.Length==0) continue;
                var img=m.M(7);
                switch((Kind)m.I(2))
                {
                    case Kind.Image: case Kind.Frames: case Kind.Fill: case Kind.Color:
                    case Kind.Video: case Kind.TouchRect: break;
                    case Kind.Judgment: img=m.M(9).All(1).FirstOrDefault(); break;
                    default:continue;
                }
                if(img!=null && img.I(17)==0 && img.N(6)>0) items[name]=img.N(6);
            }
            string body=Skin.ReadScript("SmallHands.lua").Replace("HAND_SCALE",Num(pct/100d))
                .Replace("HAND_ASPECT",Num(aspect)).Replace("HAND_WIDTHS",string.Join(",",
                    items.Select(pair=>"["+Motion.LuaText(pair.Key)+"]="+Num(pair.Value))));
            // Converted note planes use the authored aspect, independent of the device.
            if(lua.Contains("local function updateBodies()") || lua.Contains("local function resize()") || lua.Contains("local aspect=u.Screen.width/math.max(1,u.Screen.height)"))
                lua=lua.Replace("(w / h) * (720 / ","(kbSmallAspect or w / h) * (720 / ")
                .Replace("(w/h)*(720/","(kbSmallAspect or w/h)*(720/")
                .Replace("local aspect=u.Screen.width/","local aspect=kbSmallAspect or u.Screen.width/");
            if(!lua.Contains(Lifecycle))
                lua=lua.TrimEnd()+"\n"+OwnScene+"\n"+Skin.ReadScript("UnityListeners.lua")+"\n"+Skin.SceneCleanup(keys)+"\n"+OwnScene+"-End";
            return "local kbSmallAspect="+Num(aspect)+" -- KeyBridge viewport\n"+
                lua.Insert(lua.IndexOf(Lifecycle,StringComparison.Ordinal),body+"\n");
        }
    }
}
