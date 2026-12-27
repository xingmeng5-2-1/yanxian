using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

internal sealed class Node {
    internal readonly Map Map;
    internal readonly int Index;
    public string Name {get{return (string)Map["name"];}}
    public string Kind {get{return Map["type"].ToString().ToUpperInvariant();}}
    public string Address {get{return Map["server"].ToString();}}
    public bool CanUdp {get{return (bool)Map["udp"];}}
    public string Protocol {get{return CanUdp?"TCP + UDP":"仅 TCP";}}
    public string Detail {get{return Kind+"   ·   "+Protocol+(Insecure?"   ·   忽略证书验证":"");}}
    public bool Insecure {get{return IsTrue(Map,"skip-cert-verify");}}
    public override string ToString(){return Name;}
    internal Node(Map m,int index){Map=m;Index=index;}
    static bool IsTrue(Map m,string key){
        if(!m.TryGetValue(key,out object v))return false;
        var t=Convert.ToString(v);
        return t=="1"||"true".Equals(t,StringComparison.OrdinalIgnoreCase)||"yes".Equals(t,StringComparison.OrdinalIgnoreCase);
    }
    static readonly HashSet<string> Supported=new HashSet<string>("ss ssr vmess vless trojan socks5 http hysteria hysteria2 tuic anytls snell wireguard".Split(' '));
    // Project node fields only. Do not pass through subscription DNS, providers,
    // scripts, arbitrary listeners, file-backed keys, interfaces or route overrides.
    static readonly HashSet<string> Fields=new HashSet<string>((
        "type name server port username password cipher uuid alterId network tls servername sni udp skip-cert-verify alpn "+
        "client-fingerprint fingerprint reality-opts ws-opts http-opts h2-opts grpc-opts xhttp-opts ws-path ws-headers "+
        "flow encryption packet-encoding packet-addr xudp authenticated-length global-padding plugin plugin-opts headers "+
        "udp-over-tcp udp-over-tcp-version tfo mptcp protocol protocol-param obfs obfs-param obfs-password "+
        "ports hop-interval auth auth-str up down recv-window recv-window-conn disable-mtu-discovery "+
        "token reduce-rtt disable-sni udp-relay-mode congestion-controller heartbeat-interval max-udp-relay-packet-size "+
        "request-timeout udp-over-stream ip ip-version ipv6 mtu reserved public-key private-key pre-shared-key allowed-ips "+
        "psk version obfs-opts idle-session-check-interval idle-session-timeout min-idle-session").Split(' '));
    static readonly HashSet<string> Unsafe=new HashSet<string>("ca ca-str certificate private-key client-key client-certificate cert key path-to-cert certificate-path key-path dialer-proxy interface-name routing-mark external-ui external-controller ech-opts __type".Split(' '),StringComparer.OrdinalIgnoreCase);
    static bool SafeValue(object value,int depth){
        if(depth>10)return false;
        if(value is string s)return s.Length<65536&&!s.Any(c=>c=='\0'||c=='\n'||c=='\r');
        if(value is Map m)return m.Count<=128&&m.All(p=>p.Key.Length<256&&!p.Key.Any(char.IsControl)&&!Unsafe.Contains(p.Key)&&SafeValue(p.Value,depth+1));
        if(value is IEnumerable seq){int i=0;foreach(var v in seq)if(++i>1024||!SafeValue(v,depth+1))return false;return true;}
        return value!=null&&value.GetType().IsValueType;
    }
    internal static string Label(string s){
        if(string.IsNullOrWhiteSpace(s)||s.Contains("://"))return "";
        var b=new StringBuilder();
        foreach(char c in s){
            if(char.IsControl(c)||char.GetUnicodeCategory(c)==System.Globalization.UnicodeCategory.Format)continue;
            if(b.Length>=120&&!char.IsLowSurrogate(c))break;
            b.Append(c);
        }
        return b.ToString().Trim();
    }
    internal static Map Project(Map raw){
        if(raw==null||!raw.TryGetValue("type",out object k)||!(k is string type)||!Supported.Contains(type))return null;
        if(!raw.TryGetValue("server",out object h)||!(h is string host)||host.Length<1||host.Length>253||
           Uri.CheckHostName(host)==UriHostNameType.Unknown||host.Any(c=>char.IsWhiteSpace(c)||char.IsControl(c)))return null;
        if(!raw.TryGetValue("port",out object p)||!int.TryParse(Convert.ToString(p),out int port)||port<1||port>65535)return null;
        if(raw.Keys.Any(key=>Unsafe.Contains(key)&&!(key=="private-key"&&type=="wireguard")))return null;
        if(raw.TryGetValue("plugin",out object pl)&&!new[]{"obfs","v2ray-plugin","shadow-tls","restls"}.Contains(Convert.ToString(pl)))return null;
        if(type=="wireguard"&&(!raw.TryGetValue("private-key",out object keyText)||!(keyText is string text)||text.Length>64||text.Length<40))return null;
        var m=new Map();
        foreach(var pair in raw){
            if(!Fields.Contains(pair.Key)||pair.Key=="name"||pair.Value==null)continue;
            if(!SafeValue(pair.Value,0))return null;
            m[pair.Key]=pair.Value;
        }
        string name=raw.TryGetValue("name",out object n)?Label(n as string):"";
        m["name"]=name.Length==0?host+" · "+port:name;
        m["port"]=port;
        m["udp"]=type!="http"&&(!raw.ContainsKey("udp")||IsTrue(raw,"udp"))&&
            (type!="snell"||raw.TryGetValue("version",out object version)&&int.TryParse(Convert.ToString(version),out int ver)&&ver>=3);
        return m;
    }
}

