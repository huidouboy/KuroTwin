using System;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
 string root,manual,mode="home",autoMode,dest,page="home";
 bool locked,installing,done,started,binding;
 CancellationTokenSource cancel;
 readonly Dictionary<Button,Action> handlers=new Dictionary<Button,Action>();
 FeaturesFile features=new FeaturesFile(),appliedFeatures=new FeaturesFile();
 PathsFile paths=new PathsFile();
 ExtrasFile extrasWorking;
 readonly HashSet<int> pendingAddedUids=new HashSet<int>();
 readonly HashSet<int> removeSelected=new HashSet<int>();
 sealed class AdaptiveCard {
    public FoundClient client;
    public string game;
    public bool hasLauncher;
    public string root;
    public bool enabled,appliedEnabled;
    public ToggleButton toggle;
    public TextBlock state;
    public TextBlock hint;
 }
 readonly List<AdaptiveCard> adaptiveCards=new List<AdaptiveCard>();

 T Get<T>(string name) where T:class {return (T)w.FindName(name);}
 void Visible(string name,bool yes){Get<UIElement>(name).Visibility=yes?Visibility.Visible:Visibility.Collapsed;}
 void Text(string name,string text){Get<TextBlock>(name).Text=text??"";}
 static Brush Brush(string hex){try{return (Brush)new BrushConverter().ConvertFromString(hex);}catch{return Brushes.Transparent;}}
 static bool ContainsAny(string text,string[] keys){if(String.IsNullOrEmpty(text))return false;foreach(var k in keys)if(text.IndexOf(k,StringComparison.Ordinal)>=0)return true;return false;}
 static FeaturesFile CopyFeatures(FeaturesFile f){
    return new FeaturesFile{
        schema=2,wwBili=f!=null&&f.wwBili,pgrBili=f!=null&&f.pgrBili,
        wwOfficial=(f==null||!f.wwOfficial.HasValue)?true:f.wwOfficial.Value,
        pgrOfficial=(f==null||!f.pgrOfficial.HasValue)?true:f.pgrOfficial.Value
    };
 }
 void OnClick(string name,Action action){Get<Button>(name).Click+=(s,e)=>{action();};}

 internal Tool(){
    using(var x=Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))w=(Window)XamlReader.Load(x);
    // 小屏幕或高缩放下自动收窄，避免底部操作栏落到屏幕外；内容区可滚动。
    try{
        double maxW=Math.Max(880,SystemParameters.WorkArea.Width-24),maxH=Math.Max(500,SystemParameters.WorkArea.Height-24);
        if(w.Width>maxW)w.Width=maxW;
        if(w.Height>maxH)w.Height=maxH;
    }catch{}
    using(var ico=Assembly.GetExecutingAssembly().GetManifestResourceStream("launcher.ico")){
       var frames=new IconBitmapDecoder(ico,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames;
       Get<Image>("Logo").Source=frames.OrderBy(x=>Math.Abs(x.PixelWidth-96)).First();
       w.Icon=frames.OrderBy(x=>Math.Abs(x.PixelWidth-48)).First();
    }
    foreach(string name in new[]{"Primary","Other","Extra","More","Aux"}){
        var b=Get<Button>(name);b.Click+=(s,e)=>{Action a;if(handlers.TryGetValue(b,out a))a();};
    }
    OnClick("MinButton",()=>{w.WindowState=WindowState.Minimized;});
    OnClick("CloseButton",()=>{w.Close();});
    OnClick("NavHome",NavigateHome);
    OnClick("NavExtras",NavigateExtras);
    OnClick("NavPaths",NavigatePaths);
    OnClick("RestoreNav",ConfirmRestore);
    OnClick("RescanButton",()=>{if(!locked&&!installing)Scan(root,false);});
    OnClick("OpenPathsButton",NavigatePaths);
    OnClick("PathsBackButton",()=>{if(!locked&&!installing)ShowHome();});
    OnClick("PathsApplyButton",()=>{if(locked||installing||root==null)return;SavePaths();ApplyFromHome();});
    OnClick("LocateLauncherButton",()=>{if(!locked&&!installing)ChooseLauncher();});
    OnClick("HomeManageExtras",NavigateExtras);
    OnClick("HomeApplyButton",ApplyFromHome);
    OnClick("HomeCheckButton",StartCheck);
    OnClick("AddWwOfficial",()=>ChooseExtraDir("ww",ChanFiles.Off));
    OnClick("AddWwBili",()=>ChooseExtraDir("ww",ChanFiles.Bili));
    OnClick("AddPgrOfficial",()=>ChooseExtraDir("pgr",ChanFiles.Off));
    OnClick("AddPgrBili",()=>ChooseExtraDir("pgr",ChanFiles.Bili));
    OnClick("InstallPrimary",()=>Install(null));
    OnClick("InstallOther",ChooseLauncher);
    OnClick("InstallExtra",LocalSetup);
    OnClick("AdaptiveApplyButton",RunAdaptiveApply);
    OnClick("AdaptiveRescanButton",()=>{if(!locked&&!installing)Scan();});
    OnClick("Copy",()=>{if(!String.IsNullOrEmpty(dest)){try{Clipboard.SetText(dest);Get<Button>("Copy").Content="已复制";}catch{Get<TextBox>("Where").SelectAll();}}});
    Text("VersionBadge",AppInfo.DisplayVersion);Text("VersionFooter",AppInfo.Version+" Beta · 非官方工具");
    BindModeButton("WwModeOfficial","ww","official");BindModeButton("WwModeBoth","ww","both");BindModeButton("WwModeBili","ww","bili");
    BindModeButton("PgrModeOfficial","pgr","official");BindModeButton("PgrModeBoth","pgr","both");BindModeButton("PgrModeBili","pgr","bili");
    w.Closing+=(s,e)=>{
        if(installing||locked){e.Cancel=true;MessageBox.Show(w,"当前操作尚未完成。请等待操作结束，或在支持取消的任务中先取消。","库洛双栖",MessageBoxButton.OK,MessageBoxImage.Information);return;}
        if(ExtrasDirty()&&!ConfirmDiscardExtras()){e.Cancel=true;return;}
        if(HomeFeaturesDirty()){
            var r=MessageBox.Show(w,"有入口设置尚未应用到启动器。设置草稿已经保存，关闭后不会修改启动器。\n\n仍要关闭助手吗？","存在待应用更改",MessageBoxButton.OKCancel,MessageBoxImage.Question);
            if(r!=MessageBoxResult.OK){e.Cancel=true;return;}
        }
        if(cancel!=null)cancel.Cancel();
        done=true;
    };
 }

 // ---------------- 通用界面状态 ----------------
 void SetNav(string active){
    Brush onBg=Brush("#17313C"),onFg=Brush("#74EEE3"),offFg=Brush("#A9BECC");
    Get<Button>("NavHome").Background=active=="home"?onBg:Brushes.Transparent;
    Get<Button>("NavHome").Foreground=active=="home"?onFg:offFg;
    Get<Button>("NavHome").FontWeight=active=="home"?FontWeights.SemiBold:FontWeights.Normal;
    Get<Button>("NavExtras").Background=active=="extras"?onBg:Brushes.Transparent;
    Get<Button>("NavExtras").Foreground=active=="extras"?onFg:offFg;
    Get<Button>("NavExtras").FontWeight=active=="extras"?FontWeights.SemiBold:FontWeights.Normal;
    Get<Button>("NavPaths").Background=active=="paths"?onBg:Brushes.Transparent;
    Get<Button>("NavPaths").Foreground=active=="paths"?onFg:offFg;
    Get<Button>("NavPaths").FontWeight=active=="paths"?FontWeights.SemiBold:FontWeights.Normal;
 }
 void SetHeaderStatus(bool found,string text,bool busy=false){
    Text("HeaderLauncherText",text);
    Get<System.Windows.Shapes.Ellipse>("HeaderDot").Fill=busy?Brush("#E8B75E"):found?Brush("#57E1D6"):Brush("#E8B75E");
    Get<Border>("HeaderLauncherPill").Background=busy?Brush("#1B2A2C"):found?Brush("#122C31"):Brush("#2A241C");
 }
 void UpdateLauncherCard(){
    string ver=(inv!=null&&root!=null&&inv.roots.ContainsKey(root))?inv.roots[root]:"—";
    Text("LauncherVersionText","版本 "+ver);
    Text("LauncherPathText",String.IsNullOrEmpty(root)?"未定位启动器":root);
    var pinParts=new List<string>();
    if(paths!=null&&paths.wwPinned&&!String.IsNullOrEmpty(paths.wwDir))pinParts.Add("鸣潮："+paths.wwDir);
    if(paths!=null&&paths.pgrPinned&&!String.IsNullOrEmpty(paths.pgrDir))pinParts.Add("战双："+paths.pgrDir);
    string extraInfo=pinParts.Count>0?"固定默认路径 · "+String.Join(" · ",pinParts):(String.IsNullOrEmpty(manual)?"":"手动定位游戏目录："+manual);
    Text("LauncherManualText",extraInfo);
    Get<TextBlock>("LauncherManualText").Foreground=Brush(pinParts.Count>0?"#7BE9DF":"#E5B969");
    Visible("LauncherManualText",!String.IsNullOrEmpty(extraInfo));
 }
 void RefreshSidebarCount(int n){
    Get<Button>("NavExtras").Content=n>0?"额外客户端  ·  "+n:"额外客户端";
 }
 void SetExtrasHomeSummary(List<ExtraItem> items){
    if(items==null||items.Count==0){Text("ExtrasHomeSummary","暂无额外客户端 · 可添加独立目录的官服 / B 服入口");return;}
    var names=items.Take(2).Select(x=>x.name).ToList();
    string s="已添加："+String.Join("、",names)+(items.Count>2?" 等 "+items.Count+" 个":"");
    Text("ExtrasHomeSummary",s);
 }
 int SavedExtrasCount(){try{return root==null?0:ExtrasStore.Load(root).items.Count;}catch{return 0;}}

 // ---------------- 自适应：只检测 B 服单游戏启动器 ----------------
 static string GameShort(string game){return game=="ww"?"鸣潮":"战双";}
 static string GameFullName(string game){return game=="ww"?"鸣潮":"战双帕弥什";}
 static string ChannelShort(string channel){return channel==ChanFiles.Bili?"B 服":"官服";}
 static string ClientLabel(FoundClient c){return GameFullName(c.game)+" · "+ChannelShort(c.channel);}

 // ---------------- 页面切换 ----------------
 void ClearChoices(){var panel=Get<WrapPanel>("Choices");panel.Children.Clear();Visible("Choices",false);}
 void ShowStatusPage(string title,string description,string detail=null,string status=null){
    page="status";locked=false;
    Visible("HomePage",false);Visible("ExtrasPage",false);Visible("PathsPage",false);Visible("AdaptivePage",false);Visible("InstallPagePanel",false);Visible("StatusPage",true);
    Visible("HomeActionBar",false);Visible("ExtrasActionBar",false);Visible("PathsActionBar",false);Visible("AdaptiveActionBar",false);
    try{Visible("NavPaths",root!=null);}catch{}
    SetNav("status");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    Text("TitleText",title);Text("Info",description);Text("Detail",detail);
    Visible("DetailBox",!String.IsNullOrEmpty(detail));
    Visible("Meter",status!=null);
    if(status!=null)Meter(status,-1);
    Visible("Actions",false);
    foreach(var name in new[]{"Primary","Other","Extra","More","Aux"})Visible(name,false);
    ClearChoices();
    handlers.Clear();
    SetNavAvailability(false,false);
 }
 void Meter(string s,int n){
    var bar=Get<ProgressBar>("Progress");bar.IsIndeterminate=n<0;bar.Value=Math.Max(0,n);Text("Status",s);
 }
 void Btn(string name,string label,Action action){
    var b=Get<Button>(name);b.Content=label;b.IsEnabled=true;Visible(name,true);Visible("Actions",true);
    b.Style=(Style)w.FindResource(name=="Primary"?"PrimaryButton":"SecondaryButton");
    handlers[b]=action;
 }
 void BindModeButton(string name,string game,string mode){Get<RadioButton>(name).Checked+=(s,e)=>SetHomeMode(game,mode);}
 void SetHomeMode(string game,string mode){
    if(binding||root==null)return;
    bool bili=mode!="official",official=mode!="bili";
    if(game=="ww"){features.wwBili=bili;features.wwOfficial=official;}else{features.pgrBili=bili;features.pgrOfficial=official;}
    try{SaveFeatures();}catch(Exception ex){MessageBox.Show(w,"保存设置草稿失败："+ex.Message,"库洛双栖",MessageBoxButton.OK,MessageBoxImage.Warning);}
    UpdateHomeSelection();
 }
 static string ModeOf(bool bili,bool official){return !bili?"official":official?"both":"bili";}
 static string ModeLabel(string mode){return mode=="both"?"官服 + B 服":mode=="bili"?"仅 B 服":"仅官服";}
 string ModeOfGame(FeaturesFile f,bool ww){return ww?ModeOf(f!=null&&f.wwBili,f==null||!f.wwOfficial.HasValue||f.wwOfficial.Value):ModeOf(f!=null&&f.pgrBili,f==null||!f.pgrOfficial.HasValue||f.pgrOfficial.Value);}
 bool HomeFeaturesDirty(){return ModeOfGame(features,true)!=ModeOfGame(appliedFeatures,true)||ModeOfGame(features,false)!=ModeOfGame(appliedFeatures,false);}
 void SetNavAvailability(bool officialPages,bool canRestore){
    Get<Button>("NavHome").IsEnabled=officialPages;Get<Button>("NavExtras").IsEnabled=officialPages;Get<Button>("NavPaths").IsEnabled=officialPages;Get<Button>("RestoreNav").IsEnabled=canRestore;
 }
 void UpdateHomeSelection(){
    if(root==null)return;
    string wm=ModeOfGame(features,true),pm=ModeOfGame(features,false),awm=ModeOfGame(appliedFeatures,true),apm=ModeOfGame(appliedFeatures,false);
    bool wDirty=wm!=awm,pDirty=pm!=apm;
    binding=true;
    Get<RadioButton>("WwModeOfficial").IsChecked=wm=="official";Get<RadioButton>("WwModeBoth").IsChecked=wm=="both";Get<RadioButton>("WwModeBili").IsChecked=wm=="bili";
    Get<RadioButton>("PgrModeOfficial").IsChecked=pm=="official";Get<RadioButton>("PgrModeBoth").IsChecked=pm=="both";Get<RadioButton>("PgrModeBili").IsChecked=pm=="bili";
    binding=false;
    Get<Border>("WwCard").Background=Brush(wm!="official"?"#132630":"#121F2B");Get<Border>("WwCard").BorderBrush=Brush(wDirty?"#6E8F91":wm!="official"?"#39BEB6":"#223646");
    Get<Border>("PgrCard").Background=Brush(pm!="official"?"#132630":"#121F2B");Get<Border>("PgrCard").BorderBrush=Brush(pDirty?"#6E8F91":pm!="official"?"#39BEB6":"#223646");
    Text("WwAppliedText","上次应用："+ModeLabel(awm));Text("PgrAppliedText","上次应用："+ModeLabel(apm));
    Text("WwBiliState",wDirty?"待应用":"未更改");Get<TextBlock>("WwBiliState").Foreground=Brush(wDirty?"#E5B969":"#7F98AA");
    Text("PgrBiliState",pDirty?"待应用":"未更改");Get<TextBlock>("PgrBiliState").Foreground=Brush(pDirty?"#E5B969":"#7F98AA");
    Text("WwBiliHint",wm=="official"?"只显示鸣潮官服，不添加 B 服入口。":wm=="both"?"官服与 B 服同时显示，共用游戏文件并按入口切服。":"只显示鸣潮 B 服；官服组件仍保留，可随时恢复。");
    Text("PgrBiliHint",pm=="official"?"只显示战双官服，不添加 B 服入口。":pm=="both"?"官服与 B 服同时显示，共用游戏文件并按入口切服。":"只显示战双 B 服；官服组件仍保留，可随时恢复。");
    int ex=SavedExtrasCount();var entries=new List<string>();
    if(wm!="bili")entries.Add("鸣潮官服");if(wm!="official")entries.Add("鸣潮 B 服");
    if(pm!="bili")entries.Add("战双官服");if(pm!="official")entries.Add("战双 B 服");
    string extras=ex>0?" · 额外客户端 "+ex+" 个":"";
    if(wDirty||pDirty){Text("HomeSummaryTitle","有入口更改待应用");Text("HomeSummarySub","应用后将显示："+String.Join("、",entries)+extras);}
    else{Text("HomeSummaryTitle","当前选择与上次应用一致");Text("HomeSummarySub","启动器入口："+String.Join("、",entries)+extras);}
    RefreshSidebarCount(ex);
 }

 void ShowHome(){
    if(root==null)return;
    page="home";ResetExtrasWorking();adaptiveCards.Clear();
    Visible("HomePage",true);Visible("ExtrasPage",false);Visible("PathsPage",false);Visible("AdaptivePage",false);Visible("InstallPagePanel",false);Visible("StatusPage",false);
    Visible("HomeActionBar",true);Visible("ExtrasActionBar",false);Visible("PathsActionBar",false);Visible("AdaptiveActionBar",false);
    Visible("NavPaths",true);SetNavAvailability(true,true);
    SetNav("home");SetHeaderStatus(true,"已找到库洛启动器");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    UpdateLauncherCard();
    List<ExtraItem> saved=null;try{saved=ExtrasStore.Load(root).items;}catch{}
    SetExtrasHomeSummary(saved);
    UpdateHomeSelection();
    Get<Button>("HomeApplyButton").IsEnabled=true;Get<Button>("HomeCheckButton").IsEnabled=true;
 }
 FeaturesFile LoadFeaturesAt(string dir){
    try{var f=FeaturesStore.Load(dir);return f??new FeaturesFile();}catch{return new FeaturesFile();}
 }
 FeaturesFile LoadAppliedFeaturesAt(string dir){
    try{var f=FeaturesStore.LoadApplied(dir);return f??LoadFeaturesAt(dir);}catch{return LoadFeaturesAt(dir);}
 }
 void BuildAdaptiveCards(){
    adaptiveCards.Clear();
    if(inv==null)return;
    foreach(string game in new[]{"ww","pgr"}){
        var cands=inv.clients.Where(c=>c.isStandalone&&c.installed&&c.game==game&&c.channel==ChanFiles.Bili).ToList();
        if(cands.Count==0)continue;
        var launcher=cands.Where(c=>!String.IsNullOrEmpty(c.launcherRoot)&&File.Exists(Path.Combine(c.launcherRoot,"launcher.exe"))).OrderByDescending(c=>ChanFiles.VersionKey(c.version)).FirstOrDefault();
        var chosen=launcher??cands.OrderByDescending(c=>ChanFiles.VersionKey(c.version)).First();
        var card=new AdaptiveCard{client=chosen,game=game,hasLauncher=launcher!=null,root=launcher!=null?launcher.launcherRoot:null};
        if(card.hasLauncher){var f=LoadFeaturesAt(card.root);var applied=LoadAppliedFeaturesAt(card.root);card.enabled=game=="ww"?f.wwBili:f.pgrBili;card.appliedEnabled=game=="ww"?applied.wwBili:applied.pgrBili;}
        adaptiveCards.Add(card);
    }
 }
 void UpdateCardVisual(AdaptiveCard card){
    bool dirty=card.hasLauncher&&card.enabled!=card.appliedEnabled;
    if(card.state!=null){
        card.state.Text=!card.hasLauncher?"仅客户端":dirty?(card.enabled?"待添加官服":"待还原为 B 服"):(card.enabled?"已开启":"未开启");
        card.state.Foreground=Brush(!card.hasLauncher?"#7F98AA":dirty?"#E5B969":card.enabled?"#6FE9DF":"#7F98AA");
    }
    if(card.hint!=null){
        card.hint.Text=!card.hasLauncher?"未检测到该游戏的 B 服启动器，暂时无法添加官服切换。可以先直接启动已有客户端；安装官方统一启动器后会回到官方配置模式。":
            dirty?"此项更改尚未写入启动器。点击底部「应用配置」后生效，关闭助手不会写入启动器。":card.enabled?"已写入官服切换入口，与 B 服共用游戏文件并按所选入口自动切换登录组件。":"保持 B 服启动器原样，不添加官服入口。";
    }
 }
 void UpdateAdaptiveSummary(){
    if(page!="adaptive")return;
    var launchers=adaptiveCards.Where(c=>c.hasLauncher).ToList();
    var on=launchers.Where(c=>c.enabled).ToList();
    if(launchers.Count==0){
        Text("AdaptiveSummaryTitle","仅检测到独立 B 服客户端");
        Text("AdaptiveSummarySub","未发现 B 服启动器，无法为它添加官服切换；可先直接启动客户端或安装官方统一启动器");
        var b0=Get<Button>("AdaptiveApplyButton");b0.Content="未发现 B 服启动器";b0.IsEnabled=false;
        return;
    }
    if(on.Count==0){
        Text("AdaptiveSummaryTitle","将保持 B 服启动器原样");
        Text("AdaptiveSummarySub","只显示检测到的游戏；按需开启上方「添加官服切换」，应用后只为开启的启动器写入");
    }else{
        var names=on.Select(c=>GameFullName(c.game)).ToList();
        Text("AdaptiveSummaryTitle","将为 "+String.Join("、",names)+" 添加官服切换");
        Text("AdaptiveSummarySub","分别写入对应的 B 服启动器，官服 / B 服共用游戏文件并自动切换登录组件");
    }
    var b=Get<Button>("AdaptiveApplyButton");b.Content="应用配置";b.IsEnabled=true;
 }
 void BuildAdaptiveCard(AdaptiveCard card,StackPanel panel){
    var c=card.client;bool hasL=card.hasLauncher;bool ww=card.game=="ww";
    var row=new Border{Background=Brush("#121F2B"),BorderBrush=Brush(hasL?"#2B4F55":"#2C3945"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(16,13,16,13),Margin=new Thickness(0,0,0,11)};
    var rootPanel=new StackPanel();
    var head=new Grid();
    head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
    head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
    head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
    var badge=new Border{Width=42,Height=42,CornerRadius=new CornerRadius(11),Background=Brush(ww?"#17343F":"#36232D"),VerticalAlignment=VerticalAlignment.Center};
    badge.Child=new TextBlock{Text=ww?"鸣":"战",FontSize=18,FontWeight=FontWeights.Bold,Foreground=Brush(ww?"#7EEBE3":"#FF9BAA"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
    head.Children.Add(badge);
    var mid=new StackPanel{Margin=new Thickness(12,0,10,0),VerticalAlignment=VerticalAlignment.Center};
    var top=new WrapPanel{Orientation=Orientation.Horizontal};
    top.Children.Add(new TextBlock{Text=GameFullName(card.game)+" · "+(hasL?"B 服启动器":"B 服客户端"),FontSize=15.5,FontWeight=FontWeights.Bold,Foreground=Brush("#F1F7FA"),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center});
    top.Children.Add(new Border{Background=Brush(ww?"#15343A":"#382431"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text="v"+(c.version??"?"),FontSize=10.5,Foreground=Brush(ww?"#72E8DE":"#FFA4B3")}});
    top.Children.Add(new Border{Background=Brush("#1A2B38"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,0,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text=hasL?"独立单游戏启动器":"仅检测到客户端",FontSize=10.5,Foreground=Brush("#9AB4C6")}});
    if(hasL)top.Children.Add(new Border{Background=Brush("#14343A"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,0,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text="可单独配置",FontSize=10.5,Foreground=Brush("#7FE8E0")}});
    mid.Children.Add(top);
    if(hasL){
        mid.Children.Add(new TextBlock{Text="启动器："+card.root,FontSize=11.5,Foreground=Brush("#8CA6B8"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(0,4,0,0)});
        mid.Children.Add(new TextBlock{Text="游戏目录："+c.dir,FontSize=11.5,Foreground=Brush("#7F99AC"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(0,2,0,0)});
    }else{
        mid.Children.Add(new TextBlock{Text="游戏目录："+c.dir,FontSize=11.5,Foreground=Brush("#8CA6B8"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(0,4,0,0)});
    }
    Grid.SetColumn(mid,1);head.Children.Add(mid);
    if(hasL){
        var tg=new ToggleButton{Style=(Style)w.FindResource("SwitchToggle"),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,4,0,0)};
        try{System.Windows.Automation.AutomationProperties.SetName(tg,"为"+GameFullName(card.game)+" B 服启动器添加官服切换");System.Windows.Automation.AutomationProperties.SetAutomationId(tg,"AdaptiveToggle_"+card.game);}catch{}
        binding=true;tg.IsChecked=card.enabled;binding=false;
        card.toggle=tg;Grid.SetColumn(tg,2);head.Children.Add(tg);
    }else{
        string target=(!String.IsNullOrEmpty(c.launcherPath)&&File.Exists(c.launcherPath))?c.launcherPath:c.exePath;
        if(!String.IsNullOrEmpty(target)&&File.Exists(target)){
            var act=new Button{Content="直接启动",Style=(Style)w.FindResource("SmallButton"),VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(14,7,14,7),Background=Brush("#1B343A"),Foreground=Brush("#8AECE4")};
            act.Click+=(s,e)=>LaunchStandalone(c);Grid.SetColumn(act,2);head.Children.Add(act);
        }
    }
    rootPanel.Children.Add(head);
    rootPanel.Children.Add(new Border{Height=1,Background=Brush("#1E3040"),Margin=new Thickness(0,10,0,9)});
    var foot=new Grid();
    foot.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
    foot.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
    var left=new StackPanel();
    left.Children.Add(new TextBlock{Text=hasL?"添加官服切换":"未发现该游戏的 B 服启动器",FontSize=12.5,FontWeight=FontWeights.SemiBold,Foreground=Brush("#DDEAF2")});
    var hint=new TextBlock{FontSize=11.5,Foreground=Brush("#8FA7B9"),LineHeight=18,Margin=new Thickness(0,4,10,0),TextWrapping=TextWrapping.Wrap};
    card.hint=hint;left.Children.Add(hint);
    foot.Children.Add(left);
    var state=new TextBlock{Text=hasL?(card.enabled?"已开启":"未开启"):"仅客户端",FontSize=11.5,Foreground=Brush(hasL&&card.enabled?"#6FE9DF":"#7F98AA"),VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,1,0,0)};
    card.state=state;Grid.SetColumn(state,1);foot.Children.Add(state);
    rootPanel.Children.Add(foot);
    row.Child=rootPanel;panel.Children.Add(row);
    if(hasL){
        card.toggle.Checked+=(s,e)=>{if(binding)return;card.enabled=true;UpdateCardVisual(card);UpdateAdaptiveSummary();};
        card.toggle.Unchecked+=(s,e)=>{if(binding)return;card.enabled=false;UpdateCardVisual(card);UpdateAdaptiveSummary();};
    }
    UpdateCardVisual(card);
 }
 void ShowAdaptivePage(){
    page="adaptive";root=null;locked=false;installing=false;features=new FeaturesFile();
    Visible("HomePage",false);Visible("ExtrasPage",false);Visible("PathsPage",false);Visible("AdaptivePage",true);Visible("InstallPagePanel",false);Visible("StatusPage",false);
    Visible("HomeActionBar",false);Visible("ExtrasActionBar",false);Visible("PathsActionBar",false);Visible("AdaptiveActionBar",true);
    Visible("NavPaths",false);SetNavAvailability(false,true);
    SetNav("status");SetHeaderStatus(false,"未检测到官方启动器 · 自适应配置");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    BuildAdaptiveCards();
    int launcherCount=adaptiveCards.Count(c=>c.hasLauncher);
    Text("AdaptiveCountText",adaptiveCards.Count>0?"检测到 "+adaptiveCards.Count+" 个游戏 · "+(launcherCount>0?launcherCount+" 个 B 服启动器可单独配置":"仅检测到独立客户端"):"");
    var panel=Get<StackPanel>("AdaptiveClientList");panel.Children.Clear();
    foreach(var card in adaptiveCards)BuildAdaptiveCard(card,panel);
    UpdateAdaptiveSummary();
 }
 void LaunchStandalone(FoundClient c){
    bool hasL=!String.IsNullOrEmpty(c.launcherPath)&&File.Exists(c.launcherPath);
    string target=hasL?c.launcherPath:c.exePath;
    try{
        if(String.IsNullOrEmpty(target)||!File.Exists(target))throw new IOException("找不到可启动的客户端程序，请重新检测。");
        string work=hasL?Path.GetDirectoryName(target):c.dir;
        Process.Start(new ProcessStartInfo(target){WorkingDirectory=work,UseShellExecute=true});
        ShowStatusPage("已启动已有客户端","已直接启动 "+ClientLabel(c)+"（"+(hasL?"B 服独立启动器":"游戏程序")+"）。这是未检测到 B 服启动器时的兼容入口，不会添加官服入口或自动切换渠道。",c.dir);
        Btn("Primary","关闭",()=>w.Close());Btn("Other","返回自适应配置",()=>{ShowAdaptivePage();});
    }catch(Exception ex){Fail(ex);}
 }
 void LaunchAdaptiveLauncher(AdaptiveCard card){
    try{
        string exe=Path.Combine(card.root,"launcher.exe");
        if(!File.Exists(exe))throw new IOException("找不到 B 服启动器，请重新检测。");
        Process.Start(new ProcessStartInfo(exe){WorkingDirectory=card.root,UseShellExecute=true});
        ShowStatusPage("已打开 "+GameFullName(card.game)+" B 服启动器","现在可以在该启动器左侧看到原有 B 服入口（带 B 角标）和新增的「官服」入口（带官角标）。选中入口后正常点击进入游戏，登录组件会按入口自动切换。",card.root);
        Btn("Primary","完成",()=>w.Close());Btn("Other","返回自适应配置",()=>{ShowAdaptivePage();});
    }catch(Exception ex){Fail(ex);}
 }
 async void RunAdaptiveApply(){
    if(locked||installing)return;
    var cards=adaptiveCards.Where(c=>c.hasLauncher).ToList();
    if(cards.Count==0)return;
    try{
    mode="adaptive";
    ShowStatusPage("正在应用自适应配置","只为检测到的 B 服启动器写入配置，不影响其他启动器。","已开启："+(cards.Any(c=>c.enabled)?String.Join("、",cards.Where(c=>c.enabled).Select(c=>GameFullName(c.game)+" B 服启动器")):"无（保持原样）"),"正在关闭相关启动器与守护…");
    locked=true;SetHeaderStatus(false,"正在应用自适应配置…",true);
    var poster=new Action<string,int>((s,n)=>{w.Dispatcher.BeginInvoke(new Action(()=>{if(!done)Meter(s,n);}));});
    var cardsCopy=cards;
    List<string> lines=await Task.Run(()=>{
        var all=new List<string>();
        foreach(var card in cardsCopy){
            string label=GameFullName(card.game)+" B 服启动器";
            poster("正在处理 "+label+"…",-1);
            var block=new List<string>();
            try{
                var f=LoadFeaturesAt(card.root);
                if(card.game=="ww")f.wwBili=card.enabled;else f.pgrBili=card.enabled;
                FeaturesStore.SaveDraft(card.root,f);
                var closed=Blocker.AutoClose(card.root);
                if(closed!=null&&closed.Count>0)block.Add("已自动关闭："+String.Join("、",closed));
                string first=Engine.Run(inv,card.root,"apply",null,null,card.game=="ww"?card.client.dir:null,card.game=="pgr"?card.client.dir:null,card.game,card.enabled);
                if(!String.IsNullOrEmpty(first))block.Add(first);
                ChannelSetup.StopGuardFor(ChannelSetup.GuardPath(card.root));
                poster("正在准备 "+GameShort(card.game)+" 的登录组件…",-1);
                var extra=ChannelSetup.Apply(card.root,poster,CancellationToken.None);
                if(extra!=null)block.AddRange(extra);
                FeaturesStore.SaveApplied(card.root,f);card.appliedEnabled=card.enabled;
            }catch(Exception ex){
                block.Add(label+"：操作未完成（"+ex.Message+"）");
            }
            all.Add("【"+label+"】\n"+String.Join("\n",block));
        }
        return all;
    });
    if(done)return;locked=false;SetHeaderStatus(false,"自适应配置已处理");
    string desc=String.Join("\n\n",lines);
    bool warn=ContainsAny(desc,new[]{"未完成","尚未","暂未","失败","新版本","未能"});
    var enabledCards=cardsCopy.Where(c=>c.enabled).ToList();
    ShowStatusPage(warn?"自适应配置已处理（有提示）":"自适应配置已应用",enabledCards.Count>0?"配置已写入对应 B 服启动器。在启动器里选带「官」标记的入口即可切换官服，选带「B」标记的入口使用 B 服。":"已保持 / 还原 B 服启动器原样，未添加官服入口。",desc);
    ClearChoices();
    if(enabledCards.Count>0){
        var panel=Get<WrapPanel>("Choices");
        foreach(var card in enabledCards){
            var cc=card;
            var b=new Button{Content="打开"+GameFullName(cc.game)+" B 服启动器",Style=(Style)w.FindResource("SecondaryButton"),Margin=new Thickness(0,0,8,8)};
            b.Click+=(s,e)=>LaunchAdaptiveLauncher(cc);panel.Children.Add(b);
        }
        Visible("Choices",true);
    }
    Btn("Primary","完成",()=>w.Close());
    Btn("Other","返回自适应配置",()=>{ShowAdaptivePage();});
    }catch(Exception ex){if(done)return;locked=false;Fail(ex);}
 }
 void ShowInstallPage(){
    page="install";root=null;locked=false;installing=false;
    Visible("HomePage",false);Visible("ExtrasPage",false);Visible("PathsPage",false);Visible("AdaptivePage",false);Visible("StatusPage",false);Visible("InstallPagePanel",true);
    Visible("HomeActionBar",false);Visible("ExtrasActionBar",false);Visible("PathsActionBar",false);Visible("AdaptiveActionBar",false);
    Visible("NavPaths",false);SetNavAvailability(false,false);
    SetNav("status");SetHeaderStatus(false,"未检测到启动器");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    BuildDiskList();
    var copy=Get<Button>("Copy");copy.Content="复制";
    Get<TextBox>("Where").Text=dest??"请选择磁盘或自定义目录";
    Get<Button>("InstallPrimary").IsEnabled=dest!=null;
    handlers.Clear();
 }

 // ---------------- 额外客户端 ----------------
 void ResetExtrasWorking(){extrasWorking=null;pendingAddedUids.Clear();removeSelected.Clear();}
 void EnsureExtrasWorking(){
    if(extrasWorking!=null)return;
    extrasWorking=ExtrasStore.Load(root);pendingAddedUids.Clear();removeSelected.Clear();
 }
 bool ExtrasDirty(){return pendingAddedUids.Count>0||removeSelected.Count>0;}
 bool ConfirmDiscardExtras(){
    if(!ExtrasDirty())return true;
    return MessageBox.Show(w,"放弃对额外客户端的未保存更改？","额外客户端",MessageBoxButton.OKCancel,MessageBoxImage.Question)==MessageBoxResult.OK;
 }
 // ---------------- 默认游戏路径 ----------------
 static string GameExeName(string game){return game=="ww"?"Wuthering Waves.exe":"PGR.exe";}
 static bool IsValidBaseGameDir(string dir,string game){
    try{
        if(String.IsNullOrWhiteSpace(dir)||!Directory.Exists(dir))return false;
        return File.Exists(Path.Combine(dir,GameExeName(game)))&&File.Exists(Path.Combine(dir,"launcherDownloadConfig.json"));
    }catch{return false;}
 }
 string ResolvePickedGameDir(string selected,string game){
    if(IsValidBaseGameDir(selected,game))return Path.GetFullPath(selected);
    string[] subs=game=="ww"?new[]{"Wuthering Waves Game","Wuthering Waves bilibili Game","Wuthering Waves"}:new[]{"Punishing Gray Raven Game","Punishing Gray Raven bilibili Game","Punishing Gray Raven"};
    foreach(string sub in subs){
        string c=Path.Combine(selected,sub);
        if(IsValidBaseGameDir(c,game))return Path.GetFullPath(c);
    }
    return null;
 }
 void SavePaths(){
    if(root==null)return;
    try{PathsStore.Save(root,paths);}catch(Exception ex){MessageBox.Show(w,"保存默认游戏路径失败："+ex.Message,"默认游戏路径",MessageBoxButton.OK,MessageBoxImage.Warning);}
 }
 void SetPathPinned(string game,bool pinned){
    if(game=="ww")paths.wwPinned=pinned;else paths.pgrPinned=pinned;
    SavePaths();UpdateLauncherCard();RenderPathsPage();
 }
 void PickPinnedDir(string game){
    if(root==null)return;
    string title="选择"+(game=="ww"?"鸣潮":"战双帕弥什")+"默认游戏目录（包含 "+GameExeName(game)+"）";
    using(var f=new Forms.FolderBrowserDialog{Description=title+"；也可以选择包含该游戏目录的上级文件夹。",ShowNewFolderButton=true}){
        if(f.ShowDialog()!=Forms.DialogResult.OK)return;
        string resolved=ResolvePickedGameDir(f.SelectedPath,game);
        if(resolved==null){
            MessageBox.Show(w,"所选目录没有找到 "+GameExeName(game)+" 和 launcherDownloadConfig.json。\n请选择完整的默认游戏包体目录（包含 "+GameExeName(game)+" 的文件夹，或包含它的上级文件夹）。","默认游戏路径",MessageBoxButton.OK,MessageBoxImage.Warning);
            return;
        }
        if(game=="ww"){paths.wwDir=resolved;paths.wwPinned=true;}else{paths.pgrDir=resolved;paths.pgrPinned=true;}
        SavePaths();UpdateLauncherCard();RenderPathsPage();
    }
 }
 void RenderPathsPage(){
    var panel=Get<StackPanel>("PathsListPanel");panel.Children.Clear();
    foreach(string game in new[]{"ww","pgr"}){
        bool ww=game=="ww";bool pinned=ww?paths.wwPinned:paths.pgrPinned;string dir=ww?paths.wwDir:paths.pgrDir;
        bool hasDir=!String.IsNullOrEmpty(dir);bool valid=hasDir&&IsValidBaseGameDir(dir,game);
        var row=new Border{Background=Brush(pinned?"#132630":"#121F2B"),BorderBrush=Brush(pinned?"#39BEB6":"#223646"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Padding=new Thickness(16,13,16,13),Margin=new Thickness(0,0,0,11)};
        var rootPanel=new StackPanel();
        var head=new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        head.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var badge=new Border{Width=42,Height=42,CornerRadius=new CornerRadius(11),Background=Brush(ww?"#17343F":"#36232D"),VerticalAlignment=VerticalAlignment.Center};
        badge.Child=new TextBlock{Text=ww?"鸣":"战",FontSize=18,FontWeight=FontWeights.Bold,Foreground=Brush(ww?"#7EEBE3":"#FF9BAA"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        head.Children.Add(badge);
        var mid=new StackPanel{Margin=new Thickness(12,0,10,0),VerticalAlignment=VerticalAlignment.Center};
        var top=new WrapPanel{Orientation=Orientation.Horizontal};
        top.Children.Add(new TextBlock{Text=GameFullName(game)+" · 默认游戏包体",FontSize=15.5,FontWeight=FontWeights.Bold,Foreground=Brush("#F1F7FA"),Margin=new Thickness(0,0,8,0),VerticalAlignment=VerticalAlignment.Center});
        top.Children.Add(new Border{Background=Brush("#1A2B38"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text="第 1 份",FontSize=10.5,Foreground=Brush("#9AB4C6")}});
        top.Children.Add(new Border{Background=Brush(pinned?(ww?"#15343A":"#382431"):"#1A2B38"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,0,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text=pinned?"固定路径":"自动检测",FontSize=10.5,Foreground=Brush(pinned?(ww?"#72E8DE":"#FFA4B3"):"#9AB4C6")}});
        mid.Children.Add(top);
        mid.Children.Add(new TextBlock{Text="启动器里该游戏的第一份包体，与官服 / B 服切换无关；额外客户端仍在「额外客户端」管理。",FontSize=11.5,Foreground=Brush("#8CA6B8"),Margin=new Thickness(0,4,0,0)});
        Grid.SetColumn(mid,1);head.Children.Add(mid);
        var tg=new ToggleButton{Style=(Style)w.FindResource("SwitchToggle"),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,4,0,0)};
        try{System.Windows.Automation.AutomationProperties.SetName(tg,(pinned?"固定":"自动检测")+" "+GameFullName(game)+" 默认游戏路径");System.Windows.Automation.AutomationProperties.SetAutomationId(tg,"PathsPin_"+game);}catch{}
        binding=true;tg.IsChecked=pinned;binding=false;
        Grid.SetColumn(tg,2);head.Children.Add(tg);
        rootPanel.Children.Add(head);
        rootPanel.Children.Add(new Border{Height=1,Background=Brush("#1E3040"),Margin=new Thickness(0,10,0,9)});
        var body=new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        body.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        var left=new StackPanel{Margin=new Thickness(0,0,12,0)};
        left.Children.Add(new TextBlock{Text="指定目录",FontSize=11.5,FontWeight=FontWeights.SemiBold,Foreground=Brush("#C7D9E5")});
        left.Children.Add(new TextBlock{Text=hasDir?dir:"尚未选择目录",FontSize=12,Foreground=Brush(hasDir?(valid?"#E2EEF5":"#FF9CAE"):"#7F98AA"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(0,4,0,0)});
        string hint;
        if(pinned&&valid)hint="已固定：每次应用都会使用这个目录，不再跟随启动器自动检测结果。";
        else if(pinned)hint="路径无效：目录不存在或缺少 "+GameExeName(game)+" / launcherDownloadConfig.json，请重新选择目录或关闭固定路径。";
        else if(hasDir&&valid)hint="自动检测中 · 已记住上次选择的目录，开启固定路径即可强行使用它。";
        else hint="自动检测：由启动器记录、常见目录和目录扫描决定。";
        left.Children.Add(new TextBlock{Text=hint,FontSize=11,Foreground=Brush(pinned&&!valid?"#FF9CAE":"#829CAF"),LineHeight=17,Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap});
        body.Children.Add(left);
        var pick=new Button{Content="选择目录…",Style=(Style)w.FindResource("SmallButton"),VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(14,7,14,7)};
        try{System.Windows.Automation.AutomationProperties.SetAutomationId(pick,"PathsPick_"+game);}catch{}
        pick.Click+=(s,e)=>PickPinnedDir(game);
        Grid.SetColumn(pick,1);body.Children.Add(pick);
        rootPanel.Children.Add(body);
        row.Child=rootPanel;panel.Children.Add(row);
        tg.Checked+=(s,e)=>{
            if(binding)return;
            string cur=ww?paths.wwDir:paths.pgrDir;
            if(!IsValidBaseGameDir(cur,game)){binding=true;tg.IsChecked=false;binding=false;PickPinnedDir(game);return;}
            SetPathPinned(game,true);
        };
        tg.Unchecked+=(s,e)=>{if(binding)return;SetPathPinned(game,false);};
    }
    bool anyPinned=paths.wwPinned||paths.pgrPinned;
    Text("PathsSummaryTitle","鸣潮："+(paths.wwPinned?"固定路径":"自动检测")+"  ·  战双："+(paths.pgrPinned?"固定路径":"自动检测"));
    Text("PathsSummarySub",anyPinned?"固定路径已保存，应用后生效；点击右侧「应用并打开启动器」立即生效":"全部自动检测 · 路径设置已自动保存");
 }
 void NavigatePaths(){
    if(locked||installing||root==null)return;
    if(page=="extras"&&!ConfirmDiscardExtras())return;
    ShowPaths();
 }
 void ShowPaths(){
    if(root==null)return;
    page="paths";locked=false;installing=false;ResetExtrasWorking();adaptiveCards.Clear();
    Visible("HomePage",false);Visible("ExtrasPage",false);Visible("PathsPage",true);Visible("AdaptivePage",false);Visible("InstallPagePanel",false);Visible("StatusPage",false);
    Visible("HomeActionBar",false);Visible("ExtrasActionBar",false);Visible("PathsActionBar",true);Visible("AdaptiveActionBar",false);
    Visible("NavPaths",true);SetNavAvailability(true,true);
    SetNav("paths");SetHeaderStatus(true,"已找到库洛启动器");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    UpdateLauncherCard();RenderPathsPage();
 }
 void NavigateHome(){
    if(locked||installing||root==null)return;
    if(page=="extras"&&!ConfirmDiscardExtras())return;
    ShowHome();
 }
 void NavigateExtras(){
    if(locked||installing||root==null)return;
    if(page=="extras")return;
    EnsureExtrasWorking();
    page="extras";
    Visible("HomePage",false);Visible("ExtrasPage",true);Visible("PathsPage",false);Visible("AdaptivePage",false);Visible("InstallPagePanel",false);Visible("StatusPage",false);
    Visible("HomeActionBar",false);Visible("ExtrasActionBar",true);Visible("PathsActionBar",false);Visible("AdaptiveActionBar",false);
    Visible("NavPaths",true);SetNavAvailability(true,true);
    SetNav("extras");
    try{Get<ScrollViewer>("MainScroll").ScrollToTop();}catch{}
    RefreshExtrasPage();
 }
 void RefreshExtrasPage(){
    if(extrasWorking==null)return;
    removeSelected.RemoveWhere(uid=>!extrasWorking.items.Any(x=>x.uid==uid));
    pendingAddedUids.RemoveWhere(uid=>!extrasWorking.items.Any(x=>x.uid==uid));
    var panel=Get<StackPanel>("ExtrasListPanel");panel.Children.Clear();
    var items=extrasWorking.items;
    Visible("ExtrasEmptyCard",items.Count==0);
    Text("ExtrasListTitle","当前列表"+(items.Count>0?"（"+items.Count+"）":""));
    foreach(var it in items){
        var item=it;int uid=item.uid;bool isNew=pendingAddedUids.Contains(uid);bool marked=removeSelected.Contains(uid);
        var row=new Border{Background=Brush(marked?"#2A1B25":isNew?"#13272C":"#121F2B"),BorderBrush=Brush(marked?"#6A3548":isNew?"#2D5A5A":"#223646"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(13,10,13,10),Margin=new Thickness(0,0,0,8)};
        var g=new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
        bool bili=item.channel==ChanFiles.Bili;
        var badge=new Border{Width=36,Height=36,CornerRadius=new CornerRadius(9),Background=Brush(bili?"#123D46":"#1B2D3B"),VerticalAlignment=VerticalAlignment.Center};
        badge.Child=new TextBlock{Text=bili?"B":"官",FontSize=14,FontWeight=FontWeights.Bold,Foreground=Brush(bili?"#70EEE2":"#B4CAD9"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        g.Children.Add(badge);
        var mid=new StackPanel{Margin=new Thickness(11,0,10,0),VerticalAlignment=VerticalAlignment.Center};
        var top=new WrapPanel{Orientation=Orientation.Horizontal};
        top.Children.Add(new TextBlock{Text=item.name??"",FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Brush("#EBF4F9"),Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
        top.Children.Add(new Border{Background=Brush(bili?"#123D46":"#1B2E3C"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text=(item.game=="ww"?"鸣潮":"战双")+" · "+(bili?"B 服":"官服"),FontSize=10.5,Foreground=Brush(bili?"#70EEE2":"#B4CAD9")}});
        if(isNew)top.Children.Add(new Border{Background=Brush("#352D1C"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text="新添加 · 未保存",FontSize=10.5,Foreground=Brush("#F0C36A")}});
        if(marked)top.Children.Add(new Border{Background=Brush("#3A202B"),CornerRadius=new CornerRadius(4),Padding=new Thickness(6,1,6,1),Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center,Child=new TextBlock{Text="标记移除 · 应用后生效",FontSize=10.5,Foreground=Brush("#FF9CAE")}});
        mid.Children.Add(top);
        mid.Children.Add(new TextBlock{Text=item.dir??"",FontSize=11.5,Foreground=Brush("#849DB0"),TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap,Margin=new Thickness(0,4,0,0)});
        Grid.SetColumn(mid,1);g.Children.Add(mid);
        var act=new Button{Content=isNew?"撤销":marked?"撤销移除":"移除",Style=(Style)w.FindResource("SmallButton"),VerticalAlignment=VerticalAlignment.Center,Padding=new Thickness(13,6,13,6)};
        if(marked){act.Background=Brush("#3B232E");act.Foreground=Brush("#FFA6B5");}
        else if(isNew){act.Background=Brush("#1B343A");act.Foreground=Brush("#89EBE3");}
        else{act.Foreground=Brush("#E8A4B0");}
        act.Click+=(s,e)=>{
            if(isNew){extrasWorking.items.RemoveAll(x=>x.uid==uid);pendingAddedUids.Remove(uid);removeSelected.Remove(uid);}
            else if(removeSelected.Contains(uid))removeSelected.Remove(uid);else removeSelected.Add(uid);
            RefreshExtrasPage();
        };
        Grid.SetColumn(act,2);g.Children.Add(act);
        row.Child=g;panel.Children.Add(row);
    }
    int total=items.Count,added=pendingAddedUids.Count,removed=removeSelected.Count;bool dirty=ExtrasDirty();
    RefreshSidebarCount(total);
    SetExtrasHomeSummary(items);
    if(dirty){
        Text("ExtrasSummaryTitle","共 "+total+" 个额外客户端"+(added>0?" · 待添加 "+added+" 个":"")+(removed>0?" · 标记移除 "+removed+" 个":""));
        Text("ExtrasSummarySub","所有更改会在点击右侧按钮后统一保存并应用");
        var apply=Get<Button>("ExtrasApplyButton");
        apply.Content=added>0&&removed>0?"保存更改并应用（+"+added+" / -"+removed+"）":added>0?"保存并应用（+"+added+"）":"移除选中并应用（"+removed+"）";
        apply.IsEnabled=true;
        var back=Get<Button>("ExtrasBackButton");back.Content="放弃更改";Visible("ExtrasBackButton",true);
    }else{
        Text("ExtrasSummaryTitle","暂无未保存的更改");
        Text("ExtrasSummarySub","可在下方继续添加客户端，或返回入口设置");
        var apply=Get<Button>("ExtrasApplyButton");apply.Content="返回入口设置";apply.IsEnabled=true;
        Visible("ExtrasBackButton",false);
    }
 }
 void ChooseExtraDir(string game,string channel){
    if(root==null)return;
    EnsureExtrasWorking();
    string title=(game=="ww"?"鸣潮":"战双帕弥什")+"（"+(channel==ChanFiles.Off?"官服":"B服")+"）";
    string exe=game=="ww"?"Wuthering Waves.exe":"PGR.exe";
    using(var f=new Forms.FolderBrowserDialog{Description="选择"+title+"的游戏目录：已有客户端请选择包含 "+exe+" 的目录；也可以选择空文件夹用于以后在启动器里下载。",ShowNewFolderButton=true}){
        if(f.ShowDialog()!=Forms.DialogResult.OK)return;
        string error;var item=ExtrasStore.AddTo(extrasWorking,root,game,channel,f.SelectedPath,out error);
        if(item==null){MessageBox.Show(w,error??"添加失败。","添加客户端",MessageBoxButton.OK,MessageBoxImage.Warning);return;}
        pendingAddedUids.Add(item.uid);
    }
    RefreshExtrasPage();
 }
 void ExtrasBack(){
    if(locked||installing)return;
    if(!ConfirmDiscardExtras())return;
    ShowHome();
 }
 void ExtrasApplyOrBack(){
    if(locked||installing||extrasWorking==null)return;
    if(!ExtrasDirty()){ShowHome();return;}
    try{
        mode="apply";
        extrasWorking.items.RemoveAll(x=>removeSelected.Contains(x.uid));
        ExtrasStore.Save(root,extrasWorking);
        ResetExtrasWorking();
        SaveFeatures();
        Run();
    }catch(Exception ex){Fail(ex);}
 }

 // ---------------- 设置持久化与操作 ----------------
 void SaveFeatures(){if(root!=null)FeaturesStore.SaveDraft(root,CopyFeatures(features));}
 void LoadFeatures(){try{features=FeaturesStore.Load(root)??new FeaturesFile();appliedFeatures=FeaturesStore.LoadApplied(root)??CopyFeatures(features);}catch{features=new FeaturesFile();appliedFeatures=CopyFeatures(features);}}
 void ApplyFromHome(){
    if(locked||installing||root==null)return;
    mode="apply";
    try{SaveFeatures();}catch(Exception ex){Fail(ex);return;}
    ResetExtrasWorking();Run();
 }
 void StartCheck(){
    if(locked||installing||root==null)return;
    mode="check";Run();
 }
 void ConfirmRestore(){
    if(locked||installing)return;
    if(page=="adaptive"&&adaptiveCards.Count>0){
        var ar=MessageBox.Show(w,"关闭检测到的 B 服启动器的官服切换，并还原为原样？\n\n只会移除通过助手添加的官服入口、切服守护和组件仓库；不会删除游戏本体和画面设置。","还原 B 服启动器",MessageBoxButton.OKCancel,MessageBoxImage.Question);
        if(ar!=MessageBoxResult.OK)return;
        foreach(var c in adaptiveCards){
            if(!c.hasLauncher)continue;
            binding=true;if(c.toggle!=null)c.toggle.IsChecked=false;binding=false;
            c.enabled=false;UpdateCardVisual(c);
        }
        UpdateAdaptiveSummary();RunAdaptiveApply();return;
    }
    if(root==null)return;
    var r=MessageBox.Show(w,"移除通过助手添加的 B 服入口、额外客户端入口和自动切服守护，并把默认游戏目录切回官服登录组件？\n\n所有游戏文件、画面设置和已保存的额外客户端配置都会保留。","还原原版启动器",MessageBoxButton.OKCancel,MessageBoxImage.Question);
    if(r!=MessageBoxResult.OK)return;
    ResetExtrasWorking();mode="restore";Run();
 }
 void ChooseLauncher(){
    var dlg=new OpenFileDialog{Title="选择库洛游戏目录内的 launcher.exe",Filter="库洛启动器|launcher.exe",CheckFileExists=true};
    if(dlg.ShowDialog(w)==true)Scan(Path.GetDirectoryName(dlg.FileName),true);
 }
 string PickPlatform(Inventory catalog){
    // 检测到多个库洛启动器时自动选择已经配置过 / 系统关联的库洛启动器，不弹页阻断进入设置页
    Func<string,string> matchRoot=cmd=>{
        try{
            if(String.IsNullOrEmpty(cmd))return null;
            string exe=cmd.Trim();
            if(exe.StartsWith("\"")){int end=exe.IndexOf('"',1);exe=end>1?exe.Substring(1,end-1):exe.Trim('"');}
            else{int sp=exe.IndexOf(' ');if(sp>0)exe=exe.Substring(0,sp);}
            string dir=Path.GetDirectoryName(exe);
            if(String.IsNullOrEmpty(dir))return null;
            return catalog.platforms.FirstOrDefault(p=>String.Equals(Path.GetFullPath(p).TrimEnd('\\'),Path.GetFullPath(dir).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase));
        }catch{return null;}
    };
    try{
        using(var run=Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")){
            string hit=matchRoot(run==null?null:(run.GetValue("KuroTwinGuard") as string));
            if(hit!=null)return hit;
        }
    }catch{}
    try{
        using(var cmd=Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"KuroLauncher.10003\shell\open\command")){
            string hit=matchRoot(cmd==null?null:(cmd.GetValue(null) as string));
            if(hit!=null)return hit;
        }
    }catch{}
    string best=null;DateTime bestTime=DateTime.MinValue;
    foreach(string p in catalog.platforms){
        foreach(string rel in new[]{"KuroBiliBackup\\channels\\config.json","KuroBiliBackup\\features.json","KuroBiliBackup"}){
            try{
                string path=Path.Combine(p,rel);
                if(!File.Exists(path)&&!Directory.Exists(path))continue;
                DateTime t=File.GetLastWriteTime(path);
                if(t>bestTime){bestTime=t;best=p;}
            }catch{}
        }
    }
    return best??catalog.platforms[0];
 }
 void ChooseGame(){
    if(locked||installing||root==null)return;
    var dlg=new OpenFileDialog{Title="选择已安装的鸣潮或战双游戏本体（Wuthering Waves.exe / PGR.exe）",Filter="游戏本体|Wuthering Waves.exe;PGR.exe",CheckFileExists=true};
    if(dlg.ShowDialog(w)==true){
        manual=Path.GetDirectoryName(dlg.FileName);
        UpdateLauncherCard();
        ApplyFromHome();
    }
 }

 // ---------------- 扫描与主流程 ----------------
 async void Scan(string preferred=null,bool exact=false,bool afterInstall=false){
   try{
    if(locked||installing)return;
    ShowStatusPage("正在查找库洛游戏","找到后会在设置页选择是否添加 B 服入口，不会默认写入。",null,"检查本机安装记录…");
    SetHeaderStatus(false,"正在检测启动器…",true);
    inv=await Task.Run(()=>Inventory.Scan(preferred));
    if(done)return;
    if(exact&&preferred!=null&&!inv.platforms.Contains(preferred,StringComparer.OrdinalIgnoreCase)){
        SetHeaderStatus(false,"未识别选定的启动器");
        ShowStatusPage("未识别选定的启动器","请选择国服统一启动器根目录的 launcher.exe，请勿选择独立渠道版或游戏本体。",preferred);
        Btn("Primary","重新定位",ChooseLauncher);Btn("Other","返回设置入口",()=>{if(root!=null)ShowHome();else Scan();});return;
    }
    if(inv.platforms.Count==0){
        SetHeaderStatus(false,"未检测到启动器");
        // 自适应：只有没有官方统一启动器、且检测到 B 服客户端 / B 服单游戏启动器时才进入；有官方启动器时绝不显示。
        bool hasBiliClient=inv.clients.Any(c=>c.isStandalone&&c.installed&&c.channel==ChanFiles.Bili);
        if(mode!="restore"&&!afterInstall&&hasBiliClient){ShowAdaptivePage();return;}
        if(afterInstall||inv.suspect.Count>0||mode=="restore"){
            ShowStatusPage("还未找到可配置的版本",afterInstall?"如果安装已经完成，请确认安装位置。若官方安装器已打开库洛游戏，请先从托盘退出。":"请确认国服统一启动器已安装并更新完成，再选择它的 launcher.exe。",inv.suspect.FirstOrDefault()??preferred);
            Btn("Primary","重新检测",()=>Scan(preferred));Btn("Other","手动定位",ChooseLauncher);
            if(mode!="restore")Btn("Extra","选择安装位置",()=>ShowInstallPage());
            return;
        }
        ShowInstallPage();return;
    }
    if(preferred!=null&&inv.platforms.Contains(preferred,StringComparer.OrdinalIgnoreCase))root=inv.platforms.First(s=>String.Equals(preferred,s,StringComparison.OrdinalIgnoreCase));
    else if(inv.platforms.Count==1)root=inv.platforms[0];
    else root=PickPlatform(inv);
    OnRootResolved();
   }catch(Exception ex){Fail(ex);}
 }
 void OnRootResolved(){
    ResetExtrasWorking();
    LoadFeatures();
    try{paths=PathsStore.Load(root);}catch{paths=new PathsFile();}
    UpdateLauncherCard();
    SetHeaderStatus(true,"已找到库洛启动器");
    string pending=autoMode;autoMode=null;
    if(pending!=null){mode=pending;Run();return;}
    mode="home";ShowHome();
 }
 async void Run(){
   try{
    bool restore=mode=="restore",test=mode=="check";
    string info=restore?"游戏文件会保留；B 服入口、额外客户端入口和切服守护会被移除，并切回官服登录组件。":test?"只核对当前设置，不会写入启动器文件。":(features.wwBili||features.pgrBili||SavedExtrasCount()>0?"正在核对资源编号、共享目录与登录组件。":"未启用 B 服入口，正在确认启动器保持原样。");
    ShowStatusPage(restore?"正在还原启动器":test?"正在检查配置":"正在应用设置",info,root+"  ·  版本 "+inv.roots[root],restore?"正在关闭库洛启动器与切服守护…":test?"验证官方签名及同版本备份…":"正在关闭库洛启动器与切服守护…");
    locked=true;SetHeaderStatus(false,restore?"正在还原…":test?"正在检查…":"正在应用设置…",true);
    var poster=new Action<string,int>((s,n)=>{w.Dispatcher.BeginInvoke(new Action(()=>{if(!done)Meter(s,n);}));});
    var feat=CopyFeatures(features);
    string wwPin=restore?null:(paths!=null&&paths.wwPinned&&!String.IsNullOrEmpty(paths.wwDir)?paths.wwDir:null);
    string pgrPin=restore?null:(paths!=null&&paths.pgrPinned&&!String.IsNullOrEmpty(paths.pgrDir)?paths.pgrDir:null);
    string desc=await Task.Run(()=>{
        var lines=new List<string>();
        if(mode=="apply"||mode=="restore"){
            poster("正在关闭库洛启动器与切服守护…",-1);
            var closed=Blocker.AutoClose(root);
            if(closed!=null&&closed.Count>0)lines.Add("已自动关闭："+String.Join("、",closed));
        }
        string first=Engine.Run(inv,root,mode,manual,feat,wwPin,pgrPin);
        if(!String.IsNullOrEmpty(first))lines.Add(first);
        if(mode=="apply"){
            ChannelSetup.StopGuardFor(ChannelSetup.GuardPath(root));
            poster("正在准备共享包体登录组件…",-1);
            var extra=ChannelSetup.Apply(root,poster,CancellationToken.None);
            if(extra!=null)lines.AddRange(extra);
        }else if(mode=="restore"){
            ChannelSetup.StopGuardFor(ChannelSetup.GuardPath(root));
            poster("正在切回官服登录组件…",-1);
            var extra=ChannelSetup.Restore(root,poster,CancellationToken.None);
            if(extra!=null)lines.AddRange(extra);
        }
        return String.Join("\n",lines);
    });
    if(done)return;
    locked=false;
    if(restore){
        features=new FeaturesFile();appliedFeatures=CopyFeatures(features);
        try{FeaturesStore.Save(root,features);FeaturesStore.SaveApplied(root,appliedFeatures);}catch{}
        ResetExtrasWorking();UpdateLauncherCard();
        ShowStatusPage("已还原原版","启动器已恢复原版，游戏文件、画面设置和已保存的额外客户端配置仍然保留。",desc);
        SetHeaderStatus(true,"已还原 · 可重新设置");
        Btn("Primary","完成",()=>w.Close());Btn("Other","返回入口设置",()=>{LoadFeatures();ShowHome();});
        return;
    }
    if(test){
        ShowStatusPage("检查完成","本次未写入启动器文件。",desc);
        SetHeaderStatus(true,"已找到库洛启动器");
        Btn("Primary","返回入口设置",ShowHome);Btn("Other","关闭",()=>w.Close());
        return;
    }
    // apply
    appliedFeatures=CopyFeatures(feat);
    try{FeaturesStore.SaveApplied(root,appliedFeatures);}catch(Exception ex){desc+="\n状态快照保存失败："+ex.Message;}
    bool warn=ContainsAny(desc,new[]{"未完成","尚未","暂未","失败","新版本","手动删除","未能"});
    if(warn){
        SetHeaderStatus(false,"设置已写入 · 有提示");
        ShowStatusPage("设置已应用（有提示）","设置已写入，但下面有需要留意的提示。",desc);
        Btn("Primary","打开库洛启动器",OpenLauncherAndClose);
        Btn("Other","返回入口设置",()=>{LoadFeatures();ShowHome();});
        return;
    }
    SetHeaderStatus(true,"设置已应用");
    ShowStatusPage("设置已应用","配置已写入启动器。你可以直接打开库洛游戏，或返回入口设置继续调整。",desc);
    SetNavAvailability(true,true);
    Btn("Primary","打开库洛启动器",OpenLauncherAndClose);Btn("Other","返回入口设置",()=>{LoadFeatures();ShowHome();});
    Get<ScrollViewer>("MainScroll").ScrollToTop();
   }catch(Exception ex){locked=false;Fail(ex);}
 }
 void OpenLauncherAndClose(){
    try{
        locked=true;
        Trust.Verify(Inventory.Launcher(root),false);
        Process.Start(new ProcessStartInfo(Inventory.Launcher(root)){WorkingDirectory=root,UseShellExecute=true});
        locked=false;w.Close();
    }catch(Exception ex){locked=false;Fail(ex);}
 }
 void Fail(Exception e){
    if(done)return;
    locked=false;installing=false;
    string state=root==null?"未找到启动器":root+(manual==null?"":"\n手动游戏目录："+manual);
    SetHeaderStatus(false,"操作未完成");
    if(e is Access||e is UnauthorizedAccessException){
        ShowStatusPage("需要写入安装目录",e.Message,state);
        Btn("Primary","以管理员身份重试",()=>{
            try{
                if(root==null){Scan();return;}
                var a=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,"--"+mode+" \""+root+"\""+(manual==null?"":" \""+manual+"\"")){UseShellExecute=true,Verb="runas"};
                Process.Start(a);done=true;w.Close();
            }catch(Exception ee){ShowStatusPage("未获得写入权限",ee.Message,state);Btn("Primary","重新检测",()=>Scan(root,true));Btn("Other","关闭",()=>w.Close());}
        });
        Btn("Other","返回入口设置",()=>{if(root!=null)ShowHome();else Scan();});
        return;
    }
    if(e is Busy){
        ShowStatusPage("请先退出库洛游戏",e.Message,state);
        Btn("Primary","已退出，继续",Run);Btn("Other","返回入口设置",()=>{if(root!=null)ShowHome();else Scan();});
        return;
    }
    ShowStatusPage("操作未完成",e.Message,state);
    Btn("Primary","重新检测",()=>Scan(root,true));
    Btn("Other",root!=null?"返回入口设置":"选择启动器",()=>{if(root!=null)ShowHome();else ChooseLauncher();});
 }

 // ---------------- 安装启动器 ----------------
 void Pick(string path){
    try{
        dest=Official.Destination(path);
        Get<TextBox>("Where").Text=dest;
        Get<Button>("InstallPrimary").IsEnabled=true;
        Get<Button>("Copy").Content="复制";
        foreach(var child in Get<WrapPanel>("DiskList").Children){
            var button=child as Button;if(button==null)continue;
            string tag=button.Tag as string;if(String.IsNullOrEmpty(tag))continue;
            button.Background=Brush(String.Equals(tag,path,StringComparison.OrdinalIgnoreCase)?"#17424A":"#1A2B39");
            button.Foreground=Brush(String.Equals(tag,path,StringComparison.OrdinalIgnoreCase)?"#8AF0E7":"#C6DAE8");
        }
    }catch(Exception e){MessageBox.Show(w,e.Message);}
 }
 void BuildDiskList(){
    var list=Get<WrapPanel>("DiskList");list.Children.Clear();
    foreach(var d in DriveInfo.GetDrives()){
        try{
            if(d.DriveType!=DriveType.Fixed||!d.IsReady||d.AvailableFreeSpace<1073741824)continue;
            string disk=d.Name;
            bool sel=dest!=null&&String.Equals(Path.GetPathRoot(dest),disk,StringComparison.OrdinalIgnoreCase);
            var b=new Button{Content=disk.Substring(0,2)+"   "+(d.AvailableFreeSpace/1073741824L)+" GB 可用",Tag=disk,Style=(Style)w.FindResource("SmallButton"),Margin=new Thickness(0,0,8,7),Padding=new Thickness(13,8,13,8),Background=Brush(sel?"#17424A":"#1A2B39"),Foreground=Brush(sel?"#8AF0E7":"#C6DAE8")};
            b.Click+=(s,a)=>Pick((string)((Button)s).Tag);
            list.Children.Add(b);
        }catch(IOException){}
    }
    var browse=new Button{Content="自定义目录…",Tag="",Style=(Style)w.FindResource("SmallButton"),Margin=new Thickness(0,0,0,7),Padding=new Thickness(13,8,13,8)};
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
 }
 void LocalSetup(){
    if(dest==null){MessageBox.Show(w,"请先选择目标磁盘或目录。");return;}
    var dlg=new OpenFileDialog{Title="选择库洛游戏官方安装程序",Filter="安装程序|*.exe"};
    if(dlg.ShowDialog(w)==true)Install(dlg.FileName);
 }
 static bool Occupied(string dir){try{return Directory.EnumerateFileSystemEntries(dir).Any();}catch{return true;}}
 async void Install(string local){
    if(dest==null||installing)return;
    if(Directory.Exists(dest)&&Occupied(dest)){
        if(File.Exists(Inventory.Launcher(dest))){Scan(dest,true);return;}
        MessageBox.Show(w,"所选文件夹已包含其他文件。请选择一个空目录。");return;
    }
    using(var space=new Scratch())
    using(var cts=new CancellationTokenSource()){
        cancel=cts;
        try{
            ShowStatusPage(local==null?"正在获取官方安装包":"正在验证本地安装包","安装界面打开后，请核对目录。安装完成后会回到助手的入口设置。",dest,"检查安装包…");
            SetHeaderStatus(false,"正在准备安装包…",true);
            Btn("Other","取消",()=>{cts.Cancel();Text("Status","正在取消…");});
            var poster=new Action<string,int>((s,n)=>{w.Dispatcher.BeginInvoke(new Action(()=>{if(cancel==cts&&!cts.IsCancellationRequested)Meter(s,n);}));});
            string file=await Task.Run(()=>{if(local!=null){Trust.Verify(local,true);return local;}return Official.Download(space.dir,poster,cts.Token);});
            cts.Token.ThrowIfCancellationRequested();
            cancel=null;if(done)return;
            ShowStatusPage("请在官方窗口完成安装","请核对安装位置。若安装完成后自动打开库洛游戏，请从托盘退出，助手会继续检测。",dest,"等待官方安装程序…");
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
        }catch(OperationCanceledException){if(!done)ShowInstallPage();}
        catch(Exception e){
            if(done)return;
            ShowStatusPage("安装尚未完成",e.Message,dest);
            SetHeaderStatus(false,"安装尚未完成");
            Btn("Primary","返回安装选项",ShowInstallPage);Btn("Other","重新检测",()=>Scan(dest));Btn("Extra","使用本地安装包",LocalSetup);
        }finally{cancel=null;}
    }
 }

 internal void Start(string[] args){
    var app=new Application();
    autoMode=args.Contains("--restore")?"restore":args.Contains("--check")?"check":args.Contains("--apply")?"apply":null;
    mode=autoMode??"home";
    string pref=null;
    foreach(var a in args.Where(v=>!v.StartsWith("--"))){
        try{
            string path=Path.GetFullPath(a);
            if(File.Exists(path))path=Path.GetDirectoryName(path);
            if(File.Exists(Inventory.Launcher(path)))pref=path;
            else if(File.Exists(Path.Combine(path,"PGR.exe"))||File.Exists(Path.Combine(path,"Wuthering Waves.exe")))manual=path;
        }catch{}
    }
    w.ContentRendered+=delegate{if(!started){started=true;Scan(pref??manual,pref!=null);}};
    app.Run(w);
 }
 [STAThread] public static void Main(string[] args){
    try{
        if(args.Contains("--guard")){Guard.Run(args);return;}
        bool owner;
        using(var gate=new Mutex(true,@"Local\KuroDualAssistant"+(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)?"Admin":"User"),out owner)){
            if(!owner){MessageBox.Show("库洛双栖已在运行。","库洛双栖");return;}
            new Tool().Start(args);
        }
    }catch(Exception e){
        MessageBox.Show(e.Message,"库洛双栖");
    }
 }
}
