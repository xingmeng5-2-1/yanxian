using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

internal static class Bundle {
    internal static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Yanxian");
    internal static readonly string Runtime=Path.Combine(Root,"runtime");
    internal static readonly string Data=Path.Combine(Root,"data");
    internal static readonly string State=Path.Combine(Root,"core");
    static readonly Assembly Self=typeof(Bundle).Assembly;
    static readonly Lazy<Assembly> Yaml=new Lazy<Assembly>(()=> {
        using(var file=Self.GetManifestResourceStream("YamlDotNet.dll"))
        using(var b=new MemoryStream()){file.CopyTo(b);return Assembly.Load(b.ToArray());}
    });
    internal static void Init(){
        AppDomain.CurrentDomain.AssemblyResolve+=(s,e)=>{
            var n=new AssemblyName(e.Name).Name;
            if(n=="YamlDotNet")return Yaml.Value;
            if(n==Self.GetName().Name)return Self;
            return null;
        };
        foreach(string d in new[]{Root,Runtime,Data,State}){
            Directory.CreateDirectory(d);CheckPath(d);
        }
    }
    internal static void CheckPath(string p){
        if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("沿线的本地数据目录或组件是链接，已停止写入。");
    }
    static bool Matches(string path,string hash){
        if(!File.Exists(path))return false;
        CheckPath(path);
        try{using(Checks.Pin(path,hash))return true;}catch{return false;}
    }
    internal static void Prepare(bool updaterOnly=false){
        CheckPath(Root);CheckPath(Runtime);
        using(var file=Self.GetManifestResourceStream("runtime.zip"))
        using(var z=new ZipArchive(file,ZipArchiveMode.Read)){
            foreach(var p in Payload.Digests){
                if((p.Key==UpdateFiles.WorkerName)!=updaterOnly)continue;
                string dest=Path.Combine(Runtime,p.Key);
                if(Matches(dest,p.Value))continue;
                var tmp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{
                    using(var input=z.GetEntry(p.Key).Open())
                    using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                        input.CopyTo(output);output.Flush(true);
                    }
                    if(!Matches(tmp,p.Value))throw new IOException("组件解包失败，请重新下载沿线。");
                    if(File.Exists(dest))File.Replace(tmp,dest,null);else File.Move(tmp,dest);
                }finally{try{File.Delete(tmp);}catch{}}
            }
        }
    }
}

