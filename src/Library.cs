using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Markup;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Collections.Generic;

internal sealed class Library {
    readonly Window panel,owner;
    internal readonly Subscriptions book;
    readonly Subscriptions original;
    readonly Func<bool> isActive;
    internal bool ExitChanged{get;private set;}
    readonly ListBox groups,nodes;
    readonly TextBox search;
    readonly CheckBox onlyUdp;
    readonly Button apply;
    T Get<T>(string key)where T:FrameworkElement=>(T)panel.FindName(key);
    Button B(string key)=>Get<Button>(key);
    TextBlock T(string key)=>Get<TextBlock>(key);
    TextBox X(string key)=>Get<TextBox>(key);
    internal Feed Group=>groups.SelectedItem as Feed;
    Node Choice=>nodes.SelectedItem as Node;
    int tab;
    bool loading,importing,rebind;
    string path;
    CancellationTokenSource pending;
    void Msg(string s,bool fail=false){
        var label=T(importing?"ImportMsg":"Msg");
        label.Foreground=fail?Brushes.Firebrick:Brushes.DarkSlateGray;
        label.Text=s;label.ToolTip=s;
    }
    bool Ask(string s)=>MessageBox.Show(panel,s,"沿线 · 确认",MessageBoxButton.OKCancel,MessageBoxImage.Question,MessageBoxResult.Cancel)==MessageBoxResult.OK;
    public Library(Window w,Subscriptions source,Func<bool> active){
        owner=w;original=source;isActive=active;
        // Edit a draft, sharing immutable maps. Cancel never overwrites a working subscription.
        book=new Subscriptions{Selected=source.Selected,Feeds=source.Feeds.Select(f=>new Feed{Title=f.Title,Link=f.Link,Client=f.Client,
            Updated=f.Updated,Items=f.Items,Cursor=f.Cursor}).ToList()};
        using(var file=typeof(Library).Assembly.GetManifestResourceStream("Nodes.xaml"))panel=(Window)XamlReader.Load(file);
        panel.Owner=w;panel.Icon=w.Icon;panel.Resources.MergedDictionaries.Add(w.Resources);
        panel.Height=Math.Min(panel.Height,SystemParameters.WorkArea.Height-12);
        panel.Width=Math.Min(panel.Width,SystemParameters.WorkArea.Width-10);
        groups=Get<ListBox>("Feeds");nodes=Get<ListBox>("Choices");search=X("FindNode");onlyUdp=Get<CheckBox>("UdpFilter");apply=B("Apply");
        groups.SelectionChanged+=(s,e)=>{if(rebind)return;search.Clear();onlyUdp.IsChecked=false;ShowGroup();};
        nodes.SelectionChanged+=(s,e)=>{if(!rebind&&Choice!=null&&Group!=null)Group.Cursor=Choice.Index;Buttons();};
        nodes.MouseDoubleClick+=(s,e)=>{
            if(e.ChangedButton==MouseButton.Left&&e.OriginalSource is DependencyObject target&&
               ItemsControl.ContainerFromElement(nodes,target) is ListBoxItem row&&row.IsSelected)Commit();
        };
        search.TextChanged+=(s,e)=>Filter();
        onlyUdp.Checked+=(s,e)=>Filter();onlyUdp.Unchecked+=(s,e)=>Filter();
        B("AddFeed").Click+=(s,e)=>Edit(true);
        B("DelFeed").Click+=(s,e)=>{
            if(Group==null||!Ask("从列表移除「"+Group.Title+"」及其节点？保存后生效，不影响服务商账户。"))return;
            int index=groups.SelectedIndex;book.Feeds.RemoveAt(index);Bind(Math.Min(index,book.Feeds.Count-1));
            Msg("已从草稿移除，点击保存后生效。");
        };
        B("UpdateFeed").Click+=async(s,e)=>await Read(Group);
        B("Cancel").Click+=(s,e)=>panel.DialogResult=false;
        apply.Click+=(s,e)=>Commit();
        B("UrlTab").Click+=(s,e)=>SetTab(0);
        B("TextTab").Click+=(s,e)=>SetTab(1);
        B("FileTab").Click+=(s,e)=>SetTab(2);
        B("Browse").Click+=(s,e)=>{
            var dlg=new OpenFileDialog{Title="选择订阅文件",Filter="订阅文件|*.yaml;*.yml;*.json;*.txt;*.conf;*.ini;*.list|所有文件|*.*",CheckFileExists=true};
            if(dlg.ShowDialog(panel)==true){path=dlg.FileName;T("Filename").Text=Path.GetFileName(path);}
        };
        B("ReadFeed").Click+=async(s,e)=>await Read(null);
        B("Back").Click+=(s,e)=>Edit(false);
        panel.PreviewKeyDown+=(s,e)=>{
            if(e.Key!=Key.Escape)return;
            e.Handled=true;
            if(loading)pending?.Cancel();else if(importing)Edit(false);else panel.DialogResult=false;
        };
        panel.Closing+=(s,e)=>{if(loading){pending?.Cancel();e.Cancel=true;Msg("正在取消读取…");}};
        panel.Closed+=(s,e)=>{panel.Resources.MergedDictionaries.Remove(owner.Resources);};
        Bind(book.Selected);
        if(book.Feeds.Count==0)Edit(true);
    }
    internal bool Show()=>panel.ShowDialog()==true;
    void Buttons(){
        B("UpdateFeed").IsEnabled=!loading&&!String.IsNullOrEmpty(Group?.Link);
        B("DelFeed").IsEnabled=!loading&&Group!=null;
        apply.Content=book.Feeds.Count==0?"保存更改":"保存并使用";
        apply.IsEnabled=!loading&&(Choice!=null||book.Feeds.Count==0);
    }
    void Bind(int index){
        rebind=true;
        groups.ItemsSource=null;groups.ItemsSource=book.Feeds;
        groups.SelectedIndex=book.Feeds.Count==0?-1:Math.Max(0,Math.Min(index,book.Feeds.Count-1));
        if(Group!=null)groups.ScrollIntoView(Group);
        search.Clear();onlyUdp.IsChecked=false;
        rebind=false;ShowGroup();
    }
    void ShowGroup(){
        T("FeedCount").Text="我的订阅  ·  "+book.Feeds.Count;
        T("When").Text=Group==null?"":"更新于 "+Group.Updated;
        Msg(book.Feeds.Count==0?"暂时没有订阅。":"选中节点后点击「保存并使用」。导入、更新或删除均在保存后生效。");
        Filter();
    }
    void Filter(){
        if(rebind)return;
        rebind=true;
        string q=search.Text.Trim();
        T("FindHint").Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
        var matches=Group==null?new List<Node>():Group.Items.Select((m,i)=>new Node(m,i))
            .Where(n=>(onlyUdp.IsChecked!=true||n.CanUdp)&&(q.Length==0||(n.Name+" "+n.Kind+" "+n.Address).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0)).ToList();
        nodes.ItemsSource=matches;
        nodes.SelectedItem=matches.FirstOrDefault(x=>x.Index==Group.Cursor);
        if(Choice!=null)nodes.ScrollIntoView(Choice);
        T("NodeCount").Text="可选节点  "+matches.Count+" / "+(Group?.Items.Count??0)+"    ·    UDP 标记来源于节点配置";
        T("EmptyHint").Text=Group==null?"点击右上角导入订阅":matches.Count==0?"没有匹配的节点，请调整筛选条件":"";
        rebind=false;Buttons();
    }
    void Commit(){
        if(loading||importing||!apply.IsEnabled)return;
        if(Choice!=null&&Choice.Insecure&&!Ask("此节点设置了忽略 TLS 证书验证。无法验证服务器身份，仍要选用吗？"))return;
        if(Group!=null&&Choice!=null)Group.Cursor=Choice.Index;
        book.Selected=groups.SelectedIndex;
        ExitChanged=!ReferenceEquals(original.Choice?.Map,book.Choice?.Map);
        if(ExitChanged&&isActive()&&!Ask("当前正在转发。更换或更新当前节点将停止全部转发，已有连接可能中断，应用可能直连。\n\n保存后请重新打开所需应用的开关。确定继续？"))return;
        try{book.Save();panel.DialogResult=true;}
        catch(InvalidDataException ex){Msg(ex.Message,true);}
        catch{Msg("无法加密或保存订阅。请检查当前用户的本地数据目录或缩小订阅。",true);}
    }
    void Edit(bool on){
        importing=on;
        Get<Grid>("Editor").Visibility=on?Visibility.Visible:Visibility.Collapsed;
        Get<Grid>("Library").Visibility=on?Visibility.Collapsed:Visibility.Visible;
        Get<PasswordBox>("Link").Clear();X("RawText").Clear();X("FeedName").Clear();
        Get<ComboBox>("Agent").SelectedIndex=0;
        path=null;T("Filename").Text="YAML、JSON、TXT、CONF 或其他 UTF-8 文本";
        if(on)SetTab(0);else ShowGroup();
    }
    void SetTab(int n){
        tab=n;
        string[] tabs={"UrlTab","TextTab","FileTab"},panes={"Remote","Pasted","Disk"};
        for(int i=0;i<3;i++){
            B(tabs[i]).Style=(Style)owner.FindResource(n==i?"Primary":"Btn");
            Get<FrameworkElement>(panes[i]).Visibility=i==n?Visibility.Visible:Visibility.Collapsed;
        }
        T("Label").Text=n==0?"HTTP(S) 订阅地址":n==1?"订阅正文 / 多行分享链接 / Base64":"选择配置或订阅文件";
        Msg(n==0?"直接访问订阅地址。若无法直连，可下载后从本地导入。":n==1?"每行一个节点，或粘贴完整的 YAML、JSON 或 Base64 内容。":"只读入文件中的节点，不执行文件内容。");
        if(n==0)Get<PasswordBox>("Link").Focus();else if(n==1)X("RawText").Focus();
    }
    void Lock(bool b){
        loading=b;
        Get<Grid>("Library").IsEnabled=Get<Grid>("Fields").IsEnabled=B("ReadFeed").IsEnabled=B("Back").IsEnabled=!b;
        Buttons();
    }
    static int MatchIndex(Feed f,Node original){
        if(original==null)return 0;
        for(int i=0;i<f.Items.Count;i++){
            var n=new Node(f.Items[i],i);
            if(n.Name==original.Name&&n.Kind==original.Kind&&n.Address==original.Address)return i;
        }
        return f.Items.FindIndex(x=>Convert.ToString(x["name"])==original.Name);
    }
    string PickProvider(string[] links){
        var d=new Window{Title="选择节点来源 · 沿线",Width=455,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,Owner=panel,ShowInTaskbar=false,
            ResizeMode=ResizeMode.NoResize,Background=Brushes.White,FontFamily=panel.FontFamily,FontSize=13};
        var a=new StackPanel{Margin=new Thickness(22)};
        a.Children.Add(new TextBlock{FontSize=15,FontWeight=FontWeights.SemiBold,Text="订阅引用了外部节点列表"});
        a.Children.Add(new TextBlock{Text="请选择一个可信的来源。继续将直接访问该域名，并把所选的提供方地址保存为订阅。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,14)});
        var c=new ComboBox{ItemsSource=links.Select((v,i)=>(i+1)+"  ·  "+new Uri(v).IdnHost).ToList(),SelectedIndex=0,Height=36,VerticalContentAlignment=VerticalAlignment.Center};
        var b=new Button{Content="访问并导入所选来源",Margin=new Thickness(0,18,0,0),Style=(Style)owner.FindResource("Primary")};
        a.Children.Add(c);a.Children.Add(b);b.Click+=(s,e)=>d.DialogResult=true;d.Content=a;
        return d.ShowDialog()==true&&c.SelectedIndex>=0?links[c.SelectedIndex]:null;
    }
    async Task Read(Feed old){
        if(loading)return;
        if(old==null&&book.Feeds.Count>=48){Msg("最多保留 48 份订阅，请先移除不用的订阅。",true);return;}
        pending=new CancellationTokenSource();var token=pending.Token;
        Lock(true);
        try{
            string title=old?.Title??Node.Label(X("FeedName").Text);
            int client=old?.Client??Get<ComboBox>("Agent").SelectedIndex;
            string url=old?.Link??"",body;
            Msg("正在读取节点…  按 Esc 可取消");
            if(old!=null||tab==0){
                var address=Fetch.ParseAddress(old!=null?url:Get<PasswordBox>("Link").Password.Trim());
                if(address.Scheme=="http"&&!Ask("此链接使用未加密的 HTTP，订阅令牌和节点信息可能泄露。是否继续访问 "+address.IdnHost+"？")){Msg("已取消。");return;}
                url=address.AbsoluteUri;
                body=await Fetch.Online(address,client,token);
            }else if(tab==1)body=X("RawText").Text;
            else{
                if(String.IsNullOrEmpty(path))throw new InvalidDataException("请先选择本地订阅文件。");
                body=await Task.Run(()=>Fetch.ReadFile(path));
            }
            token.ThrowIfCancellationRequested();
            int skip=0;
            Feed incoming;
            try{incoming=await Task.Run(()=>Subscriptions.Import(body,url,title,client,out skip));}
            catch(InvalidDataException){
                var providers=await Task.Run(()=>NodeImport.ProviderUrls(body));
                token.ThrowIfCancellationRequested();
                if(providers.Length==0)throw;
                string picked=PickProvider(providers);
                if(picked==null){Msg("已取消，未连接外部来源。");return;}
                url=picked;
                body=await Fetch.Online(Fetch.ParseAddress(url),client,token);
                incoming=await Task.Run(()=>Subscriptions.Import(body,url,title,client,out skip));
            }
            token.ThrowIfCancellationRequested();
            int index=old!=null?book.Feeds.IndexOf(old):String.IsNullOrEmpty(url)?-1:book.Feeds.FindIndex(f=>f.Link==url);
            if(old==null&&index>=0){
                old=book.Feeds[index];
                if(!Ask("已存在相同链接。要更新「"+old.Title+"」吗？")){Msg("已取消，原订阅保留。");return;}
            }
            if(title==""){
                if(old!=null)incoming.Title=old.Title;
                else{
                    string prefix=url.Length>0?"在线订阅 ":"本地订阅 ";int n=1;
                    while(book.Feeds.Any(x=>x.Title==prefix+n))n++;
                    incoming.Title=prefix+n;
                }
            }
            int pos=MatchIndex(incoming,old?.Current);
            incoming.Cursor=pos;
            if(index>=0)book.Feeds[index]=incoming;else{book.Feeds.Add(incoming);index=book.Feeds.Count-1;}
            Edit(false);Bind(index);
            Msg("已读取 "+incoming.Items.Count+" 个节点"+(skip==0?"":"，跳过 "+skip+" 项")+
                (pos<0?"。原节点已不在列表中，请重新选择。":"。请选好节点并保存。"),pos<0);
        }catch(InvalidDataException ex){Msg(ex.Message,true);}
        catch(OperationCanceledException){Msg(token.IsCancellationRequested?"已取消读取，未修改订阅。":"读取超时。请检查网络或从本地导入。",true);}
        catch(Exception){Msg("无法读取订阅。请检查链接、文件编码或网络，也可尝试其他格式。原订阅未改动。",true);}
        finally{pending.Dispose();pending=null;Lock(false);}
    }
}
