// Isolated stand-ins for the network, runtime directory, and WPF. Compile the
// actual OnlineUpdate and UpdateFiles with these in a disposable build folder.
using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

internal static class Checks
{
    public static FileStream Pin(string file, string hash)
    {
        using (var f = File.OpenRead(file))
            if (UpdateFiles.Hash(f) != hash) throw new InvalidDataException();
        return File.OpenRead(file);
    }
}

internal static class Bundle
{
    internal static string Runtime => Environment.CurrentDirectory;
    internal static void Prepare(bool updaterOnly) { if (!updaterOnly) throw new Exception(); }
}
internal sealed class ReleaseInfo
{
    public Version Version;
    public long Size;
    public string Sha256;
}
internal static class ReleaseClient
{
    public static Task DownloadAsync(ReleaseInfo info, Stream output, IProgress<int> progress, CancellationToken token)
    {
        using (var source = File.OpenRead("next.exe")) source.CopyTo(output);
        return Task.CompletedTask;
    }
}
internal static class Fixture
{
    static string Hash(string file)
    {
        using (var f = File.OpenRead(file)) return UpdateFiles.Hash(f);
    }

    static int Main(string[] args)
    {
        try
        {
            var next = new Version(AssemblyName.GetAssemblyName("next.exe").Version.ToString(3));
            var release = new ReleaseInfo {
                Version = next, Size = new FileInfo("next.exe").Length, Sha256 = Hash("next.exe")
            };
            var path = typeof(Fixture).Assembly.Location;
            var selfHash = Hash(path);
            var token = CancellationToken.None;
            if (args[0] == "rollback")
            {
                var target = Path.GetFullPath("rollback.exe");
                File.Copy(path, target);
                var files = new UpdateFiles(target, Guid.NewGuid());
                File.Copy("next.exe", files.Stage);
                File.WriteAllText("exit-before-ready", "");
                try { UpdateWorker.Apply(files, selfHash, release.Sha256, next); return 1; }
                catch (IOException) { }
                if (Hash(target) != release.Sha256 || !UpdateWorker.Restore(files, selfHash, release.Sha256, next)
                    || Hash(target) != selfHash || File.Exists(files.Backup)) return 2;
                return 0;
            }
            if (args[0] == "version") release.Version = UpdateFiles.Current;
            if (args[0] == "digest") release.Sha256 = new string('0', 64);
            if (args[0] == "cancel") token = new CancellationToken(true);
            try
            {
                using (var update = new OnlineUpdate(release))
                {
                    update.DownloadAsync(null, token).GetAwaiter().GetResult();
                    bool apply = args[0] == "apply";
                    if (!apply && args[0] != "decline") return 3;
                    bool called = false;
                    bool ok = update.ApplyAsync(() => { called = true; return Task.FromResult(apply); })
                        .GetAwaiter().GetResult();
                    return called && ok == apply ? 0 : 4;
                }
            }
            catch (InvalidOperationException) when (args[0] == "version") { return 0; }
            catch (InvalidDataException) when (args[0] == "digest") { return 0; }
            catch (OperationCanceledException) when (args[0] == "cancel") { return 0; }
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 5; }
    }
}
