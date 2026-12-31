using System;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Linq;
using System.Text;
using System.Collections.Generic;

namespace KeySkin
{
    internal static class Pack
    {
        public static int Main(string[] args)
        {
            try
            {
                if(args.Length<6)throw new ArgumentException("Pack.exe NEW_EXE OUTPUT NOTES PUBLIC_KEY PRIVATE_DPAPI PAGES_OR_DASH [BASE_EXES...]");
                string exe=args[0], folder=args[1];
                var name=AssemblyName.GetAssemblyName(exe);
                if(name.Name!="MalodyKeyBridge" || name.Version.Revision!=0)throw new InvalidDataException("Unexpected binary name or revision.");
                var v=name.Version.ToString(3);
                var to=File.ReadAllBytes(exe);
                if(to.Length>UpdatePackage.MaxBytes)throw new InvalidDataException("Binary too large.");
                var keys=File.ReadAllText(args[3]).Trim();
                var notes=File.ReadAllText(args[2]);
                var files=new Dictionary<string,byte[]>();
                var patches=new List<UpdateAsset>();
                var stamp=DateTimeOffset.UtcNow;
                var package=new UpdatePackage { Id=UpdatePackage.Product,Version=v,Notes=notes,
                    Serial=stamp.ToUnixTimeSeconds(),Expires=stamp.AddDays(365).ToUnixTimeSeconds(),
                    Pages=args[5]=="-"?null:args[5],Target=UpdateAsset.Describe(UpdatePackage.Exe,to) };
                if(package.Pages!=null && !UpdatePackage.ValidPages(package.Pages))throw new ArgumentException("Use an exact *.pages.dev hostname.");
                using(var ms=new MemoryStream())
                {
                    using(var zip=new ZipArchive(ms,ZipArchiveMode.Create,true))
                    using(var item=zip.CreateEntry(UpdatePackage.Exe,CompressionLevel.Optimal).Open())item.Write(to,0,to.Length);
                    files["update.zip"]=ms.ToArray();
                }
                package.Full=UpdateAsset.Describe("update.zip",files["update.zip"]);
                foreach(var path in args.Skip(6).Take(3))
                {
                    if(AssemblyName.GetAssemblyName(path).Version>=name.Version)throw new InvalidOperationException("Expected an earlier version.");
                    var from=File.ReadAllBytes(path);
                    var patch=WindowsDelta.Create(from,to);
                    if(patch.Length>=package.Full.Size*.7)continue;
                    var origin=UpdatePackage.Hash(from);
                    string file="delta-"+origin+".bin";
                    files.Add(file,patch);
                    patches.Add(UpdateAsset.Describe(file,patch,origin));
                    Console.WriteLine("v"+AssemblyName.GetAssemblyName(path).Version.ToString(3)+" -> v"+v+"  "+patch.Length+" bytes");
                }
                package.Patches=patches.ToArray();
                var json=UpdatePackage.Json();
                var payload=Encoding.UTF8.GetBytes(json.Serialize(package));
                byte[] signature;
                using(var rsa=new RSACryptoServiceProvider(new CspParameters(24){Flags=CspProviderFlags.CreateEphemeralKey}))
                {
                    byte[] blob=ProtectedData.Unprotect(File.ReadAllBytes(args[4]),null,DataProtectionScope.CurrentUser);
                    try {rsa.ImportCspBlob(blob);}finally{Array.Clear(blob,0,blob.Length);}
                    if(rsa.ToXmlString(false)!=keys)throw new CryptographicException("Local signing key does not match the pinned public key.");
                    signature=rsa.SignData(payload,CryptoConfig.MapNameToOID("SHA256"));
                }
                var envelope=new UpdatePackage.Envelope{Payload=Convert.ToBase64String(payload),Signature=Convert.ToBase64String(signature)};
                files["stable.json"]=Encoding.UTF8.GetBytes(json.Serialize(envelope));
                var signed=UpdatePackage.Verify(files["stable.json"],keys);
                signed.Unpack(files["update.zip"]);
                foreach(var a in signed.Patches)
                {
                    var source=args.Skip(6).Select(File.ReadAllBytes).First(b=>UpdatePackage.Hash(b)==a.FromSha256);
                    signed.Restore(source,a,files[a.File]);
                }
                files[UpdatePackage.Exe]=to;
                Directory.CreateDirectory(folder);
                foreach(var f in files)File.WriteAllBytes(Path.Combine(folder,f.Key),f.Value);
                File.WriteAllLines(Path.Combine(folder,"SHA256SUMS.txt"),files.Select(f=>UpdatePackage.Hash(f.Value)+"  "+f.Key),Encoding.ASCII);
                Console.WriteLine("Verified release v"+v+"  "+package.Full.Size+" bytes (full).");
                return 0;
            }
            catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        }
    }
}
