using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using KeySkin;

// Behavioral checks exercise the public reader pipeline on a real zip, without relying on V's encoder.
class LegacyReaderCheck
{
    static void Write(ZipArchive z,string name,string text)
    {
        using(var w=new StreamWriter(z.CreateEntry(name).Open(),new UTF8Encoding(false))) w.Write(text.Replace("\n","\r"));
    }
    static void Check(bool value,string test) { if(!value) throw new Exception(test); }
    static void Eq(double a,double b,string test) { Check(Math.Abs(a-b)<.00001,test+": "+a+" vs "+b); }
    static int Main(string[] args)
    {
        string file=Path.GetTempFileName();
        try {
            using(var s=File.Open(file,FileMode.Create))
            using(var z=new ZipArchive(s,ZipArchiveMode.Create))
            {
                Write(z,"skin/script-key-4K.mui",@"@unit 360
@define n 30
_original
    pos={n},50%
_oldref
    pos=_original 1px,2x
@define n 70
_original
    pos={n},1
_temp
    pos=70,71
@del _temp
_node-[1-3]
    opacity=30.5$2.5
    zindex=5$-1
_parent
    size=200px,100px
    pos=400px,300px
    anchor=4
_child
    parent=_parent
    pos=50%,100%
+ui
_template
    pos=4,4
@if >1.6
_wide
    pos=0,0
@endif
@if ios
@if windows
_hidden
  pos=1,2
@endif
_visible
  pos=2,1
@endif
@include phonex absent.mui
@includex <1.6 branches/narrow.mui
@includex branches/wide.mui
_unreachable
    pos=1,2");
                Write(z,"skin/branches/narrow.mui","@best key.ogg\n@apply soundend\n_narrow\n    pos=100%,100%");
                Write(z,"skin/branches/wide.mui","_fallback\n    pos=100%,100%");
                Write(z,"skin/branches/key.ogg","");
            }
            using(var a=new Archive(file)) {
                var n=new Mui(a,a.EntryPoints(1.6)[4],4,1.6);
                Check(!n.Parts.ContainsKey("_temp")&&!n.Parts.ContainsKey("_unreachable")&&!n.Parts.ContainsKey("_wide"),"deletion, early return, equality");
                Eq(n.Number(n.Parts["_node-3"],"zindex",0),3,"group z-order");
                Eq(n.Number(n.Parts["_node-3"],"opacity",0),34.5,"group truncation");
                Check(n.Parts.ContainsKey("_visible")&&!n.Parts.ContainsKey("_hidden"),"native non-nested skip");
                Check(n.SoundEnd && n.Sounds["best"]=="skin/branches/key.ogg" && n.Parts.ContainsKey("_narrow"),"selected relative include + sound");
                Eq(n.Coord(n.Parts["_oldref"],"pos",true),61*1280.0/1152,"reference/definition snapshot, aspect, pixels");
                Eq(n.Coord(n.Parts["_original"],"pos",true),140*1280.0/1152,"redefinition");
                Eq(n.Coord(n.Parts["_oldref"],"pos",false),362,"reference Y");
                Eq(n.Coord(n.Parts["_child"],"pos",false),350,"parent extent/anchor");
                Eq(n.Coord(n.Parts["_child"],"pos",true),400*1280.0/1152,"parent extent/anchor on X");
                Check(n.Parts["_template"].GroupName=="ui" && !n.Parts["_template"].DefaultDecoration &&
                    n.Parts["_child"].DefaultDecoration && !n.Parts.ContainsKey("+ui"),"template and default decoration groups");
                Check(n.Warnings.Count==0,string.Join("; ",n.Warnings));
                var w=new Mui(a,a.EntryPoints()[4],4);
                Check(w.Parts.ContainsKey("_fallback") && w.Parts.ContainsKey("_wide") && !w.Parts.ContainsKey("_narrow")&&!w.Parts.ContainsKey("_unreachable"),"wide branch");
            }
        } finally { File.Delete(file); }
        int count=0;
        foreach(string path in args)
        using(var a=new Archive(path)) {
            foreach(double ratio in new[]{4.0/3,16.0/10,16.0/9}) foreach(var e in a.EntryPoints(ratio))
            {
                var d=new Mui(a,e.Value,e.Key,ratio);
                Check(d.Parts.Count>0,path);
                foreach(var part in d.Parts.Values) foreach(var key in part.Props.Keys.Where(k=>k.StartsWith("pos")||k.StartsWith("size")))
                foreach(bool x in new[]{false,true}) Check(!double.IsNaN(d.Coord(part,key,x)),path);
                foreach(var g in d.Warnings.Where(x=>x.Contains("无法换算")||x.Contains("未识别条件"))) Console.WriteLine(path+" "+e.Key+" "+g);
                count++;
            }
        }
        Console.WriteLine("Reader behavior OK. Parsed "+count+" corpus variants."); return 0;
    }
}
