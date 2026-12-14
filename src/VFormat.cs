using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace KeySkin
{
    // Only the published SkinFile fields emitted by this converter are needed.
    internal sealed class Pb
    {
        readonly MemoryStream bytes = new MemoryStream();
        HashSet<string> images;
        void UseImage(string file)
        {
            if(file==null) return;
            if(images==null) images=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            images.Add(file);
        }
        public bool UsesImage(string file) => images!=null && images.Contains(file);
        void Var(ulong n)
        {
            while(n>=128) { bytes.WriteByte((byte)((n&127)|128)); n>>=7; }
            bytes.WriteByte((byte)n);
        }
        public Pb Int(int field,int n)
        {
            if(n!=0) { Var((uint)field<<3); Var(unchecked((ulong)(long)n)); } return this;
        }
        public Pb Real(int field,double value)
        {
            if(value!=0)
            {
                if(double.IsNaN(value)||double.IsInfinity(value)) throw new InvalidDataException("无效的布局数值。");
                Var(((uint)field<<3)|5u); var b=BitConverter.GetBytes((float)value); bytes.Write(b,0,4);
            }
            return this;
        }
        public Pb Data(int field,byte[] b)
        { Var(((uint)field<<3)|2u); Var((ulong)b.Length); bytes.Write(b,0,b.Length); return this; }
        public Pb Str(int field,string text)
        { if(!string.IsNullOrEmpty(text)) Data(field,Encoding.UTF8.GetBytes(text)); return this; }
        public Pb Image(int field,Picture picture)
        {
            UseImage(picture?.File);
            return Str(field,picture?.File);
        }
        public Pb UseFrames(Series series,int start,int count)
        {
            foreach(var frame in series.Items.Skip(start-series.Start).Take(count)) UseImage(frame.File);
            return this;
        }
        public Pb Msg(int field,Pb child)
        {
            if(child.images!=null)
                foreach(string image in child.images) UseImage(image);
            Var(((uint)field<<3)|2u);
            Var((ulong)child.bytes.Length);
            child.bytes.WriteTo(bytes);
            return this;
        }
        public byte[] ToArray() => bytes.ToArray();
    }
    internal sealed class Visual
    {
        public Picture Picture;
        public Series Series;
        public double W,H;
        public double ExactFps;
        public int Start,Count,Fps=24;
        public bool HideOnStop,Repeat,FlipX,FlipY;
        public int Blend;
        public bool RetainLastFrame=>Series?.Playback==FramePlayback.HoldLast;
        public Pb Write()
        {
            var p=new Pb().Image(1,Picture).Real(6,W).Real(7,H)
                .Int(8,FlipX?1:0).Int(9,FlipY?1:0).Int(19,Blend==1 || Blend==2?1:0);
            // V enables looping when Repeat (field 5) is 1. A one-shot uses the default 0.
            if(Series!=null) p.Int(3,Count).Int(4,Fps).Int(5,Repeat?1:0)
                .Str(11,Series.Prefix).Int(12,Start).Int(16,HideOnStop?1:0).UseFrames(Series,Start,Count);
            return p;
        }
    }
    internal enum Usage { Note=1, Pause=2, Skip=3, HP=4, Progress=5, Cover=6, Judge=7, Bar=9, Touch=10, ScriptVar=98, Custom=99 }
    internal enum Kind { Hold=6, Tap=7, TouchRect=4500, Bar=4600, VarString=4701, VarBool=4702, Judgment=4800, Fill=4900, Image=5000, Text=5001, Frames=5002, Number=5003, Color=5004, Video=5005 }
    internal enum Layer { Background=1, TrackBelow=2, TrackAbove=3, Foreground=4 }
    internal sealed class Module
    {
        public Usage Usage=Usage.Custom;
        public Kind Kind;
        public string Name;
        public Part Source;
        public int PaintRank;
        public int Lane, Trigger, TriggerValue, Pivot=4, Rotate, Alpha=100, Z;
        public Layer Layer=Layer.Foreground;
        public double X,Y;
        public bool RuntimeSkew;
        public bool RuntimeProjection;
        public bool ScreenBlend;
        public double LegacyScaleRatio=1;
        public double ShearOffsetX,ShearOffsetY;
        public double InitialShearX,InitialShearY;
        public Pb Content;
        public int Slot=7;
        public readonly List<Pb> Animations=new List<Pb>();
        public void TranslatePixels(double x,double y,double sourceWidth)
        {
            double angle=Rotate*Math.PI/180,cos=Math.Cos(angle),sin=Math.Sin(angle);
            X+=(cos*x-sin*y)*100/sourceWidth;
            Y+=(sin*x+cos*y)*100/Mui.Height;
        }
        public Pb Write(int order,int id,string creator)
        {
            var meta=new Pb().Str(1,creator).Str(3,Name).Int(4,Skin.Client).Int(5,id);
            var p=new Pb().Int(2,Pivot).Int(3,Rotate).Real(4,X).Real(5,Y).Int(6,Alpha).Int(7,(int)Layer).Int(8,order);
            var m=new Pb().Int(1,(int)Usage).Int(2,(int)Kind).Msg(3,meta);
            if(Lane!=0) m.Msg(4,new Pb().Int(1,1).Int(3,Lane));
            if(Trigger!=0) m.Msg(5,new Pb().Int(1,Trigger).Int(3,TriggerValue));
            foreach(var animation in Animations) m.Msg(20,animation);
            return m.Msg(6,p).Msg(Slot,Content);
        }
    }
    internal sealed class Skin
    {
        public const int Client=0x060720, Minimum=0x050302;
        public string Title,Creator,Description,Cover;
        public int Keys,Angle,JudgePos;
        public double SourceWidth=Mui.Width;
        public bool ThreeD;
        public bool PreferNative,NativeNotes;
        public double Scale,Compensation;
        public readonly List<Module> Modules=new List<Module>();
        public readonly SortedSet<int> Disabled=new SortedSet<int>();
        public readonly SortedSet<int> TiledLanes=new SortedSet<int>();
        public readonly SortedSet<int> NativeStretch=new SortedSet<int>();
        public readonly List<string> SlicedHolds=new List<string>();
        public readonly List<string> LegacyHoldBodies=new List<string>();
        public readonly List<string> StretchedHolds=new List<string>();
        public readonly List<string> ChordImages=new List<string>();
        public readonly List<string> NoteBehavior=new List<string>();
        public bool UsesLayoutScript => true;
        public string CustomLanePaths;
        public string BarLayout;
        public string MusicBarLayout;
        public readonly List<string> BarBand=new List<string>();
        public int BarBandOrder;
        public readonly List<string> TimingIndicators=new List<string>();
        public readonly List<string> HitEffects=new List<string>();
        public readonly List<string> FrameRates=new List<string>();
        public readonly List<string> JudgmentRates=new List<string>();
        public readonly List<string> StaticJudges=new List<string>();
        public readonly List<string> DotGauges=new List<string>();
        public readonly List<string> FillGauges=new List<string>();
        public readonly List<string> AudioGrades=new List<string>();
        public readonly List<string> ModuleColors=new List<string>();
        public readonly List<string> ScoreDisplay=new List<string>();
        public readonly List<string> GlyphSpacing=new List<string>();
        public readonly List<string> KeySprites=new List<string>();
        public readonly List<string> AudioHoldLanes=new List<string>();
        public bool AudioHoldEnd;
        public readonly List<string> TouchShapes=new List<string>();
        public int MixedTouchCount;
        public readonly List<string> ScriptMotions=new List<string>();
        public readonly List<string> ParentLinks=new List<string>();
        public readonly List<string> ProjectedModules=new List<string>();
        public readonly List<string> FixedPlaneRows=new List<string>();
        readonly HashSet<string> scriptImages=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int LegacyAngle;
        public bool SourceThreeD;
        public readonly ShortHolds ShortHolds = new ShortHolds();
        public double LnCutPx;
        public double DetectedSourceLnCut;
        public bool EnableOsuSim;
        public int? Hands;
        public bool UsesScript => Hands<100 || TouchShapes.Count>0 || ScriptMotions.Count>0 || UsesLayoutScript || TimingIndicators.Count>0 || StaticJudges.Count>0 || DotGauges.Count>0 || FillGauges.Count>0 || LnCutPx>0.5 || EnableOsuSim;
        public int Feature => (UsesScript?3:1) | (EnableOsuSim?4:0);
        public const string ScriptName="key-skin.lua";
        public string LuaImage(Picture picture)
        {
            if(picture==null) return "false";
            scriptImages.Add(picture.File);
            return Motion.LuaText(picture.File);
        }
        public bool UsesScriptImage(string file) => scriptImages.Contains(file);
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> Scripts =
            new System.Collections.Concurrent.ConcurrentDictionary<string,string>(StringComparer.Ordinal);
        internal static string ReadScript(string name) => Scripts.GetOrAdd(name, LoadScript);
        static string LoadScript(string name)
        {
            using(var stream=typeof(Skin).Assembly.GetManifestResourceStream(name))
            using(var reader=new StreamReader(stream,Encoding.UTF8))
                return reader.ReadToEnd();
        }
        // Larger Key pools create enough short-lived xLua wrappers that a
        // 12 KiB step falls behind on dense charts. Keep the smaller budget
        // on ordinary 3K–6K layouts. No full collections during play.
        internal static string CleanupStep(int keys) =>
            keys >= 7 ? "collectgarbage('step',32)" : "collectgarbage('step',12)";
        internal static string SceneCleanup(int keys) =>
            ReadScript("SceneCleanup.lua").Replace("CLEANUP_STEP", CleanupStep(keys));

        public string CreateScript()
        {
            var scripts=new List<string>();
            scripts.Add(ReadScript("UnityListeners.lua"));
            if(Keys==3) scripts.Add(ReadScript("Key3Input.lua"));
            if(UsesLayoutScript) scripts.Add(ReadScript(NativeNotes?"NativeLayout.lua":"HoldTiles.lua").Replace("KEYCOUNT",Keys.ToString())
                    .Replace("STRAIGHT",ThreeD?"false":"true")
                    .Replace("SOURCE_WIDTH",SourceWidth.ToString("R",System.Globalization.CultureInfo.InvariantCulture))
                    .Replace("LANES",string.Join(",",TiledLanes.Select(i=>"["+i+"]=true")))
                    .Replace("NATIVE_STRETCH",string.Join(",",NativeStretch.Select(i=>"["+i+"]=true")))
                    .Replace("HOLD_SLICES",string.Join(",",SlicedHolds))
                    .Replace("LEGACY_HOLD_BODIES",string.Join(",",LegacyHoldBodies)));
            if(NativeNotes && (LnCutPx>0.5 || EnableOsuSim)) scripts.Add(ShortHolds.Apply(ReadScript("LnCutStandalone.lua"))
                    .Replace("LN_CUT_PX",LnCutPx.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)));
            if(TouchShapes.Count>0) scripts.Add(ReadScript("TouchShapes.lua").Replace("SHAPES",string.Join(",\n",TouchShapes)));
            if(MixedTouchCount>1) scripts.Add(ReadScript("MixedTouch.lua").Replace("TOUCH_COUNT",MixedTouchCount.ToString()));
            if(CustomLanePaths!=null) scripts.Add(ShortHolds.Apply(ReadScript("LanePaths.lua")).Replace("GEOMETRY_PATHS",CustomLanePaths)
                .Replace("SOURCE_WIDTH",SourceWidth.ToString("R",System.Globalization.CultureInfo.InvariantCulture))
                .Replace("SOURCE_PLANE",SourceThreeD?LegacyAngle.ToString():"false")
                .Replace("LN_CUT_PX",LnCutPx.ToString("0.##",System.Globalization.CultureInfo.InvariantCulture)));
            if(CustomLanePaths!=null && SourceThreeD) scripts.Add(ReadScript("ProjectedCaps.lua"));
            if(StretchedHolds.Count>0) scripts.Add(ReadScript("HoldQuads.lua").Replace("STRETCHED_HOLDS",string.Join(",",StretchedHolds)).Replace("KEYCOUNT",Keys.ToString()));
            if(BarLayout!=null) scripts.Add(ReadScript("MeasureBars.lua").Replace("BAR_LAYOUT",BarLayout));
            if(MusicBarLayout!=null) scripts.Add(ReadScript("MusicBar.lua").Replace("MUSIC_BAR_LAYOUT",MusicBarLayout));
            if(BarBand.Count>0) scripts.Add(ReadScript("BarOrder.lua").Replace("BAR_MODULES",string.Join(",",BarBand)).Replace("BAND_ORDER",BarBandOrder.ToString()));
            if(ChordImages.Count>0) scripts.Add(ReadScript("ChordImages.lua").Replace("CHORD_IMAGES",string.Join(",",ChordImages)).Replace("KEYCOUNT",Keys.ToString()));
            // Classic skins also need the pool snapshot, with no MUI hit overrides.
            if(NoteBehavior.Count>0 || CustomLanePaths!=null || NativeNotes && (TiledLanes.Count>0 || NativeStretch.Count>0))
                scripts.Add(ReadScript("NoteBehavior.lua").Replace("NOTE_BEHAVIOR",string.Join(",",NoteBehavior)).Replace("KEYCOUNT",Keys.ToString()));
            if(TimingIndicators.Count>0) scripts.Add(ReadScript("HitTiming.lua").Replace("TIMING_INDICATORS",string.Join(",",TimingIndicators)));
            if(HitEffects.Count>0) scripts.Add(ReadScript("HitEffects.lua").Replace("HIT_EFFECTS",string.Join(",",HitEffects)));
            if(FrameRates.Count>0) scripts.Add(ReadScript("FrameRates.lua").Replace("FRAME_RATES",string.Join(",",FrameRates)));
            if(JudgmentRates.Count>0) scripts.Add(ReadScript("JudgmentRates.lua").Replace("JUDGMENT_RATES",string.Join(",",JudgmentRates)));
            if(StaticJudges.Count>0) scripts.Add(ReadScript("StaticJudges.lua").Replace("JUDGES",string.Join(",",StaticJudges)));
            if(ModuleColors.Count>0) scripts.Add(ReadScript("ScoreColors.lua").Replace("MODULE_COLORS",string.Join(",",ModuleColors)));
            if(ScoreDisplay.Count>0) scripts.Add(ReadScript("ScoreDisplay.lua").Replace("SCORE_ROWS",string.Join(",",ScoreDisplay)));
            if(GlyphSpacing.Count>0) scripts.Add(ReadScript("GlyphSpacing.lua").Replace("GLYPH_ROWS",string.Join(",",GlyphSpacing)));
            if(KeySprites.Count>0) scripts.Add(ReadScript("KeySprites.lua").Replace("KEY_SPRITES",string.Join(",",KeySprites)));
            if(ProjectedModules.Count>0) scripts.Add(ReadScript("PlaneProjection.lua").Replace("PLANE_MODULES",string.Join(",",ProjectedModules))
                .Replace("FIXED_PLANE_ROWS",string.Join(",",FixedPlaneRows)).Replace("PLANE_ANGLE",LegacyAngle.ToString()));
            if(ScriptMotions.Count>0) scripts.Add(ReadScript("Motion.lua").Replace("MOTION_ROWS",string.Join(",\n",ScriptMotions)));
            if(DotGauges.Count>0 || FillGauges.Count>0)
                scripts.Add(ReadScript("DotGauges.lua").Replace("DOT_GAUGES",string.Join(",\n",DotGauges))
                    .Replace("FILL_GAUGES",string.Join(",\n",FillGauges)));
            if(AudioGrades.Count>0) scripts.Add(ReadScript("GradeAudio.lua").Replace("GRADE_MODULES",string.Join(",",AudioGrades))
                .Replace("PLAY_HOLD_END", AudioHoldEnd?"true":"false").Replace("SOUND_END_LANES",string.Join(",",AudioHoldLanes)));
            if(ParentLinks.Count>0) scripts.Add(ReadScript("ParentLinks.lua").Replace("PARENT_LINKS",string.Join(",\n",ParentLinks)));
            var screenModules=Modules.Where(m=>m.ScreenBlend).Select(m=>Motion.LuaText(m.Name)).ToList();
            if(screenModules.Count>0) scripts.Add(ReadScript("ScreenBlend.lua").Replace("SCREEN_MODULES",string.Join(",",screenModules)));
            if(EnableOsuSim) scripts.Add(OsuSim.BuildLuaBlock(Modules.Where(m => m.Usage==Usage.Judge).Select(m => m.Name),Modules));
            scripts.Add(SceneCleanup(Keys));
            string code=string.Join("\n",scripts);
            return Hands<100?SmallHands.Install(code,new VMsg(Encode().ToArray()),Hands.Value,SourceWidth/Mui.Height,Keys):code;
        }
        public Pb Encode()
        {
            var key=new Pb().Int(1,ThreeD?1:0).Int(2,Angle).Int(3,ThreeD?1:0).Int(4,Keys)
                .Real(5,Scale).Int(6,1).Int(7,1).Int(8,JudgePos);
            var meta=new Pb().Str(1,Title).Str(2,Description).Str(3,Creator).Str(4,Cover)
                .Int(6,Client).Msg(7,key).Str(23,UsesScript?ScriptName:null).Int(24,Minimum).Int(25,Feature);
            var file=new Pb().Msg(1,meta);
            if(Disabled.Count>0) file.Data(2,Disabled.Select(x=>(byte)x).ToArray());
            // Keep paint order stable for components with the same original zindex.
            int id=0;
            foreach(var group in Modules.GroupBy(m=>m.Layer))
            {
                int order=0;
                foreach(var m in group.OrderBy(m=>m.Z).ThenBy(m=>m.PaintRank))
                    file.Msg(3,m.Write(order++,1650000000+(++id),Creator));
            }
            return file;
        }
    }
}
