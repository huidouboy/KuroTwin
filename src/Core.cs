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

[assembly:AssemblyTitle("双服助手")]
[assembly:AssemblyDescription("鸣潮、战双官服及 B 服共享包体、多客户端助手（非官方）")]
[assembly:AssemblyVersion("1.3.0.0")]
[assembly:AssemblyFileVersion("1.3.0.0")]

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
sealed class Inventory {
 internal readonly Dictionary<string,string> roots=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 internal readonly List<string> platforms=new List<string>();
 internal readonly List<string> suspect=new List<string>();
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
            if(File.Exists(Path.Combine(root,"kr_game_cache","kr_game_temp.bin"))||File.Exists(Path.Combine(root,"Wuthering Waves.exe"))||File.Exists(Path.Combine(root,"Wuthering Waves Game","Wuthering Waves.exe"))||File.Exists(Path.Combine(root,"PGR.exe"))||File.Exists(Path.Combine(root,"Punishing Gray Raven Game","PGR.exe")))roots[root]="";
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
              if(Convert.ToString(c["appId"])=="10003")platforms.Add(root);else suspect.Add(root);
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
          foreach(string k in all.GetSubKeyNames())if(Regex.IsMatch(k,"KRInstall|KuroGame|Wuthering|Punishing|Haru|Aki|鸣潮|库洛|战双",RegexOptions.IgnoreCase))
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
           if(!Regex.IsMatch(Path.GetFileName(f),"库洛|战双|鸣潮|Wuthering Waves|Punishing Gray Raven|Kuro",RegexOptions.IgnoreCase))continue;
           try{dynamic sc=com.CreateShortcut(f);Add((string)sc.TargetPath);Marshal.ReleaseComObject(sc);}catch{}
        }}catch{}
    }
    Marshal.ReleaseComObject(com);
   }catch{}
 }
 internal static Inventory Scan(string preferred){
    var result=new Inventory();
    result.Add(preferred);
    result.RegistryPaths();result.Links();
    foreach(var disk in DriveInfo.GetDrives())if(disk.DriveType==DriveType.Fixed&&disk.IsReady)
     foreach(var d in new[]{"","Program Files","Games"})foreach(var folder in new[]{"KuroGames Launcher","Wuthering Waves","Wuthering Waves bilibili","Wuthering Waves Bilibili","Wuthering Waves bilibili Game","Punishing Gray Raven bilibili","Punishing Gray Raven"})
      result.Add(Path.Combine(disk.Name,d,folder));
    return result;
 }
 internal static bool Running(string root){
    foreach(var n in new[]{"launcher_main","launcher_updater","KRInstallExternal","PGR","Wuthering Waves","Client-Win64-Shipping","launcher"})foreach(var proc in Process.GetProcessesByName(n))
    using(proc){try{if(!proc.HasExited&&(n!="launcher"||String.Equals(proc.MainModule.FileName,Launcher(root),StringComparison.OrdinalIgnoreCase)))return true;}catch{return true;}}
    return false;
 }
}

// 自动关闭阻挡助手继续运行的进程：切服守护、库洛启动器（含托盘）以及正在运行的游戏
static class Blocker {
 internal static List<string> AutoClose(string root) {
    var closed=new List<string>();
    try{ if(ChannelSetup.StopGuard()>0) closed.Add("切服守护"); }catch{}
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
    // 正在运行的游戏（先尝试正常关闭窗口，超时后结束进程）
    foreach(string name in new[]{"Wuthering Waves","Client-Win64-Shipping","PGR"}){
      foreach(var p in Process.GetProcessesByName(name)) using(p){
        try{
          if(p.HasExited) continue;
          try{ p.CloseMainWindow(); }catch{}
          if(!p.WaitForExit(1200)){ p.Kill(); p.WaitForExit(3500); }
          if(!closed.Contains("游戏进程")) closed.Add("游戏进程");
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
 internal static string Run(Inventory catalog,string root,string mode,string manual) {
    var exe=Inventory.Launcher(root);
    if(!catalog.platforms.Contains(root,StringComparer.OrdinalIgnoreCase))throw new InvalidDataException("请选择国服库洛统一启动器的 launcher.exe。");
    Trust.Verify(exe,false);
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
          string request=Inventory.Json().Serialize(new{versions=catalog.roots,root=root,mode=mode,manual=manual});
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
