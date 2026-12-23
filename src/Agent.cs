using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Security.Principal;
using System.Net.NetworkInformation;
using System.Collections.Generic;

internal static class Relay
{
    const string Lib="LocalRoute.dll";
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(IntPtr handle,out uint pid);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr LoadLibraryEx(string name,IntPtr file,int flags);
    [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport(Lib)] static extern uint ProxyBridge_AddProxyConfig(int type,string addr,ushort port,string user,string password,int domains);
    [DllImport(Lib)] static extern uint ProxyBridge_AddRule(byte[] image,string hosts,string ports,string domains,int proto,int action,uint id,int local);
    [DllImport(Lib)] static extern int ProxyBridge_DeleteRule(uint id);
    [DllImport(Lib)] static extern int ProxyBridge_Start();
    [DllImport(Lib)] static extern int ProxyBridge_Stop();
    [DllImport(Lib)] static extern void ProxyBridge_SetTrafficLoggingEnabled(int enabled);
    [DllImport(Lib)] static extern uint ProxyBridge_GetFlows(IntPtr buffer,uint n);
    [DllImport(Lib)] static extern void ProxyBridge_SetLogCallback(LogCB callback);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void LogCB(IntPtr message);
    static readonly LogCB Callback=Log;
    static volatile bool tcpReady,udpReady;
    static volatile string cause="";
    static int warning;
    static void Log(IntPtr m){
        try{
            string line=Marshal.PtrToStringAnsi(m)??"";
            if(line.StartsWith("[AL-UDP]"))Interlocked.Exchange(ref warning,1);
            else if(line.StartsWith("SOCKS5 ")&&line.Contains("failed")||line.StartsWith("[RELAY] Failed"))Interlocked.Exchange(ref warning,2);
            else if(line.StartsWith("WinDivertSend failed")||line.StartsWith("Failed to receive packet"))Interlocked.Exchange(ref warning,3);
            if(line.StartsWith("Local proxy listening on port "))tcpReady=true;
            if(line.StartsWith("UDP relay listening on port "))udpReady=true;
            if(line.Contains("Failed to open WinDivert")){
                var err=System.Text.RegularExpressions.Regex.Match(line,@"WinDivert \((\d+)\)");
                cause="驱动加载失败"+(err.Success?"（Windows "+err.Groups[1].Value+"）":"")+"。请检查系统兼容性，勿关闭安全防护。";
            }
        }catch{}
    }
    static int Main(string[] a){
        if(a.Length!=5||!Guid.TryParseExact(a[0],"N",out _)||!int.TryParse(a[1],out int parent)||!(a[3]=="0"||a[3]=="1"))return 9;
        try{
            using(var p=Process.GetProcessById(parent))
            using(var pipe=new NamedPipeClientStream(".","AlongLine_"+a[0],PipeDirection.InOut,PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)){
                pipe.Connect(8000);
                if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out uint server)||server!=parent||p.HasExited)return 10;
                using(var writer=new StreamWriter(pipe,Checks.Utf8,4096,true){AutoFlush=true}){
                    try{
                        bool owner;
                        using(var one=new Mutex(true,@"Local\AlongLine_RouteAgent_1",out owner)){
                            if(!owner)throw new Exception("上一个代理会话尚未结束，请稍后再试。");
                            try{
                                var path=Checks.PathOK(Checks.Utf8.GetString(Convert.FromBase64String(a[4])));
                                int port=Checks.Port(a[2]);
                                bool udp=a[3]=="1";
                                if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))throw new Exception("中继组件需要管理员权限。");
                                if(!SetDefaultDllDirectories(0xA00))throw new Exception("系统不支持安全加载组件。");
                                var net=IPGlobalProperties.GetIPGlobalProperties();
                                if(net.GetActiveTcpListeners().Any(e=>e.Port==34010)||net.GetActiveUdpListeners().Any(e=>e.Port==34011))
                                    throw new Exception("中继端口已被占用，请先退出其他 ProxyBridge 会话。");
                                Checks.CheckSocks(port,udp);
                                string dir=AppDomain.CurrentDomain.BaseDirectory;
                                using(Checks.Pin(Path.Combine(dir,Lib),Pinned.Core))
                                using(Checks.Pin(Path.Combine(dir,"WinDivert.dll"),Pinned.Library))
                                using(Checks.Pin(Path.Combine(dir,"WinDivert64.sys"),Pinned.Driver)){
                                    if(LoadLibraryEx(Path.Combine(dir,Lib),IntPtr.Zero,0x900)==IntPtr.Zero)
                                        throw new Exception("无法加载完整转发组件，系统错误 "+Marshal.GetLastWin32Error()+"。");
                                    Run(p,pipe,writer,path,port,udp);
                                }
                            }finally{one.ReleaseMutex();}
                        }
                        return 0;
                    }catch(IOException){if(p.HasExited||!pipe.IsConnected)return 0;try{writer.WriteLine("E 组件缺失、代理握手失败或本地通信断开。");}catch{}return 11;}
                    catch(Exception ex){try{writer.WriteLine("E "+ex.Message.Replace('\n',' ').Replace('\r',' '));}catch{}return 12;}
                }
            }
        }catch{return 13;}
    }
    // Only the agent's main thread updates this map and writes replies/stats. Commands
    // cannot change the proxy, protocol, endpoint filters or launch an executable.
    internal sealed class RuleSet {
        readonly Dictionary<string,uint> active=new Dictionary<string,uint>(StringComparer.OrdinalIgnoreCase);
        readonly uint config;
        readonly int protocol;
        internal RuleSet(uint config,bool udp){this.config=config;protocol=udp?2:0;}
        internal void Add(string path){
            path=Checks.PathOK(path);
            if(active.ContainsKey(path))throw new InvalidOperationException("此应用已开启代理。");
            if(active.Count>=150)throw new InvalidOperationException("最多同时代理 150 个应用。");
            uint id=ProxyBridge_AddRule(Checks.Utf8.GetBytes(path+"\0"),"*","*","*",protocol,0,config,0);
            if(id==0)throw new InvalidOperationException("未能建立应用规则。");
            active.Add(path,id);
        }
        void Remove(string path){
            // Look up only a previously validated exact key: uninstalling an app
            // or moving its EXE must not prevent turning it off.
            if(!active.TryGetValue(path,out uint id))throw new InvalidOperationException("该应用的代理规则不存在。");
            if(active.Count==1)throw new InvalidOperationException("请结束中继以关闭最后一条规则。");
            if(ProxyBridge_DeleteRule(id)==0)throw new InvalidOperationException("未能关闭该应用的代理规则。");
            active.Remove(path);
        }
        static string Error(string id,string text)=>"ERR "+id+" "+Convert.ToBase64String(Checks.Utf8.GetBytes(text));
        internal string Command(string line){
            var fields=line.Split(' ');
            if(fields.Length<2||!long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out long n)||n<=0)
                return Error("0","无效的规则请求编号。");
            string id=fields[1];
            if(fields.Length!=3||(fields[0]!="ADD"&&fields[0]!="DEL")||fields[2].Length>1040)
                return Error(id,"无效的规则请求。");
            try{
                string path=Checks.Utf8.GetString(Convert.FromBase64String(fields[2]));
                if(fields[0]=="ADD")Add(path);else Remove(path);
                return "OK "+id;
            }catch(InvalidOperationException ex){return Error(id,ex.Message);}
            catch(Exception){return Error(id,"应用路径无效，请检查本机 EXE 文件并重新添加。");}
        }
    }
    // Bounded command framing, accepting LF/CRLF and fragmented or coalesced pipe reads.
    internal sealed class Commands {
        readonly Stream input;
        readonly byte[] data=new byte[1152];
        int count;
        internal Commands(Stream input){this.input=input;}
        internal async Task<string> Next(){
            while(true){
                int lf=Array.IndexOf(data,(byte)'\n',0,count);
                if(lf>=0){
                    string line=Checks.Utf8.GetString(data,0,lf>0&&data[lf-1]=='\r'?lf-1:lf);
                    count-=lf+1;
                    Buffer.BlockCopy(data,lf+1,data,0,count);
                    return line;
                }
                if(count==data.Length)throw new InvalidDataException("规则请求过长。");
                int read=await input.ReadAsync(data,count,data.Length-count).ConfigureAwait(false);
                if(read==0)return null;
                count+=read;
            }
        }
    }
    static void Run(Process parent,Stream input,StreamWriter stdout,string exe,int port,bool udp){
        ProxyBridge_SetLogCallback(Callback);
        ProxyBridge_SetTrafficLoggingEnabled(0);
        var config=ProxyBridge_AddProxyConfig(1,"127.0.0.1",(ushort)port,"","",1);
        if(config==0)throw new Exception("无法建立本机 SOCKS5 配置。");
        var rules=new RuleSet(config,udp);
        rules.Add(exe);
        if(parent.HasExited)return;
        if(ProxyBridge_Start()==0)throw new Exception(cause.Length>0?cause:"引擎启动失败。请检查驱动签名和端口冲突。");
        try{
            for(int i=0;i<65&&(!tcpReady||udp&&!udpReady);i++)Thread.Sleep(60);
            if(!tcpReady||udp&&!udpReady)throw new Exception("本地中继未就绪，未启动目标应用。");
            stdout.WriteLine("READY");
            // ProxyBridge 4.4.0 x64 PB_FLOW: sizeof=168. Only aggregate counts leave this process.
            const int size=168;
            var buffer=Marshal.AllocHGlobal(400*size);
            var meter=new FlowMeter();var sw=Stopwatch.StartNew();
            try{
                var requests=new Commands(input);
                var pending=requests.Next();
                long nextSample=0;
                while(!parent.HasExited){
                    int remaining=(int)(nextSample-sw.ElapsedMilliseconds);
                    if(remaining>0){
                        if(Task.WhenAny(pending,Task.Delay(remaining)).GetAwaiter().GetResult()!=pending)continue;
                        string line=pending.GetAwaiter().GetResult();
                        if(line==null||parent.HasExited)break;
                        stdout.WriteLine(rules.Command(line));
                        pending=requests.Next();
                        continue;
                    }
                    nextSample=sw.ElapsedMilliseconds+500;
                    int n=(int)ProxyBridge_GetFlows(buffer,400);
                    meter.ResetFrame();
                    for(int j=0;j<n;j++){
                        int off=j*size;
                        if(Marshal.ReadInt32(buffer,off+12)!=config)continue;
                        long fid=Marshal.ReadInt64(buffer,off);
                        bool isUdp=Marshal.ReadByte(buffer,off+42)>0;
                        long tx=Marshal.ReadInt64(buffer,off+24),rx=Marshal.ReadInt64(buffer,off+32);
                        meter.Observe(fid,isUdp,tx,rx);
                    }
                    meter.Finish(sw.ElapsedMilliseconds);
                    stdout.WriteLine("S "+meter.Count+" "+meter.Total+" "+meter.Replies+" "+meter.Rate+" "+meter.WaitSeconds+" "+Interlocked.Exchange(ref warning,0));
                }
            }catch(IOException){/* Launcher closed the pipe: end this session. */}
            finally{Marshal.FreeHGlobal(buffer);}
        }finally{ProxyBridge_Stop();GC.KeepAlive(Callback);}
    }
}
