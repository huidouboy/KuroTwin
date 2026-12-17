using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Collections.Generic;
using Microsoft.Win32;
using Forms=System.Windows.Forms;
using Path=System.IO.Path;

sealed class Tool {
 Window w; Inventory inv;
 string root,manual,mode="apply",dest;
 bool locked,installing,done;
 CancellationTokenSource cancel;
 readonly Dictionary<Button,Action> handlers=new Dictionary<Button,Action>();
 T Get<T>(string name) where T:class {return (T)w.FindName(name);}
 void Visible(string name,bool yes){Get<UIElement>(name).Visibility=yes?Visibility.Visible:Visibility.Collapsed;}
 void Text(string name,string text){Get<TextBlock>(name).Text=text??"";}
 internal Tool(){
    using(var x=Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))w=(Window)XamlReader.Load(x);
    using(var ico=Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.ico")){
       var frames=new IconBitmapDecoder(ico,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames;
       Get<Image>("Logo").Source=frames.OrderBy(x=>Math.Abs(x.PixelWidth-96)).First();
       w.Icon=frames.OrderBy(x=>Math.Abs(x.PixelWidth-48)).First();
    }
    foreach(string name in new[]{"Primary","Other","Extra"}){
        var b=Get<Button>(name);b.Click+=(s,e)=>{Action a;if(handlers.TryGetValue(b,out a))a();};
    }
    Get<Button>("Copy").Click+=(s,e)=>{if(!String.IsNullOrEmpty(dest)){try{Clipboard.SetText(dest);Get<Button>("Copy").Content="已复制";}catch{Get<TextBox>("Where").SelectAll();}}};
    Get<Button>("Site").Click+=(s,e)=>{try{Process.Start(new ProcessStartInfo(Official.Site){UseShellExecute=true});}catch{MessageBox.Show(w,Official.Site);}};
    w.Closing+=(s,e)=>{
        if(installing||locked){e.Cancel=true;Text("Foot",installing?"请先在官方安装窗口中完成或取消安装。":"正在核对文件，请稍候。");return;}
        if(cancel!=null)cancel.Cancel();
        done=true;
    };
 }
 void Btn(string name,string label,Action action) {
    var b=Get<Button>(name);b.Content=label;b.IsEnabled=true;Visible(name,true);Visible("Actions",true);handlers[b]=action;
 }
 void Page(string title,string description,string detail=null,string status=null) {
    locked=false;
    Text("TitleText",title);Text("Info",description);Text("Detail",detail);Text("Foot","按住 Shift 启动可管理或还原配置");
    Visible("DetailBox",!String.IsNullOrEmpty(detail));
    Visible("InstallBox",false);Visible("Actions",false);Visible("Meter",status!=null);
    foreach(var name in new[]{"Primary","Other","Extra"})Visible(name,false);
    handlers.Clear();
    if(status!=null)Meter(status,-1);
 }
 void Meter(string s,int n){
    var bar=Get<ProgressBar>("Progress");bar.IsIndeterminate=n<0;bar.Value=Math.Max(0,n);Text("Status",s);
 }
 void ChooseLauncher(){
    var dlg=new OpenFileDialog{Title="选择库洛游戏目录内的 launcher.exe",Filter="库洛启动器|launcher.exe",CheckFileExists=true};
    if(dlg.ShowDialog(w)==true)Scan(Path.GetDirectoryName(dlg.FileName),true);
 }
 void ChooseGame(){
    var dlg=new OpenFileDialog{Title="选择已安装的鸣潮或战双游戏本体（Wuthering Waves.exe / PGR.exe）",Filter="游戏本体|Wuthering Waves.exe;PGR.exe",CheckFileExists=true};
    if(dlg.ShowDialog(w)==true){manual=Path.GetDirectoryName(dlg.FileName);mode="apply";Scan(root,true);}
 }
 void Manage() {
    Page("管理双服配置","鸣潮和战双的官服、B 服共用同一份游戏文件；切换入口时后台守护会自动切换登录组件。还原会移除新增入口和守护，不会卸载游戏。",root+"\n版本  "+inv.roots[root]+(manual==null?"":"\n定位  "+manual));
    Btn("Primary","配置并打开",()=>{mode="apply";Run();});
    Btn("Other","定位游戏",ChooseGame);
    Btn("Extra","还原原版",()=>{
        if(MessageBox.Show(w,"移除双服入口与自动切服守护，并把游戏目录切回官服登录组件？所有游戏文件都会保留。","还原原版",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK){mode="restore";Run();}
    });
 }
 async void Scan(string preferred=null,bool exact=false,bool afterInstall=false) {
   try{
    Page("正在查找库洛游戏","找到后将核对双服配置，四个入口共用一份游戏文件。",null,"检查本机安装记录…");
    inv=await Task.Run(()=>Inventory.Scan(preferred));
    if(done)return;
    if(exact&&preferred!=null&&!inv.platforms.Contains(preferred,StringComparer.OrdinalIgnoreCase)){
        Page("未识别选定的启动器","请选择国服统一启动器根目录的 launcher.exe。请勿选择独立渠道版或游戏本体。",preferred);
        Btn("Primary","重新定位",ChooseLauncher);Btn("Other","自动检测",()=>Scan());return;
    }
    if(inv.platforms.Count==0){
        if(afterInstall||inv.suspect.Count>0||mode=="restore"){
            Page("还未找到可配置的版本",afterInstall?"如果安装已经完成，请确认安装位置。若官方安装器已打开库洛游戏，请先从托盘退出。":"请确认国服统一启动器已安装并更新完成，再选择它的 launcher.exe。",inv.suspect.FirstOrDefault()??preferred);
            Btn("Primary","重新检测",()=>Scan(preferred));Btn("Other","手动定位",ChooseLauncher);
            if(mode!="restore")Btn("Extra","选择安装位置",InstallPage);return;
        }
        InstallPage();return;
    }
    if(preferred!=null&&inv.platforms.Contains(preferred,StringComparer.OrdinalIgnoreCase))root=inv.platforms.First(s=>String.Equals(preferred,s,StringComparison.OrdinalIgnoreCase));
    else if(inv.platforms.Count==1)root=inv.platforms[0];
    else{
        Page("检测到多个库洛启动器","请选择需要配置的 launcher.exe。其他目录将保持原样。",String.Join("\n",inv.platforms));
        Btn("Primary","选择启动器",ChooseLauncher);return;
    }
    if(mode=="manage")Manage();else Run();
   }catch(Exception ex){Fail(ex);}
 }
 async void Run(){
   try{
    bool restore=mode=="restore",test=mode=="check";
    Page(restore?"正在还原启动器":test?"正在检查配置":"正在准备双服入口",restore?"游戏文件会保留，并切回官服登录组件。":"正在核对两个渠道的资源编号、共享目录和登录组件。",root+"  ·  "+inv.roots[root],"验证官方签名及同版本备份…");
    locked=true;
    var poster=new Action<string,int>((s,n)=>{w.Dispatcher.BeginInvoke(new Action(()=>{if(!done)Meter(s,n);}));});
    string desc=await Task.Run(()=>{
        var lines=new List<string>();
        string first=Engine.Run(inv,root,mode,manual);
        if(!String.IsNullOrEmpty(first))lines.Add(first);
        if(mode=="apply"){
            ChannelSetup.StopGuard();
            poster("正在准备共享包体登录组件…",-1);
            var extra=ChannelSetup.Apply(root,poster,CancellationToken.None);
            if(extra!=null)lines.AddRange(extra);
        }else if(mode=="restore"){
            ChannelSetup.StopGuard();
            poster("正在切回官服登录组件…",-1);
            var extra=ChannelSetup.Restore(root,poster,CancellationToken.None);
            if(extra!=null)lines.AddRange(extra);
        }
        return String.Join("\n",lines);
    });
    if(done)return;
    if(restore||test){
       Page(restore?"已还原原版":"检查完成",restore?"启动器已恢复原版，游戏文件仍然保留。":"本次未写入启动器文件。",desc);
       Btn("Primary","完成",()=>w.Close());Btn("Other","管理配置",Manage);return;
    }
    Page("双服入口已就绪","正在打开库洛游戏。四个入口共用同一份游戏文件；选择带 B 标记的入口时会自动切换登录组件。",desc);
    locked=true;
    await Task.Delay(550);
    Trust.Verify(Inventory.Launcher(root),false);
    Process.Start(new ProcessStartInfo(Inventory.Launcher(root)){WorkingDirectory=root,UseShellExecute=true});
    locked=false;
    w.Close();
   }catch(Exception ex){Fail(ex);}
 }
 void Fail(Exception e) {
    if(done)return;
    if(e is Access||e is UnauthorizedAccessException) {
        Page("需要写入安装目录",e.Message,root);
        Btn("Primary","以管理员身份重试",()=>{
            try{
              if(root==null){Scan();return;}
              var a=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--"+mode+" \""+root+"\""+(manual==null?"":" \""+manual+"\"")){UseShellExecute=true,Verb="runas"};
              Process.Start(a);w.Close();
            }catch(Exception ee){Page("未获得写入权限",ee.Message);Btn("Primary","重新检测",()=>Scan());}
        });Btn("Other","关闭",()=>w.Close());return;
    }
    if(e is Busy){
        Page("请先退出库洛游戏",e.Message,root);
        Btn("Primary","已退出，继续",()=>Scan(root,true));Btn("Other","关闭",()=>w.Close());return;
    }
    Page("操作未完成",e.Message,root);
    Btn("Primary","重新检测",()=>Scan());
    Btn("Other","选择启动器",ChooseLauncher);
    if(root!=null)Btn("Extra","管理配置",Manage);
 }
 void Pick(string path){
    try{
       dest=Official.Destination(path);
       Get<TextBox>("Where").Text=dest;
       Get<Button>("Primary").IsEnabled=true;
       Get<Button>("Copy").Content="复制";
       foreach(Button button in Get<WrapPanel>("DiskList").Children)
        button.Background=(Brush)new BrushConverter().ConvertFromString((string)button.Tag==path?"#125E64":"#253342");
    }catch(Exception e){MessageBox.Show(w,e.Message);}
 }
 void InstallPage(){
    mode="apply";root=null;
    Page("选择库洛游戏安装位置","未找到可用的国服统一启动器。请选择目标磁盘，或定位已安装的 launcher.exe。");
    Visible("InstallBox",true);
    var list=Get<WrapPanel>("DiskList");
    list.Children.Clear();
    foreach(var d in DriveInfo.GetDrives()){
      try{
       if(d.DriveType!=DriveType.Fixed||!d.IsReady||d.AvailableFreeSpace < 1073741824)continue;
       string disk=d.Name;
       var b=new Button{Content=disk.Substring(0,2)+"   "+(d.AvailableFreeSpace/1073741824L)+" GB 可用",Tag=disk,Margin=new Thickness(0,0,8,6),Padding=new Thickness(12,7,12,7),FontSize=13};
       b.Click+=(s,a)=>Pick(disk);
       list.Children.Add(b);
      }catch(IOException){}
    }
    var browse=new Button{Content="自定义目录…",Tag="",Margin=new Thickness(0,0,0,6),FontSize=13};
    browse.Click+=(s,e)=>{
        using(var f=new Forms.FolderBrowserDialog{Description="选择安装位置，将在所选文件夹下使用 KuroGames Launcher 子目录。",ShowNewFolderButton=true}){
            if(f.ShowDialog()==Forms.DialogResult.OK){
                string path=f.SelectedPath;
                if(path==Path.GetPathRoot(path))Pick(path);
                else Pick(String.Equals(Path.GetFileName(path),"KuroGames Launcher",StringComparison.OrdinalIgnoreCase)?path:Path.Combine(path,"KuroGames Launcher"));
            }
        }
    };
    list.Children.Add(browse);
    Btn("Primary","下载并运行官方安装包",()=>Install(null));
    Btn("Other","已有启动器",ChooseLauncher);
    Btn("Extra","使用本地安装包",LocalSetup);
    Get<Button>("Primary").IsEnabled=dest!=null;
    Get<TextBox>("Where").Text=dest??"请选择磁盘或自定义目录";
    Text("Foot","仅安装启动器，不会自动下载游戏");
 }
 void LocalSetup(){
    if(dest==null){MessageBox.Show(w,"请先选择目标磁盘或目录。");return;}
    var dlg=new OpenFileDialog{Title="选择库洛游戏官方安装程序",Filter="安装程序|*.exe"};
    if(dlg.ShowDialog(w)==true)Install(dlg.FileName);
 }
 static bool Occupied(string dir){ try{return Directory.EnumerateFileSystemEntries(dir).Any();}catch{return true;} }
 async void Install(string local){
    if(dest==null)return;
    if(Directory.Exists(dest)&&Occupied(dest)){
      if(File.Exists(Inventory.Launcher(dest))){Scan(dest,true);return;}
      MessageBox.Show(w,"所选文件夹已包含其他文件。请选择一个空目录。");return;
    }
    using(var space=new Scratch())
    using(var cts=new CancellationTokenSource()){
      cancel=cts;
      try{
        Page(local==null?"正在获取官方安装包":"正在验证本地安装包","安装界面打开后，请核对目录。安装完成后助手会继续配置。",dest,"检查安装包…");
        Btn("Other","取消",()=>{cts.Cancel();Text("Status","正在取消…");});
        var poster=new Action<string,int>((s,n)=>{w.Dispatcher.BeginInvoke(new Action(()=>{if(cancel==cts&&!cts.IsCancellationRequested)Meter(s,n);}));});
        string file=await Task.Run(()=>{if(local!=null){Trust.Verify(local,true);return local;}return Official.Download(space.dir,poster,cts.Token);});
        cts.Token.ThrowIfCancellationRequested();
        cancel=null;if(done)return;
        Page("请在官方窗口完成安装","请核对安装位置。若安装完成后自动打开库洛游戏，请从托盘退出，助手会继续配置。",dest,"等待官方安装程序…");
        Btn("Other","复制目标路径",()=>{try{Clipboard.SetText(dest);}catch{MessageBox.Show(w,dest);}});
        installing=true;
        try{
           using(var process=Process.Start(new ProcessStartInfo(file,"/D="+dest){UseShellExecute=true,WorkingDirectory=Path.GetDirectoryName(file)})){
              if(process==null)throw new IOException("无法启动安装程序。");
              await Task.Run(()=>process.WaitForExit());
           }
           await Task.Delay(1200);
        }finally{installing=false;}
        Scan(dest,false,true);
      }catch(OperationCanceledException){if(!done)InstallPage();}
      catch(Exception e){
          if(done)return;
          Page("安装尚未完成",e.Message,dest);
          Btn("Primary","返回安装选项",InstallPage);Btn("Other","重新检测",()=>Scan(dest));Btn("Extra","使用本地安装包",LocalSetup);
      }finally{cancel=null;}
    }
 }
 internal void Start(string[] args) {
    var app=new Application();
    mode=args.Contains("--restore")?"restore":args.Contains("--check")?"check":args.Contains("--manage")||(Keyboard.Modifiers&ModifierKeys.Shift)!=0?"manage":"apply";
    string pref=null;
    foreach(var a in args.Where(v=>!v.StartsWith("--"))){
        try{
          string path=Path.GetFullPath(a);
          if(File.Exists(path))path=Path.GetDirectoryName(path);
          if(File.Exists(Inventory.Launcher(path)))pref=path;
          else if(File.Exists(Path.Combine(path,"PGR.exe"))||File.Exists(Path.Combine(path,"Wuthering Waves.exe")))manual=path;
        }catch{}
    }
    w.ContentRendered+=delegate{if(!started){started=true;Scan(pref,pref!=null);}};
    app.Run(w);
 }
 bool started=false;
 [STAThread] public static void Main(string[] args){
    try {
        if(args.Contains("--guard")){Guard.Run(args);return;}
        bool owner;
        using(var gate=new Mutex(true,@"Local\KuroDualAssistant"+(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)?"Admin":"User"),out owner)){
          if(!owner){MessageBox.Show("双服助手已在运行。","双服助手");return;}
          new Tool().Start(args);
        }
    }catch(Exception e){
      MessageBox.Show(e.Message,"双服助手");
    }
 }
}

