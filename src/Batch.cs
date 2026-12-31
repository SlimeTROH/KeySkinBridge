using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;

namespace KeySkin
{
    // Resolve each route separately. A mixed auto batch may write all three formats.
    internal sealed class Route
    {
        public readonly SkinFormat Source;
        public readonly bool V, Four, Osu, Same;
        public readonly string Error;
        public bool HasSim => V;
        public bool HasJudge => !Same && (Osu || Source == SkinFormat.OsuMania);
        public bool HasNative => V && !Same;
        public bool HasStock => Source == SkinFormat.Malody4;
        public bool HasCut => V || Osu;
        public bool HasThickness => !Same && !Osu && Source != SkinFormat.OsuMania;
        public string Label => Same ? (V ? "调整 V" : Four ? "调整 4.x" : "调整 osu!") : V && Four ? "4.x + V" : V ? "Malody V" : Four ? "Malody 4.x" : "osu!mania";

        public Route(SkinFormat source, ConvertTarget target)
        {
            Source = source;
            bool from4 = source == SkinFormat.Malody4, fromV = source == SkinFormat.MalodyV;
            bool mania = source == SkinFormat.OsuMania;
            Same = target == ConvertTarget.LnCutOnly || (target == ConvertTarget.Malody4 && from4) ||
                   (target == ConvertTarget.MalodyV && fromV) ||
                   (target == ConvertTarget.OsuMania && mania);
            if (Same)
            {
                Four = from4;
                V = fromV;
                Osu = mania;
                return;
            }
            bool both = target == ConvertTarget.MalodyBoth, auto = target == ConvertTarget.Auto;
            V = target == ConvertTarget.MalodyV || both || auto && !fromV;
            Four = target == ConvertTarget.Malody4 || both || auto && !from4;
            Osu = target == ConvertTarget.OsuMania;
            if (both && !mania) Error = "双版本输出需要 osu!mania 输入";

        }

        public string Blocked(bool cut, bool sim, bool hands=false, bool tracks=false)
        {
            if (Error != null) return Error;
            if (tracks) return null;
            if (Same && Four && !hands) return "已是 4.x 皮肤，可在布局页调整直轨，或开启上隐、小手手模式";
            if (Same && !cut && !(V && sim) && !((V || Four) && hands))
                return V ? "已是 V 皮肤，可调整直轨、上隐、小手手模式、面尾缩短、计分或判定条即可调整" : "已是 osu! 皮肤，可调整直轨或面尾缩短";
            return null;
        }

        public static IEnumerable<Route> Available(ConvertTarget target)
            => Enum.GetValues(typeof(SkinFormat)).Cast<SkinFormat>().Select(f => new Route(f,target)).Where(r => r.Error == null);
    }

    internal sealed class BatchSettings
    {
        public ConvertTarget Target;
        public JudgeMode Judge;
        public string Stock, Output;
        public double Aspect;
        public int? Thickness, Hands;
        public TopCover Cover;
        public TrackLayout Tracks;
        public bool Native;
        public double? Cut;
        public OsuSimOptions Sim;

        public static bool Number(string s, double min, double max, out double value)
            => double.TryParse(s.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value)
                && value >= min && value <= max;

        public Conversion.Result ConvertOne(Job job, Action<string> log)
        {
            var route = new Route(job.Format, Target);
            string error = route.Blocked(Cut.HasValue, Sim.HasAnyOutput, Hands.HasValue || Cover!=null, Tracks!=null);
            if (error != null) throw new InvalidOperationException(error);
            bool native = route.HasNative && Native;
            var effTarget = route.Same && !route.Four ? ConvertTarget.LnCutOnly : Target;
            return Conversion.Convert(job.Path, Output, effTarget, log,
                Conversion.Factor(job.Format, effTarget, native, route.HasThickness ? Thickness : null), Aspect,
                route.HasStock ? Stock : null, native, route.HasJudge ? Judge : JudgeMode.AutoDerive,
                route.HasCut ? Cut : null, route.HasSim && Sim.HasAnyOutput ? Sim.Clone() : null, route.Osu ? null : Hands, route.Osu ? null : Cover, Tracks);
        }
    }

