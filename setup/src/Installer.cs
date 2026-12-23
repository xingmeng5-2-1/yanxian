using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

public static class Installer {
    public const string Exe="沿线启动器.exe";
    const string Manifest="SHA256.txt", Runtime="runtime", Notes="使用说明.txt";
    const string ZipDigest="9C027576BF2771861C81B0EF84F41B6CAB8B2D767AE90228B1DF7B338A9C0FD6";
    static readonly string[] Known={Notes,Manifest,Runtime+@"\LocalRoute.dll",Runtime+@"\ProxyBridge-LICENSE.txt",
        Runtime+@"\RouteAgent.exe",Runtime+@"\WinDivert-LICENSE.txt",Runtime+@"\WinDivert.dll",Runtime+@"\WinDivert64.sys",Exe};
    static readonly StringComparer CI=StringComparer.OrdinalIgnoreCase;
    static readonly Dictionary<string,string> Expected=Digests();
    static Stream Resource(string name){
        return typeof(Installer).Assembly.GetManifestResourceStream(name)??throw new InvalidDataException("安装资源不完整。");
    }
    static Dictionary<string,string> Digests(){
        var result=new Dictionary<string,string>(CI);
        using(var file=Resource("Files.sha256"))
        using(var r=new StreamReader(file,Encoding.UTF8)){
            for(string line;(line=r.ReadLine())!=null;){
                if(line.Length<67||!Known.Contains(line.Substring(66)))throw new InvalidDataException("文件清单不匹配。");
                result.Add(line.Substring(66),line.Substring(0,64));
            }
        }
        if(result.Count!=Known.Length)throw new InvalidDataException("安装清单不完整。");
        return result;
    }
    static string Hash(Stream s){
        using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
    }
    static string Hash(string path){
        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read))return Hash(f);
    }
    static void CheckNode(string path,bool folder){
        FileAttributes a;
        try{a=File.GetAttributes(path);}
        catch(FileNotFoundException){return;}
        catch(DirectoryNotFoundException){return;}
        if((a&FileAttributes.ReparsePoint)!=0)throw new IOException("路径中含有链接或重定向，请改选本地普通文件夹。");
        if(((a&FileAttributes.Directory)!=0)!=folder)throw new IOException("所选路径与现有文件或目录冲突，请改选其他位置。");
    }
    public static string Normalize(string folder){
        string input=Environment.ExpandEnvironmentVariables((folder??"").Trim().Trim('"')).Replace('/','\\').TrimEnd('\\');
        if(!Regex.IsMatch(input,@"^[a-zA-Z]:\\")||input.Length<4||input.Length>185)
            throw new ArgumentException("请输入本地磁盘上的完整文件夹路径，长度不超过 185 个字符。");
        foreach(var part in input.Substring(3).Split('\\')){
            if(part.Length==0||part.EndsWith(".")||part.EndsWith(" ")||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                Regex.IsMatch(part,@"^(CON|PRN|NUL|AUX|COM[0-9]|LPT[0-9])(\.|$)",RegexOptions.IgnoreCase))
                throw new ArgumentException("文件夹名称无效，请重新选择安装位置。");
        }
        string dir=Path.GetFullPath(input);
        if(!CI.Equals(dir,input)||dir.Length<=3)throw new ArgumentException("请选择磁盘上的普通子文件夹。");
        var drive=new DriveInfo(dir.Substring(0,3));
        if(drive.DriveType!=DriveType.Fixed&&drive.DriveType!=DriveType.Removable)
            throw new ArgumentException("仅支持本机可写磁盘。");
        var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(CI.Equals(windows,dir)||dir.StartsWith(windows+"\\",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请勿安装到 Windows 系统目录。");
        var current=dir.Substring(0,3);
        foreach(var part in dir.Substring(3).Split('\\')){current=Path.Combine(current,part);CheckNode(current,true);}
        return dir;
    }
    static bool Recognized(string dir){
        foreach(var rel in new[]{Exe,Manifest}){
            string p=Path.Combine(dir,rel);CheckNode(p,false);
            if(!File.Exists(p)||new FileInfo(p).Length>2048000)continue;
            string h=Hash(p);
            if(h==Expected[rel]||Older(rel,h))return true;
        }
        return false;
    }
    public static bool Running(string dir){
        foreach(string name in new[]{"沿线启动器","RouteAgent"}){
            foreach(var p in Process.GetProcessesByName(name))using(p){
                try{
                    string image=p.MainModule.FileName;
                    if(CI.Equals(image,Path.Combine(dir,Exe))||
                       (name=="RouteAgent"&&image.StartsWith(dir+@"\runtime",StringComparison.OrdinalIgnoreCase)))return true;
                }catch{ }
            }
        }
        return false;
    }
    public static string Suggested(){
        try{
            string here=Normalize(AppDomain.CurrentDomain.BaseDirectory);
            if(Recognized(here))return here;
        }catch{}
        foreach(var p in Process.GetProcessesByName("沿线启动器"))using(p){
            try{
                string dir=Normalize(Path.GetDirectoryName(p.MainModule.FileName));
                if(Recognized(dir))return dir;
            }catch{ }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Programs","沿线");
    }
    internal static bool IsValid(string folder){
        try{var dir=Normalize(folder);CheckNode(Path.Combine(dir,Runtime),true);
            foreach(var name in Known){
                string f=Path.Combine(dir,name);CheckNode(f,false);
                if(!File.Exists(f)||Hash(f)!=Expected[name])return false;
            }
            return true;
        }catch{return false;}
    }
    // Validate all legacy files before changing any target. Only our exact release
    // files ever qualify. Never recursively clean, follow links, or touch settings.
    static readonly string[] LegacyFolders={"runtime-1.1","runtime-1.2"};
    static readonly HashSet<string> History=ReadHistory();
    static HashSet<string> ReadHistory(){
        var found=new HashSet<string>(CI);
        using(var r=new StreamReader(Resource("Legacy.sha256"),Encoding.UTF8)){
            for(string row;(row=r.ReadLine())!=null;)found.Add(row);
        }
        return found;
    }
    static bool Older(string rel,string h){return History.Contains(h+"  "+rel);}
    static void CheckDriver(string oldDir){
        using(var key=Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\WinDivert")){
            string path=key?.GetValue("ImagePath") as string;
            if(!string.IsNullOrEmpty(path)&&path.Replace('/','\\').IndexOf(oldDir+@"\WinDivert64.sys",StringComparison.OrdinalIgnoreCase)>=0)
                throw new IOException("系统仍在使用旧目录内的网络驱动。请重启 Windows 后，在打开沿线之前重新安装。");
        }
    }
    static Dictionary<string,byte[]> ReadBundle(Action<int,string> report){
        var data=new Dictionary<string,byte[]>(CI);
        using(var source=Resource("Line.zip")){
            if(Hash(source)!=ZipDigest)throw new InvalidDataException("安装包校验失败，请重新获取安装程序。");
            source.Position=0;
            using(var archive=new ZipArchive(source,ZipArchiveMode.Read,false,Encoding.UTF8)){
                foreach(var rel in Known){
                    var item=archive.Entries.Single(e=>e.FullName.Replace('/','\\')=="Line\\"+rel);
                    using(var input=item.Open())
                    using(var mem=new MemoryStream()){
                        input.CopyTo(mem);mem.Position=0;
                        if(Hash(mem)!=Expected[rel])throw new InvalidDataException("校验失败："+rel);
                        data.Add(rel,mem.ToArray());
                    }
                    report(10+40*data.Count/Known.Length,"正在校验安装文件");
                }
            }
        }
        return data;
    }
    static void Put(string dest,byte[] bytes,bool replace){
        string parent=Path.GetDirectoryName(dest);
        CheckNode(parent,true);CheckNode(dest,false);
        string temp=Path.Combine(parent,".沿线-"+Guid.NewGuid().ToString("N")+".tmp");
        bool created=false;
        try{
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                created=true;output.Write(bytes,0,bytes.Length);output.Flush(true);
            }
            if(replace)File.Replace(temp,dest,null);else File.Move(temp,dest);
            created=false;
        }finally{if(created)File.Delete(temp);}
    }
    sealed class Change {
        public string Path,OriginalHash,NewHash;
        public byte[] Old,Next;
        public void Commit(){
            CheckNode(System.IO.Path.GetDirectoryName(Path),true);CheckNode(Path,false);
            if(OriginalHash!=null){
                Old=File.ReadAllBytes(Path);
                using(var stream=new MemoryStream(Old)){
                    if(Hash(stream)!=OriginalHash)throw new IOException("文件在安装过程中被修改，已取消更新。");
                }
            }
            if(Next!=null)Put(Path,Next,Old!=null);
            else File.Delete(Path);
        }
        public void Undo(){
            CheckNode(System.IO.Path.GetDirectoryName(Path),true);CheckNode(Path,false);
            if(Next!=null&&Hash(Path)!=NewHash)throw new IOException("文件已被其他程序修改。");
            if(Old==null){File.Delete(Path);return;}
            Put(Path,Old,Next!=null);
            if(Hash(Path)!=OriginalHash)throw new IOException("恢复校验失败。");
        }
    }
    public static string Install(string folder,Action<int,string> progress){
        var report=progress??((int p,string text)=>{});
        string dir=Normalize(folder),exe=Path.Combine(dir,Exe),run=Path.Combine(dir,Runtime);
        report(4,"正在检查安装位置");
        bool existing=Directory.Exists(dir),hasRuntime=Directory.Exists(run);
        bool recognized=existing&&Recognized(dir);
        if(existing&&Directory.EnumerateFileSystemEntries(dir).Any()&&!recognized)
            throw new IOException("这个文件夹已有其他内容。请选择空文件夹或原沿线目录。");
        if(!recognized&&Recognized(Path.GetDirectoryName(dir)))
            throw new IOException("请选择原沿线目录，不要在其中重复安装。");
        CheckNode(run,true);
        var changes=new List<Change>();
        var dropDirs=new List<string>();
        var data=ReadBundle(report);
        foreach(var rel in Known){
            string target=Path.Combine(dir,rel);CheckNode(target,false);
            string old=null;
            if(File.Exists(target)){
                old=new FileInfo(target).Length<2048000?Hash(target):"";
                if(old==Expected[rel])continue;
                if(!Older(rel,old))throw new IOException("检测到未知或改动过的文件："+rel+"。请先核对，未覆盖该文件。");
            }
            changes.Add(new Change{Path=target,OriginalHash=old,NewHash=Expected[rel],Next=data[rel]});
        }
        foreach(string legacy in LegacyFolders){
            string sub=Path.Combine(dir,legacy);
            CheckNode(sub,true);
            if(!Directory.Exists(sub))continue;
            CheckDriver(sub);
            foreach(string path in Directory.GetFileSystemEntries(sub)){
                CheckNode(path,false);
                string rel=legacy+"\\"+Path.GetFileName(path);
                string prev=new FileInfo(path).Length<2048000?Hash(path):"";
                if(!Older(rel,prev))throw new IOException("旧运行目录中有非原版文件："+rel+"。请先移出该文件，安装程序不会删除它。");
                changes.Add(new Change{Path=path,OriginalHash=prev});
            }
            dropDirs.Add(sub);
        }
        if(changes.Count==0&&dropDirs.Count==0){report(90,"现有文件已通过校验");return exe;}
        if(existing&&Running(dir))throw new IOException("请先退出当前目录的沿线再重试。无需更换目录。");
        // Hold previous bytes in memory only. Per-file atomic replacements are
        // committed in order, then known old files are retired. No backup trees.
        var applied=new List<Change>();var removed=new List<string>();
        try{
            Directory.CreateDirectory(dir);Normalize(dir);
            Directory.CreateDirectory(run);CheckNode(run,true);
            foreach(var c in changes){
                c.Commit();applied.Add(c);
                report(50+35*applied.Count/changes.Count,c.Next==null?"正在合并旧版组件":"正在安装沿线");
            }
            foreach(var path in dropDirs){
                CheckNode(path,true);
                Directory.Delete(path,false);
                removed.Add(path);
            }
            if(!IsValid(dir))throw new IOException("安装结果校验失败。");
            report(90,"运行组件已统一到 runtime");
            return exe;
        }catch(Exception cause){
            bool recovered=true;
            foreach(string sub in removed)try{CheckNode(sub,true);Directory.CreateDirectory(sub);}catch{recovered=false;}
            for(int i=applied.Count-1;i>=0;i--)try{applied[i].Undo();}catch{recovered=false;}
            if(!hasRuntime)try{Directory.Delete(run,false);}catch{}
            if(!existing)try{Directory.Delete(dir,false);}catch{}
            if(!recovered)throw new IOException("部分文件未能还原，请核对原目录后重新安装。",cause);
            throw;
        }
    }
}
