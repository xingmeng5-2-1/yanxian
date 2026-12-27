using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

internal partial class App
{
    void InitAbout()
    {
        w.Title = "沿线 " + UpdateFiles.Current + " · 应用代理";
        Get<TextBlock>("MainVersion").Text = UpdateFiles.Current.ToString();
        Get<Button>("AboutBtn").Click += (sender, e) =>
        {
            if (busy || selecting || ending || closing || disposed) return;
            try
            {
                if (!new AboutDialog(w, StopForUpdate).Show()) return;
                // COMMIT has been sent. Do not ask for normal shutdown a second time.
                Save();
                closing = disposed = true;
                w.Close();
            }
            catch (Exception ex) { Notice("无法打开关于项目：" + ex.GetBaseException().Message); }
        };
    }

    async Task<bool> StopForUpdate(Window dialog)
    {
        if (busy || ending || selecting || closing || disposed || (testing && session == null))
            throw new InvalidOperationException("沿线还有操作未完成，请稍后重试。");
        if (session == null) return true;
        if (MessageBox.Show(dialog, "更新会重启沿线并停止所有代理。其他应用不会被关闭，但连接可能中断或改为直连。更新后需要重新打开代理开关。\n\n现在继续吗？",
            "沿线 · 重启并更新", MessageBoxButton.OKCancel, MessageBoxImage.Question,
            MessageBoxResult.Cancel) != MessageBoxResult.OK) return false;
        if (busy || session == null) throw new InvalidOperationException("代理状态已改变，请稍后重试。");
        if (!await Shutdown(session))
        {
            SetState("中继仍在退出", "请等待中继退出后再尝试更新。", true);
            throw new IOException("中继未及时退出，已暂停更新。");
        }
        Idle();
        return true;
    }
}

internal sealed class AboutDialog
{
    readonly Window dialog;
    readonly TextBlock status;
    readonly Button action;
    readonly ProgressBar bar;
    readonly Func<Window,Task<bool>> stop;
    ReleaseInfo available;
    OnlineUpdate staged;
    CancellationTokenSource pending;
    bool applying, closeRequested;

    T Find<T>(string name) where T : FrameworkElement => (T)dialog.FindName(name);

    internal AboutDialog(Window owner, Func<Window,Task<bool>> stop)
    {
        this.stop = stop;
        using (var file = typeof(AboutDialog).Assembly.GetManifestResourceStream("About.xaml"))
            dialog = (Window)XamlReader.Load(file);
        dialog.Owner = owner;
        dialog.Icon = owner.Icon;
        dialog.Resources.MergedDictionaries.Add(owner.Resources);
        dialog.MaxHeight = SystemParameters.WorkArea.Height - 12;
        dialog.Width = Math.Min(dialog.Width, SystemParameters.WorkArea.Width - 10);
        Find<TextBlock>("AboutVersion").Text = "v" + UpdateFiles.Current;
        Find<Button>("RepoBtn").Click += (s,e) => Browse(ReleaseClient.Repository);
        Find<Button>("ReleasesBtn").Click += (s,e) => Browse(ReleaseClient.Repository + "/releases");
        status = Find<TextBlock>("UpdateStatus");
        bar = Find<ProgressBar>("DownloadProgress");
        action = Find<Button>("UpdateBtn");
        action.Click += async (s,e) => await Next();
        dialog.PreviewKeyDown += (s,e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; dialog.Close(); }
        };
        dialog.Closing += (s,e) =>
        {
            if (applying) { e.Cancel = true; return; }
            if (pending == null) return;
            e.Cancel = true;
            closeRequested = true;
            pending.Cancel();
        };
    }

    internal bool Show()
    {
        try { return dialog.ShowDialog() == true; }
        finally { staged?.Dispose(); }
    }

    void Browse(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch { MessageBox.Show(dialog, "无法打开浏览器，请手动访问：\n" + url, "沿线"); }
    }

    void Message(string text, bool error = false)
    {
        status.Text = text;
        status.ToolTip = text;
        status.Foreground = error ? Brushes.Firebrick : Brushes.DarkSlateGray;
    }

    void Offer()
    {
        action.Content = "下载更新";
        Message("发现新版本 v" + available.Version + "（" +
                (available.Size / 1048576.0).ToString("0.#") + " MB）。下载后可选择何时重启。");
    }

    async Task Next()
    {
        if (applying) return;
        if (pending != null) { pending.Cancel(); return; }
        try
        {
            if (staged != null)
            {
                applying = true;
                action.IsEnabled = false;
                action.Content = "正在准备…";
                Message("正在准备更新，请稍候。");
                if (await staged.ApplyAsync(() => stop(dialog)))
                {
                    applying = false;
                    dialog.DialogResult = true;
                    return;
                }
                Message("已暂停。点击「重启并更新」继续。");
                action.Content = "重启并更新";
                return;
            }

            pending = new CancellationTokenSource();
            var token = pending.Token;
            if (available == null)
            {
                action.Content = "取消检查";
                Message("正在检查 GitHub 正式版…");
                var latest = await Task.Run(() => ReleaseClient.CheckAsync(token), token);
                token.ThrowIfCancellationRequested();
                if (latest.Version > UpdateFiles.Current)
                {
                    available = latest;
                    Offer();
                }
                else
                {
                    action.Content = "再次检查";
                    Message(latest.Version == UpdateFiles.Current ? "当前已是最新正式版。"
                        : "GitHub 正式版为 v" + latest.Version + "，当前版本更高，无需更新。");
                }
                return;
            }

            action.Content = "取消下载";
            bar.Value = 0;
            bar.Visibility = Visibility.Visible;
            Message("正在下载 v" + available.Version + "…");
            var progress = new Progress<int>(n =>
            {
                if (pending == null || token.IsCancellationRequested) return;
                bar.Value = n;
                Message(n == 100 ? "正在校验更新文件…" : "正在下载 v" + available.Version + " · " + n + "%");
            });
            staged = new OnlineUpdate(available);
            await Task.Run(() => staged.DownloadAsync(progress, token), token);
            token.ThrowIfCancellationRequested();
            action.Content = "重启并更新";
            Message("v" + available.Version + " 已通过校验。将保留应用列表和订阅，关闭此窗口则放弃本次更新。");
        }
        catch (OperationCanceledException) when (pending != null && pending.IsCancellationRequested)
        {
            staged?.Dispose();
            staged = null;
            if (available == null) { Message("已取消检查。"); action.Content = "检查更新"; }
            else Offer();
        }
        catch (Exception ex)
        {
            staged?.Dispose();
            staged = null;
            available = null;
            string reason = ex is UnauthorizedAccessException ? "当前目录不可写，请从版本记录手动下载。"
                : ex is InvalidDataException || ex is IOException || ex is TimeoutException || ex is InvalidOperationException
                ? ex.Message : "未完成更新。请重试，或从版本记录手动下载。";
            Message(reason, true);
            action.Content = "重新检查";
        }
        finally
        {
            applying = false;
            pending?.Dispose();
            pending = null;
            bar.Visibility = Visibility.Collapsed;
            action.IsEnabled = true;
            if (closeRequested) dialog.Close();
        }
    }
}
