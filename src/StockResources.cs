using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace KeySkin
{
    // Scorpio v1 in the Windows 4.3.7 install. This file is data, never loaded as a DLL.
    internal sealed class StockResources : IDisposable
    {
        readonly FileStream file;
        readonly Dictionary<string,Tuple<long,int>> items=new Dictionary<string,Tuple<long,int>>(StringComparer.Ordinal);
        readonly Dictionary<string,string> hashes=new Dictionary<string,string>();
        public StockResources(string path)
        {
            if(Directory.Exists(path)) path=Path.Combine(path,"skin.dll");
            file=File.OpenRead(path);
            try
            {
                using(var r=new BinaryReader(file,Encoding.ASCII,true))
                {
                    if(r.ReadUInt64()!=0x0053636f7270696fUL || r.ReadInt32()!=1) throw Bad();
                    int count=r.ReadInt32();if(count<0 || count>64000) throw Bad();
                    for(int i=0;i<count;i++)
                    {
                        if(r.ReadUInt64()!=0xffac9c908d8f9690UL || r.ReadUInt32()!=40) throw Bad();
                        string hash=Encoding.ASCII.GetString(r.ReadBytes(40));
                        int n=r.ReadInt32(), encoding=r.ReadInt32(),flags=r.ReadInt32();
                        if(n<0 || file.Length-file.Position<n || encoding!=1 || flags!=32 || items.ContainsKey(hash)) throw Bad();
                        items.Add(hash,Tuple.Create(file.Position,n));file.Position+=n;
                    }
                    if(file.Position!=file.Length) throw Bad();
                }
            }
            catch { file.Dispose(); throw; }
        }
        static Exception Bad()=>new InvalidDataException("无法识别 4.x 资源库，需要 Windows 4.3.7 的 skin.dll。");
        string Hash(string name)
        {
            if(!hashes.TryGetValue(name,out var h))
            {
                using(var sha=SHA1.Create()) h=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(name))).Replace("-","").ToLowerInvariant();
                hashes[name]=h;
            }
            return h;
        }
        internal string Lookup(string path)
        {
            if(path.StartsWith("__stock__/",StringComparison.Ordinal)) path=path.Substring(10);
            if(path.StartsWith("skin/",StringComparison.OrdinalIgnoreCase)) path=path.Substring(5);
            return items.ContainsKey(Hash(path))?path:null;
        }
        internal byte[] Read(string name,int max)
        {
            var e=items[Hash(name)];
            if(e.Item2>max) throw new InvalidDataException("旧版资源超过大小限制："+name);
            file.Position=e.Item1;
            using(var reader=new BinaryReader(file,Encoding.UTF8,true)) return reader.ReadBytes(e.Item2);
        }
        internal void CopyTo(string name,Stream target)
        {
            var e=items[Hash(name)];
            file.Position=e.Item1;
            Archive.CopyExactly(file,target,e.Item2);
        }
        public void Dispose()=>file.Dispose();
    }
}
