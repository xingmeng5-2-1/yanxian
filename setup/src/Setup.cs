using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using System.Threading.Tasks;

[assembly: AssemblyTitle("沿线安装程序")]
[assembly: AssemblyProduct("沿线 · 应用代理启动器")]
[assembly: AssemblyVersion("1.4.0.0")]
[assembly: AssemblyFileVersion("1.4.0.0")]
internal sealed class SetupUI {
    internal readonly Window window;
    readonly TextBox location;
    readonly TextBlock hint,status;
    readonly Button action,cancel,browse;
    readonly ProgressBar bar;
    readonly string desktop,programs;
    bool active,complete;
    string exe;
    T Get<T>(string id) where T:class=>(T)window.FindName(id);
    static bool IsOpen(){
        try{if(Mutex.TryOpenExisting(@"Local\AlongLine_UI_v1",out var other)){other.Dispose();return true;}}
        catch(UnauthorizedAccessException){return true;}
        return false;
    }
    internal SetupUI(string desktopFolder,string startFolder){
        desktop=desktopFolder;programs=startFolder;
        var a=typeof(SetupUI).Assembly;
        using(var s=a.GetManifestResourceStream("Setup.xaml"))window=(Window)XamlReader.Load(s);
        using(var s=a.GetManifestResourceStream("Line.ico")){
            var ico=new IconBitmapDecoder(s,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            window.Icon=ico.Frames[0];BitmapFrame frame=ico.Frames[0];
            foreach(var f in ico.Frames)if(f.PixelWidth>frame.PixelWidth)frame=f;
            Get<Image>("Brand").Source=frame;
        }
        location=Get<TextBox>("Location");hint=Get<TextBlock>("Hint");status=Get<TextBlock>("Status");bar=Get<ProgressBar>("Bar");
        action=Get<Button>("Primary");cancel=Get<Button>("Cancel");browse=Get<Button>("Browse");
        location.Text=Installer.Suggested();
        if(File.Exists(Path.Combine(location.Text,Installer.Exe)))hint.Text="将原地更新，保留设置。运行组件统一放在 runtime，不另存备份。";
        window.Loaded+=(s,e)=>location.ScrollToEnd();
        location.TextChanged+=(s,e)=>{
            if(active||complete)return;
            hint.Text="上方是最终路径。浏览选择上级文件夹时，会自动添加「沿线」子目录。";
            hint.Foreground=Brushes.SlateGray;hint.ToolTip=null;
        };
        browse.Click+=(s,e)=>Browse();
        cancel.Click+=(s,e)=>window.Close();
        window.Closing+=(s,e)=>{if(active)e.Cancel=true;};
        window.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape&&!active)window.Close();};
        action.Click+=async(s,e)=>{
            if(active)return;
            if(complete){Launch();return;}
            await Begin();
        };
    }
    internal static string Destination(string chosen){
        string path=Path.GetFullPath(chosen);
        if(string.Equals(new DirectoryInfo(path).Name,"沿线",StringComparison.OrdinalIgnoreCase)||
           File.Exists(Path.Combine(path,Installer.Exe))||
           (File.Exists(Path.Combine(path,"SHA256.txt"))&&Directory.Exists(Path.Combine(path,"runtime"))))return path;
        return Path.Combine(path,"沿线");
    }
    void Browse(){
        try{
            if(complete){
                Process.Start(new ProcessStartInfo(Path.GetDirectoryName(exe)){UseShellExecute=true});
                return;
            }
            string start=null;
            try{start=Installer.Normalize(location.Text);
                if(!Directory.Exists(start))start=Path.GetDirectoryName(start);
            }catch{}
            string chosen=SetupShell.Choose(new WindowInteropHelper(window).Handle,start);
            if(!string.IsNullOrEmpty(chosen)){
                if(chosen.StartsWith(@"\\"))throw new IOException("请改选本机磁盘上的文件夹。");
                location.Text=Destination(chosen);location.CaretIndex=location.Text.Length;location.ScrollToEnd();
            }
        }catch(Exception e){Error("无法打开文件夹："+e.Message);}
    }
    void Error(string text){
        hint.Text=text;hint.Foreground=Brushes.Firebrick;hint.ToolTip=text;
    }
    void Lock(bool value){
        active=value;location.IsReadOnly=value||complete;
        action.IsEnabled=browse.IsEnabled=cancel.IsEnabled=Get<StackPanel>("Tasks").IsEnabled=!value;
        bar.Visibility=value?Visibility.Visible:Visibility.Collapsed;
    }
    void Report(int p,string msg){status.Text=msg+"  ·  "+p+"%";bar.Value=p;}
    async Task Begin(){
        string target=location.Text;
        bool addDesktop=Get<CheckBox>("Desktop").IsChecked==true;
        bool addMenu=Get<CheckBox>("Menu").IsChecked==true;
        Lock(true);action.Content="正在安装";Report(0,"正在检查安装包");
        try{
            exe=await Task.Run(()=>Installer.Install(target,(p,msg)=>window.Dispatcher.Invoke(()=>Report(p,msg))));
            complete=true;
            location.Text=Path.GetDirectoryName(exe);
            Get<TextBlock>("TitleText").Text="安装完成";
            Get<TextBlock>("Subtitle").Text="沿线已安装到下方文件夹。";
            Get<TextBlock>("LocationTitle").Text="安装目录";
            Get<TextBlock>("BrowseLabel").Text="打开目录";
            Get<StackPanel>("Tasks").Visibility=Visibility.Collapsed;
            bool alreadyOpen=IsOpen();
            cancel.Content="完成";action.Content=alreadyOpen?"完成":"启动沿线";
            if(alreadyOpen)cancel.Visibility=Visibility.Collapsed;
            action.IsDefault=alreadyOpen;cancel.IsDefault=!alreadyOpen;
            location.CaretIndex=location.Text.Length;location.ScrollToEnd();
            var ok=new List<string>();var fail=new List<string>();
            Action<string,string> add=(folder,which)=>{
                try{SetupShell.Link(folder,exe);ok.Add(which);}
                catch{fail.Add(which);}
            };
            Report(94,"正在设置快捷方式");
            if(addDesktop)add(desktop,"桌面");
            if(addMenu)add(programs,"开始菜单");
            var result=Get<TextBlock>("Result");result.Visibility=Visibility.Visible;
            result.Text=ok.Count>0?"快捷方式已就绪："+string.Join("、",ok)+"。":"可以在安装目录中双击「沿线启动器.exe」。";
            if(fail.Count>0){result.Foreground=Brushes.DarkOrange;result.Text+=" 未能创建"+string.Join("、",fail)+"快捷方式。";}
            hint.Foreground=Brushes.SlateGray;hint.ToolTip=null;
            hint.Text=alreadyOpen?"沿线已在运行。若要改用其他安装目录，请先退出旧窗口。":"应用首次开启代理时才需要确认中继权限。";
            status.Text="9 个文件已通过校验";
        }catch(Exception ex){
            action.Content="重新安装";status.Text="未完成安装";
            Error(ex is UnauthorizedAccessException?"此位置无法写入。请换到你的账户可写的普通文件夹。":ex.Message);
        }finally{Lock(false);if(complete){location.ScrollToEnd();if(cancel.IsVisible)cancel.Focus();else action.Focus();}}
    }
    void Launch(){
        if(action.Content.ToString()=="完成"){window.Close();return;}
        if(IsOpen()){Error("沿线已经打开，不需要重复启动。");return;}
        try{
            string dir=Path.GetDirectoryName(exe);
            if(!Installer.IsValid(dir))throw new IOException("应用文件已更改。请重新校验安装目录。");
            using(var p=Process.Start(new ProcessStartInfo(exe){WorkingDirectory=dir,UseShellExecute=false})){
                if(p==null)throw new IOException("请从安装目录打开沿线。");
            }
            window.Close();
        }catch(Exception ex){Error("无法打开沿线："+ex.Message);}
    }
    [STAThread] static int Main(){
        try{
            using(var mutex=new Mutex(true,@"Local\AlongLine_Installer_1",out bool owner)){
                if(!owner){MessageBox.Show("已有沿线安装程序打开，请在原窗口继续。","沿线安装程序");return 1;}
                var app=new Application();
                var ui=new SetupUI(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.Programs));
                return app.Run(ui.window);
            }
        }catch(Exception ex){MessageBox.Show(ex.Message,"无法打开沿线安装程序",MessageBoxButton.OK,MessageBoxImage.Error);return 2;}
    }
}