    internal sealed class Job : INotifyPropertyChanged
    {
        public string Path { get; private set; }
        public SkinFormat Format { get; private set; }
        public int[] Keys { get; private set; } = new int[0];
        public string ProbeNote { get; private set; }
        public string Name => Program.InputName(Path);
        public string Badge => Format == SkinFormat.Malody4 ? "4.x" : Format == SkinFormat.MalodyV ? "V" : "osu!";
        public string Tile => Format == SkinFormat.Malody4 ? "#243650" : Format == SkinFormat.MalodyV ? "#1D403F" : "#462E44";
        public string Tint => Format == SkinFormat.Malody4 ? "#94C9FF" : Format == SkinFormat.MalodyV ? "#71E3CE" : "#F5B3D6";
        int[] crossKeys;
        public int[] OutputKeys => Format == SkinFormat.OsuMania && !Route.Same ? crossKeys : Keys;
        public string KeyText
        {
            get
            {
                var keys = OutputKeys;
                if (keys.Length == 0) return "转换时识别键数";
                if (keys.Length > 3 && keys.Last()-keys.First()+1 == keys.Length)
                    return keys.First() + "K – " + keys.Last() + "K";
                return string.Join(" / ",keys.Select(k => k + "K"));
            }
        }
        public string Details => Block ?? Failure ?? (KeyText + " → " + Route.Label);
        public string Tip => Path + "\n" + Details + (Keys.Length > OutputKeys.Length ? "\n跨版本仅导出 3K 至 10K。" : "") +
            (ProbeNote == null ? "" : "\n" + ProbeNote)
            + (Written.Count == 0 ? "" : "\n" + string.Join("\n",Written));
        public string Status => Block != null ? "跳过" : Running ? "转换中" : Failure != null ?
            (Written.Count == 0 ? "失败" : "部分失败") : Written.Count > 0 ? "已生成 " + Written.Count : "待转换";
        public string StatusColor => Block != null ? "#FFBD83" : Running ? "#B7A2FF" : Failure != null ? "#FF8B9D" :
            Written.Count > 0 ? "#5DE7CA" : "#9BA7C0";
        public Route Route;
        public string Block, Failure;
        public bool Running;
        public readonly List<string> Written = new List<string>();
        bool canRemove = true;
        public bool CanRemove
        {
            get => canRemove;
            set
            {
                if (canRemove == value) return;
                canRemove = value;
                PropertyChanged?.Invoke(this, CanRemoveEvent);
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        static readonly PropertyChangedEventArgs CanRemoveEvent = new PropertyChangedEventArgs(nameof(CanRemove));
        static readonly PropertyChangedEventArgs RefreshEvent = new PropertyChangedEventArgs(null);
        public void Notify() => PropertyChanged?.Invoke(this, RefreshEvent);
        public void Reset()
        {
            if (Written.Count == 0 && Failure == null && !Running) return;
            Written.Clear(); Failure = null; Running = false; Notify();
        }

        public static string Normalize(string input)
        {
            string path = System.IO.Path.GetFullPath(input);
            if (Directory.Exists(path))
            {
                if (System.IO.Path.GetPathRoot(path) == path) throw new InvalidDataException("请选择皮肤文件夹，不能选择磁盘根目录。");
                return path.TrimEnd('\\','/');
            }
            if (!File.Exists(path)) throw new FileNotFoundException("找不到文件 " + input);
            string name = Program.InputName(path).ToLowerInvariant();
            if (name == "info.asm" || name == "skin.ini") return System.IO.Path.GetDirectoryName(path);
            if (!new[]{".msz",".msp",".osk",".zip",".7z"}.Contains(System.IO.Path.GetExtension(name)))
                throw new InvalidDataException("不支持的文件 " + name);
            return path;
        }

        // Metadata is advisory. A broken variant must not exclude other K modes.
        public static Job Read(string path, double aspect)
        {
            var job = new Job { Path = path, Format = Conversion.DetectFormat(path) };
            try
            {
                using (var ar = new Archive(path, null, job.Format != SkinFormat.Malody4))
                {
                    IEnumerable<int> keys;
                    if (job.Format == SkinFormat.Malody4)
                        keys = ar.EntryPoints(aspect, note => job.ProbeNote = note).Keys;
                    else if (job.Format == SkinFormat.OsuMania)
                        keys = new OsuSkin(ar,job.Name).Mania.Keys;
                    else
                        keys = ar.VKeyEntries(note => job.ProbeNote=note).Select(e => e.Key);
                    job.Keys = keys.Where(k => k > 0).Distinct().OrderBy(k => k).ToArray();
                }
            }
            catch (Exception ex) { job.ProbeNote = ex.Message; }
            job.crossKeys = job.Keys.Where(k => k >= 3 && k <= 10).ToArray();
            return job;
        }
    }
}
