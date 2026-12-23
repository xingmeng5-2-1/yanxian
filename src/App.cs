using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Markup;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.Linq;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Threading;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Text;

namespace AlongLine {
    // A switch requests a change. Only a confirmed rule may move the thumb.
    public sealed class ProxySwitch : System.Windows.Controls.Primitives.ToggleButton {
        protected override void OnToggle(){
            if(IsEnabled && DataContext is Entry row)row.RequestToggle();
        }
    }
}
public class Entry : INotifyPropertyChanged
{
    readonly Action<Entry> request;
    public bool CanSwitch=>request!=null;
    internal void RequestToggle(){request?.Invoke(this);}
    public bool Active{get;private set;}
    public string SwitchHelp=>(Active?"关闭此应用的代理":"为此应用开启代理")+"\n"+FullPath+"\n只影响新连接，不会启动或退出应用。";
    public event PropertyChangedEventHandler PropertyChanged;
    internal void SetActive(bool value){
        if(Active==value)return;
        Active=value;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Active)));
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(SwitchHelp)));
    }
    public string FullPath {get;set;}
    public string FileName {get{return Path.GetFileName(FullPath);}}
    public string Title {get;set;}
    public ImageSource Icon {get;set;}
    public Entry(string full,Action<Entry> callback=null){
        request=callback;
        FullPath=full;
        Title=Path.GetFileNameWithoutExtension(full);
        try{
            string desc=FileVersionInfo.GetVersionInfo(full).FileDescription;
            if(!string.IsNullOrWhiteSpace(desc)&&desc.Length<=40)Title=desc;
            if(FileName.Equals("RobloxPlayerBeta.exe",StringComparison.OrdinalIgnoreCase))Title="Roblox Player";
            using(var ic=System.Drawing.Icon.ExtractAssociatedIcon(full)){
                Icon=Imaging.CreateBitmapSourceFromHIcon(ic.Handle,Int32Rect.Empty,BitmapSizeOptions.FromWidthAndHeight(32,32)); Icon.Freeze();
            }
        }catch{}
    }
}
internal partial class App
{
    readonly ObservableCollection<Entry> rows=new ObservableCollection<Entry>();
    readonly string config=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"沿线设置.txt");
    Window w;
    T Get<T>(string n) where T:class => (T)w.FindName(n);
    ListBox list; TextBox port; ComboBox mode;
    Button add,pick,remove,test,go,toggle;
    TextBlock pt,title,info,flows,bytes,speed,activeCount;
    int CountOn=>rows.Count(r=>r.Active);
    int waiting,warning;DateTime warnUntil,receivedAt;
    Entry Item=>list.SelectedItem as Entry;
    Session session;
    bool busy,closing,preview,receiving,disposed,suppress;
    int cycle;bool testing;
    readonly DispatcherTimer heartbeat=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
    static readonly Brush good=(Brush)new BrushConverter().ConvertFrom("#087969"), bad=(Brush)new BrushConverter().ConvertFrom("#B33C28");
    [STAThread]
    static int Main(string[] args){
        bool snap=args.Length==2&&args[0]=="--preview";
        if(snap){
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
            Console.SetError(new StreamWriter(Console.OpenStandardError(),new UTF8Encoding(false)){AutoFlush=true});
        }
        using(var mx=new Mutex(true,@"Local\AlongLine_UI_v1",out bool owned)){
            if(!owned&&!snap){MessageBox.Show("沿线已在运行。请先退出正在运行的版本，再打开 1.4。","沿线");return 1;}
            try{
                var app=new Application();
                var self=new App();
                self.Init(snap);
                if(snap){
                    self.w.ShowInTaskbar=false;self.w.ShowActivated=false;self.w.Left=-30000;self.w.Top=-30000;
                    self.w.WindowStartupLocation=WindowStartupLocation.Manual;
                    self.w.ContentRendered+=async (s,e)=>{
                        try {
                            await self.Probe();
                            await self.w.Dispatcher.InvokeAsync(()=>self.Preview(args[1]),DispatcherPriority.ApplicationIdle);
                        }catch(Exception x){Console.Error.WriteLine(x);Environment.ExitCode=2;}
                        self.w.Close();
                    };
                }
                app.Run(self.w);
                return Environment.ExitCode;
            }catch(Exception ex){
                if(snap)Console.Error.WriteLine(ex.ToString());else MessageBox.Show(ex.Message,"沿线 · 无法打开",MessageBoxButton.OK,MessageBoxImage.Error);
                return 2;
            }
        }
    }
    void Init(bool snap){
        preview=snap;suppress=true;
        var assembly=Assembly.GetExecutingAssembly();
        using(var stream=assembly.GetManifestResourceStream("Main.xaml"))w=(Window)XamlReader.Load(stream);
        using(var stream=assembly.GetManifestResourceStream("Line.ico"))w.Icon=BitmapFrame.Create(stream,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        w.Height=Math.Min(w.Height,SystemParameters.WorkArea.Height-12);
        w.Width=Math.Min(w.Width,SystemParameters.WorkArea.Width-10);
        list=Get<ListBox>("Apps");port=Get<TextBox>("PortBox");mode=Get<ComboBox>("ProtoBox");
        add=Get<Button>("AddBtn");pick=Get<Button>("PickBtn");remove=Get<Button>("RemoveBtn");test=Get<Button>("TestBtn");go=Get<Button>("StartBtn");toggle=Get<Button>("ToggleBtn");
        pt=Get<TextBlock>("ProxyText");title=Get<TextBlock>("StateTitle");info=Get<TextBlock>("StateHint");flows=Get<TextBlock>("FlowText");bytes=Get<TextBlock>("ByteText");speed=Get<TextBlock>("SpeedText");
        activeCount=Get<TextBlock>("ActiveCount");
        WireEndActions();
        list.ItemsSource=rows;Restore();suppress=false;
        list.SelectionChanged+=(s,e)=>{if(!busy){RefreshSelection();Save();}};
        add.Click+=(s,e)=>{
            var d=new OpenFileDialog{Title="选择应用的主程序",Filter="应用程序 (*.exe)|*.exe",CheckFileExists=true,Multiselect=true};
            if(d.ShowDialog(w)==true){foreach(var path in d.FileNames)Add(path,true);Save();RefreshSelection();}
        };
        pick.Click+=(s,e)=>Pick();
        remove.Click+=(s,e)=>{if(busy||Item==null||Item.Active)return;int i=list.SelectedIndex;rows.Remove(Item);list.SelectedIndex=Math.Min(i,rows.Count-1);Save();RefreshSelection();};
        port.TextChanged+=(s,e)=>Changed();
        mode.SelectionChanged+=(s,e)=>Changed();
        test.Click+=async(s,e)=>await Probe(true);
        go.Click+=async(s,e)=>{if(busy||Item==null)return;if(Item.Active)Launch(Item.FullPath);else await Switch(Item,true);};
        toggle.Click+=async(s,e)=>await Switch(Item,false);
        w.AllowDrop=true;
        w.PreviewDragOver+=(s,e)=>{e.Effects=!busy&&!ending&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        w.Drop+=(s,e)=>{if(busy||ending||!e.Data.GetDataPresent(DataFormats.FileDrop))return;foreach(var f in (string[])e.Data.GetData(DataFormats.FileDrop))Add(f,true);Save();RefreshSelection();};
        w.Closing+=OnClose;
        heartbeat.Tick+=async(s,e)=>{if(session!=null&&!busy&&!testing)await Probe();};
        Idle();
        if(!snap)w.ContentRendered+=async(s,e)=>await Probe();
    }
    void Changed(){cycle++;pt.Text="等待检测本机代理";pt.Foreground=Brushes.SlateGray;if(session==null&&!busy)Idle();}
    string CurrentRoblox(){
        try{
            return new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}
                .Select(root=>Path.Combine(root,@"Roblox\Versions")).Where(Directory.Exists)
                .SelectMany(root=>Directory.GetDirectories(root,"version-*")).Select(d=>Path.Combine(d,"RobloxPlayerBeta.exe"))
                .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }catch{return null;}
    }
    void Restore(){
        string selected=null;
        var rb=CurrentRoblox();
        if(File.Exists(config)){
            try{
                var lines=File.ReadAllLines(config,Checks.Utf8);
                if(lines.Length>=3){
                    try{port.Text=Checks.Port(lines[0]).ToString();}catch{}
                    mode.SelectedIndex=lines[1]=="TCP"?1:0;selected=lines[2];
                    foreach(var f in lines.Skip(3).Take(150)){
                        if(!File.Exists(f)&&Path.GetFileName(f).Equals("RobloxPlayerBeta.exe",StringComparison.OrdinalIgnoreCase)&&rb!=null)Add(rb,false);
                        else Add(f,false);
                    }
                }
            }catch{}
        }else{
            if(rb!=null)Add(rb,false);
            foreach(var root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}){
                var c=Path.Combine(root,@"Google\Chrome\Application\chrome.exe");if(File.Exists(c)){Add(c,false);break;}
            }
        }
        list.SelectedItem=rows.FirstOrDefault(r=>r.FullPath==selected)??rows.FirstOrDefault();
    }
    void Save(){
        if(suppress||preview)return;
        try{
            string p;try{p=Checks.Port(port.Text).ToString();}catch{p="7897";}
            var lines=new[]{p,mode.SelectedIndex==1?"TCP":"BOTH",Item?.FullPath??""}.Concat(rows.Select(r=>r.FullPath));
            File.WriteAllLines(config,lines,Checks.Utf8);
        }catch{pt.Text="设置未保存 · 目录不可写";pt.Foreground=bad;}
    }
    void Add(string path,bool prompt){
        try{
            string f=Checks.PathOK(path);
            var item=rows.FirstOrDefault(x=>string.Equals(x.FullPath,f,StringComparison.OrdinalIgnoreCase));
            if(item==null){if(rows.Count>=150)throw new Exception("应用列表最多保存 150 个程序。");item=new Entry(f,SwitchRow);rows.Add(item);}
            list.SelectedItem=item;if(!suppress)list.ScrollIntoView(item);
        }catch(Exception e){if(prompt)Notice(e.Message);}
    }
    void Pick(){
        var options=new List<Entry>();
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var p in Process.GetProcesses())using(p){
            try{if(p.SessionId!=Process.GetCurrentProcess().SessionId||Checks.Skip.Contains(p.ProcessName))continue;
                var path=Checks.PathOK(p.MainModule.FileName);
                if(seen.Add(path))options.Add(new Entry(path));}catch{}
        }
        var pop=new Window{Owner=w,Title="从运行中选择 · 沿线",Width=525,Height=Math.Min(508,w.ActualHeight),MinHeight=340,MinWidth=390,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Background=w.Background,FontFamily=w.FontFamily,FontSize=14,ShowInTaskbar=false};
        var pane=new DockPanel{Margin=new Thickness(20)};
        var hint=new TextBlock{Text="搜索程序名或路径",FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10)};
        var query=new TextBox{Height=36,Style=w.TryFindResource("Field") as Style,Margin=new Thickness(0,0,0,12)};
        var choices=new ListBox{ItemTemplate=list.ItemTemplate,ItemContainerStyle=list.ItemContainerStyle,Background=Brushes.White,BorderThickness=new Thickness(0),Padding=new Thickness(4)};
        ScrollViewer.SetHorizontalScrollBarVisibility(choices,ScrollBarVisibility.Disabled);
        var ok=new Button{Content="添加所选应用",IsDefault=true,Style=w.TryFindResource("Primary") as Style,Height=38,Margin=new Thickness(0,14,0,0)};
        Action show=()=>{choices.ItemsSource=options.Where(o=>(o.Title+" "+o.FullPath).IndexOf(query.Text.Trim(),StringComparison.OrdinalIgnoreCase)>=0).OrderBy(o=>o.Title).ToList();choices.SelectedIndex=choices.Items.Count>0?0:-1;ok.IsEnabled=choices.SelectedIndex!=-1;};
        query.TextChanged+=(s,e)=>show();
        ok.Click+=(s,e)=>{if(choices.SelectedItem!=null)pop.DialogResult=true;};
        choices.MouseDoubleClick+=(s,e)=>{if(choices.SelectedItem!=null)pop.DialogResult=true;};
        DockPanel.SetDock(hint,Dock.Top);DockPanel.SetDock(query,Dock.Top);DockPanel.SetDock(ok,Dock.Bottom);
        pane.Children.Add(hint);pane.Children.Add(query);pane.Children.Add(ok);pane.Children.Add(choices);pop.Content=pane;show();pop.Loaded+=(s,e)=>query.Focus();
        if(pop.ShowDialog()==true){Add(((Entry)choices.SelectedItem).FullPath,true);Save();RefreshSelection();}
    }
    void Notice(string text)=>MessageBox.Show(w,text,"沿线 · 应用代理",MessageBoxButton.OK,MessageBoxImage.Information);
    bool Confirm(string text)=>MessageBox.Show(w,text,"沿线 · 确认操作",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
    void SetState(string t,string h,bool fail=false){title.Text=t;title.Foreground=fail?bad:good;info.Text=h;info.ToolTip=h;}
    void RefreshSelection(){if(session==null)Idle();else Controls();}
    void Controls(){
        bool on=Item?.Active==true;
        bool ready=!busy&&!ending;
        list.IsEnabled=add.IsEnabled=pick.IsEnabled=ready;
        port.IsEnabled=mode.IsEnabled=ready&&session==null;
        remove.IsEnabled=ready&&Item!=null&&!on;
        remove.ToolTip=on?"请先关闭该应用的代理":"从列表移除，不删除程序";
        go.IsEnabled=toggle.IsEnabled=ready&&Item!=null;
        test.IsEnabled=ready&&!testing;
        toggle.Content=on?"关闭此代理":"仅开启代理";
        go.Content=on?"启动应用":"启动并代理";
        toggle.ToolTip=Item?.SwitchHelp;
        activeCount.Text="已开启 "+CountOn+" 个应用 · 仅匹配新连接";
    }
    void Idle(){
        Controls();flows.Text="0";bytes.Text="0 B";speed.Text="0 B/s";
        if(Item==null)SetState("选择一个应用","添加 EXE 文件或从正在运行的程序中选择。");
        else if(Checks.Running(Item.FullPath))SetState("应用已在运行","开关只代理新连接。要清理后台进程，请点「结束」，也可以右键选择「结束并重启」。");
        else SetState("尚未开启代理","点击应用右侧的开关，可同时代理多个应用。需要打开程序时，点击「启动并代理」。");
    }
    async Task<bool> Probe(bool manual=false){
        int id=++cycle;bool u=mode.SelectedIndex==0;
        testing=true;test.IsEnabled=false;if(session==null||manual)pt.Text="正在检测本机代理…";
        try{
            int p=Checks.Port(port.Text);
            await Task.Run(()=>Checks.CheckSocks(p,u));
            if(id!=cycle||disposed)return false;
            pt.Text=u?"SOCKS5 可用 · 支持 UDP 关联":"SOCKS5 可用 · TCP";
            pt.Foreground=good;pt.ToolTip="本机 SOCKS5 协商通过，不代表目标应用已有实际流量。";if(manual){Save();if(session==null&&!busy)Idle();}
            return true;
        }catch(Exception ex){
            if(id!=cycle||disposed)return false;
            pt.Text="本机代理不可用";pt.Foreground=bad;pt.ToolTip=ex.Message;
            if(session==null)SetState("代理检测未通过",ex.Message,true);else SetState("上游连接异常","请检查 Clash 是否运行。规则仍开启，转发可能失败。",true);
            return false;
        }finally{testing=false;test.IsEnabled=!busy&&!ending;}
    }
    static string Format(long v){string[] unit={"B","KB","MB","GB","TB"};double x=v;int i=0;while(x>=1024&&i<4){x/=1024;i++;}return x.ToString(i==0?"0":"0.#")+" "+unit[i];}
    void Launch(string full){
        if(session==null||!session.Started||session.Finished){Notice("中继未运行，未启动应用。");return;}
        try{
            Checks.PathOK(full);
            if(Checks.Running(full)){Notice("应用已在运行。旧连接不会重建；可右键该应用选择「结束并重启」。");return;}
            Process.Start(new ProcessStartInfo(full){WorkingDirectory=Path.GetDirectoryName(full),UseShellExecute=false});
        }catch(Exception ex){Notice("规则仍在运行，但启动应用失败："+ex.Message);}
    }
    void UpdateState(int n,long amount,int ret){
        flows.Text=n.ToString();bytes.Text=Format(amount);
        if(ret>0){receiving=true;receivedAt=DateTime.UtcNow;}
        if(pt.Foreground==bad)return;
        if(waiting>=6){SetState("UDP 暂无回包","应用持续发送，但已 "+waiting+" 秒未见 UDP 回包。请检查当前节点的 UDP 线路。",true);return;}
        if(DateTime.UtcNow<warnUntil){
            SetState(warning==1?"UDP 转发异常":warning==2?"上游连接失败":"本机转发异常",
              warning==1?"本机 UDP 关联或发送出现错误，请检查 Clash。":warning==2?"近期有 SOCKS5 连接失败，请检查当前节点。":"本机网络转发报告错误。请在本局结束后检查其他网络工具。",true);return;
        }
        bool recent=(DateTime.UtcNow-receivedAt).TotalSeconds<3;
        if(n>0)SetState(recent?"已收到回传流量":"等待新数据",recent?"中继有流量回传。关闭单个开关只停止接管该应用的新连接，其他开关不受影响。":"连接仍在，近期未观察到新回包。静止画面或空闲连接也会出现这种情况。");
        else SetState(receiving?"已转发 · 当前空闲":"规则已开启",receiving?"当前没有活动连接，保留规则等待下一次连接。":"等待应用发起新连接。未观察到流量时，请完全退出应用再启动。");
    }
    async void SwitchRow(Entry row){await Switch(row,false);}
    async Task Switch(Entry row,bool start){
        if(busy||ending||disposed||closing||row==null||!rows.Contains(row))return;
        list.SelectedItem=row;
        if(row.Active&&CountOn==1){await End();return;}
        string full=row.FullPath;int p;bool u=mode.SelectedIndex==0;
        try{if(!row.Active)Checks.PathOK(full);p=Checks.Port(port.Text);}catch(Exception ex){Notice(ex.Message);return;}
        if(start&&Checks.Running(full)){
            if(!Confirm("该应用已在运行，现有连接不会切换。是否仅为它的新连接开启代理？"))return;
            start=false;
        }
        if(session!=null){
            var current=session;bool enable=!row.Active;
            busy=true;Controls();
            SetState(enable?"正在开启代理":"正在关闭代理",row.Title+" · 正在更新此应用的规则。");
            string error;
            try{
                error=await current.Change(full,enable);
                if(!current.Started||current.Finished)throw new IOException("中继已退出。");
            }catch(Exception ex){
                await Shutdown(current);
                SetState("无法确认转发状态",ex.Message+" 已请求停止本次全部转发，请检查后重新开启。",true);return;
            }
            if(error==null)row.SetActive(enable);
            busy=false;Controls();
            if(error!=null){Notice("未更改此应用的代理："+error);return;}
            SetState(enable?"规则已开启":"此应用代理已关闭",row.Title+(enable?" 的新连接将通过本机代理。":" 的新连接不再接管。已有连接可能继续转发。"));
            if(start&&enable)Launch(full);
            return;
        }
        if(!Confirm("为以下程序的新 "+(u?"TCP 和 UDP":"TCP")+" 连接开启转发：\n"+full+"\n→ 127.0.0.1:"+p+"（SOCKS5）\n\n首次开启需要管理员权限以加载 WinDivert 驱动。它在系统网络层工作，可能影响其他连接或与游戏保护冲突。不会修改防火墙、系统代理或 Clash 配置。\n\n本次会话中，你可用其他应用的开关追加规则，无需再次授权。关闭最后一个开关将停止中继，后续连接可能直连。确定继续？"))return;
        Save(); busy=true;Controls();receiving=false;flows.Text="0";bytes.Text="0 B";
        if(!await Probe()){busy=false;Controls();return;}
        var s=new Session();Attach(s);Controls();SetState("正在开启代理","等待中继就绪。请在系统提示时核对并确认授权。");
        waiting=warning=0;warnUntil=receivedAt=DateTime.MinValue;speed.Text="0 B/s";
        try{
            await s.Start(full,p,u);
            if(!s.Started||s.Finished)throw new IOException("中继已退出。");
            row.SetActive(true);busy=false;Controls();UpdateState(0,0,0);heartbeat.Start();
            if(start)Launch(full);
        }catch(Exception e){
            await Shutdown(s);
            SetState("未开启代理",e is Win32Exception we&&we.NativeErrorCode==1223?"你已取消管理员授权，应用未启动。":e.Message,true);
        }
    }
    void Attach(Session s){
        session=s;
        s.Vitals+=(rate,gap,warn)=>w.Dispatcher.BeginInvoke(new Action(()=>{
            if(session!=s||busy||disposed)return;
            speed.Text=Format(rate)+"/s";waiting=gap;
            if(warn!=0){warning=warn;warnUntil=DateTime.UtcNow.AddSeconds(6);}
        }));
        s.Stats+=(n,b,r)=>w.Dispatcher.BeginInvoke(new Action(()=>{if(session==s&&!busy&&!disposed)UpdateState(n,b,r);}));
        s.Lost+=msg=>w.Dispatcher.BeginInvoke(new Action(async ()=>{
            if(session!=s||busy||disposed)return;
            await Shutdown(s);SetState("中继连接中断",msg,true);
        }));
    }
    async Task<bool> Shutdown(Session s){
        busy=true;Controls();heartbeat.Stop();cycle++;
        bool ok=await s.Stop();
        foreach(var row in rows)row.SetActive(false);
        session=null;busy=false;Controls();speed.Text="0 B/s";flows.Text="0";
        return ok;
    }
    async Task End(){
        var s=session;if(s==null||busy)return;
        SetState("正在停止代理","正在释放本次转发规则，请稍候。");
        var ok=await Shutdown(s);
        SetState(ok?"代理已停止":"中继仍在退出",ok?"后续连接可能直连。空闲驱动可在重启后卸载，详见使用说明。":"请先退出目标程序，等待 RouteAgent.exe 结束后再试。",!ok);
    }
    async void OnClose(object sender,CancelEventArgs e){
        if(closing)return;
        if(busy||ending){e.Cancel=true;return;}
        if(session!=null){
            e.Cancel=true;if(!Confirm("退出会停止全部应用的代理，后续连接可能直连。是否确认退出？"))return;
            await End();closing=true;disposed=true;Save();_=w.Dispatcher.BeginInvoke(new Action(w.Close));return;
        }
        disposed=true;Save();
    }
    void Preview(string dest){
        w.UpdateLayout();var pane=(FrameworkElement)w.Content;
        var bmp=new RenderTargetBitmap((int)Math.Ceiling(pane.ActualWidth),(int)Math.Ceiling(pane.ActualHeight),96,96,PixelFormats.Pbgra32);
        bmp.Render(pane);var e=new PngBitmapEncoder();e.Frames.Add(BitmapFrame.Create(bmp));using(var output=File.Create(dest))e.Save(output);
        Console.WriteLine("UI rows="+rows.Count+" selected="+Item?.FileName+" proxy="+pt.Text+" layout="+bmp.PixelWidth+"x"+bmp.PixelHeight);
    }
}
