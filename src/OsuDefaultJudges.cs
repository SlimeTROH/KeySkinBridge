using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace KeySkin
{
    // Optional, local osu!stable fallback. The DLL is treated only as a data
    // file. Do not load the assembly or deserialize its Bitmap objects.
    internal static class OsuDefaultJudges
    {
        const string Library = "osu!gameplay.dll";
        static readonly string[] Names = { "mania-hit300g", "mania-hit300", "mania-hit200", "mania-hit100", "mania-hit50", "mania-hit0" };
        static readonly Regex Grade = new Regex(@"^mania-hit(?:300g|300|200|100|50|0)(?:-\d{1,3})?(?:@2x)?(?:\.png)?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly object Gate = new object();
        static string cachedFile;
        static long cachedLength, cachedTime;
        static Dictionary<string,OsuAnim> cached;

        static string Registered(string key)
        {
            try
            {
                using (var k = Registry.ClassesRoot.OpenSubKey(key + @"\shell\open\command"))
                {
                    var cmd = (k?.GetValue("") as string)?.Trim();
                    if (string.IsNullOrEmpty(cmd)) return null;
                    int end = cmd.IndexOf("osu!.exe", StringComparison.OrdinalIgnoreCase);
                    return end < 0 ? null : Path.GetDirectoryName(cmd.Substring(0,end+8).Trim('"'));
                }
            }
            catch (Exception) { return null; }
        }

        static IEnumerable<string> Candidates(string source)
        {
            if (!string.IsNullOrWhiteSpace(source))
            {
                DirectoryInfo dir = null;
                try { dir = new DirectoryInfo(source); }
                catch (Exception) { }
                for (; dir != null; dir = dir.Parent)
                    if (dir.Name.Equals("Skins",StringComparison.OrdinalIgnoreCase) ||
                        dir.Name.Equals("Exports",StringComparison.OrdinalIgnoreCase))
                    {
                        yield return dir.Parent?.FullName;
                        break;
                    }
            }
            yield return AppDomain.CurrentDomain.BaseDirectory;
            yield return Environment.GetEnvironmentVariable("KEYBRIDGE_OSU_DIR");
            foreach (string key in new[]{ "osustable.File.osk", "osustable.Uri.osu", "osu.File.osk", "osu", "osu!skin" })
                yield return Registered(key);
            foreach (var folder in new[]{ Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string root = Environment.GetFolderPath(folder);
                if (root.Length != 0) yield return Path.Combine(root,"osu!");
            }
        }

        // The six shared animations are read-only. Cache one installation at a
        // time and discard its entries after an osu! update or installation switch.
        internal static OsuAnim Resolve(string sourcePath,string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in Candidates(sourcePath))
            {
                if (string.IsNullOrWhiteSpace(dir) || !seen.Add(dir)) continue;
                try
                {
                    var file = new FileInfo(Path.Combine(dir,Library));
                    if (file.FullName.StartsWith(@"\\",StringComparison.Ordinal) || !file.Exists ||
                        file.Length < 64 || file.Length > (256L << 20)) continue;
                    lock (Gate)
                    {
                        if (cached == null || !file.FullName.Equals(cachedFile,StringComparison.OrdinalIgnoreCase) ||
                            file.Length != cachedLength || file.LastWriteTimeUtc.Ticks != cachedTime)
                        {
                            using (var input = new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete))
                            using (var reader = new JudgeReader(input))
                                cached = reader.ReadGrades();
                            cachedFile = file.FullName;
                            cachedTime = file.LastWriteTimeUtc.Ticks;
                            cachedLength = file.Length;
                        }
                        if (cached.TryGetValue(name,out var animation)) return animation;
                    }
                }
                catch (Exception) { /* An unreadable optional library must not stop conversion. */ }
            }
            return null;
        }

        sealed class JudgeReader : BinaryReader
        {
            readonly Stream input;
            readonly Dictionary<string,int> offsets = new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            readonly List<int> ends = new List<int>();
            long data;
            int budget = 16 << 20;
            public JudgeReader(Stream stream) : base(stream) { input = stream; }

            // Embedded .resources starts with the 0xBEEFCACE signature. Its
            // length in the CLR resource section is stored just before it.
            public Dictionary<string,OsuAnim> ReadGrades()
            {
                var result = new Dictionary<string,OsuAnim>(StringComparer.OrdinalIgnoreCase);
                byte[] prefix = ReadBytes((int)Math.Min(input.Length,4 << 20));
                int attempts = 0;
                for (int i=4; i+16<=prefix.Length && attempts<16; i++)
                {
                    if (prefix[i]!=0xce || prefix[i+1]!=0xca || prefix[i+2]!=0xef || prefix[i+3]!=0xbe) continue;
                    int length = BitConverter.ToInt32(prefix,i-4);
                    if (length<32 || i+(long)length>input.Length) continue;
                    attempts++;
                    if (!Index(i,i+(long)length)) continue;
                    foreach (string name in Names)
                    {
                        var anim = new OsuAnim { StableDefault=true };
                        for (int frame=0; frame<256; frame++)
                        {
                            var sprite = ReadSprite(name+"-"+frame.ToString(CultureInfo.InvariantCulture));
                            if (sprite==null) break;
                            anim.Frames.Add(sprite);
                        }
                        if (anim.IsEmpty)
                        {
                            var sprite=ReadSprite(name);
                            if (sprite!=null) anim.Frames.Add(sprite);
                        }
                        if (!anim.IsEmpty) result[name]=anim;
                    }
                    break;
                }
                return result;
            }

            bool Index(long start,long limit)
            {
                offsets.Clear(); ends.Clear();
                input.Position=start+4;
                if (ReadInt32()!=1) return false;
                int header=ReadInt32();
                if (header<0 || input.Position+header+12>limit) return false;
                input.Position+=header;
                if (ReadInt32()!=2) return false;
                int count=ReadInt32(), types=ReadInt32();
                if (count<1 || count>65536 || types<0 || types>256) return false;
                for (int j=0; j<types; j++)
                {
                    int size=Read7BitEncodedInt();
                    if (size<0 || input.Position+size>limit) return false;
                    input.Position+=size;
                }
                long pos=start+((input.Position-start+7)&~7L)+4L*count;
                long names=pos+4L*count+4;
                if (names>limit) return false;
                input.Position=names-4;
                data=start+ReadInt32();
                if (data<names || data>=limit) return false;
                for (int j=0;j<count;j++)
                {
                    input.Position=pos+4L*j;
                    long at=names+ReadInt32();
                    if (at<names || at+5>data) return false;
                    input.Position=at;
                    int size=Read7BitEncodedInt();
                    if (size<0 || (size&1)!=0 || input.Position+size+4>data) return false;
                    string key=null;
                    if (size<=128) key=Encoding.Unicode.GetString(ReadBytes(size));
                    else input.Position+=size;
                    int relative=ReadInt32();
                    if (relative<0 || data+relative>=limit) return false;
                    ends.Add(relative);
                    if (key!=null && Grade.IsMatch(key))
                    {
                        if (key.EndsWith(".png",StringComparison.OrdinalIgnoreCase)) key=key.Substring(0,key.Length-4);
                        offsets[key]=relative;
                    }
                }
                ends.Add((int)(limit-data));
                ends.Sort();
                return offsets.Count>0;
            }

            OsuSprite ReadSprite(string name) => ReadPng(name+"@2x",2) ?? ReadPng(name,1);

            OsuSprite ReadPng(string key,int scale)
            {
                if (!offsets.TryGetValue(key,out int start)) return null;
                int index=ends.BinarySearch(start);
                if (index<0 || index+1>=ends.Count) return null;
                while (index+1<ends.Count && ends[index+1]==start) index++;
                if (index+1>=ends.Count) return null;
                int length=ends[index+1]-start;
                if (length<45 || length>(4 << 20) || length>budget) return null;
                input.Position=data+start;
                byte[] raw=ReadBytes(length);
                if (raw.Length!=length) return null;
                budget-=length;
                // Treat every record header as opaque. Locate only a PNG
                // wholly contained in this key's own data record.
                for (int p=0;p+45<=length && p<4096;p++)
                {
                    if (raw[p]!=137 || BitConverter.ToUInt64(raw,p)!=0x0a1a0a0d474e5089UL ||
                        Big(raw,p+8)!=13 || Big(raw,p+12)!=0x49484452) continue;
                    int w=Big(raw,p+16),h=Big(raw,p+20);
                    if (w<=0 || h<=0 || w>4096 || h>4096 || w*h>4194304) return null;
                    bool pixels=false;
                    for (int at=p+8; at+12<=length;)
                    {
                        int size=Big(raw,at),type=Big(raw,at+4);
                        if (size<0 || size>length-at-12) return null;
                        at+=size+12;
                        if (type==0x49444154) pixels=true;
                        if (type!=0x49454e44) continue;
                        if (!pixels || size!=0) return null;
                        var png=new byte[at-p];
                        Buffer.BlockCopy(raw,p,png,0,png.Length);
                        using (var stream=new MemoryStream(png,false))
                        using (var bitmap=new Bitmap(stream))
                        {
                            if (bitmap.Width!=w || bitmap.Height!=h) return null;
                            return new OsuSprite { SourcePath=key+".png",PixelWidth=w,PixelHeight=h,RawWidth=w,
                                PngBytes=png,ScaleAdjust=scale,IsTransparent=OsuSkin.IsAllTransparentBitmap(bitmap) };
                        }
                    }
                    return null;
                }
                return null;
            }
            static int Big(byte[] b,int i) => b[i]<<24 | b[i+1]<<16 | b[i+2]<<8 | b[i+3];
        }
    }
}
