using System;
using System.IO;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

internal partial class App {
    bool ending;
    readonly DispatcherTimer feedbackTimeout=new DispatcherTimer{Interval=TimeSpan.FromSeconds(6)};
    void Feedback(string text,bool error=false){
        var box=Get<Border>("Feedback");
        var label=Get<TextBlock>("FeedbackText");
        label.Text=text;label.ToolTip=text;label.Foreground=error?bad:good;
        box.Visibility=Visibility.Visible;
        feedbackTimeout.Stop();feedbackTimeout.Start();
    }
    void WireEndActions(){
        feedbackTimeout.Tick+=(s,e)=>{feedbackTimeout.Stop();Get<Border>("Feedback").Visibility=Visibility.Collapsed;};
        w.Closed+=(s,e)=>feedbackTimeout.Stop();
        list.AddHandler(Button.ClickEvent,new RoutedEventHandler(async (s,e)=>{
            if(!(e.OriginalSource is Button button)||button.Name!="EndApp")return;
            e.Handled=true;
            await EndApplication(button.DataContext as Entry,false);
        }));
        var menu=new ContextMenu{MinWidth=164,Padding=new Thickness(3),FontFamily=w.FontFamily,FontSize=13};
        var stopItem=new MenuItem{Header="结束运行…",Foreground=bad,Padding=new Thickness(10,6,12,6)};
        var restartItem=new MenuItem{Header="结束并重启…",Padding=new Thickness(10,6,12,6)};
        menu.Items.Add(stopItem);menu.Items.Add(restartItem);
        list.ContextMenu=menu;
        list.ContextMenuOpening+=(s,e)=>{
            Entry entry=null;
            if(e.CursorLeft<0&&e.CursorTop<0)entry=Item; // keyboard menu
            else if(e.OriginalSource is DependencyObject target){
                var container=ItemsControl.ContainerFromElement(list,target) as ListBoxItem;
                entry=container?.DataContext as Entry;
            }
            menu.Tag=entry;
            if(entry==null||!rows.Contains(entry)||busy||ending){e.Handled=true;return;}
            list.SelectedItem=entry;
        };
        stopItem.Click+=async(s,e)=>await EndApplication(menu.Tag as Entry,false);
        restartItem.Click+=async(s,e)=>await EndApplication(menu.Tag as Entry,true);
    }

    // Returns null on cancel/window close, otherwise the user's restart choice.
    bool? AskEnd(Entry row,AppProcesses targets,bool restart){
        var panel=(FrameworkElement)((DataTemplate)w.FindResource("EndPanel")).LoadContent();
        panel.DataContext=row;
        var pop=new Window{
            Title="结束运行 · 沿线", Owner=w, ShowInTaskbar=false, Icon=w.Icon,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,
            Width=Math.Min(468,w.ActualWidth), SizeToContent=SizeToContent.Height,
            FontFamily=w.FontFamily,FontSize=13,Foreground=w.Foreground,Background=Brushes.White,
            Content=panel,UseLayoutRounding=true
        };
        ((TextBlock)panel.FindName("EndCount")).Text="此路径共 "+targets.Count+" 个进程（包括后台实例）";
        var again=(CheckBox)panel.FindName("RestartAfter");
        var hint=(TextBlock)panel.FindName("RestartHint");
        var apply=(Button)panel.FindName("ApplyEnd");
        var abort=(Button)panel.FindName("AbortEnd");
        if(targets.Unavailable>0){
            var warningText=(TextBlock)panel.FindName("Skipped");
            warningText.Text="另有 "+targets.Unavailable+" 个同名进程无法核验或无权限，将跳过。为避免重复启动，本次不自动重启。";
            warningText.Visibility=Visibility.Visible;again.IsEnabled=false;
        }
        Action refresh=()=>{
            bool second=again.IsChecked==true;
            apply.Content=second?"结束并重启":"结束运行";
            hint.Text=second?"直接打开此 EXE，不携带原启动参数。代理保持"+(row.Active?"开启。":"关闭。"):"不会移除应用，也不会更改代理开关。";
        };
        again.Checked+=(s,e)=>refresh();again.Unchecked+=(s,e)=>refresh();
        again.IsChecked=restart&&again.IsEnabled;refresh();
        abort.Click+=(s,e)=>pop.DialogResult=false;
        apply.Click+=(s,e)=>pop.DialogResult=true;
        pop.Loaded+=(s,e)=>abort.Focus();
        if(pop.ShowDialog()!=true)return null;
        return again.IsChecked==true;
    }

    async Task EndApplication(Entry row,bool restart){
        if(ending||busy||disposed||closing||row==null||!rows.Contains(row)||!row.CanSwitch)return;
        list.SelectedItem=row;
        var expectedSession=row.Active?session:null;
        var path=row.FullPath;
        ending=true;Controls();
        try{
            using(var targets=await Task.Run(()=>AppProcesses.Capture(path))){
                if(targets.Count==0){
                    Feedback(targets.Unavailable>0?"同名进程无法核验或无权限，未执行结束操作。":row.Title+" 未在运行。",targets.Unavailable>0);
                    return;
                }
                var file=new FileInfo(path);
                var stamp=file.LastWriteTimeUtc;long length=file.Length;
                bool? answer=AskEnd(row,targets,restart);
                if(!answer.HasValue)return;
                Feedback("正在结束 "+row.Title+" 的 "+targets.Count+" 个进程…");
                int done=await Task.Run(()=>targets.Finish());
                if(done!=targets.Count||targets.Unavailable>0){
                    Feedback("已退出 "+done+" / "+targets.Count+" 个进程。未能核验或未退出的进程已跳过，未重启。",true);return;
                }
                await Task.Delay(280);
                using(var after=await Task.Run(()=>AppProcesses.Capture(path))){
                    if(after.Unavailable>0){Feedback("已退出 "+done+" 个进程，但有同名进程无法核验，未重复启动。",true);return;}
                    if(after.Count!=0){Feedback("原有进程已退出，又检测到 "+after.Count+" 个新进程。未重复结束或启动。",true);return;}
                }
                if(!answer.Value){Feedback(row.Title+" 已结束 · "+done+" 个进程已退出。");return;}
                if(expectedSession!=null&&(session!=expectedSession||!row.Active||!expectedSession.Started||expectedSession.Finished)){
                    Feedback("程序已结束，原代理已中断。为避免直连，没有重启应用。",true);return;
                }
                file.Refresh();
                if(!file.Exists||file.Length!=length||file.LastWriteTimeUtc!=stamp){
                    Feedback("程序已结束，但 EXE 已发生变化，未自动重启。",true);return;
                }
                try{
                    var start=new ProcessStartInfo(Checks.PathOK(path)){WorkingDirectory=Path.GetDirectoryName(path),UseShellExecute=false};
                    using(var child=Process.Start(start)){
                        if(child==null)throw new InvalidOperationException("未能创建进程。");
                    }
                    Feedback(row.Title+" · "+done+" 个原进程已退出，已发出重新启动请求。");
                }catch(Exception ex){Feedback("原进程已退出，重启失败："+ex.Message,true);}
            }
        }catch(Exception ex){Feedback("进程操作未完成："+ex.Message,true);}
        finally{
            ending=false;
            if(!disposed){if(session==null&&!busy)Idle();else Controls();}
        }
    }
}
