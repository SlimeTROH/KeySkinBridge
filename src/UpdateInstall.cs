using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;

namespace KeySkin
{
    internal static class UpdateInstall
    {
        internal const string Command="--apply-keyskin-update";
        internal static string Image => Assembly.GetExecutingAssembly().Location;
        static string Cache => Path.Combine(UpdateSettings.Home,"Staging");
        const string Ack="KEYSKINBRIDGE_UPDATE_ACK";

        static void CheckFile(string path, UpdatePackage p)
        {
            if(new FileInfo(path).Length!=p.Target.Size) throw new InvalidDataException("目标程序大小不符。");
            p.Target.Check(File.ReadAllBytes(path));
            var id=AssemblyName.GetAssemblyName(path);
            if(id.Name!="MalodyKeyBridge" || id.Version.ToString(3)!=p.Version || new Version(p.Version)<=UpdateClient.Current)
                throw new InvalidDataException("程序标识或版本不符。");
        }
        static void Remove(string path)
        {
            try { if(File.Exists(path))File.Delete(path); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        static void Clean(string dir)
        {
            foreach(var name in new[]{"runner.exe","stable.json","new.exe"})Remove(Path.Combine(dir,name));
            try { Directory.Delete(dir,false); } catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
        internal static void CleanOld()
        {
            try
            {
                if(!Directory.Exists(Cache))return;
                foreach(var path in Directory.EnumerateDirectories(Cache))
                    if(Guid.TryParseExact(Path.GetFileName(path),"N",out _) &&
                        (File.GetAttributes(path)&FileAttributes.ReparsePoint)==0 &&
                        DateTime.UtcNow-Directory.GetLastWriteTimeUtc(path)>TimeSpan.FromHours(1))Clean(path);
            }
            catch(Exception e) when(!(e is OutOfMemoryException)) {}
        }

        // Never accept an arbitrary executable or a path from a network response.
        // Use the exact running image as the helper; the parent must still be alive
        // for the handshake and the target must still match when it is replaced.
        internal static void Begin(UpdateClient.Offer offer, byte[] bytes)
        {
            string target=Path.GetFullPath(Image);
            if(Path.GetExtension(target).ToLowerInvariant()!=".exe" || (File.GetAttributes(target)&(FileAttributes.ReadOnly|FileAttributes.ReparsePoint))!=0)
                throw new IOException("程序只读或是链接。请将新版另存到可写目录。");
            string id=Guid.NewGuid().ToString("N"), folder=Path.Combine(Cache,id);
            string probe=target+"."+id+".tmp";
            using(new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose)) {}
            Directory.CreateDirectory(folder);
            try
            {
                string next=Path.Combine(folder,"new.exe"), helper=Path.Combine(folder,"runner.exe");
                File.WriteAllBytes(next,bytes);
                var p=UpdatePackage.Verify(offer.Signed,UpdateClient.TrustKey);
                CheckFile(next,p);
                File.WriteAllBytes(Path.Combine(folder,"stable.json"),offer.Signed);
                File.Copy(target,helper);
                using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\KSB-ready-"+id))
                using(var proc=Process.Start(new ProcessStartInfo(helper,Command+" "+Process.GetCurrentProcess().Id+" \""+target+"\"")
                    {UseShellExecute=false,WorkingDirectory=folder}))
                {
                    if(!ready.WaitOne(8000))throw new IOException("无法启动更新助手。原程序未改动，可另存新版。");
                }
            }
            catch { Clean(folder); throw; }
        }

        internal static int Apply(string[] args)
        {
            try
            {
                if(args.Length!=3 || !int.TryParse(args[1],out int pid) || !Path.IsPathRooted(args[2]))return 2;
                string folder=Path.GetDirectoryName(Image), id=Path.GetFileName(folder);
                if(!Guid.TryParseExact(id,"N",out _) || !string.Equals(Image,Path.Combine(Cache,id,"runner.exe"),StringComparison.OrdinalIgnoreCase))return 2;
                string next=Path.Combine(folder,"new.exe"),target=Path.GetFullPath(args[2]);
                if(!target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || target.Equals(Image,StringComparison.OrdinalIgnoreCase))return 2;
                string manifest=Path.Combine(folder,"stable.json");
                if(new FileInfo(manifest).Length>UpdatePackage.MaxManifest)return 2;
                var p=UpdatePackage.Verify(File.ReadAllBytes(manifest),UpdateClient.TrustKey);
                CheckFile(next,p);
                var settings=UpdateSettings.Load();
                if(settings.Serial>p.Serial || settings.Serial==p.Serial && settings.LastDigest!=null && settings.LastDigest!=p.Target.Sha256)
                    return 2;
                using(var parent=Process.GetProcessById(pid))
                {
                    if(!string.Equals(parent.MainModule.FileName,target,StringComparison.OrdinalIgnoreCase))return 2;
                    using(var ready=EventWaitHandle.OpenExisting(@"Local\KSB-ready-"+id))ready.Set();
                    if(!parent.WaitForExit(60000))return 3;
                }
                string tmp=target+"."+id+".tmp", backup=target+"."+id+".bak";
                bool replaced=false;
                try
                {
                    File.Copy(next,tmp);
                    CheckFile(tmp,p);
                    var currentHash=UpdatePackage.Hash(File.ReadAllBytes(Image));
                    for(int attempt=0;;attempt++)
                    {
                        try
                        {
                            if((File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0 ||
                               new FileInfo(target).Length!=new FileInfo(Image).Length ||
                               UpdatePackage.Hash(File.ReadAllBytes(target))!=currentHash)
                                throw new InvalidDataException("程序已被替换，已取消本次更新。");
                            File.Replace(tmp,target,backup);
                            replaced=true;
                            break;
                        }
                        catch(IOException) when(attempt<15) {Thread.Sleep(200);}
                    }
                    p.Target.Check(File.ReadAllBytes(target));
                    string ackName=@"Local\KSB-started-"+id;
                    using(var signal=new EventWaitHandle(false,EventResetMode.ManualReset,ackName))
                    {
                        var info=new ProcessStartInfo(target){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(target)};
                        info.EnvironmentVariables[Ack]=ackName;
                        using(var child=Process.Start(info))
                        {
                            for(int i=0;i<300;i++)
                            {
                                if(signal.WaitOne(100))
                                {
                                    Remove(backup);Remove(next);Remove(manifest);
                                    return 0;
                                }
                                if(child.HasExited)throw new InvalidOperationException("新版在工作台就绪前退出。");
                            }
                            // Never terminate a live user session or remove the backup on a timeout.
                            throw new TimeoutException("新版尚未确认启动。旧版保留在 "+backup);
                        }
                    }
                }
                catch(Exception error)
                {
                    if(replaced && !(error is TimeoutException) && File.Exists(backup) &&
                        UpdatePackage.Hash(File.ReadAllBytes(target))==p.Target.Sha256)
                    {
                        File.Replace(backup,target,null);
                        throw new IOException("新版启动失败，已还原上一版。请重新打开转换器。",error);
                    }
                    throw;
                }
                finally { Remove(tmp); }
            }
            catch(Exception ex)
            {
                System.Windows.MessageBox.Show("更新未完成。\n"+ex.Message,"KeySkinBridge");
                return 1;
            }
        }
        internal static void Started()
        {
            var name=Environment.GetEnvironmentVariable(Ack);
            if(name==null || !name.StartsWith(@"Local\KSB-started-",StringComparison.Ordinal))return;
            Environment.SetEnvironmentVariable(Ack,null);
            try { using(var done=EventWaitHandle.OpenExisting(name))done.Set(); }
            catch(WaitHandleCannotBeOpenedException) {}
        }
    }
}
