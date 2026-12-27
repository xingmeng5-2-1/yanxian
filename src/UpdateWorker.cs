using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;

[assembly: System.Reflection.AssemblyTitle("沿线 · 在线更新")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class UpdateWorker
{
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out int pid);

    // The server end of redirected stdout belongs to the launching process.
    // No command-line API for choosing an arbitrary PID, executable or URL.
    [STAThread]
    static int Main()
    {
        try
        {
            if (!Console.IsInputRedirected || !Console.IsOutputRedirected ||
                !GetNamedPipeServerProcessId(GetStdHandle(-11), out int pid)) return 1;
            using (var parent = Process.GetProcessById(pid))
            {
                var files = new UpdateFiles(parent.MainModule.FileName, Guid.ParseExact(Console.ReadLine(), "N"));
                var version = Version.Parse(Console.ReadLine());
                if (version <= UpdateFiles.Current || version.Build < 0 || version.Revision >= 0) return 1;
                var original = Console.ReadLine();
                var digest = Console.ReadLine();
                using (UpdateFiles.PinLauncher(files.Target, original, UpdateFiles.Current))
                using (UpdateFiles.PinLauncher(files.Stage, digest, version))
                { if (parent.HasExited) return 1; }
                Console.WriteLine("READY");
                if (Console.ReadLine() != "COMMIT") return 1;
                Console.WriteLine("ACCEPTED");
                if (!parent.WaitForExit(30000))
                {
                    Warn("沿线未及时退出，未替换程序。请稍后重试。");
                    TryDelete(files.Stage);
                    return 2;
                }
                try { Apply(files, original, digest, version); }
                catch
                {
                    bool restored = Restore(files, original, digest, version);
                    Warn(restored ? "更新未完成，已保留原版。请重新打开沿线，或从 GitHub 手动下载。"
                        : "无法安全完成更新，请检查原程序和备份文件：\n" + files.Backup);
                    return 3;
                }
                finally { TryDelete(files.Stage); }
                return 0;
            }
        }
        catch { return 1; } // No READY or COMMIT: the launcher stays in control.
    }

    static void Warn(string message)
    {
        MessageBox.Show(message, "沿线 · 在线更新", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    static void TryDelete(string path) { try { File.Delete(path); } catch { } }

    internal static void Apply(UpdateFiles files, string original, string digest, Version next)
    {
        using (var ready = new EventWaitHandle(false, EventResetMode.ManualReset, files.Signal, out bool created))
        {
            if (!created) throw new IOException();
            // Recheck both files after the old process exits, including on retries
            // while Windows or a scanner is still releasing the executable.
            for (int attempt = 0; ; attempt++)
            {
                files.CheckDirectory();
                if (File.Exists(files.Backup)) throw new IOException();
                using (UpdateFiles.PinLauncher(files.Target, original, UpdateFiles.Current)) { }
                using (UpdateFiles.PinLauncher(files.Stage, digest, next)) { }
                try { File.Replace(files.Stage, files.Target, files.Backup); break; }
                catch (IOException) when (attempt < 5) { Thread.Sleep(350); }
                catch (UnauthorizedAccessException) when (attempt < 5) { Thread.Sleep(350); }
            }
            var start = new ProcessStartInfo(files.Target, "--updated " + files.Id) {
                UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(files.Target)
            };
            Process app;
            using (UpdateFiles.PinLauncher(files.Target, digest, next))
                app = Process.Start(start) ?? throw new IOException();
            using (app)
            {
                var watch = Stopwatch.StartNew();
                while (!ready.WaitOne(200))
                {
                    if (app.HasExited && !ready.WaitOne(0)) throw new IOException();
                    if (watch.Elapsed.TotalSeconds >= 45)
                    {
                        // A slow or blocked new window is not evidence of failure.
                        // Don't kill it or overwrite a live executable.
                        Warn("新版尚未确认启动，已保留旧版备份：\n" + files.Backup);
                        return;
                    }
                }
            }
            TryDelete(files.Backup);
        }
    }

    internal static bool Restore(UpdateFiles files, string original, string digest, Version next)
    {
        try
        {
            files.CheckDirectory();
            if (File.Exists(files.Backup))
            {
                using (UpdateFiles.PinLauncher(files.Backup, original, UpdateFiles.Current)) { }
                if (File.Exists(files.Target))
                {
                    // Don't overwrite a third file placed at the same path meanwhile.
                    using (UpdateFiles.PinLauncher(files.Target, digest, next)) { }
                    File.Replace(files.Backup, files.Target, null);
                }
                else File.Move(files.Backup, files.Target);
            }
            using (UpdateFiles.PinLauncher(files.Target, original, UpdateFiles.Current)) { }
            return true;
        }
        catch { return false; }
    }
}
