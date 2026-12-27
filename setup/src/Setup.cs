using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

[assembly: AssemblyTitle("沿线安装程序")]
[assembly: AssemblyProduct("沿线 · 应用代理")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal sealed class SetupUI
{
    readonly Window window;
    readonly TextBox location;
    readonly TextBlock hint, status;
    readonly Button install, cancel, browse;
    readonly ProgressBar bar;
    bool busy, done;
    T Get<T>(string key) where T : class => (T)window.FindName(key);

    SetupUI()
    {
        var assembly = typeof(SetupUI).Assembly;
        using (var data = assembly.GetManifestResourceStream("Setup.xaml"))
            window = (Window)XamlReader.Load(data);
        string version = assembly.GetName().Version.ToString(3);
        window.Title += " " + version;
        Get<TextBlock>("VersionLabel").Text = version;
        using (var image = assembly.GetManifestResourceStream("Line.ico"))
        {
            var decoder = new IconBitmapDecoder(image, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            window.Icon = decoder.Frames[0];
            Get<Image>("Brand").Source = decoder.Frames.OrderByDescending(frame => frame.PixelWidth).First();
        }
        window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width - 12);
        location = Get<TextBox>("Location");
        hint = Get<TextBlock>("Hint");
        status = Get<TextBlock>("Status");
        install = Get<Button>("Primary");
        cancel = Get<Button>("Cancel");
        browse = Get<Button>("Browse");
        bar = Get<ProgressBar>("Bar");
        location.Text = Installer.Suggested;
        string normalHint = hint.Text;
        status.Text = "当前用户  ·  离线安装  ·  " + (Installer.Size / 1048576.0).ToString("0.0") + " MB";
        location.TextChanged += (s,e) => {
            if (!done && !busy) { hint.Text = normalHint; hint.Foreground = Brushes.SlateGray; }
        };
        browse.Click += (s,e) => Browse();
        cancel.Click += (s,e) => window.Close();
        install.Click += async (s,e) => {
            if (busy) return;
            if (done) window.Close();
            else await Install();
        };
        window.Loaded += (s,e) => location.ScrollToEnd();
        window.Closing += (s,e) => { if (busy) e.Cancel = true; };
        window.PreviewKeyDown += (s,e) => { if (e.Key == Key.Escape && !busy) window.Close(); };
    }

    void Browse()
    {
        try
        {
            if (done)
            {
                string folder = Installer.Normalize(location.Text);
                if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("安装目录已不存在。");
                Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
                return;
            }
            string start = null;
            try
            {
                start = Installer.Normalize(location.Text);
                while (start != null && !Directory.Exists(start)) start = Path.GetDirectoryName(start);
            }
            catch { }
            string choice = SetupShell.Choose(new WindowInteropHelper(window).Handle, start);
            if (String.IsNullOrEmpty(choice)) return;
            string folderName = File.Exists(Path.Combine(choice, Installer.AppName)) ||
                String.Equals(Path.GetFileName(choice), Installer.Folder, StringComparison.OrdinalIgnoreCase)
                ? choice : Path.Combine(choice, Installer.Folder);
            location.Text = Installer.Normalize(folderName);
            location.CaretIndex = location.Text.Length;
            location.ScrollToEnd();
        }
        catch (Exception e) { Error(e.Message); }
    }

    void Error(string message)
    {
        hint.Foreground = Brushes.Firebrick;
        hint.Text = message;
    }

    void Lock(bool value)
    {
        busy = value;
        location.IsReadOnly = value || done;
        install.IsEnabled = cancel.IsEnabled = browse.IsEnabled = Get<StackPanel>("Tasks").IsEnabled = !busy;
        bar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }

    async Task Install()
    {
        var dir = location.Text;
        Lock(true);
        install.Content = "正在安装";
        bar.Value = 0;
        try
        {
            var exe = await Task.Run(() => Installer.Install(dir, (n,msg) => window.Dispatcher.Invoke(() => {
                status.Text = msg;
                bar.Value = n;
            }), path => window.Dispatcher.Invoke(() => MessageBox.Show(window,
                "检测到官方旧版沿线。要将以下启动器升级到 " + Get<TextBlock>("VersionLabel").Text +
                " 吗？\n\n" + path + "\n\n将替换原程序，保留现有订阅、应用列表和快捷方式。请先退出沿线。",
                "确认升级沿线", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No)
                == MessageBoxResult.Yes)));
            done = true;
            status.Text = "正在设置快捷方式";
            bar.Value = 95;
            var good = new List<string>();
            var bad = new List<string>();
            void Shortcut(string id, Environment.SpecialFolder destination, string label)
            {
                if (Get<CheckBox>(id).IsChecked != true) return;
                try { SetupShell.Link(Environment.GetFolderPath(destination), exe); good.Add(label); }
                catch { bad.Add(label); }
            }
            Shortcut("Desktop", Environment.SpecialFolder.DesktopDirectory, "桌面");
            Shortcut("Menu", Environment.SpecialFolder.Programs, "开始菜单");

            location.Text = Path.GetDirectoryName(exe);
            location.CaretIndex = location.Text.Length;
            location.ScrollToEnd();
            Get<TextBlock>("TitleText").Text = "安装完成";
            Get<TextBlock>("Subtitle").Text = "双击沿线启动器，导入订阅并选择节点。";
            Get<TextBlock>("LocationTitle").Text = "安装目录";
            Get<TextBlock>("BrowseLabel").Text = "打开目录";
            Get<StackPanel>("Tasks").Visibility = Visibility.Collapsed;
            var result = Get<TextBlock>("Result");
            result.Visibility = Visibility.Visible;
            result.Text = good.Count > 0 ? "快捷方式已就绪：" + String.Join("、", good) + "。"
                : "从安装目录打开「" + Installer.AppName + "」。";
            if (bad.Count > 0)
            {
                result.Foreground = Brushes.DarkOrange;
                result.Text += " 未能创建" + String.Join("、", bad) + "快捷方式。";
            }
            hint.Foreground = Brushes.SlateGray;
            hint.Text = "今后可从「关于项目」检查更新。首次开启应用转发时才会请求管理员权限。";
            cancel.Visibility = Visibility.Collapsed;
            install.Content = "完成";
            status.Text = "启动器 SHA-256 校验通过";
        }
        catch (OperationCanceledException)
        {
            install.Content = "立即安装";
            status.Text = "已取消升级，原文件未更改";
        }
        catch (Exception ex)
        {
            install.Content = done ? "完成" : "重新安装";
            status.Text = done ? "安装已完成，快捷方式设置失败" : "未完成安装";
            Error(ex is UnauthorizedAccessException ? "当前用户无写入权限，请选择可写入的本地目录。" : ex.Message);
        }
        finally { Lock(false); }
    }

    [STAThread]
    static int Main()
    {
        try
        {
            using (var mutex = new Mutex(true, @"Local\Yanxian_Setup_2", out bool first))
            {
                if (!first) { MessageBox.Show("请在已打开的安装窗口继续。", "沿线安装程序"); return 1; }
                var app = new Application();
                return app.Run(new SetupUI().window);
            }
        }
        catch (Exception e)
        {
            MessageBox.Show(e.GetBaseException().Message, "无法打开沿线安装程序", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }
    }
}
