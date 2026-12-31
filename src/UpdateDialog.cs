using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace KeySkin
{
    internal sealed class UpdateDialog : Screen
    {
        readonly Window owner;
        readonly Studio studio;
        readonly Button launch;
        readonly DispatcherTimer timer;
        readonly string[] sources={"Auto","CNB","GitHub","Pages"}, networks={"System","Direct","Custom"};
        UpdateSettings settings=UpdateSettings.Load();
        UpdateClient.Offer offer,pending;
        byte[] download;
        Window dialog;
        CancellationTokenSource working;
        bool applying, startup=true;
        public UpdateDialog(Window owner, Studio studio) : base("UpdateDialog.xaml")
        {
            this.owner=owner;this.studio=studio;
            launch=(Button)studio.Root.FindName("Updates");
            launch.Click+=(s,e)=>Open();
            Text("Current").Text="当前 v"+UpdateClient.Current;
            Select("Source").ItemsSource=new[]{"自动切换","国内 · CNB","GitHub","Cloudflare Pages"};
            Select("Network").ItemsSource=new[]{"跟随系统代理","直接连接","指定 HTTP 代理"};
            Select("Network").SelectionChanged+=(s,e)=>Show("Proxy",Select("Network").SelectedIndex==2);
            Select("Source").SelectedIndex=Math.Max(0,Array.IndexOf(sources,settings.Source));
            Select("Network").SelectedIndex=Math.Max(0,Array.IndexOf(networks,settings.Network));
            Box("Proxy").Text=string.IsNullOrEmpty(settings.Proxy)?"http://127.0.0.1:7890":settings.Proxy;
            Toggle("Auto").IsChecked=settings.Auto;
            Toggle("Later").IsChecked=settings.OnExit;
            Toggle("Later").Click+=(s,e)=>Btn("Install").Content=On("Later")?"下载更新":"更新并重启";
            Click("Close",()=>dialog.Close());
            Click("Check",async ()=>await Check(false));
            Click("Install",async ()=>await Install());
            Click("Skip",()=>{settings.Skip=offer.Package.Version;offer=null;ShowOffer();dialog.Close();});
            Present();
            timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(3)};
            timer.Tick+=async(s,e)=>{
                if(dialog!=null || working!=null || pending!=null)return;
                bool first=startup;
                startup=false;
                timer.Interval=TimeSpan.FromHours(12);
                if(settings.Auto && (first || !studio.IsBusy)) await Check(true);
            };
            owner.Closed+=(s,e)=>{timer.Stop();working?.Cancel();};
        }
        internal void Start()
        {
            UpdateInstall.Started();
            Task.Run((Action)UpdateInstall.CleanOld);
            timer.Start();
        }
        void ShowOffer()
        {
            launch.Content=offer==null?"检查更新":"新版 v"+offer.Package.Version;
            launch.FontWeight=offer==null?FontWeights.Normal:FontWeights.Bold;
            launch.ToolTip=offer==null?"版本、下载线路与代理":"发现可用更新，点击查看发布说明";
            launch.Style=(Style)studio.Root.FindResource(offer==null?"Quiet":"Action");
            if(offer==null) launch.Foreground=Color("Mint");
            else launch.ClearValue(Control.ForegroundProperty);
        }
        void Open()
        {
            if(dialog!=null)return;
            if(pending!=null)
            {
                if(MessageBox.Show(owner,"退出时将自动安装新版。要取消这次安装吗？","软件更新",MessageBoxButton.YesNo)==MessageBoxResult.Yes)
                {pending=null;download=null;ShowOffer();}
                return;
            }
            dialog=new Window {Owner=owner,Title="KeySkinBridge · 软件更新",Content=Root,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,
                ShowInTaskbar=false,Width=524,SizeToContent=SizeToContent.Height,Background=Color("Panel")};
            DesktopApp.UseDarkTitleBar(dialog);
            dialog.Closed+=(s,e)=>{
                working?.Cancel();
                try { Save(); } catch(Exception ex) {MessageBox.Show(owner,ex.Message,"设置未保存");}
                dialog.Content=null; dialog=null;
            };
            Present();
            if(working!=null) Status("正在检查更新…","");
            else if(offer==null && startup && settings.Auto) _=Check(true);
            dialog.ShowDialog();
        }
        void Save()
        {
            var prefs=new UpdateSettings { Network=networks[Select("Network").SelectedIndex],Proxy=Box("Proxy").Text.Trim() };
            if(prefs.Network=="Custom")prefs.GetProxy();
            settings.Network=prefs.Network;settings.Proxy=prefs.Network=="Custom"?prefs.Proxy:"";
            settings.Source=sources[Select("Source").SelectedIndex];
            settings.Auto=On("Auto"); settings.OnExit=On("Later");
            settings.Save();
        }
        void Status(string status,string details)
        {
            Text("Status").Text=status;
            Text("Details").Text=details;
        }
        void Present()
        {
            bool found=offer!=null;
            Show("Skip",found); Show("Install",found); Show("Later",found);
            Btn("Install").Content=On("Later")?"下载更新":"更新并重启";
            if(found)
            {
                string mode="完整包";
                try
                {
                    var hash=UpdatePackage.Hash(File.ReadAllBytes(UpdateInstall.Image));
                    foreach(var patch in offer.Package.Patches)
                        if(patch.FromSha256==hash)mode="增量包 "+Math.Ceiling(patch.Size/1024d)+" KiB";
                }catch(IOException){}
                Status("v"+offer.Package.Version+"    ·    "+offer.Source+"    ·    "+mode,offer.Package.Notes??"");
            }
            else Status("检查稳定版更新","优先下载增量包，无法使用时自动切换完整包。");
        }
        CancellationToken Busy(bool active)
        {
            foreach(string name in new[]{"Check","Install","Skip","Later","Auto","Source","Network","Proxy"})
                Get<FrameworkElement>(name).IsEnabled=!active;
            Btn("Close").Content=active?"取消":"关闭";
            if(active) {working=new CancellationTokenSource();return working.Token;}
            working?.Dispose();working=null;
            Show("Meter",false);
            return CancellationToken.None;
        }
        async Task Check(bool background)
        {
            if(working!=null)return;
            var token=Busy(true);
            try
            {
                startup=false;
                timer.Interval=TimeSpan.FromHours(12);
                if(!background) Save();

                Status("正在检查更新…","连接可用的发布源并验证签名。");
                var client=await Task.Run(()=>new UpdateClient(settings),token);
                var found=await Task.Run(()=>client.Check(token),token);
                if(token.IsCancellationRequested)return;
                client.Remember(found);
                settings.Save();
                offer=new Version(found.Package.Version)>UpdateClient.Current && (!background || settings.Skip!=found.Package.Version)?found:null;
                ShowOffer();
                Present();
                if(offer==null)Status("没有可用的新版本","已通过 "+found.Source+" 验证发布清单。");
            }
            catch(Exception ex)
            {
                if(!token.IsCancellationRequested)
                    Status("暂时无法检查更新",UpdateClient.Reason(ex)+"\n请检查线路或代理设置，稍后再试。");
            }
            finally {Busy(false);}
        }
        async Task Install()
        {
            if(offer==null || working!=null)return;
            if(studio.IsBusy){Status("工作台正在处理文件","请完成当前任务后再更新。");return;}
            if(!On("Later") && studio.HasJobs && MessageBox.Show(dialog,"重启会清空当前队列和未保存的设置。确定立即更新吗？","软件更新",
                MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
            var token=Busy(true);
            try
            {
                Save();
                var meter=Get<ProgressBar>("Meter");meter.Value=0;Show("Meter",true);
                var current=offer;
                Action<string,int,int> report=(label,n,size)=>owner.Dispatcher.BeginInvoke(new Action(()=>{
                    if(token.IsCancellationRequested || working==null || working.Token!=token)return;
                    meter.Value=100d*n/size;
                    Status("正在下载 v"+current.Package.Version,label+"   "+n/1024+" / "+(size+1023)/1024+" KiB");
                }));
                var bytes=await Task.Run(()=>new UpdateClient(settings).Get(current,File.ReadAllBytes(UpdateInstall.Image),report,token));
                if(token.IsCancellationRequested || dialog==null)return;
                download=bytes;pending=current;launch.Content="退出时更新";
                bool later=On("Later");
                dialog.Close();
                if(!later && !studio.IsBusy)owner.Close();
            }
            catch(Exception ex)
            {
                if(!token.IsCancellationRequested)Status("未安装，已保留当前版本",UpdateClient.Reason(ex));
            }
            finally { Busy(false); }
        }
        internal void BeforeClose()
        {
            if(pending==null || applying)return;
            applying=true;
            try {UpdateInstall.Begin(pending,download);}
            catch(Exception ex)
            {
                var picker=new SaveFileDialog { FileName="MalodyKeyBridge-"+pending.Package.Version+".exe",Filter="应用程序|*.exe" };
                if(MessageBox.Show(owner,ex.Message+"\n要把校验通过的新版另存为新文件吗？","无法原地更新",
                    MessageBoxButton.YesNo)==MessageBoxResult.Yes && picker.ShowDialog(owner)==true)
                {
                    try
                    {
                        pending.Package.Target.Check(download);
                        using(var f=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write))f.Write(download,0,download.Length);
                    }
                    catch(Exception err){MessageBox.Show(owner,err.Message,"另存失败");}
                }
            }
        }
    }
}
