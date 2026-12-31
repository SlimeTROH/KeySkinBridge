using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;

namespace KeySkin
{
    internal sealed class UpdateSettings
    {
        public bool Auto {get; set;} = true;
        public string Source {get; set;} = "Auto";
        public string Network {get; set;} = "System";
        public string Proxy {get; set;} = "";
        public string LastSource {get; set;}
        public string Skip {get; set;}
        public long LastCheck {get; set;}
        public long Serial {get; set;}
        public string LastVersion {get; set;}
        public string LastDigest {get; set;}
        public string Pages {get; set;} = UpdateClient.DefaultPages;
        public bool OnExit {get;set;}
        internal static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KeySkinBridge");
        internal static string Config => Path.Combine(Home,"updates.json");
        internal static UpdateSettings Load()
        {
            try {
                if(new FileInfo(Config).Length<16384)
                {
                    var result=UpdatePackage.Json().Deserialize<UpdateSettings>(File.ReadAllText(Config))??new UpdateSettings();
                    if(!UpdatePackage.ValidPages(result.Pages))result.Pages=UpdateClient.DefaultPages;
                    return result;
                }
            } catch(Exception e) when(!(e is OutOfMemoryException)) {}
            return new UpdateSettings();
        }
        internal void Save()
        {
            Directory.CreateDirectory(Home);
            string temp=Config+"."+Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(temp,UpdatePackage.Json().Serialize(this));
                if(File.Exists(Config)) File.Replace(temp,Config,null);
                else File.Move(temp,Config);
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
        internal IWebProxy GetProxy()
        {
            if(Network=="Direct") return null;
            if(Network!="Custom") return WebRequest.GetSystemWebProxy();
            if(!Uri.TryCreate(Proxy,UriKind.Absolute,out var uri) || uri.Scheme!="http" || uri.Port<1 ||
                uri.UserInfo!="" || uri.AbsolutePath!="/" || uri.Query!="" || uri.Fragment!="")
                throw new InvalidDataException("HTTP 代理请填写 http://地址:端口，不能包含账号、密码或路径。");
            return new WebProxy(uri,false);
        }
    }

    internal sealed class UpdateClient
    {
        internal const string DefaultPages="maniabridge.pages.dev";
        internal const string Repo="SlimeTROH/KeySkinBridge", Mirror="SlimeTROH/ManiaBridge";
        internal const string Github="https://github.com/"+Repo+"/releases/";
        internal const string Cnb="https://cnb.cool/"+Mirror+"/-/";
        internal static readonly Version Current=new Version(Assembly.GetExecutingAssembly().GetName().Version.ToString(3));
        internal static string TrustKey
        {
            get { using(var reader=new StreamReader(DesktopApp.Resource("UpdateKey.txt"))) return reader.ReadToEnd().Trim(); }
        }
        readonly UpdateSettings settings;
        readonly IWebProxy proxy;
        readonly string key;
        readonly Func<Uri,int,Action<int>,CancellationToken,byte[]> fetch;
        internal sealed class Offer
        {
            internal UpdatePackage Package;
            internal string Source;
            internal byte[] Signed;
        }
        internal UpdateClient(UpdateSettings settings,Func<Uri,int,Action<int>,CancellationToken,byte[]> fetch=null,string key=null)
        {
            this.settings=settings;
            proxy=settings.GetProxy();
            this.fetch=fetch??Download;
            this.key=key??TrustKey;
        }

