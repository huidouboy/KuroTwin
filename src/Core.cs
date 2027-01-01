using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Web.Script.Serialization;
using System.Diagnostics;
using Microsoft.Win32;
using System.Net;
using System.Threading.Tasks;

[assembly:AssemblyTitle("库洛双栖 KuroTwin")]
[assembly:AssemblyDescription("鸣潮、战双官服及按需添加 B 服入口的共享包体助手（非官方）")]
[assembly:AssemblyVersion("1.4.1.0")]
[assembly:AssemblyFileVersion("1.4.1.0")]
[assembly:AssemblyInformationalVersion(AppInfo.InformationalVersion)]

static class AppInfo {
 internal const string Version="1.4.1";
 internal const string InformationalVersion="1.4.1-beta";
 internal const string DisplayVersion="v1.4.1 Beta";
 internal const string UserAgent="KuroTwin/1.4.1-beta (Windows x64)";
}

static class Trust {
 [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
 class Info { public uint size=(uint)Marshal.SizeOf(typeof(Info)); public string path;public IntPtr handle=IntPtr.Zero,subject=IntPtr.Zero; }
 [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
 class Data {
  public uint size=(uint)Marshal.SizeOf(typeof(Data));
  public IntPtr policy=IntPtr.Zero,client=IntPtr.Zero;
  public uint ui=2,revocation=0,choice=1;
  public IntPtr pFile;
  public uint action=0;
  public IntPtr state=IntPtr.Zero,url=IntPtr.Zero;
  public uint flags=0,context=0;
  public IntPtr signature=IntPtr.Zero;
 }
 [DllImport("wintrust.dll",ExactSpelling=true)]
 static extern int WinVerifyTrust(IntPtr hwnd,[In]ref Guid id,[In,Out]Data data);
 internal static void Verify(string path,bool setup) {
    var file=new Info{path=Path.GetFullPath(path)};
    var guid=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
    var d=new Data{pFile=Marshal.AllocHGlobal(Marshal.SizeOf(file))};
    try {
        Marshal.StructureToPtr(file,d.pFile,false);
        if(WinVerifyTrust(new IntPtr(-1),ref guid,d)!=0)throw new InvalidDataException("Windows 无法验证该文件的数字签名，已停止。");
    } finally {Marshal.DestroyStructure(d.pFile,typeof(Info));Marshal.FreeHGlobal(d.pFile);}
    using(var cert=new X509Certificate2(X509Certificate.CreateFromSignedFile(path))) {
        string name=cert.GetNameInfo(X509NameType.SimpleName,false);
        if(name!="广州库洛科技有限公司")throw new InvalidDataException("签名发布者不是广州库洛科技有限公司，已停止。");
    }
    if(setup) {
        string name=FileVersionInfo.GetVersionInfo(path).ProductName??"";
        if(!Regex.IsMatch(name,"库洛游戏|KuroGames Launcher|战双帕弥什|鸣潮|Wuthering Waves|Punishing Gray Raven",RegexOptions.IgnoreCase) ||
           new FileInfo(path).Length<15000000 || Path.GetFileName(path).StartsWith("unins",StringComparison.OrdinalIgnoreCase))
           throw new InvalidDataException("无法确认这是国服库洛游戏安装程序。");
        using(var stream=File.OpenRead(path)) {
          byte[] bytes=new byte[Math.Min(8388608L,stream.Length)];
          int n=stream.Read(bytes,0,bytes.Length);
          if(!Encoding.ASCII.GetString(bytes,0,n).Contains("NullsoftInst"))throw new InvalidDataException("官方安装包格式已变化，请手动使用官网安装包。");
        }
    }
 }
}
sealed class Busy : Exception {public Busy():base("请退出鸣潮和战双，并右键系统托盘中的库洛游戏图标选择退出。退出后再继续。"){}}
sealed class Access : Exception {public Access():base("当前账户无法写入安装目录。可用管理员权限重试。"){}}
sealed class GameBusy : Exception {public GameBusy():base("游戏正在运行，退出游戏后会自动继续切换。"){}}

static class ProcessUtil {
 internal static string FullPath(Process p){try{return p.MainModule.FileName;}catch{return null;}}
 internal static bool Under(string root,string path){
    if(String.IsNullOrEmpty(root)||String.IsNullOrEmpty(path))return false;
    try{
        string baseDir=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        string full=Path.GetFullPath(path);
        return full.StartsWith(baseDir,StringComparison.OrdinalIgnoreCase);
    }catch{return false;}
 }
 internal static bool BelongsToGame(Process p,string gameDir){
    try{if(p.HasExited)return false;}catch{return false;}
    return Under(gameDir,FullPath(p));
 }
 // 自动关闭游戏前至少确认它确实是库洛客户端，避免误伤其他使用 Client-Win64-Shipping 的 UE 游戏。
 internal static bool IsKuroGameProcess(string name,string path){
    if(String.IsNullOrEmpty(path))return false;
    try{
        string exeDir=Path.GetDirectoryName(path),gameDir=null,mainExe=null;
        if(name=="Client-Win64-Shipping"){
            var d=new DirectoryInfo(exeDir);
            if(d.Parent==null||d.Parent.Parent==null||d.Parent.Parent.Parent==null)return false;
            gameDir=d.Parent.Parent.Parent.FullName;mainExe="Wuthering Waves.exe";
        }else if(name=="Wuthering Waves"||name=="PGR"){
            gameDir=exeDir;mainExe=name+".exe";
            if(!String.Equals(Path.GetFileName(path),mainExe,StringComparison.OrdinalIgnoreCase))return false;
        }else return false;
        return File.Exists(Path.Combine(gameDir,mainExe))&&File.Exists(Path.Combine(gameDir,"launcherDownloadConfig.json"));
    }catch{return false;}
 }
}
// 独立发现的游戏客户端（官方启动器之外先下载的 B 服客户端，或独立渠道启动器里的客户端）。
sealed class FoundClient {
 public string game {get;set;}          // ww / pgr
 public string channel {get;set;}       // official / bilibili
 public string dir {get;set;}           // 包含游戏 exe 与 launcherDownloadConfig.json 的游戏目录
 public string exePath {get;set;}
 public string version {get;set;}
 public bool installed {get;set;}
 public string launcherPath {get;set;}  // 可选的独立渠道启动器 launcher.exe
 public string launcherRoot {get;set;}  // 独立渠道启动器根目录（B 服单游戏启动器）
 public string launcherVersion {get;set;}
 public bool isStandalone {get;set;}
}
sealed class Inventory {
 internal readonly Dictionary<string,string> roots=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 internal readonly List<string> platforms=new List<string>();
 internal readonly List<string> suspect=new List<string>();
 internal readonly List<FoundClient> clients=new List<FoundClient>();
 internal static string Launcher(string root){return Path.Combine(root,"launcher.exe");}
 internal static string Version(string root){return FileVersionInfo.GetVersionInfo(Launcher(root)).FileVersion;}
 internal static string Config(string root,string ver){return Path.Combine(root,ver,"Assets","KRApp.conf");}
 internal static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=4*1024*1024};}
 internal static Dictionary<string,object> ReadConfig(string root,string ver) {
    byte[] bytes=Convert.FromBase64String(File.ReadAllText(Config(root,ver)));
    for(int i=0;i<bytes.Length;i++)bytes[i]^=99;
    return Json().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
 }
 internal void Add(string input) {
    if(String.IsNullOrWhiteSpace(input))return;
    string path=Environment.ExpandEnvironmentVariables(input.Trim());
    var m=Regex.Match(path,"^\x22([^\x22]+)\x22");
    if(m.Success)path=m.Groups[1].Value;
    path=Regex.Replace(path,@",\s*-?\d+$","");
    if(!Regex.IsMatch(path,@"^[a-zA-Z]:\\"))return;
    try{
        string root=Path.GetFullPath(path);
        if(root.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||root.EndsWith(".ico",StringComparison.OrdinalIgnoreCase))root=Path.GetDirectoryName(root);
        root=root.TrimEnd('\\');
        if(roots.ContainsKey(root)||!Directory.Exists(root))return;
        if(!File.Exists(Launcher(root))){
            bool hasGame=File.Exists(Path.Combine(root,"kr_game_cache","kr_game_temp.bin"));
            if(!hasGame) foreach(var sub in new[]{"Wuthering Waves.exe","Wuthering Waves Game\\Wuthering Waves.exe","Wuthering Waves bilibili Game\\Wuthering Waves.exe","PGR.exe","Punishing Gray Raven Game\\PGR.exe","Punishing Gray Raven bilibili Game\\PGR.exe"}){
                if(File.Exists(Path.Combine(root,sub))){hasGame=true;break;}
            }
            if(hasGame)roots[root]="";
            return;
        }
        string ver=Version(root);
        if(ver==null||!Regex.IsMatch(ver,@"^\d+\.\d+\.\d+\.\d+$")||!File.Exists(Config(root,ver))) {
            if(FileVersionInfo.GetVersionInfo(Launcher(root)).ProductName=="库洛游戏") suspect.Add(root);
            return;
        }
        try {
          var c=ReadConfig(root,ver);
          if(!c.ContainsKey("launcherIdentity"))return;
          if((string)c["launcherIdentity"]=="Platform") {
              string app=Convert.ToString(c["appId"]);
              if(app=="10003")platforms.Add(root);
              else if(app!="10004"&&app!="10011")suspect.Add(root); // 独立 B 服启动器由自适应流程处理
          }
          roots[root]=ver;
        } catch {if(FileVersionInfo.GetVersionInfo(Launcher(root)).ProductName=="库洛游戏")suspect.Add(root);}
    } catch(IOException){} catch(UnauthorizedAccessException){} catch(ArgumentException){}
 }
 void RegistryPaths(){
    foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}) {
       try{using(var classes=RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot,view))
        using(var key=classes.OpenSubKey(@"KuroLauncher.10003\shell\open\command"))if(key!=null)Add(key.GetValue(null) as string);}catch{}
       foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
       foreach(var group in new[]{@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",@"Software\kurogame\KRLauncher"}) {
        try {
         using(var h=RegistryKey.OpenBaseKey(hive,view))
         using(var all=h.OpenSubKey(group)){
          if(all==null)continue;
          foreach(string k in all.GetSubKeyNames())if(Regex.IsMatch(k,"KRInstall|KuroGame|Wuthering|Punishing|Haru|Aki|鸣潮|库洛|战双|bilibili|B服",RegexOptions.IgnoreCase))
           using(var sub=all.OpenSubKey(k))if(sub!=null)foreach(var key in new[]{"InstallPath","LauncherPath","SingleLauncherInstallPath","PlatformLauncherInstallPath","InstallLocation","DisplayIcon"})Add(sub.GetValue(key) as string);
         }
        }catch{}
       }
    }
 }
 void Links(){
   try{
    dynamic com=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
    foreach(var item in new[]{Environment.SpecialFolder.DesktopDirectory,Environment.SpecialFolder.CommonDesktopDirectory,Environment.SpecialFolder.CommonStartMenu,Environment.SpecialFolder.StartMenu}) {
        string root=Environment.GetFolderPath(item);
        if(!Directory.Exists(root))continue;
        try{foreach(var f in Directory.EnumerateFiles(root,"*.lnk",item.ToString().Contains("StartMenu")?SearchOption.AllDirectories:SearchOption.TopDirectoryOnly)){
           if(!Regex.IsMatch(Path.GetFileName(f),"库洛|战双|鸣潮|Wuthering Waves|Punishing Gray Raven|Kuro|bilibili|B服",RegexOptions.IgnoreCase))continue;
           try{dynamic sc=com.CreateShortcut(f);Add((string)sc.TargetPath);Marshal.ReleaseComObject(sc);}catch{}
        }}catch{}
    }
    Marshal.ReleaseComObject(com);
   }catch{}
 }
 static string NormPath(string p){try{return Path.GetFullPath(p).TrimEnd('\\');}catch{return (p??"").TrimEnd('\\');}}
 static FoundClient ReadClientDir(string full,string game,string exePath,string cfgPath){
   try{
     var o=ChanFiles.ReadMap(cfgPath);if(o==null)return null;
     string appId=ChanFiles.S(o,"appId");
     string channel=null;
     if(game=="ww")channel=appId=="10004"?ChanFiles.Bili:appId=="10003"?ChanFiles.Off:null;
     else channel=appId=="10011"?ChanFiles.Bili:appId=="10012"?ChanFiles.Off:null;
     if(channel==null){
       string folder=Path.GetFileName(full)??"";
       if(folder.IndexOf("bilibili",StringComparison.OrdinalIgnoreCase)>=0)channel=ChanFiles.Bili;
       else if(appId=="10003"||appId=="10012")channel=ChanFiles.Off;
       else return null;
     }
     var item=new FoundClient{game=game,channel=channel,dir=full,exePath=exePath};
     if(!String.IsNullOrEmpty(ChanFiles.S(o,"state")))return item; // 仍在下载中，保留记录但不视为已安装
     var vers=new List<string>();
     var bundles=ChanFiles.Map(o.ContainsKey("bundles")?o["bundles"]:null);
     if(bundles!=null)foreach(var kv in bundles){
       var b=ChanFiles.Map(kv.Value);if(b==null)continue;
       string ver=ChanFiles.S(b,"version"),st=ChanFiles.S(b,"state");
       if(!String.IsNullOrEmpty(ver)&&String.IsNullOrEmpty(st))vers.Add(ver);
     }
     if(vers.Count==0){string top=ChanFiles.S(o,"version");if(!String.IsNullOrEmpty(top))vers.Add(top);}
     string packVer=null;
     string pf=Path.Combine(full,"launcherDownloadConfig",game=="ww"?"common.json":"default.json");
     if(File.Exists(pf)){try{packVer=ChanFiles.S(ChanFiles.ReadMap(pf),"version");}catch{}}
     if(vers.Count==0&&String.IsNullOrEmpty(packVer))return item;
     string best=vers.OrderByDescending(x=>ChanFiles.VersionKey(x)).FirstOrDefault();
     string version=(!String.IsNullOrEmpty(packVer)&&(vers.Count==0||vers.Contains(packVer)))?packVer:(!String.IsNullOrEmpty(best)?best:packVer);
     if(!String.IsNullOrEmpty(version)){item.version=version;item.installed=true;}
     return item;
   }catch{return null;}
 }
 static void AddFoundClient(Dictionary<string,FoundClient> found,FoundClient item){
   string key=item.dir+"|"+item.game;
   FoundClient old;
   if(found.TryGetValue(key,out old)){
     if(String.IsNullOrEmpty(old.launcherPath)&&!String.IsNullOrEmpty(item.launcherPath)){old.launcherPath=item.launcherPath;old.launcherRoot=item.launcherRoot;old.launcherVersion=item.launcherVersion;}
     if(!old.installed&&item.installed){old.installed=true;old.version=item.version;old.channel=item.channel;old.exePath=item.exePath;}
   }else found[key]=item;
 }
 static void ProbeGameDir(string full,string launcherPath,string launcherRoot,string launcherVersion,Dictionary<string,FoundClient> found){
   foreach(var spec in new[]{new[]{"ww","Wuthering Waves.exe"},new[]{"pgr","PGR.exe"}}){
     string exePath=Path.Combine(full,spec[1]),cfgPath=Path.Combine(full,"launcherDownloadConfig.json");
     if(!File.Exists(exePath)||!File.Exists(cfgPath))continue;
     var item=ReadClientDir(full,spec[0],exePath,cfgPath);
     if(item==null)continue;
     item.isStandalone=true;item.launcherPath=launcherPath;item.launcherRoot=launcherRoot;item.launcherVersion=launcherVersion;AddFoundClient(found,item);
   }
 }
 void ProbeChildren(string baseDir,int level,int maxLevel,string launcherPath,string launcherRoot,string launcherVersion,Dictionary<string,FoundClient> found){
   if(level>maxLevel)return;
   try{
     foreach(var d in Directory.EnumerateDirectories(baseDir)){
       string name=Path.GetFileName(d);
       if(String.IsNullOrEmpty(name)||name.StartsWith(".")||name.StartsWith("$")||String.Equals(name,"KuroBiliBackup",StringComparison.OrdinalIgnoreCase)||String.Equals(name,"kr_game_cache",StringComparison.OrdinalIgnoreCase))continue;
       string full=NormPath(d);
       ProbeGameDir(full,launcherPath,launcherRoot,launcherVersion,found);
       if(level<maxLevel)ProbeChildren(full,level+1,maxLevel,launcherPath,launcherRoot,launcherVersion,found);
     }
   }catch{}
 }
 void DiscoverClients(){
   var found=new Dictionary<string,FoundClient>(StringComparer.OrdinalIgnoreCase);
   var platformSet=new HashSet<string>(platforms.Select(NormPath),StringComparer.OrdinalIgnoreCase);
   foreach(var root in roots.Keys.ToList()){
     string full=NormPath(root);
     if(String.IsNullOrEmpty(full)||platformSet.Contains(full))continue;
     bool hasLauncher=File.Exists(Launcher(full));
     string lp=hasLauncher?Launcher(full):null;
     string lv=hasLauncher&&roots.ContainsKey(full)?roots[full]:null;
     // 先检查目录本身是否就是游戏客户端目录，再有限度地检查子目录（独立 B 服启动器 / 下载器目录结构）。
     ProbeGameDir(full,lp,lp==null?null:full,lv,found);
     ProbeChildren(full,1,hasLauncher?2:1,lp,lp==null?null:full,lv,found);
   }
   clients.Clear();
   foreach(var c in found.Values.OrderBy(c=>c.game).ThenBy(c=>c.channel).ThenByDescending(c=>ChanFiles.VersionKey(c.version)))clients.Add(c);
 }
 internal FoundClient BestStandalone(string game,string channel){
   return clients.Where(c=>c.isStandalone&&c.installed&&c.game==game&&c.channel==channel).OrderByDescending(c=>ChanFiles.VersionKey(c.version)).FirstOrDefault();
 }
 internal List<FoundClient> InstalledStandalone(){
   return clients.Where(c=>c.isStandalone&&c.installed).ToList();
 }
 internal static Inventory Scan(string preferred){
    var result=new Inventory();
    result.Add(preferred);
    result.RegistryPaths();result.Links();
    foreach(var disk in DriveInfo.GetDrives())if(disk.DriveType==DriveType.Fixed&&disk.IsReady)
     foreach(var d in new[]{"","Program Files","Program Files (x86)","Games"})foreach(var folder in new[]{
       "KuroGames Launcher","KuroGames Launcher Bilibili","KuroGames Bilibili",
       "Wuthering Waves","Wuthering Waves Game","Wuthering Waves bilibili","Wuthering Waves Bilibili","Wuthering Waves bilibili Game","Wuthering Waves Bilibili Game",
       "Punishing Gray Raven","Punishing Gray Raven Game","Punishing Gray Raven bilibili","Punishing Gray Raven Bilibili","Punishing Gray Raven bilibili Game","Punishing Gray Raven Bilibili Game"
     })
      result.Add(Path.Combine(disk.Name,d,folder));
    result.DiscoverClients();
    return result;
 }
 internal static bool Running(string root){
    foreach(var n in new[]{"launcher_main","launcher_updater","KRInstallExternal","PGR","Wuthering Waves","Client-Win64-Shipping","launcher"}){
     foreach(var proc in Process.GetProcessesByName(n)) using(proc){
      try{
       if(proc.HasExited)continue;
       string path=ProcessUtil.FullPath(proc);
       if(n=="launcher"){if(path!=null&&String.Equals(Path.GetFullPath(path),Launcher(root),StringComparison.OrdinalIgnoreCase))return true;continue;}
       if(n=="launcher_main"||n=="launcher_updater"||n=="KRInstallExternal"){
        if(path==null||ProcessUtil.Under(root,path))return true;
       }else{
        if(path==null||ProcessUtil.IsKuroGameProcess(n,path))return true;
       }
      }catch{return true;}
     }
    }
    return false;
 }
}
// 自动关闭阻挡助手继续运行的进程：切服守护、库洛启动器（含托盘）以及正在运行的游戏
static class Blocker {
 internal static List<string> AutoClose(string root) {
    var closed=new List<string>();
    try{ if(ChannelSetup.StopGuardFor(ChannelSetup.GuardPath(root))>0) closed.Add("切服守护"); }catch{}
    string rootFull=null, launcherExe=null;
    try{ rootFull=Path.GetFullPath(root).TrimEnd('\\')+Path.DirectorySeparatorChar; launcherExe=Path.GetFullPath(Inventory.Launcher(root)); }catch{}
    // 启动器相关进程（只结束属于当前启动器目录的进程）
    foreach(string name in new[]{"launcher_updater","KRInstallExternal","launcher_main"}){
      foreach(var p in Process.GetProcessesByName(name)) using(p){
        try{
          if(p.HasExited) continue;
          string path=null; try{ path=p.MainModule.FileName; }catch{}
          if(rootFull!=null && path!=null && !Path.GetFullPath(path).StartsWith(rootFull,StringComparison.OrdinalIgnoreCase)) continue;
          p.Kill(); p.WaitForExit(3000);
          if(!closed.Contains("库洛启动器")) closed.Add("库洛启动器");
        }catch{}
      }
    }
    foreach(var p in Process.GetProcessesByName("launcher")) using(p){
      try{
        if(p.HasExited) continue;
        string path=null; try{ path=p.MainModule.FileName; }catch{}
        if(launcherExe!=null && path!=null && String.Equals(Path.GetFullPath(path),launcherExe,StringComparison.OrdinalIgnoreCase)){
          p.Kill(); p.WaitForExit(3000);
          if(!closed.Contains("库洛启动器")) closed.Add("库洛启动器");
        }
      }catch{}
    }
    // 正在运行的游戏：先核对真实客户端路径，再尝试正常关闭；不强制结束未退出的游戏。
    foreach(string name in new[]{"Wuthering Waves","Client-Win64-Shipping","PGR"}){
      foreach(var p in Process.GetProcessesByName(name)) using(p){
        try{
          if(p.HasExited) continue;
          if(!ProcessUtil.IsKuroGameProcess(name,ProcessUtil.FullPath(p))) continue;
          try{ p.CloseMainWindow(); }catch{}
          if(p.WaitForExit(5000)&&p.HasExited&&!closed.Contains("游戏进程")) closed.Add("游戏进程");
        }catch{}
      }
    }
    for(int i=0;i<16 && Inventory.Running(root);i++) Thread.Sleep(250);
    return closed;
 }
}

