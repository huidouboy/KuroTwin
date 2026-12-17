using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using System.Text.RegularExpressions;
static class Official {
 public const string Site="https://mc.kurogames.com/main";
 public static readonly string[] Channels={"mc_WnGtDn85y8lJB4mTmYHYuNjIl9n6YGVm","pns"};
 static readonly string[] Hosts={"mirrors-package-mc.aki-game.com","mirrors2-package-mc.aki-game.com","zspms-txcdn-media.kurogame.com","media-cdn-zspms.kurogame.com"};
 internal static bool Allowed(Uri url,string version){
    if(!url.IsAbsoluteUri||url.Scheme!="https"||!url.IsDefaultPort||!String.IsNullOrEmpty(url.UserInfo)||!Hosts.Contains(url.Host,StringComparer.OrdinalIgnoreCase))return false;
    return Regex.IsMatch(url.AbsolutePath,@"^/(client/download|install/launcher)/[a-zA-Z0-9_-]+/(WutheringWaves_official_setup|PGR_install)_"+Regex.Escape(version)+@"\.exe$",RegexOptions.IgnoreCase);
 }
 public static List<Uri> Links(string channel) {
    if(!Channels.Contains(channel))throw new ArgumentException();
    ServicePointManager.SecurityProtocol|=SecurityProtocolType.Tls12;
    var address="https://download.kurogames.com/"+channel+"/official/cn/zh-Hans/pc_app.json?_t="+(DateTime.UtcNow.Ticks-new DateTime(1970,1,1).Ticks)/TimeSpan.TicksPerMinute;
    var req=(HttpWebRequest)WebRequest.Create(address);
    req.Timeout=14000;req.ReadWriteTimeout=12000;req.AllowAutoRedirect=false;
    req.UserAgent="KuroDual/1.0 (Windows x64)";
    var links=new List<Uri>();
    using(var resp=(HttpWebResponse)req.GetResponse())
    using(var r=new StreamReader(resp.GetResponseStream())){
        if(resp.StatusCode!=HttpStatusCode.OK||resp.ContentLength>65536)throw new InvalidDataException("下载清单格式错误。");
        var buf=new char[65537];int n=r.ReadBlock(buf,0,buf.Length);
        if(n>=buf.Length)throw new InvalidDataException();
        var dict=Inventory.Json().Deserialize<Dictionary<string,object>>(new string(buf,0,n));
        var version=Convert.ToString(dict["version"]);
        if(!Regex.IsMatch(version,@"^\d+\.\d+\.\d+\.\d+$"))throw new InvalidDataException("官方版本格式变化。");
        foreach(string key in new[]{"primary","secondary","third"}){
          Uri url;
          if(dict.ContainsKey(key)&&Uri.TryCreate(dict[key] as string,UriKind.Absolute,out url)&&Allowed(url,version))links.Add(url);
        }
    }
    if(links.Count==0)throw new InvalidDataException("官方下载地址已变化。");
    return links;
 }
 internal static string Download(string dir,Action<string,int> status,CancellationToken token) {
    var file=Path.Combine(dir,"KuroGames_Setup.exe");
    Exception last=null;
    foreach(string channel in Channels){
     token.ThrowIfCancellationRequested();
     status("正在查询库洛官方下载清单…",-1);
     List<Uri> links;
     try{links=Links(channel);}catch(Exception e){last=e;continue;}
     foreach(Uri url in links){
       token.ThrowIfCancellationRequested();
       try {
         var req=(HttpWebRequest)WebRequest.Create(url);
         req.AllowAutoRedirect=false;req.Timeout=22000;req.ReadWriteTimeout=30000;req.UserAgent="KuroDual/1.0 (Windows x64)";
         using(token.Register(req.Abort))
         using(var resp=(HttpWebResponse)req.GetResponse())
         using(var src=resp.GetResponseStream())
         using(var dest=new FileStream(file,FileMode.Create,FileAccess.Write,FileShare.None)){
            long total=resp.ContentLength,got=0;
            if(resp.StatusCode!=HttpStatusCode.OK||total<15000000||total>1073741824)throw new InvalidDataException("安装包大小异常。");
            int n,prev=-1;var buf=new byte[131072];
            while((n=src.Read(buf,0,buf.Length))>0){
                token.ThrowIfCancellationRequested();
                got+=n;
                if(got>total)throw new InvalidDataException();
                dest.Write(buf,0,n);
                int pc=(int)(got*100/total);
                if(prev!=pc){prev=pc;status(String.Format("下载官方安装包   {0:F1} / {1:F1} MB",got/1048576d,total/1048576d),pc);}
            }
            if(got!=total)throw new IOException("下载不完整。");
         }
         status("正在核对安装包签名和版本…",-1);
         Trust.Verify(file,true);
         if(!url.AbsolutePath.EndsWith("_"+FileVersionInfo.GetVersionInfo(file).ProductVersion+".exe",StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("版本不匹配。");
         return file;
       }catch(Exception e){last=e;token.ThrowIfCancellationRequested();}
     }
    }
    throw new IOException("无法取得有效的官方安装包。可改选从官网获取的本地安装包。\n"+(last==null?"":last.Message));
 }
 internal static string Destination(string selected){
    if(String.IsNullOrWhiteSpace(selected)||!Regex.IsMatch(selected,@"^[A-Za-z]:\\")||selected.IndexOfAny(new[]{'"','\n','\r'})>=0)throw new ArgumentException("请先选择本机磁盘或文件夹。");
    string full=Path.GetFullPath(selected);
    if(Path.GetPathRoot(full)==full)full=Path.Combine(full,"Program Files","KuroGames Launcher");
    return full.TrimEnd('\\');
 }
}