internal sealed class Feed {
    public string Title {get;set;}
    public string Link {get;set;}
    public int Client {get;set;}
    public string Updated {get;set;}
    public List<Map> Items {get;set;}
    public int Cursor {get;set;}
    [ScriptIgnore]public string Source=>String.IsNullOrEmpty(Link)?"本地导入":"在线订阅";
    [ScriptIgnore]public string Summary=>Items.Count+" 个节点  ·  "+Source;
    [ScriptIgnore]public Node Current=>Cursor<0||Cursor>=Items.Count?null:new Node(Items[Cursor],Cursor);
    public override string ToString()=>Title;
}

internal sealed class Subscriptions {
    public List<Feed> Feeds {get;set;}=new List<Feed>();
    public int Selected {get;set;}
    [ScriptIgnore]public Feed Current=>Selected>=0&&Selected<Feeds.Count?Feeds[Selected]:null;
    [ScriptIgnore]public Node Choice=>Current?.Current;
    static string Store=>Path.Combine(Bundle.Data,"subscriptions.bin");
    const int Max=24*1024*1024;
    internal static JavaScriptSerializer Json()=>new JavaScriptSerializer{MaxJsonLength=Max,RecursionLimit=42};
    internal static Subscriptions Load(){
        if(!File.Exists(Store))return new Subscriptions();
        Bundle.CheckPath(Store);
        if(new FileInfo(Store).Length>Max+65536)throw new InvalidDataException();
        byte[] raw=ProtectedData.Unprotect(File.ReadAllBytes(Store),null,DataProtectionScope.CurrentUser);
        try{
            var s=Json().Deserialize<Subscriptions>(Checks.Utf8.GetString(raw));
            if(s==null||s.Feeds==null||s.Feeds.Count>48)throw new InvalidDataException();
            foreach(var f in s.Feeds){
                if(f.Items==null||f.Items.Count==0||f.Items.Count>4096)throw new InvalidDataException();
                f.Items=f.Items.Select(Node.Project).ToList();
                if(f.Items.Any(x=>x==null))throw new InvalidDataException();
            }
            return s;
        }finally{Array.Clear(raw,0,raw.Length);}
    }
    internal void Save(){
        if(Feeds.Count>48)throw new InvalidDataException("最多保留 48 份订阅。");
        var raw=Checks.Utf8.GetBytes(Json().Serialize(this));
        string tmp=Store+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            if(raw.Length>Max)throw new InvalidDataException("订阅总量超过 24 MB，请先删除不用的订阅。");
            var cipher=ProtectedData.Protect(raw,null,DataProtectionScope.CurrentUser);
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){f.Write(cipher,0,cipher.Length);f.Flush(true);}
            if(File.Exists(Store)){Bundle.CheckPath(Store);File.Replace(tmp,Store,null);}else File.Move(tmp,Store);
        }finally{Array.Clear(raw,0,raw.Length);try{File.Delete(tmp);}catch{}}
    }
    public static Feed Import(string body,string url,string title,int client,out int skipped){
        var raw=NodeImport.Parse(body,out skipped);
        var valid=raw.Select(Node.Project).Where(m=>m!=null).ToList();
        skipped+=raw.Count-valid.Count;
        if(valid.Count==0)throw new InvalidDataException("没有可独立使用的节点。请使用含服务器、端口和协议的通用订阅。");
        return new Feed{Link=url,Title=title,Client=client,Items=valid,Updated=DateTime.Now.ToString("yyyy-MM-dd HH:mm")};
    }
}

