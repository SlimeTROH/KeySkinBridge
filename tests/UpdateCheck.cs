// Compiled only by verify-update.ps1. Stubs remove GUI interaction without
// bypassing the production signature, download, installer or launch handshake.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;

#if NEW_BINARY
[assembly:AssemblyVersion("8.7.2.0")]
[assembly:AssemblyFileVersion("8.7.2.0")]
#else
[assembly:AssemblyVersion("8.7.1.0")]
[assembly:AssemblyFileVersion("8.7.1.0")]
#endif
namespace KeySkin
{
    internal static class DesktopApp
    {
        internal static Stream Resource(string name)=>Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
    }
    internal static class UpdateCheck
    {
        static void Require(bool ok,string message){if(!ok)throw new InvalidDataException(message);}
        static void Reject(Action check)
        {
            try {check();}catch(Exception){return;}
            throw new Exception("Expected rejection");
        }
        static string Folder=>Environment.GetEnvironmentVariable("KSB_TEST");
        static byte[] Read(string n)=>File.ReadAllBytes(Path.Combine(Folder,"bundle",n));
        public static int Main(string[] args)
        {
            if(args.Length>0 && args[0]==UpdateInstall.Command)return UpdateInstall.Apply(args);
#if NEW_BINARY
            if(Environment.GetEnvironmentVariable("KSB_ROLLBACK")=="1")return 9;
            UpdateInstall.Started();
            File.WriteAllText(Path.Combine(Folder,"started.txt"),UpdateInstall.Image);
#else
            int requests=0;
            bool corrupt=false,offline=false;
            var settings=new UpdateSettings{Network="Direct",Pages="ksb-test.pages.dev"};
            var calls=new List<string>();
            var client=new UpdateClient(settings,(url,limit,progress,token)=>{
                calls.Add(url.Host);
                if(url.Host=="cnb.cool" || offline && url.Host=="github.com")throw new IOException("offline");
                string file=Path.GetFileName(url.LocalPath);
                var bytes=Read(file);
                if(file.StartsWith("delta-") && corrupt)bytes[0]^=1;
                if(file=="update.zip")requests++;
                return bytes;
            });
            var offer=client.Check(CancellationToken.None);
            Require(offer.Source=="GitHub" && calls.Contains("cnb.cool"),"fallback from CNB");
            offline=true;
            Require(client.Check(CancellationToken.None).Source=="Pages","Pages fallback");
            offline=false;
            var old=File.ReadAllBytes(UpdateInstall.Image);
            byte[] restored=client.Get(offer,old,null,CancellationToken.None);
            Require(requests==0 && restored.SequenceEqual(Read(UpdatePackage.Exe)),"wrong delta");
            corrupt=true;
            Require(client.Get(offer,old,null,CancellationToken.None).SequenceEqual(restored) && requests==1,"bad patch fallback");
            Require(client.Get(offer,new byte[]{1},null,CancellationToken.None).SequenceEqual(restored) && requests==2,"unknown base");
            Require(!UpdateClient.Allowed(new Uri("https://github.com.attacker.invalid/download"),null),"redirect");
            Require(!UpdateClient.Allowed(new Uri("http://github.com/download"),null),"http");
            var raw=Read("stable.json");
            var json=UpdatePackage.Json();
            var env=json.Deserialize<UpdatePackage.Envelope>(System.Text.Encoding.UTF8.GetString(raw));
            var data=Convert.FromBase64String(env.Payload);
            data[6]^=1;env.Payload=Convert.ToBase64String(data);
            Reject(()=>UpdatePackage.Verify(System.Text.Encoding.UTF8.GetBytes(json.Serialize(env)),UpdateClient.TrustKey));
            var bad=Read("update.zip");bad[4]^=2;Reject(()=>offer.Package.Unpack(bad));
            settings.Serial=offer.Package.Serial+1;Reject(()=>client.Check(CancellationToken.None));
            settings.Serial=0;
            client.Remember(offer);
            settings.Save();
            Require(UpdateSettings.Load().LastDigest==offer.Package.Target.Sha256,"settings");
            Require(new UpdateSettings{Network="Direct"}.GetProxy()==null,"direct");
            var test=new UpdateSettings{Network="Custom",Proxy="http://127.0.0.1:7890"};
            Require(test.GetProxy().GetProxy(new Uri("https://github.com")).Port==7890,"proxy");
            test.Proxy="http://user:pw@localhost:5050";Reject(()=>test.GetProxy());
            Console.WriteLine("Validated delta, full fallback, signature, rollback guard, proxy routing and mirrors");
            UpdateInstall.Begin(offer,restored);
#endif
            return 0;
        }
    }
}
