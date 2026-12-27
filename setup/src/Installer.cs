using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// The launcher already embeds its own runtime. Install just that one file,
// never a second copy of the core. Only the original official release without
// an online updater can be replaced, and only after explicit confirmation.
internal static class Installer
{
    internal const string Folder = "沿线";
    internal const string AppName = "沿线启动器.exe";
    const string LegacyHash = "36A3D5BD10F8EF81EC0C31AADBB62B73755B0D127FBE7857C00CE4539B0E87BC";
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    internal static string Suggested => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", Folder);

    static Stream Payload(string name)
    {
        return typeof(Installer).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidDataException("安装包缺少文件，请重新下载。");
    }

    internal static long Size
    {
        get { using (var bytes = Payload("Yanxian.exe")) return bytes.Length; }
    }

    static string Expected()
    {
        using (var file = Payload("SHA256.txt"))
        using (var reader = new StreamReader(file, Encoding.ASCII))
        {
            var digest = reader.ReadToEnd().Trim();
            if (!Regex.IsMatch(digest, "^[0-9A-F]{64}$"))
                throw new InvalidDataException("安装包的文件摘要格式不正确。");
            return digest;
        }
    }

    static bool Valid(Stream file, string expected)
    {
        file.Position = 0;
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") == expected;
    }

    static void CheckPath(string path, bool directory)
    {
        FileAttributes flags;
        try { flags = File.GetAttributes(path); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        if ((flags & FileAttributes.ReparsePoint) != 0)
            throw new IOException("不能安装到链接或重定向目录。请选择本机普通文件夹。");
        if (((flags & FileAttributes.Directory) != 0) != directory)
            throw new IOException("安装路径与现有文件或目录冲突。");
    }

    internal static string Normalize(string value)
    {
        string path = (value ?? "").Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
        if (!Regex.IsMatch(path, @"^[a-zA-Z]:\\") || path.Length < 4 || path.Length > 195)
            throw new ArgumentException("请输入本机磁盘上完整的子目录路径，最长 195 个字符。");
        foreach (var part in path.Substring(3).Split('\\'))
        {
            if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ") ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                Regex.IsMatch(part, @"^(CON|PRN|NUL|AUX|COM[0-9]|LPT[0-9])(\.|$)", RegexOptions.IgnoreCase))
                throw new ArgumentException("路径包含无效文件夹名称，请重新选择。");
        }
        if (!Same.Equals(path, Path.GetFullPath(path)))
            throw new ArgumentException("请选择磁盘上的普通子目录。");
        string parent = path.Substring(0, 3);
        var drive = new DriveInfo(parent);
        if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable)
            throw new IOException("请选择本地可写磁盘。");
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (Same.Equals(windows, path) || path.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase))
            throw new IOException("请不要选择 Windows 系统目录。");
        foreach (var part in path.Substring(3).Split('\\'))
        {
            parent = Path.Combine(parent, part);
            CheckPath(parent, true);
        }
        return path;
    }

    static void Upgrade(string temp, string target)
    {
        // The launcher exits if this mutex already exists. Hold it until
        // replacement is complete; do not terminate any running program.
        using (var guard = new Mutex(false, @"Local\AlongLine_UI_v1", out bool first))
        {
            if (!first) throw new IOException("沿线正在运行，请先退出后重试。");
            Normalize(Path.GetDirectoryName(target));
            CheckPath(target, false);
            using (var old = File.Open(target, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                if (!Valid(old, LegacyHash)) throw new IOException("原文件已改变，已取消升级。");
            File.Replace(temp, target, null);
        }
    }

    internal static string Install(string requested, Action<int,string> report, Func<string,bool> confirmUpgrade)
    {
        string dir = Normalize(requested);
        string target = Path.Combine(dir, AppName);
        string expected = Expected();
        report(10, "正在检查安装包");
        using (var source = Payload("Yanxian.exe"))
        {
            if (!Valid(source, expected))
                throw new InvalidDataException("安装包未通过 SHA-256 校验，请重新下载。");
            bool upgrade = false;
            report(30, "正在检查安装目录");
            if (Directory.Exists(dir))
            {
                if (Directory.EnumerateFileSystemEntries(dir).Any(item => !Same.Equals(item, target)))
                    throw new IOException("目录中已有其他文件。为保留旧版和已有数据，请选择一个新的空目录。");
                CheckPath(target, false);
                if (File.Exists(target))
                {
                    using (var existing = File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        if (existing.Length == source.Length && Valid(existing, expected))
                            return target;
                        if (!Valid(existing, LegacyHash) || typeof(Installer).Assembly.GetName().Version <= new Version(2,0,0,0))
                            throw new IOException("已有其他版本或同名程序，未覆盖。请在原程序内检查更新，或另选空目录。");
                    }
                    if (!confirmUpgrade(target)) throw new OperationCanceledException();
                    upgrade = true;
                }
            }

            Directory.CreateDirectory(dir);
            Normalize(dir);
            string temp = Path.Combine(dir, "." + Guid.NewGuid().ToString("N") + ".tmp");
            bool ours = false;
            try
            {
                report(45, "正在写入启动器");
                using (var dest = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ours = true;
                    source.Position = 0;
                    source.CopyTo(dest);
                    dest.Flush(true);
                    report(75, "正在核对文件");
                    if (dest.Length != source.Length || !Valid(dest, expected))
                        throw new IOException("写入的文件未通过校验，请检查磁盘后重试。");
                }
                // Same-volume rename. File.Move will not replace a file that
                // appeared after the initial directory check.
                if (upgrade) Upgrade(temp, target);
                else File.Move(temp, target);
                ours = false;
                return target;
            }
            finally
            {
                if (ours) { try { File.Delete(temp); } catch { } }
            }
        }
    }
}
