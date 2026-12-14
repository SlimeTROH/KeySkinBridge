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
    // ZIP members and installed skin files share the same relative names.
    internal sealed partial class Archive : IDisposable
    {
        readonly ZipArchive zip;
        readonly Dictionary<string, ZipArchiveEntry> entries =
            new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> loose = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string,string> generated = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<string> Names => zip==null?(IEnumerable<string>)loose.Keys:entries.Keys;
        public string Filename { get; }

        readonly StockResources stock;
        public bool HasStock => stock!=null;
        public Archive(string path,string stockPath=null,bool utf8Names=false)
        {
            string fullPath=Path.GetFullPath(path);
            Filename=fullPath.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);
            if(string.Equals(Filename,Path.GetPathRoot(fullPath).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择单个皮肤文件夹。");
            try
            {
                if(!string.IsNullOrWhiteSpace(stockPath)) stock=new StockResources(stockPath);
                if(Directory.Exists(Filename))
                {
                    AddDirectory(Filename);
                    return;
                }
                var input=SevenZipInput.Open(Filename);
                try { zip=new ZipArchive(input,ZipArchiveMode.Read,false,utf8Names?Encoding.UTF8:Encoding.GetEncoding(936)); }
                catch { input.Dispose();throw; }
                if (zip.Entries.Count > 24000) throw new InvalidDataException("皮肤包含的文件过多。");
                foreach (var entry in zip.Entries)
                {
                    if (entry.Name == "" || entry.FullName.EndsWith("/")) continue;
                    int unixType=(entry.ExternalAttributes>>16)&0xf000;
                    if(unixType!=0 && unixType!=0x8000) continue;
                    string name = Resolve("", entry.FullName);
                    if (name.Split('/').Any(s => s == "__MACOSX" || s.StartsWith("._"))) continue;
                    if (entries.ContainsKey(name)) throw new InvalidDataException("包内有重名文件：" + name);
                    entries.Add(name, entry);
                }
            }
            catch { zip?.Dispose();stock?.Dispose(); throw; }
        }

        void AddDirectory(string root)
        {
            var pending=new Stack<string>();
            pending.Push(root);
            while(pending.Count>0)
            {
                foreach(var item in new DirectoryInfo(pending.Pop()).EnumerateFileSystemInfos())
                {
                    if(item.Name.StartsWith("._") || item.Name=="__MACOSX" ||
                        (item.Attributes&FileAttributes.ReparsePoint)!=0) continue;
                    if(item is DirectoryInfo)
                    {
                        pending.Push(item.FullName);
                        continue;
                    }
                    string name=Resolve("",item.FullName.Substring(root.Length+1));
                    if(loose.Count>=24000) throw new InvalidDataException("皮肤包含的文件过多。");
                    if(loose.ContainsKey(name)) throw new InvalidDataException("皮肤文件夹中有重名文件："+name);
                    loose.Add(name,item.FullName);
                }
            }
        }

        // A collection can contain several V skins. Partition files by the
        // nearest info.asm so sibling and nested resources never cross packages.
        public string[] VEntries() => Names
            .Where(n => Path.GetFileName(n).Equals("info.asm",StringComparison.OrdinalIgnoreCase))
            .OrderBy(n => n.Count(c=>c=='/')).ThenBy(n => n,StringComparer.OrdinalIgnoreCase).ToArray();

        public IEnumerable<KeyValuePair<int,string>> VKeyEntries(Action<string> warn = null)
        {
            foreach (var entry in VEntries())
            {
                int keys;
                try { keys = VKeyCount(entry,new VMsg(Read(entry,16<<20)).M(1)); }
                catch (Exception ex) when (!(ex is OutOfMemoryException))
                {
                    warn?.Invoke(entry+"："+ex.Message);
                    continue;
                }
                yield return new KeyValuePair<int,string>(keys,entry);
            }
        }

        public int VKeyCount(string entry, VMsg meta)
        {
            if (meta.I(5)!=0 || meta.Has(8) || meta.Has(9))
                throw new InvalidDataException("仅支持 Key 模式，当前 V 皮肤的模式编号为 "+meta.I(5)+"。");
            int keys=meta.M(7).I(4);
            if (keys==0)
            {
                string json=Resolve(Dir(entry),"info.json");
                if (HasOwn(json))
                {
                    var info=Info(json);
                    if (info.TryGetValue("mode",out var mode) && Convert.ToInt32(mode)!=0)
                        throw new InvalidDataException("只支持 Key 模式。");
                    if (info.TryGetValue("key",out var value)) keys=Convert.ToInt32(value);
                }
            }
            if (keys<3 || keys>10) throw new InvalidDataException("V 皮肤没有可用的 3K 至 10K 键数。");
            return keys;
        }

        public Dictionary<string,List<string>> VFilesByRoot(string[] entries)
        {
            var groups=entries.ToDictionary(Dir,_=>new List<string>(),StringComparer.OrdinalIgnoreCase);
            foreach (var file in Names)
            {
                string folder=Dir(file);
                while (!groups.ContainsKey(folder) && folder.Length>0) folder=Dir(folder);
                if (groups.TryGetValue(folder,out var files)) files.Add(file);
            }
            return groups;
        }

        public static string Dir(string path)
        {
            int slash = path.LastIndexOf('/');
            return slash < 0 ? "" : path.Substring(0, slash);
        }

        public static string Resolve(string parent, string relative)
        {
            relative = relative.Trim().Trim('"', '\'').Replace('\\', '/');
            if (relative.StartsWith("/") || relative.Contains(":") || relative.IndexOf('\0') >= 0)
                throw new InvalidDataException("包内路径无效：" + relative);
            var segments = new List<string>();
            foreach (var part in (parent + "/" + relative).Split('/'))
            {
                if (part == "." || part.Length == 0) continue;
                if (part == "..")
                {
                    if (segments.Count == 0) throw new InvalidDataException("皮肤路径超出了压缩包。");
                    segments.RemoveAt(segments.Count - 1);
                }
                else segments.Add(part);
            }
            return string.Join("/", segments);
        }

        public bool HasOwn(string path)=>entries.ContainsKey(path)||loose.ContainsKey(path);
        public bool Has(string path) => HasOwn(path) || stock?.Lookup(path)!=null;
        Stream OpenOwn(string path,out long length)
        {
            if(entries.TryGetValue(path,out var entry))
            {
                length=entry.Length;
                return entry.Open();
            }
            if(loose.TryGetValue(path,out var file))
            {
                var input=File.OpenRead(file);
                length=input.Length;
                return input;
            }
            length=0;
            return null;
        }
        public void CopyTo(string path,Stream target)
        {
            using(var input=OpenOwn(path,out var length))
            {
                if(input!=null) { CopyExactly(input,target,length);return; }
            }
            string name=stock?.Lookup(path);
            if(name==null) throw new InvalidDataException("找不到文件：" + path);
            stock.CopyTo(name,target);
        }
        internal static void CopyExactly(Stream input,Stream output,long length)
        {
            var block=new byte[65536];
            while(length>0)
            {
                int got=input.Read(block,0,(int)Math.Min(length,block.Length));
                if(got==0) throw new EndOfStreamException("资源数据不完整。");
                output.Write(block,0,got);
                length-=got;
            }
        }
        public byte[] Read(string path, int max = 96 << 20)
        {
            using(var stream=OpenOwn(path,out var length))
            {
                if(stream==null)
                {
                    string fallback=stock?.Lookup(path);
                    if(fallback!=null) return stock.Read(fallback,max);
                    throw new InvalidDataException("找不到文件：" + path);
                }
                if (length>max) throw new InvalidDataException("文件过大：" + path);
                var result=new byte[(int)length];
                int offset = 0;
                while (offset < result.Length)
                {
                    int n = stream.Read(result, offset, result.Length - offset);
                    if (n == 0) throw new InvalidDataException("不完整的文件：" + path);
                    offset += n;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("文件大小错误：" + path);
                return result;
            }
        }
        public string Text(string path)
        {
            if (generated.TryGetValue(path,out var virtualText)) return virtualText;
            var b = Read(path, 4 << 20);
            if (b.Length >= 2 && b[0] == 254 && b[1] == 255) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length-2);
            if (b.Length >= 2 && b[0] == 255 && b[1] == 254) return Encoding.Unicode.GetString(b, 2, b.Length-2);
            try { return new UTF8Encoding(false, true).GetString(b).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(b); }
        }
        public string Closest(string file, string from)
        {
            string dir = Dir(from);
            while (true)
            {
                var path = Resolve(dir, file);
                if (Has(path)) return path;
                if (dir == "") return null;
                dir = Dir(dir);
            }
        }
        // 4.3.7 formats script-key-%dK.mui relative to the skin folder.
        // Prefer that file to aliases and copies in descendants. A nested
        // skin wrapper works the same way. Never choose between sibling skins
        // by zip order, filename length or folder name.
        static string PrimaryEntry(IEnumerable<string> candidates,string nativeName)
        {
            string best=null;
            int depth=int.MaxValue;
            bool native=false,tie=false;
            foreach(string path in candidates)
            {
                int level=path.Count(ch=>ch=='/');
                bool canonical=Path.GetFileName(path).Equals(nativeName,StringComparison.OrdinalIgnoreCase);
                if(level<depth || level==depth && canonical && !native)
                {
                    best=path;depth=level;native=canonical;tie=false;
                }
                else if(level==depth && native==canonical) tie=true;
            }
            if(tie || best==null) return null;
            string root=Dir(best);
            if(root.Length!=0 && candidates.Any(p=>!p.StartsWith(root+"/",StringComparison.OrdinalIgnoreCase))) return null;
            return best;
        }
        public SortedDictionary<int,string> EntryPoints(double sourceAspectRatio=16.0/9,Action<string> onError=null)
        {
            var modes = new SortedDictionary<int,string>();
            var candidates = new SortedDictionary<int,List<string>>();
            var unsupportedModes = new List<int>();
            var pattern = new Regex(@"^(?:script[-_]key|key)[-_]?(\d{1,2})k?\.mui$", RegexOptions.IgnoreCase);
            foreach (string path in Names)
            {
                var m = pattern.Match(Path.GetFileName(path));
                if (!m.Success) continue;
                int keys = int.Parse(m.Groups[1].Value);
                if (keys<3 || keys>10) { unsupportedModes.Add(keys); continue; }
                if (!candidates.TryGetValue(keys,out var paths)) candidates.Add(keys,paths=new List<string>());
                paths.Add(path);
            }
            foreach(var group in candidates)
            {
                string path=PrimaryEntry(group.Value,"script-key-"+group.Key+"K.mui");
                if(path==null)
                {
                    string message=group.Key+"K 有多个同级或独立的皮肤入口，请分别转换对应文件夹。";
                    if(onError==null) throw new InvalidDataException(message);
                    onError(message);
                }
                // Reserve ambiguous modes so neither generic nor stock resources
                // silently replace a requested skin that failed to resolve.
                modes.Add(group.Key,path);
            }
            string generic=PrimaryEntry(Names.Where(x=>Regex.IsMatch(Path.GetFileName(x),
                @"^(?:script[-_]key|key)\.mui$",RegexOptions.IgnoreCase)).ToList(),"script-key.mui");
            if(generic!=null && modes.Count<8)
            {
                try { AddGeneric(modes,generic,sourceAspectRatio,onError); }
                catch(InvalidDataException e) when(onError!=null && modes.Count>0)
                { onError(generic+"："+e.Message); }
            }
            if (modes.Count==0 && unsupportedModes.Count>0) CheckKeys(unsupportedModes[0]);
            if (modes.Count<8)
            {
                try { FindClassic(modes,sourceAspectRatio,modes.Count>0); }
                catch(Exception e) when(onError!=null && modes.Count>0 && (e is InvalidDataException || e is FormatException ||
                    e is ArgumentException || e is InvalidOperationException || e is System.Xml.XmlException))
                { onError("旧版原生布局："+e.Message); }
            }
            foreach(var key in modes.Where(entry=>entry.Value==null).Select(entry=>entry.Key).ToList()) modes.Remove(key);
            if (modes.Count == 0 && candidates.Count==0) throw new InvalidDataException("未找到可识别键数的 Key 入口（例如 script-key-4K.mui）。");
            return modes;
        }
        void AddGeneric(SortedDictionary<int,string> modes,string path,double sourceAspectRatio,Action<string> onError)
        {
            var doc = new Mui(this, path, 0, sourceAspectRatio);
            var ids = doc.Parts.Keys.Select(x => Regex.Match(x, @"^(?:note|key)-(\d{1,2})$"))
                .Where(x => x.Success).Select(x => int.Parse(x.Groups[1].Value)).Distinct().OrderBy(x => x).ToList();
            if (ids.Count >= 3 && ids.Count<=10 && ids.SequenceEqual(Enumerable.Range(1, ids.Count))
                && !modes.ContainsKey(ids.Count)) modes.Add(ids.Count,path);
            foreach (int k in doc.KeyConditions)
            {
                if (k < 3 || k > 10 || modes.ContainsKey(k)) continue;
                try
                {
                    var variant = new Mui(this, path, k, sourceAspectRatio);
                    if (variant.Parts.Keys.Any(name => Regex.IsMatch(name, @"^(?:note|key)-\d+$")))
                        modes.Add(k, path);
                }
                catch(InvalidDataException) when(onError!=null)
                {
                    // Run this failing branch under the normal per-key error
                    // handler so other conditions in the file still export.
                    modes.Add(k,path);
                }
            }
        }
        public bool IsStock(string entry) => generated.ContainsKey(entry);
        static void CheckKeys(int n)
        {
            if (n < 3 || n > 10) throw new InvalidDataException("Windows 4.3.7 的 Key 谱面键数范围为 3K 至 10K，无法转换 " + n + "K。");
        }
        public Dictionary<string,object> Info(string path)
        {
            return path == null ? new Dictionary<string,object>() :
                new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(Text(path)) ?? new Dictionary<string,object>();
        }
        public void Dispose() { stock?.Dispose();zip?.Dispose(); }
    }
}