        internal static bool Allowed(Uri address,string pages)
        {
            if(!address.IsAbsoluteUri || address.Scheme!="https" || !address.IsDefaultPort || address.UserInfo!="" || address.Fragment!="")return false;
            string host=address.IdnHost;
            return host=="github.com" || host=="release-assets.githubusercontent.com" || host=="objects.githubusercontent.com"
                || host=="cnb.cool" || host=="asset.cnb.cool" || UpdatePackage.ValidPages(pages) && host==pages;
        }
        byte[] Download(Uri address,int limit,Action<int> progress,CancellationToken token)
        {
            // The single-file build runs without an app.config. Legacy Framework
            // defaults can otherwise restrict HttpWebRequest to obsolete TLS.
            ServicePointManager.SecurityProtocol=SecurityProtocolType.SystemDefault;
            var timeout=limit==UpdatePackage.MaxManifest && progress==null ? 4800 : 45000;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(timeout);
                for(int hop=0;hop<5;hop++)
                {
                    token.ThrowIfCancellationRequested();
                    if(!Allowed(address,settings.Pages))throw new InvalidDataException("更新请求跳转到未授权的地址。");
                    var request=WebRequest.CreateHttp(address);
                    request.Proxy=proxy;
                    request.UserAgent="KeySkinBridge/"+Current;
                    request.Timeout=timeout;request.ReadWriteTimeout=timeout;
                    request.AllowAutoRedirect=false;request.KeepAlive=false;
                    request.Headers[HttpRequestHeader.CacheControl]="no-cache";
                    using(deadline.Token.Register(request.Abort))
                    using(var response=OpenResponse(request))
                    {
                        int status=(int)response.StatusCode;
                        if(status==301||status==302||status==303||status==307||status==308)
                        {
                            address=new Uri(address,response.Headers["Location"]??"");
                            continue;
                        }
                        if(status!=200 || response.ContentLength>limit)throw new InvalidDataException("更新响应异常。");
                        using(var input=response.GetResponseStream())
                        using(var ms=new MemoryStream())
                        {
                            byte[] buffer=new byte[32768];
                            int n;
                            while((n=input.Read(buffer,0,buffer.Length))>0)
                            {
                                deadline.Token.ThrowIfCancellationRequested();
                                if(ms.Length+n>limit)throw new InvalidDataException("下载超过清单声明的大小。");
                                ms.Write(buffer,0,n);
                                progress?.Invoke((int)ms.Length);
                            }
                            return ms.ToArray();
                        }
                    }
                }
                throw new InvalidDataException("更新地址重定向次数过多。");
            }
        }
        static HttpWebResponse OpenResponse(HttpWebRequest request)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch(WebException error) when(error.Response is HttpWebResponse)
            {
                using(var reply=(HttpWebResponse)error.Response)
                    throw new InvalidDataException((int)reply.StatusCode==404?"未找到更新清单或文件":"HTTP "+(int)reply.StatusCode);
            }
        }
        IEnumerable<string> Sources(string first)
        {
            if(settings.Source=="CNB" || settings.Source=="GitHub" || settings.Source=="Pages")
            {
                if(settings.Source=="Pages" && !UpdatePackage.ValidPages(settings.Pages))
                    throw new InvalidOperationException("尚未从正式清单取得 Pages 地址，请先用自动线路检查。");
                return new[]{settings.Source};
            }
            bool preferGitHub=proxy!=null && !proxy.IsBypassed(new Uri(Github));
            var names=new List<string> { preferGitHub?"GitHub":"CNB",preferGitHub?"CNB":"GitHub" };
            if(UpdatePackage.ValidPages(settings.Pages))names.Add("Pages");
            return names.OrderBy(n=>n==first?0:1);
        }
        Uri Address(string name,string version=null,string file=null)
        {
            string path=version==null?"stable.json":"v"+version+"/"+file;
            if(name=="Pages")return new Uri("https://"+settings.Pages+"/"+path);
            if(name=="CNB")return new Uri(Cnb+(version==null?"git/raw/updates/":"releases/download/")+path);
            return new Uri(Github+(version==null?"latest/download/":"download/")+path);
        }
        internal static string Reason(Exception error)
        {
            if(error is WebException || error is OperationCanceledException)return "连接失败或超时";
            if(error is InvalidDataException || error is InvalidOperationException)return error.Message;
            if(error is System.Security.Cryptography.CryptographicException)return "签名校验失败";
            return "读取或校验失败";
        }
        internal Offer Check(CancellationToken token)
        {
            Offer best=null;
            var problems=new List<string>();
            foreach(var name in Sources(settings.LastSource))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var raw=fetch(Address(name),UpdatePackage.MaxManifest,null,token);
                    var p=UpdatePackage.Verify(raw,key);
                    var version=new Version(p.Version);
                    if(p.Serial<settings.Serial || Version.TryParse(settings.LastVersion,out var highest) &&
                        (version<highest || version==highest && p.Target.Sha256!=settings.LastDigest))
                        throw new InvalidDataException("镜像版本过旧或同版本文件已变化。");
                    if(best==null || version>new Version(best.Package.Version) ||
                       version==new Version(best.Package.Version) && p.Serial>best.Package.Serial)
                        best=new Offer{Package=p,Source=name,Signed=raw};
                }
                catch(Exception e) when(!(e is OutOfMemoryException)) { problems.Add(name+" · "+Reason(e)); }
            }
            token.ThrowIfCancellationRequested();
            if(best==null) throw new InvalidDataException(string.Join("\n",problems));
            return best;
        }
        internal void Remember(Offer offer)
        {
            var p=offer.Package;
            settings.Serial=p.Serial;settings.LastVersion=p.Version;settings.LastDigest=p.Target.Sha256;
            if(UpdatePackage.ValidPages(p.Pages))settings.Pages=p.Pages;
            settings.LastSource=offer.Source;
            settings.LastCheck=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }
        internal byte[] Get(Offer offer, byte[] installed,Action<string,int,int> progress,CancellationToken token)
        {
            var p=offer.Package;
            var digest=UpdatePackage.Hash(installed);
            var delta=p.Patches.FirstOrDefault(a=>a.FromSha256==digest);
            var errors=new List<string>();
            foreach(var a in new[]{delta,p.Full}.Where(i=>i!=null))
            {
                foreach(var name in Sources(offer.Source))
                {
                    token.ThrowIfCancellationRequested();
                    string label=name+" · "+(a==p.Full?(delta==null?"完整包":"改用完整包"):"增量包");
                    try
                    {
                        progress?.Invoke(label,0,a.Size);
                        var raw=fetch(Address(name,p.Version,a.File),a.Size,n=>progress?.Invoke(label,n,a.Size),token);
                        token.ThrowIfCancellationRequested();
                        return a==p.Full?p.Unpack(raw):p.Restore(installed,a,raw);
                    }
                    catch(Exception ex) when(!(ex is OutOfMemoryException)) { errors.Add(label+" · "+Reason(ex)); }
                }
            }
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException(string.Join("\n",errors));
        }
    }
}