internal static class Fetch {
    const int Limit=6*1024*1024;
    public static string ReadFile(string path){
        using(var file=File.OpenRead(path)){
            if(file.Length>Limit)throw new InvalidDataException("文件超过 6 MB，请精简后再导入。");
            using(var sr=new StreamReader(file,Checks.Utf8,true))return sr.ReadToEnd();
        }
    }
    public static Uri ParseAddress(string s){
        if(s==null||s.Length>8192||s.IndexOfAny(new[]{'\r','\n','\0'})>=0)throw new InvalidDataException("请输入有效的 HTTP(S) 订阅链接。");
        if(!Uri.TryCreate(s.Trim(),UriKind.Absolute,out Uri uri))throw new InvalidDataException("订阅地址无效，请检查地址是否完整。");
        if(new[]{"clash","clashmeta","mihomo","sing-box","v2rayng","v2rayn","hiddify","clash-verge","shadowrocket"}.Contains(uri.Scheme)){
            var inner=HttpUtility.ParseQueryString(uri.Query)["url"];
            if(!Uri.TryCreate(inner,UriKind.Absolute,out uri))throw new InvalidDataException("未找到订阅地址，请粘贴原始 HTTP(S) 链接。");
        }
        if((uri.Scheme!="https"&&uri.Scheme!="http")||uri.UserInfo!=""||string.IsNullOrEmpty(uri.Host)||uri.IsLoopback)
            throw new InvalidDataException("订阅应为 HTTP(S) 地址。不支持本机回环或带用户名的链接。");
        return uri;
    }
    static readonly string[] Agents={"clash.meta/1.19.36","v2rayN/7.0","sing-box/1.12.0","Shadowrocket/2.2.0","Clash/1.18.0"};
    public static async Task<string> Online(Uri address,int client,CancellationToken token){
        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(token))
        using(var handler=new HttpClientHandler{UseProxy=false,AllowAutoRedirect=false,UseCookies=false,UseDefaultCredentials=false,
                AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate})
        using(var web=new HttpClient(handler)){
            limit.CancelAfter(TimeSpan.FromSeconds(28));
            web.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",Agents[Math.Max(0,Math.Min(client,Agents.Length-1))]);
            Uri url=address;
            for(int i=0;i<5;i++){
                using(var resp=await web.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,limit.Token).ConfigureAwait(false))
                using(limit.Token.Register(()=>resp.Dispose())){
                    int status=(int)resp.StatusCode;
                    if(status==301||status==302||status==303||status==307||status==308){
                        if(resp.Headers.Location==null)throw new InvalidDataException("订阅地址跳转失败。");
                        var dest=new Uri(url,resp.Headers.Location);
                        if(dest.Scheme!="http"&&dest.Scheme!="https")throw new InvalidDataException("订阅服务未返回可下载的链接。");
                        var next=ParseAddress(dest.AbsoluteUri);
                        if(url.Scheme=="https"&&next.Scheme!="https")throw new InvalidDataException("已拒绝降级到明文 HTTP 的跳转。");
                        url=next;continue;
                    }
                    if(!resp.IsSuccessStatusCode)throw new InvalidDataException("订阅服务返回 HTTP "+status+"。请核对有效期，或切换订阅格式。");
                    if(resp.Content.Headers.ContentLength>Limit)throw new InvalidDataException("订阅超过 6 MB。");
                    using(var input=await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using(var buffer=new MemoryStream()){
                        byte[] chunk=new byte[32768];int n;
                        while((n=await input.ReadAsync(chunk,0,chunk.Length,limit.Token).ConfigureAwait(false))>0){
                            if(buffer.Length+n>Limit)throw new InvalidDataException("订阅超过 6 MB。");
                            buffer.Write(chunk,0,n);
                        }
                        limit.Token.ThrowIfCancellationRequested();
                        return Checks.Utf8.GetString(buffer.GetBuffer(),0,(int)buffer.Length);
                    }
                }
            }
            throw new InvalidDataException("订阅重定向次数过多。");
        }
    }
}
