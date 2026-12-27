using System;
using System.IO;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using Map = System.Collections.Generic.Dictionary<string,object>;

// Only return individual outbound definitions. Never load the original document as
// a core configuration. In particular, providers, scripts, DNS, and rules are inert.
internal static class NodeImport
{
    const int MaxText=6*1024*1024, MaxNodes=4096, MaxDepth=28;
    static readonly UTF8Encoding UTF8=new UTF8Encoding(false,true);
    sealed class TooLarge : Exception {}
    static string Get(Map m,params string[] keys) {
        if(m!=null)foreach(string k in keys)
            if(m.TryGetValue(k,out object v)&&v!=null&&!(v is Map)&&!(v is Array)){
                string s=Convert.ToString(v,CultureInfo.InvariantCulture);
                if(!String.IsNullOrWhiteSpace(s))return s;
            }
        return "";
    }
    static string First(params string[] values){
        foreach(var s in values)if(!String.IsNullOrWhiteSpace(s))return s;
        return "";
    }
    static bool On(string s){return s=="1"||s.Equals("true",StringComparison.OrdinalIgnoreCase)||s.Equals("yes",StringComparison.OrdinalIgnoreCase);}
    static bool Off(string s){return s=="0"||s.Equals("false",StringComparison.OrdinalIgnoreCase)||s.Equals("no",StringComparison.OrdinalIgnoreCase);}
    static void Put(Map map,string key,string value){if(value.Length>0)map[key]=value;}
    static string Decode(string input){
        if(input.Length<8||input.Length>MaxText)return null;
        var x=new StringBuilder(input.Length);
        foreach(char c in input){
            if(Char.IsWhiteSpace(c))continue;
            if(c=='-')x.Append('+');else if(c=='_')x.Append('/');
            else if(c=='='||c=='+'||c=='/'||c>='a'&&c<='z'||c>='A'&&c<='Z'||c>='0'&&c<='9')x.Append(c);
            else return null;
        }
        if(x.Length%4==1)return null;
        while(x.Length%4!=0)x.Append('=');
        try{return UTF8.GetString(Convert.FromBase64String(x.ToString())).Trim().TrimStart('\uFEFF').Trim();}
        catch(FormatException){return null;}catch(DecoderFallbackException){return null;}
    }
    static string Content(string raw){
        if(raw.Length>MaxText)throw new TooLarge();
        string text=raw.Trim().TrimStart('\uFEFF').Trim();
        for(int i=0;i<2;i++){
            string sub=Decode(text);
            if(sub==null)break;
            text=sub;
        }
        if(text.IndexOf('\0')>=0||text.StartsWith("<",StringComparison.Ordinal))throw new FormatException();
        return text;
    }
    static IEnumerable<object> Documents(string text){
        object root=null;
        if(text.StartsWith("{")||text.StartsWith("[")){
            try{root=Json(text);}
            catch(ArgumentException){}
            catch(InvalidOperationException){}
            catch(FormatException){}
        }
        if(root!=null){yield return root;yield break;}
        var yaml=new YamlStream();
        yaml.Load(new LimitedYaml(text));
        int budget=220000,chars=MaxText*2;
        foreach(var doc in yaml.Documents)yield return Unpack(doc.RootNode,"",0,ref budget,ref chars);
    }
    // Discovery only. The caller must obtain confirmation before following any URL.
    public static string[] ProviderUrls(string raw){
        try{
            string text=Content(raw);
            var urls=new List<string>();
            if(!IsList(text))foreach(var doc in Documents(text)){
                if(!(doc is Map root)||!root.TryGetValue("proxy-providers",out object p)||!(p is Map providers))continue;
                foreach(var value in providers.Values){
                    if(!(value is Map m)||!m.TryGetValue("url",out object url)||!(url is string s))continue;
                    string type=Get(m,"type");
                    if(type.Length>0&&!type.Equals("http",StringComparison.OrdinalIgnoreCase))continue;
                    if(s.Length>8192||!s.StartsWith("https://",StringComparison.OrdinalIgnoreCase)||s.IndexOfAny(new[]{'\r','\n','\t','\\',' '})>=0||
                        !Uri.TryCreate(s,UriKind.Absolute,out Uri uri)||uri.Scheme!=Uri.UriSchemeHttps||uri.IsLoopback||
                        uri.UserInfo.Length>0||uri.Host.Length==0||uri.HostNameType==UriHostNameType.Basic)continue;
                    if(urls.Count<64&&!urls.Contains(s))urls.Add(s);
                }
            }
            return urls.ToArray();
        }catch(Exception){return new string[0];}
    }
    public static List<Map> Parse(string raw){int skipped;return Parse(raw,out skipped);}
    public static List<Map> Parse(string raw,out int skipped){
        skipped=0;
        if(String.IsNullOrWhiteSpace(raw))throw new InvalidDataException("订阅内容为空。");
        var batch=new Batch();
        try{
            string text=Content(raw);
            if(IsList(text))batch.Lines(text);
            else foreach(var root in Documents(text))batch.AddRoot(root);
        }catch(TooLarge){throw new InvalidDataException("订阅过大或层次过深，请精简文件后重试。");}
        catch(Exception){throw new InvalidDataException("无法解析订阅。请检查链接是否有效、文件是否为 UTF-8，或改用 Clash / 通用订阅。");}
        skipped=batch.Skipped;
        if(batch.Nodes.Count==0){
            if(batch.HasProviders)throw new InvalidDataException("此配置仅引用远程节点提供方，没有可用的内嵌节点。请直接导入节点提供方的订阅地址。");
            throw new InvalidDataException("没有识别到可用节点。请检查订阅是否过期，或尝试 Clash、通用订阅及节点分享链接。");
        }
        return batch.Nodes;
    }
    static bool Section(string s){
        return s.Length>2&&s[0]=='['&&s[s.Length-1]==']'&&Char.IsLetter(s[1])&&s.IndexOfAny(new[]{',','"','\'','{',':'})<0;
    }
    static bool IsList(string text){
        using(var rd=new StringReader(text)){
            string line;
            while((line=rd.ReadLine())!=null){
                string s=line.Trim();
                if(s.Length==0||s.StartsWith("#")||s.StartsWith(";")||s.StartsWith("//"))continue;
                if(Section(s))return true;
                if(s[0]=='{'||s[0]=='['||s[0]=='-'||s[0]=='%')return false;
                int colon=s.IndexOf(':'),eq=s.IndexOf('=');
                return colon>0&&colon<25&&s.IndexOf("://",StringComparison.Ordinal)==colon ||
                       eq>0&&(colon<0||eq<colon)&&s.Contains(",");
            }
        }
        return false;
    }
    static object Json(string s){
        // Cap the number of structural tokens before building the object graph.
        bool quoted=false;int count=0;
        for(int i=0;i<s.Length;i++){
            char c=s[i];
            if(quoted&&c=='\\'){i++;continue;}
            if(c=='"')quoted=!quoted;
            else if(!quoted&&(c=='['||c=='{'||c==','||c==':')&&++count>220000)throw new TooLarge();
        }
        return new JavaScriptSerializer{MaxJsonLength=MaxText,RecursionLimit=MaxDepth}.DeserializeObject(s);
    }
    // YamlStream builds a representation tree, never CLR objects chosen by input.
    // Bound parser depth *before* tree construction, reject complex keys (recursive
    // hashing), then bound alias expansion separately when projecting the tree.
    sealed class LimitedYaml : IParser {
        readonly Parser inner;
        readonly bool[] map=new bool[MaxDepth+1], nextKey=new bool[MaxDepth+1];
        int depth,count;
        public LimitedYaml(string text){inner=new Parser(new StringReader(text));}
        public ParsingEvent Current=>inner.Current;
        public bool MoveNext(){
            if(!inner.MoveNext())return false;
            if(++count>220000)throw new TooLarge();
            var e=Current;
            if(e is NodeEvent n&&!n.Tag.IsEmpty){
                string tag=n.Tag.Value;
                if(tag!="tag:yaml.org,2002:str"&&tag!="tag:yaml.org,2002:bool"&&tag!="tag:yaml.org,2002:int"&&tag!="tag:yaml.org,2002:merge")throw new FormatException();
            }
            if((e is NodeEvent||e is AnchorAlias)&&map[depth]){
                if(nextKey[depth]&&(!(e is Scalar key)||key.Value.Length>1024))throw new FormatException();
                nextKey[depth]=!nextKey[depth];
            }
            if(e is MappingStart||e is SequenceStart){
                if(++depth>MaxDepth)throw new TooLarge();
                map[depth]=nextKey[depth]=e is MappingStart;
            }else if(e is MappingEnd||e is SequenceEnd){if(--depth<0)throw new FormatException();}
            return true;
        }
    }
    static readonly HashSet<string> BoolKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "udp","tls","skip-cert-verify","tfo","mptcp","udp-over-tcp","disable-sni","xudp","global-padding",
        "authenticated-length","packet-addr","enabled","padding","mux","reduce-rtt","fast-open","v2ray-http-upgrade","v2ray-http-upgrade-fast-open",
        "disable-mtu-discovery","udp-over-stream"
    };
    static readonly HashSet<string> IntKeys=new HashSet<string>(StringComparer.OrdinalIgnoreCase){
        "port","alterId","alter-id","server_port","max-early-data","udp-over-tcp-version","mtu","heartbeat-interval","request-timeout","max-udp-relay-packet-size","max-connections","min-streams","max-streams","hop-interval","recv-window","recv-window-conn","reserved","version","idle-session-check-interval","idle-session-timeout","min-idle-session"
    };
    static object Unpack(YamlNode node,string key,int depth,ref int budget,ref int chars){
        if(depth>MaxDepth||--budget<0)throw new TooLarge();
        if(node is YamlScalarNode sc){
            string s=sc.Value??"";
            if((chars-=s.Length)<0)throw new TooLarge();
            if(BoolKeys.Contains(key)){
                if(On(s))return true;
                if(Off(s))return false;
            }
            if(IntKeys.Contains(key)&&Int32.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out int i))return i;
            return s;
        }
        if(node is YamlSequenceNode seq){
            if(seq.Children.Count>budget)throw new TooLarge();
            var a=new object[seq.Children.Count];
            for(int i=0;i<a.Length;i++)a[i]=Unpack(seq.Children[i],key,depth+1,ref budget,ref chars);
            return a;
        }
        if(!(node is YamlMappingNode mapping))throw new FormatException();
        var dict=new Map(StringComparer.Ordinal);
        foreach(var pair in mapping.Children){
            string k=((YamlScalarNode)pair.Key).Value??"";
            if((chars-=k.Length)<0)throw new TooLarge();
            var value=Unpack(pair.Value,k,depth+1,ref budget,ref chars);
            if(k=="<<"){
                foreach(var item in value as object[]??new[]{value})if(item is Map other)
                    foreach(var kv in other)if(!dict.ContainsKey(kv.Key))dict[kv.Key]=kv.Value;
            }else dict[k]=value;
        }
        return dict;
    }

    sealed class Batch {
        public readonly List<Map> Nodes=new List<Map>();
        public int Skipped;
        public bool HasProviders;
        int submitted;
        void Add(Map m){
            if(++submitted>MaxNodes*2||Nodes.Count>=MaxNodes)throw new TooLarge();
            string server=Get(m,"server").Trim(),typ=Get(m,"type").Trim().ToLowerInvariant();
            if(server.Length<1||server.Length>512||typ.Length<1||typ.Length>32||!UInt16.TryParse(Get(m,"port"),out ushort p)||p==0){
                Skipped++;return;
            }
            if(server.StartsWith("[")&&server.EndsWith("]"))server=server.Substring(1,server.Length-2);
            m["type"]=typ;m["server"]=server;m["port"]=(int)p;
            m["name"]=First(Get(m,"name","remarks","tag"),server+":"+p).Trim();
            Nodes.Add(m);
        }
        public void AddRoot(object obj,int depth=0){
            if(depth>6)throw new TooLarge();
            if(obj is string link){OneLine(link.Trim());return;}
            if(obj is object[] list){foreach(var i in list)AddRoot(i,depth+1);return;}
            if(!(obj is Map m)){Skipped++;return;}
            if(m.ContainsKey("proxy-providers"))HasProviders=true;
            foreach(string k in new[]{"proxies","Proxies","Proxy","payload","configs","profiles","nodes","data"})
                if(m.TryGetValue(k,out object nested)&&nested is object[]){AddRoot(nested,depth+1);return;}
            if(m.TryGetValue("servers",out object servers)&&servers is object[] entries&&!m.ContainsKey("outbounds")&&
                (m.ContainsKey("encryption")||m.ContainsKey("airport")||m.ContainsKey("method"))){
                Ssd(entries,m);return;
            }
            if(m.ContainsKey("outbounds")||m.ContainsKey("outbound")||m.ContainsKey("protocol")&&m.ContainsKey("settings")||
               m.ContainsKey("type")&&m.ContainsKey("server_port")){
                var root=m;
                if(!m.ContainsKey("outbounds"))root=new Map{{"outbounds",new object[]{m.TryGetValue("outbound",out object v)?v:m}}};
                var items=OutboundImport.Parse(root,out int lost);
                Skipped+=lost;foreach(var item in items)Add(item);
                return;
            }
            if(!m.ContainsKey("type")&&m.ContainsKey("server")&&(m.ContainsKey("method")||m.ContainsKey("encryption"))){
                Add(Shadowsocks(m,null));return;
            }
            if(m.ContainsKey("type")&&m.ContainsKey("server"))Add(m);
            else if(!m.ContainsKey("proxy-providers"))Skipped++;
        }
        void Ssd(object[] entries,Map defaults){
            // Reused SSD defaults must not turn a small import into a giant cache.
            int shared=0;
            foreach(var key in new[]{"method","encryption","password","port","server_port","plugin","plugin_options","plugin_opts"})
                shared+=Get(defaults,key).Length;
            if(entries.Length>MaxNodes||(long)entries.Length*shared>MaxText)throw new TooLarge();
            foreach(var entry in entries)Add(Shadowsocks(entry as Map,defaults));
        }
        public void Lines(string text){
            bool include=true;int count=0;
            using(var sr=new StringReader(text)){
                string line;
                while((line=sr.ReadLine())!=null){
                    string s=line.Trim();
                    if(s.Length==0||s.StartsWith(";")||s.StartsWith("#")||s.StartsWith("//"))continue;
                    if(Section(s)){
                        string section=s.ToLowerInvariant();
                        include=section=="[proxy]"||section=="[server_local]"||section=="[server]";
                    }else if(include){
                        if(++count>MaxNodes*2)throw new TooLarge();
                        OneLine(s);
                    }
                }
            }
        }
        void OneLine(string line){
            if(line.Length==0)return;
            try{
                if(line.StartsWith("ssd://",StringComparison.OrdinalIgnoreCase)){
                    string data=Decode(line.Substring(6).Split(new[]{'#','?'},2)[0]);
                    if(data==null||!(Json(data) is Map root)||!root.ContainsKey("servers")||!(root["servers"] is object[] entries)){Skipped++;return;}
                    Ssd(entries,root);
                    return;
                }
                if(line.Length>65536){Skipped++;return;}
                int uri=line.IndexOf("://",StringComparison.Ordinal);
                if(uri>0&&uri<24&&line.Substring(0,uri).IndexOf('=')<0)Add(ShareLinks.Parse(line));
                else if(line.IndexOf('=')>0&&line.Contains(","))Add(Ini(line));
                else Skipped++;
            }catch(TooLarge){throw;}catch(Exception){Skipped++;}
        }
    }
    static Map Shadowsocks(Map item,Map defaults){
        if(item==null)return null;
        string password=First(Get(item,"password"),Get(defaults,"password"));
        string cipher=First(Get(item,"encryption","method"),Get(defaults,"encryption","method"));
        if(password.Length==0||cipher.Length==0)return null;
        var m=new Map{{"type","ss"},{"name",Get(item,"remarks","name","tag")},{"server",Get(item,"server","host")},
            {"port",First(Get(item,"port","server_port"),Get(defaults,"port","server_port"))},{"password",password},{"cipher",cipher},{"udp",true}};
        string plugin=First(Get(item,"plugin"),Get(defaults,"plugin"));
        if(plugin.Length==0)return m;
        string opts=First(Get(item,"plugin_options","plugin_opts"),Get(defaults,"plugin_options","plugin_opts"));
        if(plugin.Length>4096||opts.Length>4096)return null;
        int delim=plugin.IndexOf(';');
        if(delim>=0){opts=plugin.Substring(delim+1);plugin=plugin.Substring(0,delim);}
        if(plugin=="obfs-local"||plugin=="simple-obfs")plugin="obfs";
        if(plugin!="obfs"&&plugin!="v2ray-plugin")return null;
        var args=new Map();
        foreach(string field in opts.Split(';')){
            var kv=field.Split(new[]{'='},2);
            string key=kv[0].Trim().Replace("obfs-host","host").Replace("obfs","mode");
            if(key=="tls"||key=="mux")args[key]=kv.Length==1||On(kv[1]);
            else if((key=="mode"||key=="host"||key=="path")&&kv.Length==2)args[key]=kv[1];
        }
        m["plugin"]=plugin;m["plugin-opts"]=args;
        return m;
    }
    // Common static entries in Surge/Loon [Proxy] and Quantumult X
    // [server_local]. Never follow remote lists, execute converters or read files.
    static List<string> Fields(string s){
        var result=new List<string>();
        var part=new StringBuilder();bool quoted=false;
        for(int i=0;i<s.Length;i++){
            char c=s[i];
            if(c=='"'){quoted=!quoted;continue;}
            if(quoted&&c=='\\'&&i+1<s.Length&&(s[i+1]=='"'||s[i+1]=='\\')){part.Append(s[++i]);continue;}
            if(c==','&&!quoted){
                if(result.Count>=128)throw new FormatException();
                result.Add(part.ToString().Trim());part.Clear();continue;
            }
            part.Append(c);
        }
        if(quoted)throw new FormatException();
        result.Add(part.ToString().Trim());
        return result;
    }
    static Map Ini(string line){
        int eq=line.IndexOf('=');
        string lhs=line.Substring(0,eq).Trim().Trim('"');
        var args=Fields(line.Substring(eq+1));
        int colon=args[0].LastIndexOf(':');
        bool qx=colon>0;
        if(!qx&&args.Count<3)return null;
        string type=(qx?lhs:args[0]).ToLowerInvariant();
        string host=qx?args[0].Substring(0,colon):args[1];
        string port=qx?args[0].Substring(colon+1):args[2];
        var opt=new Map(StringComparer.OrdinalIgnoreCase);
        var pos=new List<string>();
        for(int i=qx?1:3;i<args.Count;i++){
            string arg=args[i];
            int split=arg.IndexOf('=');
            if(split<0)split=arg.IndexOf(':');
            if(split>0&&split<64&&split<arg.Length-1&&arg[split+1]!='='){
                string k=arg.Substring(0,split).Trim();
                if(arg[split]=='='||k=="transport"||k=="path"||k=="host"||k=="tls-name"||k=="over-tls"||k=="skip-cert-verify"){
                    opt[k]=arg.Substring(split+1).Trim();continue;
                }
            }
            pos.Add(arg);
        }
        if(opt.ContainsKey("script-path")||opt.ContainsKey("shadow-tls-password")||opt.ContainsKey("underlying-proxy")||
           opt.ContainsKey("tls-cert-sha256")||opt.ContainsKey("tls-pubkey-sha256"))return null;
        string a=pos.Count>0?pos[0]:"",b=pos.Count>1?pos[1]:"";
        string pass=Get(opt,"password","auth"),obfs=Get(opt,"obfs","obfs-name").ToLowerInvariant();
        string sni=Get(opt,"sni","tls-name","tls-host"),webHost=Get(opt,"host","obfs-host");
        string trans=Get(opt,"transport","network").ToLowerInvariant();
        bool tls=On(Get(opt,"tls","over-tls"))||obfs=="wss"||obfs=="over-tls"||type=="https"||type=="socks5-tls";
        if(type=="https")type="http";
        if(type=="socks5-tls")type="socks5";
        if(type=="shadowsocks")type=opt.ContainsKey("ssr-protocol")?"ssr":"ss";
        if(type=="shadowsocksr")type="ssr";
        if(type=="hy2")type="hysteria2";
        string udp=Get(opt,"udp","udp-relay");
        var m=new Map{{"name",qx?Get(opt,"tag"):lhs},{"type",type},{"server",host},{"port",port},{"udp",type!="http"&&!Off(udp)}};
        if(On(Get(opt,"fast-open","tfo")))m["tfo"]=true;
        if(On(Get(opt,"skip-cert-verify"))||Off(Get(opt,"tls-verification")))m["skip-cert-verify"]=true;
        if(type=="ss"||type=="ssr"){
            string cipher=First(Get(opt,"encrypt-method","method"),a);
            pass=First(pass,b);
            if(cipher.Length==0||pass.Length==0)return null;
            m["cipher"]=cipher;m["password"]=pass;
            if(type=="ssr"){
                m["protocol"]=First(Get(opt,"protocol","ssr-protocol"),"origin");m["obfs"]=First(obfs,"plain");
                Put(m,"protocol-param",Get(opt,"protocol-param","ssr-protocol-param"));
                Put(m,"obfs-param",Get(opt,"obfs-param","obfs-host"));
            }else if(obfs=="tls"||obfs=="http"){
                m["plugin"]="obfs";
                m["plugin-opts"]=new Map{{"mode",obfs},{"host",webHost}};
            }else if(obfs=="ws"||obfs=="wss"){
                m["plugin"]="v2ray-plugin";
                m["plugin-opts"]=new Map{{"mode","websocket"},{"tls",tls},{"host",webHost},{"path",First(Get(opt,"obfs-uri","path"),"/")}};
            }else if(obfs!=""&&obfs!="none"&&obfs!="plain")return null;
            string uot=Get(opt,"udp-over-tcp");
            if(On(uot)||uot=="sp.v1"||uot=="sp.v2"){m["udp-over-tcp"]=true;m["udp-over-tcp-version"]=uot=="sp.v1"?1:2;}
            return m;
        }
        bool vm=type=="vmess"||type=="vless";
        if(vm){
            string id=First(Get(opt,"uuid","username"),pass,type=="vmess"&&b!=""?b:a);
            if(id=="")return null;
            m["uuid"]=id;m["tls"]=tls;
            if(type=="vmess"){
                m["cipher"]=First(Get(opt,"method","encrypt-method"),b==""?"":a,"auto");
                m["alterId"]=Int32.TryParse(Get(opt,"alterId","alter-id"),out int n)?n:0;
            }else Put(m,"flow",Get(opt,"flow"));
            string key=Get(opt,"public-key","reality-base64-pubkey");
            if(key.Length>0){
                m["tls"]=true;
                m["reality-opts"]=new Map{{"public-key",key},{"short-id",Get(opt,"short-id","reality-hex-shortid")}};
                m["client-fingerprint"]=First(Get(opt,"tls-profile","client-fingerprint"),"chrome");
            }
        }else if(type=="http"||type=="socks5"){
            m["tls"]=tls;
            Put(m,"username",First(Get(opt,"username"),a));
            Put(m,"password",First(pass,b));
        }else if(type=="trojan"||type=="hysteria2"||type=="anytls"){
            m["password"]=First(pass,a);
            if((string)m["password"]=="")return null;
            if(type=="hysteria2"&&obfs=="salamander"){m["obfs"]=obfs;Put(m,"obfs-password",Get(opt,"obfs-password"));}
        }else return null;
        Put(m,vm?"servername":"sni",First(sni,qx?webHost:""));
        if(vm||type=="trojan"){
            if(On(Get(opt,"ws"))||obfs=="ws"||obfs=="wss"||trans=="ws"||trans=="websocket"){
                string h=Get(opt,"ws-headers");
                if(h.StartsWith("Host:",StringComparison.OrdinalIgnoreCase))webHost=h.Substring(5).Split('|')[0].Trim();
                var ws=new Map{{"path",First(Get(opt,"ws-path","path","obfs-uri"),"/")}};
                if(webHost.Length>0)ws["headers"]=new Map{{"Host",webHost}};
                m["network"]="ws";m["ws-opts"]=ws;
            }else if(trans=="grpc"){
                m["network"]="grpc";m["grpc-opts"]=new Map{{"grpc-service-name",Get(opt,"grpc-service-name","service-name","path")}};
            }else if(trans!=""&&trans!="tcp"||obfs!=""&&obfs!="none"&&obfs!="over-tls")return null;
        }
        return m;
    }
}