sealed class Scratch : IDisposable {
  internal readonly string dir=Path.Combine(Path.GetTempPath(),"KuroDual-"+Guid.NewGuid().ToString("N"));
  internal Scratch(){Directory.CreateDirectory(dir);}
  public void Dispose(){
    try{
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)return;
        foreach(var f in Directory.GetFiles(dir))if((File.GetAttributes(f)&FileAttributes.ReparsePoint)==0)File.Delete(f);
        Directory.Delete(dir,false);
    }catch{}
  }
}
static class Engine {
 internal static string Run(Inventory catalog,string root,string mode,string manual,FeaturesFile features=null,string wwDir=null,string pgrDir=null,string adaptiveGame=null,bool adaptiveOfficial=false) {
    var exe=Inventory.Launcher(root);
    if(adaptiveGame==null){
        if(!catalog.platforms.Contains(root,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("请选择国服库洛统一启动器的 launcher.exe。");
        Trust.Verify(exe,false);
    }else{
        if(!catalog.roots.ContainsKey(root)||!File.Exists(exe))throw new InvalidDataException("未找到对应的 B 服启动器。");
    }
    var version=catalog.roots[root];
    if(Inventory.Version(root)!=version)throw new IOException("启动器刚刚更新，请重新检测。");
    using(var d=new Scratch()){
        using(var z=new ZipArchive(Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip"),ZipArchiveMode.Read))
         foreach(var file in z.Entries){
            if(file.Name!=file.FullName)throw new InvalidDataException();
            file.ExtractToFile(Path.Combine(d.dir,file.Name));
         }
        var pi=new ProcessStartInfo(Path.Combine(d.dir,"python.exe"),"-I -B -X utf8 engine.py"){
           UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=d.dir,RedirectStandardInput=true,RedirectStandardError=true,RedirectStandardOutput=true,
           StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8
        };
        using(var process=Process.Start(pi)){
          var errors=process.StandardError.ReadToEndAsync();
          string request=Inventory.Json().Serialize(new{versions=catalog.roots,root=root,mode=mode,manual=manual,features=new{wwBili=features!=null&&features.wwBili,pgrBili=features!=null&&features.pgrBili,wwOfficial=features==null?true:(features.wwOfficial??true),pgrOfficial=features==null?true:(features.pgrOfficial??true)},overrides=new{ww=wwDir,pgr=pgrDir},adaptive=new{game=adaptiveGame,addOfficial=adaptiveOfficial,gameDir=adaptiveGame=="ww"?wwDir:adaptiveGame=="pgr"?pgrDir:null}});
          Action<string> send=value=>{byte[] data=Encoding.UTF8.GetBytes(value+"\n");process.StandardInput.BaseStream.Write(data,0,data.Length);process.StandardInput.BaseStream.Flush();};
          send(request);
          var notes=new List<string>();bool busy=false,access=false;
          string line;
          while((line=process.StandardOutput.ReadLine())!=null){
              if(line=="!commit"){
                 if(mode!="check" && Inventory.Running(root)) Blocker.AutoClose(root);
                 busy=Inventory.Running(root);
                 send(busy?"busy":Inventory.Version(root)==version?"ok":"启动器版本已变化");
              }else if(line=="!access")access=true;
              else if(line.Trim()!="")notes.Add(line);
          }
          process.WaitForExit();
          if(busy)throw new Busy();
          if(access)throw new Access();
          if(process.ExitCode!=0)throw new InvalidDataException(notes.LastOrDefault()??("无法运行配置组件。"+errors.Result.Split('\n').LastOrDefault()));
          return String.Join("\n",notes);
        }
    }
 }
}
