using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Threading.Tasks;

internal partial class App {
    Subscriptions subs;
    PrivateCore core;
    Button chooseNode;
    ComboBox source;
    bool damaged,selecting;
    bool BuiltIn=>source.SelectedIndex==0;
    Node Selected=>subs?.Choice;
    string LocalPrefs=>Path.Combine(Bundle.Data,"出口.txt");
    void InitRoutes(){
        chooseNode=Get<Button>("NodeBtn");source=Get<ComboBox>("SourceBox");
        try{subs=Subscriptions.Load();}catch{damaged=true;subs=new Subscriptions();}
        try{if(File.Exists(LocalPrefs)&&File.ReadAllText(LocalPrefs)=="external")source.SelectedIndex=1;}catch{}
        source.SelectionChanged+=(s,e)=>{
            if(suppress)return;
            try{File.WriteAllText(LocalPrefs,BuiltIn?"internal":"external",Checks.Utf8);}catch{Feedback("出口偏好未保存。",true);}
            if(BuiltIn&&Selected!=null&&!Selected.CanUdp)mode.SelectedIndex=1;
            RouteLabels();Changed();
        };
        chooseNode.Click+=async(s,e)=>{
            if(busy||selecting||ending||testing)return;
            await EditRoutes();
        };
        w.Closed+=(s,e)=>{heart.Stop();CloseCore();};
        RouteLabels();
    }
    void RouteLabels(){
        bool use=BuiltIn;
        var node=Selected;
        var label=Get<TextBlock>("NodeName");
        var sub=Get<TextBlock>("NodeHint");
        label.Text=node==null?"导入订阅，选择节点":node.Name;
        label.ToolTip=label.Text;
        sub.Text=node==null?"支持链接、文件或粘贴内容":subs.Current.Title+"  ·  "+node.Detail;
        sub.ToolTip=sub.Text;
        chooseNode.Visibility=use?Visibility.Visible:Visibility.Collapsed;
        Get<Grid>("LocalPort").Visibility=use?Visibility.Collapsed:Visibility.Visible;
        Get<TextBlock>("RouteHint").Text=use?"流量为全部应用合计 · 共用选中节点":"流量为全部应用合计 · 由外部代理决定出口";
        Get<TextBlock>("RouteLabel").Text=use?"订阅与节点":"本机 SOCKS5";
        Get<TextBlock>("RouteAction").Text=node==null?"导入":"更换";
        source.ToolTip=use?"内置核心使用独立端口，不修改系统代理。其他软件的 TUN 或系统代理仍可能影响实际出口。":"使用其他程序提供的本机免密 SOCKS5 代理";
        if(use&&node!=null&&!node.CanUdp&&mode.SelectedIndex==0)mode.SelectedIndex=1;
        RoutePending();
    }
    void RoutePending(){
        pt.Text=BuiltIn?(Selected==null?"尚未选择节点":"独立核心 · 待启动"):"外部端口 · 待检测";
        pt.Foreground=Brushes.SlateGray;pt.ToolTip=null;
    }
    async Task<bool> EditRoutes(){
        if(selecting||busy||ending||disposed||testing)return false;
        if(damaged&&!Confirm("现有订阅数据无法解密或损坏。继续后如保存新订阅，将覆盖原数据。是否继续？"))return false;
        selecting=true;
        try{
            var editor=new Library(w,subs,()=>session!=null);
            if(!editor.Show())return false;
            if(editor.ExitChanged&&session!=null)await End();
            bool wasTcpOnly=Selected!=null&&!Selected.CanUdp;
            subs=editor.book;damaged=false;
            if(session==null&&wasTcpOnly&&Selected!=null&&Selected.CanUdp)mode.SelectedIndex=0;
            if(session==null){RouteLabels();Changed();Save();}
            if(Selected!=null)Feedback("已选择 "+Selected.Name+(Selected.CanUdp?"":" · 仅 TCP"));
            return Selected!=null;
        }catch(Exception e){Notice("无法打开订阅面板："+e.GetType().Name);return false;}
        finally{selecting=false;}
    }
    void RouteButtons(bool ready){
        bool edit=ready&&!testing&&session==null;
        source.IsEnabled=edit;
        chooseNode.IsEnabled=ready&&!testing;
        chooseNode.ToolTip=session==null?"管理订阅、更新和选择节点":"可查看或更新订阅。更换当前节点时需要停止转发。";
        Get<TextBlock>("RouteAction").Text=session!=null?"切换":Selected==null?"导入":"更换";
        mode.IsEnabled=edit&&(!BuiltIn||Selected==null||Selected.CanUdp);
        mode.ToolTip=BuiltIn&&Selected!=null&&!Selected.CanUdp?"该节点只支持 TCP":null;
        test.IsEnabled=ready&&!testing&&(!BuiltIn||Selected!=null);
    }
    void CloseCore(){
        var previous=core;core=null;previous?.Dispose();
    }
    readonly System.Windows.Threading.DispatcherTimer heart=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
    void Guard(){
        heart.Tick+=async(s,e)=>{
            if(disposed||busy||ending||session==null)return;
            if(session.Finished||!session.Started||(BuiltIn&&(core==null||!core.Alive))){
                var current=session;
                await Shutdown(current);
                SetState("转发已停止","核心或中继意外退出，应用新连接可能直连。请检查节点后重新开启。",true);
                pt.Text="已断开";pt.Foreground=bad;
            }
        };
        heart.Start();
    }
    async Task<bool> ProbeRoute(bool manual=false,bool keep=false){
        if(testing||disposed)return false;
        int id=++cycle;bool use=BuiltIn,u=mode.SelectedIndex==0;
        var node=Selected;
        testing=true;Controls();if(session==null||manual)pt.Text=use?"正在准备独立核心…":"正在检测本机入口…";
        PrivateCore temp=null;
        try{
            if(use){
                if(session!=null){
                    var run=core;
                    if(run==null||!run.Alive)throw new IOException("独立核心已停止。");
                    await Task.Run(()=>{
                        if(!run.OwnsPort())throw new IOException("独立端口已失效。");
                        Checks.CheckSocks(run.Port,u);
                    });
                }else{
                    if(node==null)throw new InvalidOperationException("请先导入订阅并选择节点。");
                    temp=await Task.Run(()=>{Bundle.Prepare();return PrivateCore.Open(node,u);});
                }
            }else{
                int external=Checks.Port(port.Text);
                await Task.Run(()=>{if(keep)Bundle.Prepare();Checks.CheckSocks(external,u);});
            }
            if(id!=cycle||disposed)return false;
            if(keep&&temp!=null){core=temp;temp=null;}
            pt.Text=use?(core!=null?"独立核心 · 127.0.0.1:"+core.Port:"节点配置及本机入口正常"):"外部 SOCKS5 · 可用";
            pt.Foreground=good;
            pt.ToolTip="仅检测本机 SOCKS5 握手"+(u?"及 UDP 关联":"")+"；不代表节点出口已连通。";
            if(manual){
                Save();if(session==null)Idle();
                Feedback("入口检测通过 · 未测试节点出口或实际网速");
            }
            return true;
        }catch(Exception ex){
            if(id!=cycle||disposed)return false;
            string problem=(ex is IOException||ex is InvalidOperationException||!use)?ex.Message:"请检查组件解包权限、磁盘空间或节点配置。";
            pt.Text="入口不可用";pt.Foreground=bad;pt.ToolTip=problem;
            SetState("代理未就绪",problem,true);
            return false;
        }finally{temp?.Dispose();testing=false;if(!disposed)Controls();}
    }
}
