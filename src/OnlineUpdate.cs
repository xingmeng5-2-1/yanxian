using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

// A staged download is owned by the dialog until the helper accepts COMMIT.
// Cancel/close deletes only the temporary file we created, never user settings.
internal sealed class OnlineUpdate : IDisposable
{
    readonly UpdateFiles files;
    readonly ReleaseInfo release;
    string original;
    bool ownsStage;

    internal OnlineUpdate(ReleaseInfo release)
    {
        if (release.Version <= UpdateFiles.Current) throw new InvalidOperationException("不支持降级。");
        this.release = release;
        files = new UpdateFiles(typeof(OnlineUpdate).Assembly.Location, Guid.NewGuid());
    }

    internal async Task DownloadAsync(IProgress<int> progress, CancellationToken token)
    {
        using (var current = File.OpenRead(files.Target)) original = UpdateFiles.Hash(current);
        using (var output = new FileStream(files.Stage, FileMode.CreateNew, FileAccess.ReadWrite,
                                           FileShare.None, 81920, true))
        {
            ownsStage = true;
            await ReleaseClient.DownloadAsync(release, output, progress, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            output.Flush(true);
            if (output.Length != release.Size) throw new InvalidDataException("下载不完整，请重新下载。");
        }
        using (UpdateFiles.PinLauncher(files.Stage, release.Sha256, release.Version)) { }
        token.ThrowIfCancellationRequested();
    }

    Process StartWorker()
    {
        Bundle.Prepare(updaterOnly:true);
        var exe = Path.Combine(Bundle.Runtime, UpdateFiles.WorkerName);
        var start = new ProcessStartInfo(exe) {
            UseShellExecute = false, WorkingDirectory = Bundle.Runtime, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using (Checks.Pin(exe, Payload.Digests[UpdateFiles.WorkerName]))
            return Process.Start(start) ?? throw new IOException("无法启动更新组件。");
    }

    // Stay on the dispatcher when running the application shutdown callback.
    internal async Task<bool> ApplyAsync(Func<Task<bool>> stop)
    {
        using (var worker = await Task.Run(StartWorker))
        using (var input = worker.StandardInput)
        using (var output = worker.StandardOutput)
        {
            input.AutoFlush = true;
            input.WriteLine(files.Id);
            input.WriteLine(release.Version.ToString(3));
            input.WriteLine(original);
            input.WriteLine(release.Sha256);
            var ready = output.ReadLineAsync();
            if (await Task.WhenAny(ready, Task.Delay(20000)) != ready || await ready != "READY")
                throw new IOException("更新组件未就绪或文件校验失败。请重试，或从版本记录手动下载。");
            if (!await stop()) return false;
            if (worker.HasExited) throw new IOException("更新组件已退出，请重试。");
            input.WriteLine("COMMIT");
            var accepted = output.ReadLineAsync();
            if (await Task.WhenAny(accepted, Task.Delay(5000)) != accepted || await accepted != "ACCEPTED")
                throw new IOException("更新组件未确认请求，已取消更新。");
            ownsStage = false;
            return true;
        }
    }

    public void Dispose()
    {
        if (!ownsStage) return;
        try { File.Delete(files.Stage); } catch { }
    }
}