// One UI process owns one unprivileged core. The config goes through stdin,
// not a command argument, environment value, global config, or temporary YAML file.
internal sealed class PrivateCore:IDisposable {
    [StructLayout(LayoutKind.Sequential)]struct Limits {
        public long procTime,jobTime; public uint flags;
        public UIntPtr minimum,maximum;public uint active;public UIntPtr affinity;public uint priority,scheduling;
        public ulong read,write,other,rb,wb,ob;
        public UIntPtr procMem,jobMem,peakProc,peakJob;
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr CreateJobObject(IntPtr a,string n);
    [DllImport("kernel32.dll")]static extern bool SetInformationJobObject(IntPtr job,int cls,ref Limits l,uint size);
    [DllImport("kernel32.dll")]static extern bool AssignProcessToJobObject(IntPtr job,IntPtr process);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    [DllImport("iphlpapi.dll")]static extern uint GetExtendedTcpTable(IntPtr data,ref int size,bool sort,int family,int kind,uint reserved);
    Process child;
    IntPtr job;
    public int Port{get;private set;}
    public bool Alive{get{try{return child!=null&&!child.HasExited;}catch{return false;}}}
    // Avoid accepting a successful handshake from a different local proxy in a port race.
    public bool OwnsPort(){
        if(!Alive)return false;
        int size=0;GetExtendedTcpTable(IntPtr.Zero,ref size,false,2,3,0);
        if(size<=0||size>64*1024*1024)return false;
        IntPtr table=Marshal.AllocHGlobal(size);
        try{
            if(GetExtendedTcpTable(table,ref size,false,2,3,0)!=0)return false;
            int count=Marshal.ReadInt32(table);
            for(int j=0;j<count;j++){
                int off=4+24*j;
                if(Marshal.ReadInt32(table,off+20)==child.Id &&
                   Marshal.ReadInt32(table,off+4)==0x0100007f &&
                   256*Marshal.ReadByte(table,off+8)+Marshal.ReadByte(table,off+9)==Port)return true;
            }
            return false;
        }finally{Marshal.FreeHGlobal(table);}
    }
    static int FreePort(){
        for(int i=0;i<16;i++){
            var tcp=new TcpListener(IPAddress.Loopback,0);
            try{
                tcp.ExclusiveAddressUse=true;tcp.Start();
                int p=((IPEndPoint)tcp.LocalEndpoint).Port;
                if(p==34010||p==34011)continue;
                using(var udp=new UdpClient(AddressFamily.InterNetwork)){
                    udp.ExclusiveAddressUse=true;udp.Client.Bind(new IPEndPoint(IPAddress.Loopback,p));
                    return p;
                }
            }catch(SocketException){}finally{tcp.Stop();}
        }
        throw new IOException("无法分配独立的本机端口。");
    }
    public static PrivateCore Open(Node node,bool udp){
        if(node==null)throw new InvalidOperationException("请先导入订阅并选一个节点。");
        if(udp&&!node.CanUdp)throw new InvalidOperationException("此节点未提供 UDP。请换节点，或选择「仅 TCP」。");
        var host=new PrivateCore();
        try{
            host.Start(node,udp);
            return host;
        }catch{host.Dispose();throw;}
    }
    void Start(Node node,bool udp){
        Port=FreePort();
        var outbound=new Dictionary<string,object>(node.Map);
        outbound["name"]="SelectedNode";
        var config=new Dictionary<string,object>{
            {"socks-port",Port},{"allow-lan",false},{"bind-address","127.0.0.1"},{"mode","rule"},
            {"log-level","silent"},{"find-process-mode","off"},{"geo-auto-update",false},
            {"tun",new{enable=false}},{"dns",new{enable=false}},
            {"proxies",new[]{outbound}},{"rules",new[]{"MATCH,SelectedNode","MATCH,REJECT"}}
        };
        config["profile"]=new Dictionary<string,object>{{"store-selected",false},{"store-fake-ip",false}};
        var content=Checks.Utf8.GetBytes(Subscriptions.Json().Serialize(config));
        var exe=Path.Combine(Bundle.Runtime,"Yanxian.Mihomo.exe");
        var si=new ProcessStartInfo(exe,"-d \""+Bundle.State+"\" -f -"){
            WorkingDirectory=Bundle.State, UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true
        };
        foreach(var key in si.EnvironmentVariables.Keys.Cast<string>().ToList()){
            if(key.StartsWith("CLASH_",StringComparison.OrdinalIgnoreCase)||key.StartsWith("MIHOMO_",StringComparison.OrdinalIgnoreCase)||
               new[]{"HTTP_PROXY","HTTPS_PROXY","ALL_PROXY","NO_PROXY","SAFE_PATHS","SKIP_SAFE_PATH_CHECK"}.Contains(key,StringComparer.OrdinalIgnoreCase))
                si.EnvironmentVariables.Remove(key);
        }
        job=CreateJobObject(IntPtr.Zero,null);
        var limits=new Limits{flags=0x2000};
        if(job==IntPtr.Zero||!SetInformationJobObject(job,9,ref limits,(uint)Marshal.SizeOf(typeof(Limits))))
            throw new IOException("无法创建独立核心会话。");
        Bundle.CheckPath(Bundle.State);
        using(Checks.Pin(exe,Payload.Digests["Yanxian.Mihomo.exe"]))child=Process.Start(si);
        if(child==null||!AssignProcessToJobObject(job,child.Handle))throw new IOException("无法托管独立核心，请检查本机权限。");
        child.BeginOutputReadLine();child.BeginErrorReadLine();
        try{
            using(var pipe=child.StandardInput.BaseStream){pipe.Write(content,0,content.Length);pipe.Flush();}
        }finally{Array.Clear(content,0,content.Length);}
        for(int i=0;i<100;i++){
            if(child.WaitForExit(65))throw new IOException("核心未接受节点配置。请更新订阅、换节点或检查协议参数。");
            if(OwnsPort()){
                try{Checks.CheckSocks(Port,udp);if(Alive)return;}
                catch{if(i>12)break;}
            }
        }
        throw new IOException("独立核心未能创建本地代理，请重试或更换节点。");
    }
    public void Dispose(){
        if(job!=IntPtr.Zero){CloseHandle(job);job=IntPtr.Zero;}
        if(child!=null){
            try{if(!child.WaitForExit(500)){child.Kill();child.WaitForExit(1000);}}catch{}
            child.Dispose();child=null;
        }
    }
}
