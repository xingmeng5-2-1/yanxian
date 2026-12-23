using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;

internal sealed class Session : IDisposable
{
    public bool Started{get;private set;}
    public int AgentPid {get{return proc==null?0:proc.Id;}}
    public bool Finished {get{try{return proc==null||proc.HasExited;}catch{return true;}}}
    public event Action<int,long,int> Stats;
    public event Action<long,int,int> Vitals;
    public event Action<string> Lost;
    NamedPipeServerStream pipe;
    Process proc;
    volatile bool stop;
    volatile bool disconnected;
    readonly object ackLock=new object();
    int nextId;
    TaskCompletionSource<string> pending;
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(IntPtr handle,out uint pid);
    public static string HostDir {get{return Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"runtime");}}
    public async Task Start(string full,int port,bool udp)
    {
        var name=Guid.NewGuid().ToString("N");
        Checks.PathOK(full); Checks.Port(port.ToString());
        await Task.Run(()=>Checks.CheckSocks(port,udp));
        var acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid,null),PipeAccessRights.ReadWrite,AccessControlType.Allow));
        var exe=Path.Combine(HostDir,"RouteAgent.exe");
        if(stop)throw new OperationCanceledException();
        pipe=new NamedPipeServerStream("AlongLine_"+name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl);
        var start=new ProcessStartInfo(exe,name+" "+Process.GetCurrentProcess().Id+" "+port+" "+(udp?"1":"0")+" "+Convert.ToBase64String(Checks.Utf8.GetBytes(full))){
            UseShellExecute=true,Verb="runas",WorkingDirectory=HostDir,WindowStyle=ProcessWindowStyle.Hidden
        };
        using(Checks.Pin(exe,PinnedHost.Hash))proc=Process.Start(start);
        if(proc==null)throw new Exception("无法启动转发组件。");
        var connect=pipe.WaitForConnectionAsync();
        for(int i=0;i<100&&!connect.IsCompleted;i++){
            if(Finished)throw new Exception("中继未能连接。请解压全部文件，检查系统权限。");
            await Task.Delay(100);
        }
        if(!connect.IsCompleted)throw new Exception("等待中继超时。");
        await connect;
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out uint id)||id!=proc.Id)throw new Exception("中继进程不匹配。");
        var reader=new StreamReader(pipe,Checks.Utf8,false,4096,true);
        var read=reader.ReadLineAsync();
        if(await Task.WhenAny(read,Task.Delay(18000))!=read)throw new Exception("等待规则生效超时。");
        var first=await read;
        if(first!="READY")throw new Exception(first!=null&&first.StartsWith("E ")? first.Substring(2):"中继已退出。请检查组件完整性。");
        Listen(reader);
    }
    void Listen(StreamReader reader){
        Started=true;
        _=Task.Run(async ()=>{
            string why="转发已中断，应用新连接可能会直连。";
            try{
                string line;
                while(!stop&&(line=await reader.ReadLineAsync())!=null){
                    var data=line.Split(' ');
                    if(data.Length==7&&data[0]=="S"){
                        Vitals?.Invoke(long.Parse(data[4]),int.Parse(data[5]),int.Parse(data[6]));
                        Stats?.Invoke(int.Parse(data[1]),long.Parse(data[2]),int.Parse(data[3]));
                    }
                    else if((data.Length==2&&data[0]=="OK")||(data.Length==3&&data[0]=="ERR")){
                        var error=data[0]=="OK"?null:Checks.Utf8.GetString(Convert.FromBase64String(data[2]));
                        lock(ackLock){
                            if(pending==null||data[1]!=nextId.ToString())throw new IOException("中继返回的规则编号不匹配。");
                            pending.TrySetResult(error);
                        }
                    }
                    else if(line.StartsWith("E "))why=line.Substring(2);
                    else throw new IOException("无法识别中继回执。");
                }
            } catch{}finally{
                disconnected=true; Started=false;
                lock(ackLock){pending?.TrySetException(new IOException(why));}
                reader.Dispose();if(!stop)Lost?.Invoke(why);
            }
        });
    }
    // The UI serializes changes. An explicit rejection leaves all existing rules intact.
    // A missing acknowledgement is ambiguous: the caller must stop the session.
    public async Task<string> Change(string path,bool enable){
        var wait=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int id;
        lock(ackLock){
            if(stop||disconnected||!Started)throw new IOException("中继未运行。");
            if(pending!=null)throw new InvalidOperationException("请等上一项操作结束。");
            id=++nextId;pending=wait;
        }
        try{
            var command=(enable?"ADD ":"DEL ")+id+" "+Convert.ToBase64String(Checks.Utf8.GetBytes(path))+"\n";
            var data=Checks.Utf8.GetBytes(command);
            var timeout=Task.Delay(6000);
            var sent=pipe.WriteAsync(data,0,data.Length);
            if(await Task.WhenAny(sent,timeout)!=sent)throw new IOException("发送规则超时。");
            await sent;
            if(await Task.WhenAny(wait.Task,timeout)!=wait.Task)throw new IOException("等待规则生效超时。");
            return await wait.Task;
        }finally{lock(ackLock){pending=null;}}
    }
    public async Task<bool> Stop(){
        Dispose(); var p=proc;
        if(p==null)return true;
        return await Task.Run(()=>{try{return p.WaitForExit(47500);}catch{return false;}});
    }
    public void Dispose(){
        stop=true; Started=false;
        try{pipe?.Dispose();}catch{}
    }
}
