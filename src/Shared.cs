using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Linq;
#if ALONG_DESKTOP
[assembly:System.Reflection.AssemblyTitle("沿线 · 订阅与应用代理")]
#else
[assembly:System.Reflection.AssemblyTitle("沿线 · 应用转发中继")]
#endif
[assembly:System.Reflection.AssemblyVersion("2.0.0.0")]
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly:System.Reflection.AssemblyProduct("沿线 · 应用代理")]
internal static class Checks
{
    internal static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
    internal static readonly HashSet<string> Skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "Yanxian.Mihomo",
        "system","Registry","Idle","svchost","services","lsass","csrss","wininit","winlogon","dwm","smss","msmpeng","verge-mihomo","verge-mihomo-alpha","clash-verge","clash-verge-service","mihomo","clash","sing-box","xray","v2ray","RouteAgent","沿线启动器","沿线-2.0","沿线启动器-2.0","proxybridge","proxybridge_cli","proxybridgesvc"};
    internal static string PathOK(string path)
    {
        if (string.IsNullOrWhiteSpace(path)||path.Length>=260||!Regex.IsMatch(path,@"^[a-zA-Z]:\\")||path.IndexOfAny(new[]{'?', '*', ',', ';','"', '\n','\r','\t','|'})!=-1||path.IndexOf(':',2)!=-1||
            !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase))
            throw new Exception("请选择本地 EXE；不支持含逗号、分号或通配符的路径。");
        string full=Path.GetFullPath(path);
        if(!string.Equals(path,full,StringComparison.OrdinalIgnoreCase)||new DriveInfo(full.Substring(0,3)).DriveType==DriveType.Network)
            throw new Exception("只支持本机的完整程序路径。");
        if (string.Equals(full,System.Reflection.Assembly.GetExecutingAssembly().Location,StringComparison.OrdinalIgnoreCase)||Skip.Contains(Path.GetFileNameWithoutExtension(full))||full.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows)+@"\",StringComparison.OrdinalIgnoreCase))
            throw new Exception("不支持系统组件或代理核心，请选其他应用。");
        if(!File.Exists(full)) throw new FileNotFoundException("未找到应用，请重新添加 EXE。");
        return full;
    }
    internal static int Port(string value)
    {
        int port;
        if(!int.TryParse(value,out port)||port<1||port>65535||port==34010||port==34011) throw new Exception("请选择有效端口，不能占用中继端口 34010、34011。");
        return port;
    }
    internal static FileStream Pin(string file,string digest)
    {
        var f=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        try {
            using(var sha=SHA256.Create()) if(BitConverter.ToString(sha.ComputeHash(f)).Replace("-","")!=digest)
                throw new Exception("组件校验失败："+Path.GetFileName(file)+"，请重新下载沿线。");
            return f;
        } catch { f.Dispose();throw; }
    }
    static byte[] ReadN(Stream s,int n)
    {
        var b=new byte[n]; int i=0;
        while(i<n){int got=s.Read(b,i,n-i);if(got==0)throw new IOException("SOCKS5 提前断开。");i+=got;}
        return b;
    }
    // Only the local proxy is contacted. UDP ASSOCIATE is not an end-to-end UDP test.
    internal static void CheckSocks(int port,bool udp)
    {
        using(var c=new TcpClient(AddressFamily.InterNetwork)){
            c.ReceiveTimeout=2000; c.SendTimeout=2000;
            var op=c.BeginConnect(IPAddress.Loopback,port,null,null);
            using(var w=op.AsyncWaitHandle) if(!w.WaitOne(2200)) throw new TimeoutException("连接本机代理超时。");
            try{c.EndConnect(op);}catch(SocketException){throw new Exception("端口未监听，请核对本机 SOCKS5 端口。");}
            using(var s=c.GetStream()){
                s.Write(new byte[]{5,1,0},0,3);var reply=ReadN(s,2);
                if(reply[0]!=5||reply[1]!=0)throw new Exception("该端口不接受免密 SOCKS5，请核对代理类型。");
                if(!udp)return;
                s.Write(new byte[]{5,3,0,1,0,0,0,0,0,0},0,10);
                var h=ReadN(s,4);
                if(h[0]!=5||h[1]!=0) throw new Exception("代理不支持 UDP 关联，请切换到「仅 TCP」。");
                int len=h[3]==1?4:h[3]==4?16:h[3]==3?ReadN(s,1)[0]:0;
                if(len<=0)throw new Exception("代理返回的 UDP 地址无效。");
                var addr=ReadN(s,len+2); if(addr[len]==0&&addr[len+1]==0)throw new Exception("代理没有提供 UDP 端口。");
            }
        }
    }
    internal static bool Running(string full){
        foreach(var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(full))) using(p) {
            try{if(string.Equals(p.MainModule.FileName,full,StringComparison.OrdinalIgnoreCase))return true;}catch{}
        }
        return false;
    }
}

// Only anonymous counters cross the IPC boundary. Active flows are polled, not a billing ledger.
internal sealed class FlowMeter {
    struct Counts { public long sent,recv; }
    Dictionary<long,Counts> prior=new Dictionary<long,Counts>(),current=new Dictionary<long,Counts>();
    long nextTick,windowBytes,windowStart,starved=-1,udpLastSent=-1;
    bool udpSent,udpReceived;
    public long Total,Rate;
    public int Replies,Count,WaitSeconds;
    public void Observe(long key,bool udp,long tx,long rx){
        Counts prev;prior.TryGetValue(key,out prev);
        if(tx<prev.sent||rx<prev.recv)prev=default(Counts);
        long sent=tx-prev.sent,received=rx-prev.recv;
        current[key]=new Counts{sent=tx,recv=rx};
        Total+=sent+received;windowBytes+=received;Count++;
        if(received>0)Replies++;
        if(udp){udpReceived|=received>0;udpSent|=sent>0;}
    }
    public void Finish(long nowMs){
        if(nextTick==0)nextTick=nowMs+1000;
        if(nowMs>=nextTick){Rate=1000L*windowBytes/Math.Max(1,nowMs-windowStart);windowBytes=0;windowStart=nowMs;nextTick=nowMs+1000;}
        if(udpSent){udpLastSent=nowMs;if(starved<0)starved=nowMs;}
        if(udpReceived||udpLastSent<0||nowMs-udpLastSent>2500)starved=-1;
        WaitSeconds=starved<0?0:(int)((nowMs-starved)/1000);
        var old=prior;prior=current;current=old;current.Clear();
    }
    public void ResetFrame(){Count=0;Replies=0;udpSent=udpReceived=false;}
}
