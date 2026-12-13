using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace KeySkin
{
    // Screen fractions, measured from the bottom-left. Image data is frozen on the
    // worker thread. No archive handles, Lua VM or GDI objects cross into the UI.
    internal sealed class PreviewLane
    {
        public double X, Y = .14, W, H = .054, TopX, TopY = 1, TopW, TopH = .054;
        public BitmapSource Tap, Head, Body, Tail, Key;
        public bool Tiled;
        public double? Cut;

        public void Project(LegacyCamera camera,double x,double y,double w,double h,
                            double farX,double farY,double farW,double farH)
        {
            if (!camera.InDepthRange(y)) return;
            X = camera.X(x,y)/Mui.Width;
            Y = camera.Y(y)/Mui.Height;
            W = w*camera.Magnification(y)/Mui.Width;
            H = camera.SpriteHeight(y,h,.5)/Mui.Height;
            if (!camera.InDepthRange(farY)) farY = camera.UnprojectY(720);
            TopX = camera.X(farX,farY)/Mui.Width;
            TopY = camera.Y(farY)/Mui.Height;
            TopW = farW*camera.Magnification(farY)/Mui.Width;
            TopH = camera.SpriteHeight(farY,farH,.5)/Mui.Height;
        }
    }

    internal sealed class PreviewData
    {
        public string Title;
        public readonly PreviewLane[] Lanes;
        public int[] Modes;
        public int Keys => Lanes.Length;
        public double DetectedCut;
        public OsuSimOptions Saved;
        public JudgeMode GradeMode;
        public double GradeX = 0.5, GradeY = 0.45, GradeWidth, GradeHeight;
        public OsuAnim[] SourceGrades;
        public bool Demo;
        public readonly List<double[]> OriginalHud = new List<double[]>();
        readonly Dictionary<string,BitmapSource> sprites = new Dictionary<string,BitmapSource>(StringComparer.OrdinalIgnoreCase);
        internal BitmapSource Cached(string file) => sprites.TryGetValue(file,out var image) ? image : null;
        public PreviewData(int keys)
        {
            if (keys < 1 || keys > 18) throw new InvalidDataException("不支持此键数的预览。");
            double pitch = Math.Min(.105,.82/keys);
            Lanes = Enumerable.Range(0,keys).Select(i => new PreviewLane {
                X = .5 + (i-(keys-1)*.5)*pitch, TopX = .5 + (i-(keys-1)*.5)*pitch, W = pitch, TopW = pitch
            }).ToArray();
            Modes = new[]{keys};
        }

        internal BitmapSource Image(byte[] bytes, string key = null)
        {
            if (bytes == null || bytes.Length == 0) return null;
            if (key != null && sprites.TryGetValue(key,out var image)) return image;
            using(var input = new MemoryStream(bytes,false))
            {
                var decoder = BitmapDecoder.Create(input,BitmapCreateOptions.DelayCreation,BitmapCacheOption.None);
                var first = decoder.Frames[0];
                int w = first.PixelWidth, h = first.PixelHeight;
                if (w < 1 || h < 1 || (long)w*h > 48000000) throw new InvalidDataException("预览素材尺寸超限。");
                input.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = input;
                double scale = Math.Min(1,Math.Min(768d/w,1536d/h));
                bitmap.DecodePixelWidth = Math.Max(1,(int)(w*scale));
                bitmap.DecodePixelHeight = Math.Max(1,(int)(h*scale));
                bitmap.EndInit();
                bitmap.Freeze();
                if (key != null) sprites[key] = bitmap;
                return bitmap;
            }
        }

        public static PreviewData Load(Job job, double aspect, string stock, int pick = 0, JudgeMode gradeMode = JudgeMode.AutoDerive)
        {
            if (job == null)
                return new PreviewData(pick > 0 ? pick : 4) { Title = "示例皮肤", Modes = new[]{4,5,6,7,8,9,10}, Demo = true };
            using (var ar = new Archive(job.Path,job.Format == SkinFormat.Malody4 ? stock : null,job.Format != SkinFormat.Malody4))
            {
                PreviewData result;
                int Choose(IEnumerable<int> modes)
                {
                    var values = modes.ToArray();
                    if (values.Length == 0) throw new InvalidDataException("找不到 Key 模式的入口。");
                    return values.Contains(pick) ? pick : values.Contains(4) ? 4 : values.First();
                }
                if (job.Format == SkinFormat.Malody4)
                {
                    var modes = ar.EntryPoints(aspect,_ => {});
                    int k = Choose(modes.Keys);
                    var doc = new Mui(ar,modes[k],k,aspect);
                    result = new PreviewData(k) { Modes = modes.Keys.ToArray(), DetectedCut = doc.DeclaredLnCutPx };
                    using (var images = new Images(ar,doc)) result.ReadLegacy(doc,images);
                }
                else if (job.Format == SkinFormat.MalodyV)
                {
                    var entries = Job.VEntries(ar);
                    if (entries.Length == 0) throw new InvalidDataException("找不到 info.asm。");
                    int wanted = job.Keys.Length == 0 ? 4 : Choose(job.Keys);
                    var first = entries.Length == 1 ? entries[0] : entries.FirstOrDefault(n =>
                        new VMsg(ar.Read(n,16<<20)).M(1).M(7).I(4) == wanted);
                    result = ReverseSkin.ReadPreview(ar,first ?? entries[0],aspect);
                    if (job.Keys.Length > 1) result.Modes = job.Keys;
                }
                else
                {
                    var osu = new OsuSkin(ar,job.Name);
                    int k = Choose(osu.Mania.Keys);
                    result = new PreviewData(k) { Modes = osu.Mania.Keys.ToArray() };
                    result.ReadMania(osu,osu.Mania[k],aspect);
                    // Use the already-open archive and its decoded sprite cache.
                    // Optional grade art must not prevent a note preview.
                    try
                    {
                        var section = osu.Mania[k];
                        result.GradeMode = gradeMode;
                        result.GradeY = OsuToMalody.GradeY(section) / 720;
                        result.SourceGrades = OsuSim.JudgeSet(osu,section,gradeMode);
                    }
                    catch (InvalidDataException) { }
                }
                if (!result.Lanes.Any(l => l.Tap != null || l.Head != null || l.Body != null))
                    throw new InvalidDataException("没有可显示的音符贴图。需要内置资源的皮肤请在高级设置中指定 skin.dll。");
                result.Title = job.Name;
                return result;
            }
        }

        void ReadLegacy(Mui doc, Images images)
        {
            var camera = new LegacyCamera(doc.ThreeD ? doc.Angle : 0);
            BitmapSource Pic(Part part,string slot)
            {
                var image = images.Texture(part,slot);
                return image == null ? null : Image(image.Bytes,image.File);
            }
            for (int i=0; i<Keys; i++)
            {
                var lane = Lanes[i];
                if (!doc.Parts.TryGetValue("note-" + (i+1),out var p)) continue;
                double x = doc.Coord(p,"pos2",true,lane.X*1280), y = doc.Coord(p,"pos2",false,100);
                double w = doc.Coord(p,"size2",true,doc.Coord(p,"size",true,lane.W*1280));
                double h = doc.Coord(p,"size2",false,doc.Coord(p,"size",false,40));
                lane.Project(camera,x,y,w,h,doc.Coord(p,"pos",true,x),doc.Coord(p,"pos",false,720),
                    doc.Coord(p,"size",true,w),doc.Coord(p,"size",false,h));
                lane.Tap = Pic(p,"tex");
                lane.Head = Pic(p,"tex5") ?? lane.Tap;
                lane.Body = Pic(p,"tex2");
                lane.Tail = Pic(p,"tex3");
                lane.Tiled = doc.Number(p,"type",1) >= 3;
                if (doc.Parts.TryGetValue("key-" + (i+1),out var key)) lane.Key = Pic(key,"tex");
            }
            foreach (string name in new[]{"score-score","score-acc"})
                if (doc.Parts.TryGetValue(name,out var node))
                    OriginalHud.Add(new[]{doc.Coord(node,"pos",true)/Mui.Width,doc.Coord(node,"pos",false)/Mui.Height});
        }

        void ReadMania(OsuSkin osu, OsuManiaSection m, double aspect)
        {
            double width = 720*aspect;
            var layout = OsuToMalody.Layout(osu,m,width);
            bool animated = false;
            for (int i=0; i<Keys; i++)
            {
                var note = OsuToMalody.LoadNote(osu,m,layout,i,ref animated);
                var lane = Lanes[i];
                lane.X = lane.TopX = layout.Centers[i]/width;
                lane.W = lane.TopW = layout.Widths[i]/width;
                lane.H = lane.TopH = note.Height/720;
                lane.Y = (layout.Hit + note.Height*(m.UpsideDown ? -.5 : .5))/720;
                lane.TopY = m.UpsideDown ? 0 : 1;
                lane.Tap = Image(note.Tap);
                lane.Body = Image(note.Body);
                lane.Head = Image(note.Head);
                lane.Tail = Image(note.Tail);
                lane.Tiled = note.Tiled;
                lane.Cut = note.SourceCut;
                DetectedCut = Math.Max(DetectedCut,note.SourceCut);
                var key = osu.ResolveAnimation(m.GetImage("KeyImage"+i),"mania-key"+m.FallbackSymbol(i),allowAnim:false).First;
                if (key != null) lane.Key = Image(key.PngBytes);
            }
        }
    }

    internal sealed partial class ReverseSkin
    {
        public static PreviewData ReadPreview(Archive ar,string entry,double aspect)
        {
            var parsed = new VMsg(ar.Read(entry,16<<20));
            var skin = new ReverseSkin(ar,entry,aspect,0,for4xRuntime:false,parsed:parsed);
            var data = new PreviewData(skin.Keys) { DetectedCut = skin.SourceLnCutPx };
            var saved = new OsuSimOptions();
            if (OsuSim.TryReadFromVAsm(parsed,saved,out double cut))
            {
                data.Saved = saved;
                data.SourceGrades = OsuSim.SavedGrades(ar,Archive.Dir(entry),parsed);
            }
            var judges = parsed.All(3).Where(m => m.I(1) == (int)Usage.Judge).ToArray();
            if (judges.Length == 1)
            {
                data.GradeX = judges[0].M(6).N(4)/100;
                data.GradeY = judges[0].M(6).N(5)/100;
            }
            if (cut >= 0) data.DetectedCut = cut;
            skin.FillPreview(data);
            return data;
        }

        void FillPreview(PreviewData preview)
        {
            var notes = Modules.Where(m => m.I(1)==1).ToArray();
            var paths = NoteList(NoteLiteral("paths")).Take(Keys).ToArray();
            string tiles = NoteLiteral("tiledLanes"), bodies = NoteLiteral("legacyBodies");
            if (tiles.Length == 0) tiles = NoteLiteral("lanes",s => s.Contains("=true") && !s.Contains("tap="));
            var cam = new LegacyCamera(ThreeD ? Angle : 0);
            BitmapSource Pic(VMsg image)
            {
                string file = ImagePath(image);
                if (string.IsNullOrEmpty(file)) return null;
                return preview.Cached(file) ?? preview.Image(ReadSource(file),file);
            }
            for (int i=0; i<Keys; i++)
            {
                var lane = preview.Lanes[i];
                int n = i + 1;
                var tap = NoteImages(SelectNote(notes,n,false)).FirstOrDefault();
                var hold = NoteImages(SelectNote(notes,n,true));
                lane.Tap = Pic(tap);
                lane.Head = Pic(hold.FirstOrDefault()) ?? lane.Tap;
                lane.Body = Pic(hold.ElementAtOrDefault(1));
                lane.Tail = Pic(hold.ElementAtOrDefault(2));
                var body = NoteNumbers(NoteRow(bodies,n),5);
                lane.Tiled = NoteRow(tiles,n) == "true" || body != null && body[0] >= 3;
                var p = i < paths.Length ? NoteNumbers(paths[i],10) : null;
                if (p != null)
                    lane.Project(cam,p[0]*1280,p[1]*720,p[4]*1280,p[5]*720,p[2]*1280,p[3]*720,p[6]*1280,p[7]*720);
                else
                {
                    double offset = n-(Keys+1)*.5;
                    lane.W = NoteTrackWidth(JudgeY)/Width;
                    lane.TopW = NoteTrackWidth(720)/Width;
                    lane.Y = JudgeY/720;
                    lane.X = .5+offset*lane.W;
                    lane.TopX = .5+offset*lane.TopW;
                    double mult = NoteMultiplier(tap ?? hold.FirstOrDefault());
                    lane.H = cam.SpriteHeight(cam.UnprojectY(JudgeY),NotePlaneHeight(JudgeY,mult),.5)/720;
                    lane.TopH = cam.SpriteHeight(cam.UnprojectY(720),NotePlaneHeight(720,mult),.5)/720;
                }
            }
            foreach(var m in Modules.Where(x => x.I(2) == 5003 || x.I(2) == 5001))
            {
                string key = HudScoreName(m);
                if (key != "score" && key != "acc") continue;
                var box = Box(m);
                preview.OriginalHud.Add(new[]{box[0]/Width,box[1]/720});
            }
        }
    }
}
