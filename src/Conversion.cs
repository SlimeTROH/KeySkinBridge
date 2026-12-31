using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    internal enum SkinFormat { Malody4, MalodyV, OsuMania }
    internal enum ConvertTarget { Auto, MalodyV, Malody4, OsuMania, MalodyBoth, LnCutOnly }
    internal enum JudgeMode { AutoDerive, Universal, Hide300g, UniversalHide300g }

    internal static class Conversion
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static string Get(Dictionary<string,object> info,string key,string fallback)
            => info.TryGetValue(key,out var v) && !string.IsNullOrWhiteSpace(v as string) ? (string)v : fallback;
        internal sealed class Result { public readonly List<string> Files=new List<string>(); public int Failed; }
        internal static SkinFormat DetectFormat(string input)
        {
            if(Directory.Exists(input))
            {
                if(File.Exists(Path.Combine(input,"info.asm"))) return SkinFormat.MalodyV;
                if(Directory.EnumerateFiles(input,"*.mui").Any()) return SkinFormat.Malody4;
                if(File.Exists(Path.Combine(input,"skin.ini"))) return SkinFormat.OsuMania;
                // Nested V collections must use the same bounded, non-reparse-point
                // traversal as ZIP inputs. Retain the direct entry fast paths above.
                using(var folder=new Archive(input,null,true)) return DetectEntries(folder);
            }
            string name=Path.GetFileName(input);
            if(name.Equals("info.asm",StringComparison.OrdinalIgnoreCase)) return SkinFormat.MalodyV;
            if(name.Equals("skin.ini",StringComparison.OrdinalIgnoreCase)) return SkinFormat.OsuMania;
            string ext=Path.GetExtension(input);
            if(ext.Equals(".msp",StringComparison.OrdinalIgnoreCase)) return SkinFormat.MalodyV;
            if(ext.Equals(".osk",StringComparison.OrdinalIgnoreCase)) return SkinFormat.OsuMania;
            if(ext.Equals(".msz",StringComparison.OrdinalIgnoreCase)) return SkinFormat.Malody4;
            if((ext.Equals(".zip",StringComparison.OrdinalIgnoreCase) || ext.Equals(".7z",StringComparison.OrdinalIgnoreCase)) && File.Exists(input))
            {
                try
                {
                    using(var candidate=new Archive(input,null,true)) return DetectEntries(candidate);
                }
                catch(Exception) { }
            }
            return SkinFormat.Malody4;
        }
        static SkinFormat DetectEntries(Archive source)
        {
            if(source.VEntries().Length>0) return SkinFormat.MalodyV;
            if(source.Names.Any(n=>n.EndsWith(".mui",StringComparison.OrdinalIgnoreCase))) return SkinFormat.Malody4;
            if(source.Names.Any(n=>Path.GetFileName(n).Equals("skin.ini",StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(Path.GetFileName(n),@"^mania-(?:note|key)",RegexOptions.IgnoreCase))) return SkinFormat.OsuMania;
            return SkinFormat.Malody4;
        }
        internal static double Factor(SkinFormat source, ConvertTarget target, bool nativeNotes, int? thickness)
            => thickness.HasValue ? thickness.Value / 100.0 :
                (source == SkinFormat.Malody4 && target != ConvertTarget.OsuMania && !nativeNotes ? 1 : 0);

        internal static bool FromV(string input) => DetectFormat(input)==SkinFormat.MalodyV;
        public static Result Convert(string input,string output,Action<string> log,double compensation=1,double sourceAspectRatio=16d/9,string stockPath=null,bool nativeNotes=false,bool? reverse=null,JudgeMode judgeMode=JudgeMode.AutoDerive,double? lnCutPx=null,OsuSimOptions osuSim=null,int? hands=null,TopCover cover=null,TrackLayout tracks=null)
        {
            var target=reverse.HasValue?(reverse.Value?ConvertTarget.Malody4:ConvertTarget.MalodyV):ConvertTarget.Auto;
            return Convert(input,output,target,log,compensation,sourceAspectRatio,stockPath,nativeNotes,judgeMode,lnCutPx,osuSim,hands,cover,tracks);
        }
        public static Result Convert(string input,string output,ConvertTarget target,Action<string> log,double compensation=1,double sourceAspectRatio=16d/9,string stockPath=null,bool nativeNotes=false,JudgeMode judgeMode=JudgeMode.AutoDerive,double? lnCutPx=null,OsuSimOptions osuSim=null,int? hands=null,TopCover cover=null,TrackLayout tracks=null)
        {
            if(tracks!=null)
            {
                log("  直轨布局   ·   "+tracks.Label);
                var src=DetectFormat(input);
                if((src==SkinFormat.OsuMania && target==ConvertTarget.OsuMania) ||
                    (src==SkinFormat.MalodyV && target==ConvertTarget.MalodyV)) target=ConvertTarget.LnCutOnly;
                if(src==SkinFormat.Malody4 && (target==ConvertTarget.Malody4 || target==ConvertTarget.LnCutOnly))
                    return SmallHands.Legacy(input,output,log,sourceAspectRatio,hands??100,stockPath,cover:cover,keepScale:!hands.HasValue,tracks:tracks);
            }
            if(hands.HasValue || cover!=null)
            {
                if(hands<SmallHands.MinimumPercent || hands>100) throw new ArgumentOutOfRangeException(nameof(hands));
                var source=DetectFormat(input);
                if(target==ConvertTarget.OsuMania || (target==ConvertTarget.LnCutOnly && source==SkinFormat.OsuMania))
                    throw new InvalidOperationException("画面调整需要 Malody 4.x 或 V 输出。");
                if(target==ConvertTarget.MalodyV && source==SkinFormat.MalodyV) target=ConvertTarget.LnCutOnly;
                if((target==ConvertTarget.Malody4 || target==ConvertTarget.LnCutOnly) && source==SkinFormat.Malody4)
                    return SmallHands.Legacy(input,output,log,sourceAspectRatio,hands??100,stockPath,cover:cover,keepScale:!hands.HasValue);
                if(hands.HasValue) log("  小手手模式   ·   "+hands+"%   ·   "+(hands<100?"等比居中":"原尺寸"));
            }
            if(target==ConvertTarget.MalodyV && (osuSim?.HasAnyOutput==true || lnCutPx.HasValue) && DetectFormat(input)==SkinFormat.MalodyV)
                target=ConvertTarget.LnCutOnly;
            if(target==ConvertTarget.LnCutOnly)
                return LnCutAdjust.Adjust(input,output,log,lnCutPx,sourceAspectRatio,stockPath,osuSim,hands,cover,tracks);
            var format=DetectFormat(input);
            if(target==ConvertTarget.MalodyBoth && format!=SkinFormat.OsuMania)
                throw new InvalidDataException("双版本输出仅适用于 osu!mania 输入。混合队列请选择自动匹配。");
            if(target==ConvertTarget.OsuMania)
                return MalodyToOsu.Convert(input,output,log,sourceAspectRatio,compensation,stockPath,judgeMode,lnCutPx,tracks);
            if(format==SkinFormat.OsuMania)
                return OsuToMalody.Convert(input,output,target,log,compensation,sourceAspectRatio,nativeNotes,judgeMode,lnCutPx,osuSim,hands,cover,tracks);
            if(format==SkinFormat.MalodyV)
            {
                if(target==ConvertTarget.MalodyV)
                    throw new InvalidDataException("当前输入已是 Malody V 皮肤，请选择转为 Malody 4.x 或 osu!mania（或使用「同版本投机取巧 / V附加功能」模式）。");
                return ReverseSkin.ConvertPackage(input,output,log,sourceAspectRatio,compensation,lnCutPx,hands,cover,tracks);
            }
            if(target==ConvertTarget.Malody4)
                throw new InvalidDataException("当前输入已是 Malody 4.x 皮肤，请选择转为 Malody V 或 osu!mania。");
            return Convert4xToV(input,output,log,compensation,sourceAspectRatio,stockPath,nativeNotes,lnCutPx:lnCutPx,osuSim:osuSim,hands:hands,cover:cover,tracks:tracks);
        }
        internal static Result Convert4xToV(string input,string output,Action<string> log,double compensation=1,double sourceAspectRatio=16d/9,string stockPath=null,bool nativeNotes=false,string customTitle=null,string customStem=null,double? lnCutPx=null,OsuSimOptions osuSim=null,Dictionary<int,OsuAnim[]> judgeSets=null,JudgeMode judgeMode=JudgeMode.AutoDerive,int? hands=null,TopCover cover=null,TrackLayout tracks=null)
        {
            var result=new Result();
            output=Path.GetFullPath(output);
            using(var archive=new Archive(input,stockPath))
            {
                string inputName=Path.GetFileName(archive.Filename);
                var modes=archive.EntryPoints(sourceAspectRatio,message=>{
                    ++result.Failed;
                    log("  失败  "+inputName+"　"+message);
                });
                if(modes.Count==0) return result;
                if(customStem==null) log(inputName+"   ·   "+string.Join(" / ",modes.Keys.Select(k=>k+"K")));
                Directory.CreateDirectory(output);
                foreach(var entry in modes)
                {
                    string tmp=null;
                    int k=entry.Key;
                    try
                    {
                        var entryPath=SmallHands.Original(archive,entry.Value);
                        var placement=tracks??(entryPath==entry.Value?null:TrackLayout.FromLegacy(archive.Text(entry.Value)));
                        var doc=new Mui(archive,entryPath,k,sourceAspectRatio);
                        if(k==3) doc.Warn("3K 适用于 3K osu!mania 谱面。V 若未设置 3K 键盘绑定，皮肤在这局内使用 F、空格、J。");
                        var infoPath=archive.Closest("preview.json",entry.Value);
                        Dictionary<string,object> info;
                        try { info=archive.Info(infoPath); }
                        catch(Exception e) when(e is ArgumentException || e is InvalidOperationException || e is InvalidDataException || e is FormatException)
                        { info=new Dictionary<string,object>();doc.Warn("preview.json 无法读取，使用文件名和脚本作者："+e.Message); }
                        var fallbackName=Directory.Exists(archive.Filename)?inputName:Path.GetFileNameWithoutExtension(inputName);
                        var baseTitle=(!string.IsNullOrWhiteSpace(customTitle)?customTitle:Get(info,"title",fallbackName)).Trim();
                        if(baseTitle.Length>120) baseTitle=baseTitle.Substring(0,120);
                        var skin=new Skin { Keys=k,SourceWidth=doc.SourceWidth,Compensation=compensation,PreferNative=nativeNotes,Hands=hands,Title=SmallHands.Title(baseTitle+" ["+k+"K]",hands),Description=Get(info,"desc",""),
                            Creator=Get(info,"creator",Get(info,"author",doc.Creator)) };
                        string filename=!string.IsNullOrWhiteSpace(customStem)?customStem:Regex.Replace(baseTitle,@"[\x00-\x1f<>:""/\\|?*]","_").Trim(' ','.');
                        if(filename.Length>80) filename=filename.Substring(0,80).TrimEnd();
                        if(filename.Length==0) filename="Key Skin";
                        if(Regex.IsMatch(filename,@"^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.",RegexOptions.IgnoreCase)) filename="_"+filename;
                        tmp=Path.Combine(output,".keyskin-"+Guid.NewGuid().ToString("N")+".tmp");
                        using(var pictures=new Images(archive,doc))
                        {
                            var transform=placement?.Legacy(doc,pictures,k);
                            skin.TrackEdit=transform!=null;
                            new Translate(doc,pictures,skin).Run();
                            double srcCut=skin.DetectedSourceLnCut>0.5?skin.DetectedSourceLnCut:doc.DeclaredLnCutPx;
                            double effCut=lnCutPx.HasValue?Math.Max(0,Math.Min(300,lnCutPx.Value)):srcCut;
                            skin.LnCutPx=effCut;
                            if(customStem==null && srcCut>0.5)
                            {
                                if(!lnCutPx.HasValue) doc.Warn("检测到源皮肤自带投机取巧（面尾缩短约 "+srcCut.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture)+" px），已在 V 中精确保留。");
                                else doc.Warn("检测到源皮肤自带投机取巧（约 "+srcCut.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture)+" px），已按设定调整为 "+effCut.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture)+" px（未叠加）。");
                            }
                            else if(customStem==null && effCut>0.5)
                                doc.Warn("已启用投机取巧（Malody V 面尾最多缩短 "+effCut.ToString("0.#",System.Globalization.CultureInfo.InvariantCulture)+" px，短条按同轨普通音符的可见厚度显示）。");
                            if(skin.NativeNotes)
                            {
                                skin.Title+=" · V";
                                filename+=" (V)";
                            }
                            OsuAnim[] sourceGrades=null;
                            judgeSets?.TryGetValue(k,out sourceGrades);
                            var fitted=osuSim?.AutoLayout==true ? HudLayout.FromMui(doc).Fit(osuSim,placement) : osuSim;
                            var osuSimAssets=OsuSim.AttachToSkin(skin,fitted,sourceGrades,judgeMode,doc.Warn);
                            if(osuSim!=null && osuSim.HasAnyOutput)
                                doc.Warn("已启用 Malody V 实时 osu! 模拟（与原 Acc/Score 同步显示 · 自动识别 Turbo 尾判 · 已自动写入游戏内皮肤变量）。");
                            var sounds=SkinAudio.Build(doc,skin);
                            string coverPath=Get(info,"cover","");
                            var coverDir=Archive.Dir(infoPath??entry.Value);
                            var p=pictures.File(coverDir,coverPath);
                            if(p==null && coverPath!="") doc.Warn("封面不存在，改用首张皮肤图片。");
                            skin.Cover=(p??pictures.Used.FirstOrDefault())?.File??"";
                            if(cover!=null)
                            {
                                skin.Title=cover.Tag(skin.Title);
                                filename=cover.Tag(filename);
                                if(cover.Opacity>0)
                                {
                                    skin.Modules.Add(cover.Image());
                                    osuSimAssets[TopCover.File]=cover.Texture();
                                }
                            }
                            if(placement!=null) {skin.Title+=" ["+placement.Label+"]";filename+=" ["+placement.Label+"]";}
                            var layout=skin.Encode();
                            byte[] encoded=layout.ToArray();
                            string script=skin.UsesScript?skin.CreateScript():"";
                            if(placement!=null)encoded=LnCutAdjust.PlaceTracks(encoded,ref script,placement,sourceAspectRatio,k,transform);
                            // The viewport must be built last from final screen and touch widths.
                            if(hands<100)script=SmallHands.Install(script,new VMsg(encoded),hands.Value,sourceAspectRatio,k);
                            var used=pictures.Used.Where(pic=>pic.File==skin.Cover ||
                                layout.UsesImage(pic.File) || skin.UsesScriptImage(pic.File)).ToList();
                            using(var fs=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            using(var zip=new ZipArchive(fs,ZipArchiveMode.Create))
                            {
                                Write(zip,"info.asm",encoded);
                                var index=new {title=skin.Title,desc=skin.Description,cover=skin.Cover,creator=skin.Creator,
                                    version=Skin.Minimum,mode=0,key=k,feature=skin.Feature};
                                Write(zip,"info.json",Utf8.GetBytes(new JavaScriptSerializer().Serialize(index)));
                                if(skin.UsesScript) Write(zip,Skin.ScriptName,Utf8.GetBytes(script));
                                foreach(var media in sounds.Concat(doc.Videos))
                                    using(var payload=zip.CreateEntry(media.Value,CompressionLevel.NoCompression).Open())
                                        archive.CopyTo(media.Key,payload);
                                foreach(var picture in used) Write(zip,picture.File,picture.Bytes,CompressionLevel.NoCompression);
                                foreach(var extra in osuSimAssets) Write(zip,extra.Key,extra.Value,CompressionLevel.NoCompression);
                            }
                            log("  "+k+"K   ·   "+skin.Modules.Count+" 个元件，"+used.Count+" 张图片");
                        }
                        foreach(var warning in doc.Warnings) log("     · "+warning);
                        var target=Commit(tmp,output,SmallHands.Title(filename+" - "+k+"K",hands));
                        result.Files.Add(target); log("  已生成 V    "+Path.GetFileName(target));
                    }
                    catch(Exception e) when(!(e is OutOfMemoryException || e is UnauthorizedAccessException))
                    { ++result.Failed;log("  失败  "+k+"K："+e.Message); }
                    finally { if(tmp!=null && File.Exists(tmp)) File.Delete(tmp); }
                }
            }
            return result;
        }
        internal static string Commit(string source,string dir,string stem,string extension=".msp")
        {
            for(int n=1;;n++)
            {
                var candidate=Path.Combine(dir,stem+(n==1?"":" ("+n+")")+extension);
                try { File.Move(source,candidate); return candidate; }
                catch(IOException) when(File.Exists(candidate)) { }
            }
        }
        internal static void Write(ZipArchive zip,string name,byte[] data,CompressionLevel compression=CompressionLevel.Optimal)
        {
            using(var s=zip.CreateEntry(name,compression).Open()) s.Write(data,0,data.Length);
        }
        public static string DefaultOutput(string input,bool reverse=false)
            => DefaultOutput(input,reverse?ConvertTarget.Malody4:ConvertTarget.Auto);
        public static string DefaultOutput(string input,ConvertTarget target)
        {
            SkinFormat fmt;
            try { fmt=DetectFormat(input); }
            catch(Exception) { fmt=SkinFormat.Malody4; }
            return DefaultOutput(input,target,fmt);
        }
        internal static string DefaultOutput(string input,ConvertTarget target,SkinFormat fmt)
        {
            string path=Path.GetFullPath(input).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            string fname=Path.GetFileName(path);
            if(File.Exists(path) && (fname.Equals("info.asm",StringComparison.OrdinalIgnoreCase) ||
                fname.Equals("skin.ini",StringComparison.OrdinalIgnoreCase)))
                path=Path.GetDirectoryName(path);
            string folderName;
            switch(target)
            {
                case ConvertTarget.OsuMania: folderName="osu!mania 皮肤"; break;
                case ConvertTarget.Malody4: folderName="Malody 4.x 皮肤"; break;
                case ConvertTarget.MalodyV: folderName="Malody V 皮肤"; break;
                case ConvertTarget.MalodyBoth: folderName="Malody 皮肤"; break;
                case ConvertTarget.LnCutOnly: folderName="投机取巧调整皮肤"; break;
                default:
                    folderName=fmt==SkinFormat.MalodyV?"Malody 4.x 皮肤":
                        fmt==SkinFormat.OsuMania?"Malody 皮肤":"Malody V 皮肤";
                    break;
            }
            return Path.Combine(Path.GetDirectoryName(path)??Path.GetPathRoot(Path.GetFullPath(input)),folderName);
        }
    }
}
