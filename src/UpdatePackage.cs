using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace KeySkin
{
    // Both the Windows packager and the portable client compile this file.
    internal sealed class UpdateAsset
    {
        public string File { get; set; }
        public string Sha256 { get; set; }
        public int Size { get; set; }
        public string FromSha256 { get; set; }

        internal static UpdateAsset Describe(string name, byte[] bytes, string from=null) =>
            new UpdateAsset { File=name, Sha256=UpdatePackage.Hash(bytes), Size=bytes.Length, FromSha256=from };

        internal void Check(byte[] bytes)
        {
            if (bytes.Length!=Size || UpdatePackage.Hash(bytes)!=Sha256)
                throw new InvalidDataException("文件大小或 SHA-256 校验失败。");
        }
    }

    internal sealed class UpdatePackage
    {
        public const int MaxManifest=128*1024, MaxBytes=32*1024*1024;
        public const string Exe="MalodyKeyBridge.exe", Product="KeySkinBridge/windows/stable/1";
        public string Id { get; set; }
        public string Version { get; set; }
        public long Serial { get; set; }
        public long Expires { get; set; }
        public string Notes { get; set; }
        public string Pages { get; set; }
        public UpdateAsset Target { get; set; }
        public UpdateAsset Full { get; set; }
        public UpdateAsset[] Patches { get; set; }
        public sealed class Envelope
        {
            public string Payload { get; set; }
            public string Signature { get; set; }
        }
        internal static string Hash(byte[] data)
        {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant();
        }
        internal static bool ValidPages(string host) => !string.IsNullOrEmpty(host) &&
            Regex.IsMatch(host,@"\A[a-z0-9][a-z0-9-]{0,62}\.pages\.dev\z");
        internal static bool ValidHash(string s) => s!=null && Regex.IsMatch(s,@"\A[0-9a-f]{64}\z");
        static bool Valid(UpdateAsset a) => a!=null && a.Size>0 && a.Size<=MaxBytes && ValidHash(a.Sha256);
        internal static JavaScriptSerializer Json() => new JavaScriptSerializer { MaxJsonLength=MaxManifest, RecursionLimit=8 };
        internal static UpdatePackage Verify(byte[] data, string key)
        {
            if(data==null || data.Length==0 || data.Length>MaxManifest) throw new InvalidDataException("更新清单大小无效。");
            var reader=Json();
            var envelope=reader.Deserialize<Envelope>(Encoding.UTF8.GetString(data));
            if (envelope==null) throw new InvalidDataException("更新清单格式无效。");
            var payload=Convert.FromBase64String(envelope.Payload);
            using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
            {
                rsa.FromXmlString(key);
                if(!rsa.VerifyData(payload,CryptoConfig.MapNameToOID("SHA256"),Convert.FromBase64String(envelope.Signature)))
                    throw new CryptographicException("更新签名无效。");
            }
            var p=reader.Deserialize<UpdatePackage>(Encoding.UTF8.GetString(payload));
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if(p==null || p.Id!=Product || p.Serial<=0 || p.Serial>now+86400 || p.Expires<=now ||
                p.Expires<=p.Serial || p.Expires-p.Serial>366L*86400 ||
                !System.Version.TryParse(p.Version,out var ver) || ver.Build<0 || ver.Revision>=0 || ver.ToString(3)!=p.Version ||
                !Valid(p.Target) || p.Target.File!=Exe || !Valid(p.Full) || p.Full.File!="update.zip" ||
                !string.IsNullOrEmpty(p.Pages) && !ValidPages(p.Pages) ||
                p.Patches==null || p.Patches.Length>8 || p.Patches.Any(a=>!Valid(a) || !ValidHash(a.FromSha256) ||
                    a.File!="delta-"+a.FromSha256+".bin" || a.Size>=p.Full.Size))
                throw new InvalidDataException("更新清单不符合要求或已经过期。");
            return p;
        }

        internal byte[] Unpack(byte[] data)
        {
            Full.Check(data);
            using(var zip=new ZipArchive(new MemoryStream(data,false),ZipArchiveMode.Read))
            {
                if(zip.Entries.Count!=1 || zip.Entries[0].FullName!=Exe || zip.Entries[0].Length!=Target.Size)
                    throw new InvalidDataException("完整包内容无效。");
                byte[] result=new byte[Target.Size];
                using(var stream=zip.Entries[0].Open())
                using(var reader=new BinaryReader(stream))
                {
                    int at=0,n;
                    while(at<result.Length && (n=reader.Read(result,at,result.Length-at))>0) at+=n;
                    if(at!=result.Length || stream.ReadByte()!=-1) throw new InvalidDataException("完整包长度无效。");
                }
                Target.Check(result);
                return result;
            }
        }

        internal byte[] Restore(byte[] source, UpdateAsset patch, byte[] data)
        {
            if(!Patches.Contains(patch) || Hash(source)!=patch.FromSha256)
                throw new InvalidDataException("本地程序与增量包不匹配。");
            patch.Check(data);
            var bytes=WindowsDelta.Apply(source,data,Target.Size);
            Target.Check(bytes);
            return bytes;
        }
    }

    internal static class WindowsDelta
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public IntPtr Data; public UIntPtr Size; public int Editable; }
        [StructLayout(LayoutKind.Sequential)]
        struct Output { public IntPtr Data; public UIntPtr Size; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public long FileTypes, FileType, Flags;
            public UIntPtr Size;
            public System.Runtime.InteropServices.ComTypes.FILETIME Time;
            public uint Algorithm, HashLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst=32)] public byte[] Hash;
        }
        [DllImport("msdelta.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool GetDeltaInfoB(Input delta, out Header info);
        [DllImport("msdelta.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool ApplyDeltaB(long flags,Input source,Input delta,out Output output);
        [DllImport("msdelta.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool DeltaFree(IntPtr data);
#if UPDATE_PACKAGER
        [DllImport("msdelta.dll", ExactSpelling=true), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern bool CreateDeltaB(long type,long flags,long reset,Input source,Input target,
            Input a,Input b,Input c,IntPtr time,uint hash,out Output output);
        internal static byte[] Create(byte[] original,byte[] target) => WithBuffers(original,target,(a,b) =>
        {
            if(!CreateDeltaB(1,0,0,a,b,default,default,default,IntPtr.Zero,0,out var outp))
                throw new InvalidDataException("生成增量包失败。");
            return Copy(outp);
        });
#endif
        internal static byte[] Apply(byte[] original,byte[] patch,int expected) => WithBuffers(original,patch,(a,b) =>
        {
            if(!GetDeltaInfoB(b,out var header) || header.FileTypes!=1 || header.FileType!=1 ||
                header.Size.ToUInt64()!=(ulong)expected || !ApplyDeltaB(0,a,b,out var outp))
                throw new InvalidDataException("无法还原增量包。");
            return Copy(outp);
        });
        static byte[] WithBuffers(byte[] a,byte[] b,Func<Input,Input,byte[]> use)
        {
            GCHandle x=default,y=default;
            try
            {
                x=GCHandle.Alloc(a,GCHandleType.Pinned);
                y=GCHandle.Alloc(b,GCHandleType.Pinned);
                return use(new Input{Data=x.AddrOfPinnedObject(),Size=(UIntPtr)a.Length},
                    new Input{Data=y.AddrOfPinnedObject(),Size=(UIntPtr)b.Length});
            }
            finally { if(y.IsAllocated)y.Free();if(x.IsAllocated)x.Free(); }
        }
        static byte[] Copy(Output output)
        {
            try
            {
                if(output.Size.ToUInt64()>UpdatePackage.MaxBytes) throw new InvalidDataException("还原文件过大。");
                var bytes=new byte[(int)output.Size.ToUInt64()];
                Marshal.Copy(output.Data,bytes,0,bytes.Length);
                return bytes;
            }
            finally { DeltaFree(output.Data); }
        }
    }
}
