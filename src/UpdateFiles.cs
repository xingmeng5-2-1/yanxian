using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;

// The launcher and its asInvoker helper agree on a single sibling of the running
// EXE. Neither a release asset name nor a command-line path is used for writes.
internal sealed class UpdateFiles
{
    internal const string WorkerName = "Yanxian.Update.exe";
    internal static readonly Version Current =
        new Version(typeof(UpdateFiles).Assembly.GetName().Version.ToString(3));
    internal readonly string Target, Stage, Backup, Id;
    internal string Signal => @"Local\Yanxian_Updated_" + Id;

    internal UpdateFiles(string path, Guid id)
    {
        Target = Path.GetFullPath(path);
        Id = id.ToString("N");
        string prefix = Path.Combine(Path.GetDirectoryName(Target), ".yanxian-" + Id);
        Stage = prefix + ".tmp";
        Backup = prefix + ".bak";
        if (!String.Equals(Path.GetExtension(Target), ".exe", StringComparison.OrdinalIgnoreCase)
            || Target.Length >= 260 || Stage.Length >= 260 || Target.StartsWith(@"\\"))
            throw new IOException("请将沿线放在路径较短的本地目录，或从版本记录手动更新。");
        var drive = new DriveInfo(Path.GetPathRoot(Target));
        if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
            throw new IOException("仅支持在本地磁盘更新，请从版本记录手动下载。");
        CheckDirectory();
        CheckFile(Target);
    }

    internal void CheckDirectory()
    {
        for (var dir = Directory.GetParent(Target); dir != null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("不在链接或重定向目录中自动更新，请手动下载。");
    }

    static void CheckFile(string file)
    {
        if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("更新文件不是普通文件，已停止更新。");
    }

    internal static string Hash(Stream stream)
    {
        stream.Position = 0;
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    // Read the manifest, never load the candidate into the running application.
    internal static FileStream PinLauncher(string file, string expected, Version version)
    {
        CheckFile(file);
        var pin = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            if (Hash(pin) != expected)
                throw new InvalidDataException("文件校验失败，已停止更新。请重新下载。");
            var name = AssemblyName.GetAssemblyName(file);
            if (name.Name != "沿线启动器" || name.Version != new Version(version.ToString(3) + ".0"))
                throw new InvalidDataException("下载的程序与沿线版本号不符，已停止更新。");
            return pin;
        }
        catch { pin.Dispose(); throw; }
    }

    internal static void NotifyReady(string[] args)
    {
        if (args.Length != 2 || args[0] != "--updated" || !Guid.TryParseExact(args[1], "N", out var id)) return;
        try
        {
            using (var ready = EventWaitHandle.OpenExisting(@"Local\Yanxian_Updated_" + id.ToString("N")))
                ready.Set();
        }
        catch (WaitHandleCannotBeOpenedException) { }
        catch (UnauthorizedAccessException) { }
    }
}
