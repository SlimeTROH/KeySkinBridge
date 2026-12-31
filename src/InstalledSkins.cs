using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace KeySkin
{
    internal sealed class InstalledSkins : Screen
    {
        internal sealed class Entry
        {
            public string Name { get; set; }
            public string Location { get; set; }
            public int Keys { get; set; }
            public string Creator { get; set; }
            public string Badge => Keys+"K";
        }
        static string Remembered=>Path.Combine(UpdateSettings.Home,"skin-library.txt");
        internal static string[] Locate()
        {
            var roots=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string value)
            {
                if(string.IsNullOrWhiteSpace(value))return;
                try
                {
                    string dir=Path.GetFullPath(value);
                    if(Directory.Exists(Path.Combine(dir,"skin")))dir=Path.Combine(dir,"skin");
                    if(Directory.Exists(dir) && !string.Equals(Path.GetPathRoot(dir),dir,StringComparison.OrdinalIgnoreCase))roots.Add(dir);
                }
                catch(Exception e)when(!(e is OutOfMemoryException)){}
            }
            if(File.Exists(Remembered))try {Add(File.ReadAllText(Remembered));}catch(IOException){}catch(UnauthorizedAccessException){}
            Add(Environment.GetEnvironmentVariable("KEYBRIDGE_MALODYV_DIR"));
            var steam=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Steam(string path)
            {
                if(!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))steam.Add(path);
            }
            try
            {
                Steam(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam","SteamPath",null)as string);
                Steam(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam","InstallPath",null)as string);
            }catch(System.Security.SecurityException){}
            foreach(var folder in steam.ToArray())
            {
                var vdf=Path.Combine(folder,@"steamapps\libraryfolders.vdf");
                try
                {
                    if(File.Exists(vdf) && new FileInfo(vdf).Length<1048576)
                        foreach(Match m in Regex.Matches(File.ReadAllText(vdf),@"(?im)^\s*""(?:path|\d+)""\s*""([^""]+)"""))
                            Steam(m.Groups[1].Value.Replace(@"\\",@"\"));
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            foreach(var drive in DriveInfo.GetDrives())
            {
                if(drive.DriveType!=DriveType.Fixed)continue;
                foreach(var name in new[]{"Steam","SteamLibrary",@"Program Files (x86)\Steam"})Steam(Path.Combine(drive.Name,name));
                Add(Path.Combine(drive.Name,@"MalodyV\skin"));
                Add(Path.Combine(drive.Name,@"Malody V\skin"));
            }
            foreach(var folder in steam)
                foreach(var name in new[]{"MalodyV","Malody V"})Add(Path.Combine(folder,@"steamapps\common",name,"skin"));
            var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach(var path in new[]{@"AppData\LocalLow\Mugzone\Malody V\skin",@"Downloads\Malody V\skin",@"Downloads\MalodyV\skin",@"Documents\Malody V\skin"})
                Add(Path.Combine(home,path));
            Add(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"skin"));
            return roots.ToArray();
        }
        internal static List<Entry> Scan(IEnumerable<string> roots,Action<string> log)
        {
            var found=new List<Entry>();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string dir in roots)
            {
                try
                {
                    var sub=Directory.GetDirectories(dir);
                    foreach(string path in new[]{dir}.Concat(sub))
                    {
                        if(!seen.Add(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0 ||
                            !File.Exists(Path.Combine(path,"info.asm")))continue;
                        try
                        {
                            using(var archive=new Archive(path,null,true))
                            {
                                var meta=new VMsg(archive.Read("info.asm",16<<20)).M(1);
                                int keys=archive.VKeyCount("info.asm",meta);
                                string name=meta.S(1);
                                found.Add(new Entry { Location=path,Keys=keys,Name=string.IsNullOrWhiteSpace(name)?Path.GetFileName(path):name,
                                    Creator=meta.S(3) });
                            }
                        }
                        catch(Exception e)when(!(e is OutOfMemoryException)){log(Path.GetFileName(path)+" · "+e.Message);}
                    }
                }
                catch(Exception e)when(!(e is OutOfMemoryException)){log(e.Message);}
            }
            return found.OrderBy(s=>s.Keys).ThenBy(s=>s.Name).ToList();
        }
        readonly Window dialog;
        readonly ListBox list;
        readonly List<Entry> library;
        public bool Attach=>On("Attach");
        public IEnumerable<string> Selected=>list.SelectedItems.Cast<Entry>().Select(i=>i.Location);
        internal InstalledSkins(Window owner,List<Entry> entries):base("InstalledSkins.xaml")
        {
            library=entries;
            list=Get<ListBox>("Skins");
            dialog=new Window{Owner=owner,Title="本机 Malody V 皮肤",Content=Root,Background=Color("Panel"),
                Width=610,Height=Math.Min(580,SystemParameters.WorkArea.Height),MinWidth=475,MinHeight=385,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
            DesktopApp.UseDarkTitleBar(dialog);
            void Filter()
            {
                string needle=Box("Filter").Text.Trim();
                var all=library.Where(item=>(item.Name+" "+item.Creator+" "+item.Badge).IndexOf(needle,StringComparison.OrdinalIgnoreCase)>=0).ToList();
                list.ItemsSource=all;
                Text("Summary").Text=all.Count==0 ? "没有匹配项，请选择游戏目录或 skin 文件夹。" : all.Count+" 款 Key 皮肤 · 支持按住 Ctrl 或 Shift 多选";
                Btn("Pick").IsEnabled=false;
            }
            list.SelectionChanged+=(s,e)=>{Btn("Pick").IsEnabled=list.SelectedItems.Count>0;};
            list.MouseDoubleClick+=(s,e)=>{if(list.SelectedItems.Count>0 && ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject)!=null)dialog.DialogResult=true;};
            Box("Filter").TextChanged+=(s,e)=>Filter();
            Click("Cancel",()=>dialog.Close());
            Click("Pick",()=>dialog.DialogResult=true);
            Click("Browse",async ()=>{
                var picked=DesktopApp.Folder(dialog,"选择 Malody V 安装目录或 skin 文件夹");
                if(picked==null)return;
                if(Directory.Exists(Path.Combine(picked,"skin")))picked=Path.Combine(picked,"skin");
                Btn("Browse").IsEnabled=false;
                var items=await Task.Run(()=>Scan(new[]{picked},_=>{}));
                Btn("Browse").IsEnabled=true;
                if(items.Count==0){Text("Summary").Text="此目录未找到可读取的 Key 皮肤。";return;}
                try {Directory.CreateDirectory(UpdateSettings.Home);File.WriteAllText(Remembered,picked);}
                catch(IOException){}catch(UnauthorizedAccessException){}
                library.AddRange(items.Where(i=>!library.Any(j=>j.Location.Equals(i.Location,StringComparison.OrdinalIgnoreCase))).ToArray());
                Box("Filter").Clear();Filter();
            });
            dialog.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape)dialog.Close();};
            dialog.Loaded+=(s,e)=>Box("Filter").Focus();
            Filter();
        }
        internal bool Pick()=>dialog.ShowDialog()==true;
    }
    internal sealed partial class Studio
    {
        async void FromLibrary()
        {
            if(Busy)return;
            var issues=new List<string>();
            SetMode(Mode.Reading);
            List<InstalledSkins.Entry> entries;
            try {entries=await Task.Run(()=>InstalledSkins.Scan(InstalledSkins.Locate(),issues.Add));}
            catch(Exception ex){Status(ex.Message,"Error");return;}
            finally {SetMode(Mode.Idle);}
            var picker=new InstalledSkins(Owner,entries);
            if(!picker.Pick())return;
            foreach(string issue in issues.Take(5))Append("本机皮肤 · "+issue,true);
            var files=picker.Selected.ToArray();
            SelectTarget(ConvertTarget.MalodyV);
            if(picker.Attach)SetHudFlags(true,true,true);
            else if(simulation.HasAnyOutput)SetHudFlags(false,false,false);
            if(!manualPath)
            {
                string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads");
                if(!Directory.Exists(dir))dir=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                output.Text=Path.Combine(dir,"Malody V 皮肤");
                manualPath=true;
            }
            await Add(files);
            if(picker.Attach)SwitchRightTab(RightTab.Sim);
        }
    }
}
