using System;
using System.IO;
using System.Text;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

// A user-confirmed set of local processes, not a PID/name kill list.
// The same handles are checked, held through the dialog, and used once.
// There is deliberately no RouteAgent command or elevated fallback here.
internal sealed class AppProcesses : IDisposable {
    const uint Query=0x1000,Sync=0x100000,Terminate=1,TokenQuery=8;
    const uint Exited=0,Running=258;
    [DllImport("kernel32.dll")] static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeProcessHandle p,uint flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(int pid,out int session);
    [DllImport("kernel32.dll")] static extern bool IsProcessCritical(SafeProcessHandle process,out bool critical);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(SafeProcessHandle process,uint rights,out SafeAccessTokenHandle token);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(SafeProcessHandle process,uint code);

    readonly List<SafeProcessHandle> matches=new List<SafeProcessHandle>();
    public int Count=>matches.Count;
    public int Unavailable{get;private set;}
    bool used;
    AppProcesses(){}
    public static AppProcesses Capture(string full){
        full=Checks.PathOK(full);
        var snapshot=new AppProcesses();
        try{
            using(var self=Process.GetCurrentProcess())
            using(var owner=WindowsIdentity.GetCurrent()){
                if(self.SessionId==0||owner.User==null||owner.IsSystem)throw new InvalidOperationException("请在自己的桌面会话中操作。");
                var name=Path.GetFileNameWithoutExtension(full);
                foreach(var process in Process.GetProcessesByName(name))using(process){
                    int pid=process.Id;
                    if(pid==self.Id||pid<=4||!ProcessIdToSessionId(pid,out int initial)||initial!=self.SessionId)continue;
                    var handle=OpenProcess(Query|Sync|Terminate,false,pid);
                    try{
                        if(handle.IsInvalid){snapshot.Unavailable++;continue;}
                        if(WaitForSingleObject(handle,0)!=Running)continue;
                        if(!ProcessIdToSessionId(pid,out int sid)||sid!=self.SessionId)continue;
                        var path=new StringBuilder(1024);
                        int length=path.Capacity;
                        if(!QueryFullProcessImageName(handle,0,path,ref length)){snapshot.Unavailable++;continue;}
                        if(!string.Equals(path.ToString(),full,StringComparison.OrdinalIgnoreCase))continue;
                        if(!IsProcessCritical(handle,out bool critical)||critical){snapshot.Unavailable++;continue;}
                        if(!OpenProcessToken(handle,TokenQuery,out var token)){snapshot.Unavailable++;continue;}
                        using(token)
                        using(var user=new WindowsIdentity(token.DangerousGetHandle())){
                            if(!owner.User.Equals(user.User))continue;
                        }
                        if(WaitForSingleObject(handle,0)!=Running)continue;
                        snapshot.matches.Add(handle);
                        handle=null;
                    }catch(System.Security.SecurityException){snapshot.Unavailable++;}
                     catch(System.ComponentModel.Win32Exception){snapshot.Unavailable++;}
                     finally{handle?.Dispose();}
                }
            }
            return snapshot;
        }catch{snapshot.Dispose();throw;}
    }
    public int Finish(){
        if(used)throw new InvalidOperationException("请重新确认要结束的应用。");
        used=true;
        foreach(var h in matches)if(WaitForSingleObject(h,0)==Running)TerminateProcess(h,1);
        var clock=Stopwatch.StartNew();
        int done=0;
        foreach(var h in matches){
            uint remaining=(uint)Math.Max(0,2500-clock.ElapsedMilliseconds);
            if(WaitForSingleObject(h,remaining)==Exited)done++;
        }
        return done;
    }
    public void Dispose(){
        used=true;
        foreach(var handle in matches)handle.Dispose();
        matches.Clear();
    }
}
