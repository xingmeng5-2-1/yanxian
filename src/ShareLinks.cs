using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string,object>;
using Options = System.Collections.Generic.Dictionary<string,string>;

// Interpret one share URI only. Never fetch a URL, resolve a hostname, run
// plugins or turn arbitrary query parameters into application configuration.
internal static class ShareLinks {
    const int MaxLength=32768;
    static readonly Encoding Utf8=new UTF8Encoding(false,true);
    static string Decode(string s) { return Uri.UnescapeDataString(s); }
    static string B64(string s) {
        s=s.Trim().Replace('-','+').Replace('_','/');
        if(s.Length%4==1)throw new FormatException();
        return Utf8.GetString(Convert.FromBase64String(s.PadRight((s.Length+3)/4*4,'=')));
    }
    static string Tail(ref string value,char separator){
        int i=value.IndexOf(separator);
        if(i<0)return "";
        string last=value.Substring(i+1);
        value=value.Substring(0,i);
        return last;
    }
    static Options Params(string s,char sep='&'){
        var q=new Options(StringComparer.OrdinalIgnoreCase);
        foreach(var chunk in s.Split(sep)){
            if(chunk.Length==0)continue;
            if(q.Count>192)throw new FormatException();
            int i=chunk.IndexOf('=');
            var key=i<0?chunk:chunk.Substring(0,i);
            var value=i<0?"true":chunk.Substring(i+1);
            // Split on the raw separators first; '+' is often part of a key.
            if(sep=='&'){key=Decode(key);value=Decode(value);}
            q[key.Trim()]=value;
        }
        return q;
    }
    static string Q(Options q,params string[] keys){
        foreach(string k in keys)if(q.TryGetValue(k,out string v)&&!String.IsNullOrEmpty(v))return v;
        return "";
    }
    static bool Yes(string v){
        switch(v.ToLowerInvariant()){
            case "true":case "yes":case "1":case "on":case "tls":case "reality":return true;
            default:return false;
        }
    }
    static void Put(Map m,string key,string value){if(!String.IsNullOrEmpty(value))m[key]=value;}
    static int Number(string s,int min=1,int max=65535){
        if(!int.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out int x)||x<min||x>max)
            throw new FormatException();
        return x;
    }
    static string[] Csv(string s){return s.Split(',').Select(x=>x.Trim()).Where(x=>x.Length>0).ToArray();}
    static Map NewNode(string kind,string host,string port,string title,bool udp=true){
        if(host.StartsWith("[")&&host.EndsWith("]"))host=host.Substring(1,host.Length-2);
        if(host.Length==0||host.Length>253||host.IndexOfAny(new[]{'/','\\','@','%','?','#','[',']'})>=0
            ||host.Any(ch=>char.IsWhiteSpace(ch)||char.IsControl(ch))
            ||(host.Contains(":")&&!IPAddress.TryParse(host,out _)))throw new FormatException();
        int p=Number(port);
        if(string.IsNullOrWhiteSpace(title))title=host+" · "+kind.ToUpperInvariant()+" "+p;
        title=new string(title.Where(c=>!char.IsControl(c)&&char.GetUnicodeCategory(c)!=UnicodeCategory.Format).Take(180).ToArray()).Trim();
        return new Map{{"type",kind},{"name",title.Length==0?kind:title},{"server",host},{"port",p},{"udp",udp}};
    }
    static string Hops(string value){
        var tokens=value.Replace(':','-').Split(',');
        if(tokens.Length>128)throw new FormatException();
        foreach(var token in tokens){
            var p=token.Split('-');
            if(p.Length>2)throw new FormatException();
            int n=Number(p[0]);
            if(p.Length==2)Number(p[1],n);
        }
        return String.Join(",",tokens);
    }

    public static Dictionary<string,object> Parse(string line){
        if(String.IsNullOrWhiteSpace(line)||line.Length>MaxLength)return null;
        try{
            line=line.Trim().TrimStart('\uFEFF');
            if(line.Any(char.IsControl))return null;
            int ix=line.IndexOf("://",StringComparison.Ordinal);
            if(ix<2||ix>16)return null;
            string scheme=line.Substring(0,ix).ToLowerInvariant();
            string body=line.Substring(ix+3);
            string title=Decode(Tail(ref body,'#'));
            var query=Params(Tail(ref body,'?'));
            if(title=="")title=Q(query,"remarks","remark","name","ps");
            if(scheme=="ssr")return Ssr(B64(Decode(body)),title);
            if((scheme=="vmess"||scheme=="ss")&&!body.Contains("@")){
                var raw=Decode(body);
                if(!raw.Contains("@")&&!raw.StartsWith("{"))raw=B64(raw);
                raw=raw.Trim().TrimStart('\uFEFF');
                if(scheme=="vmess"&&raw.StartsWith("{"))return VmessJson(raw,title);
                body=raw;
                if(body.Contains("?")){
                    var extra=Params(Tail(ref body,'?'));
                    foreach(var pair in extra)if(!query.ContainsKey(pair.Key))query[pair.Key]=pair.Value;
                }
            }
            string kind=scheme;
            switch(scheme){
                case "trojan-go":kind="trojan";break;
                case "hy2":kind="hysteria2";break;
                case "hy":kind="hysteria";break;
                case "socks":case "socks5h":case "socks5s":kind="socks5";break;
                case "https":kind="http";break;
                case "ss":case "vmess":case "vless":case "trojan":case "anytls":
                case "tuic":case "hysteria":case "hysteria2":case "http":case "socks5":break;
                default:return null;
            }
            int at=body.LastIndexOf('@');
            string user=at<0?"":body.Substring(0,at);
            string ep=body.Substring(at+1);
            int slash=ep.IndexOf('/');
            if(slash>=0){
                if(slash!=ep.Length-1)return null;
                ep=ep.Substring(0,slash);
            }
            int colon=ep.LastIndexOf(':');
            if(colon>=0&&colon<ep.LastIndexOf(']'))colon=-1;
            string host=Decode(colon<0?ep:ep.Substring(0,colon));
            string port=colon<0?"":Decode(ep.Substring(colon+1));
            if(kind=="hysteria2"&&colon<0)port="443";
            string hops="";
            if(kind=="hysteria2"||kind=="hysteria"){
                if(port.Contains(",")||port.Contains("-")){hops=Hops(port);port=hops.Split('-',',')[0];}
                string ranges=Q(query,"mport","ports");
                if(ranges!="")hops=Hops(ranges);
            }
            bool udp=kind!="http"&&(!query.ContainsKey("udp")||Yes(Q(query,"udp")));
            var m=NewNode(kind,host,port,title,udp);
            string cred=Decode(user);
            if(cred==""&&kind!="http"&&kind!="socks5"&&kind!="hysteria"&&kind!="hysteria2"&&kind!="tuic")return null;
            switch(kind){
                case "ss":
                    if(!cred.Contains(":"))cred=B64(cred);
                    string ssPass=Tail(ref cred,':');
                    if(ssPass==""||cred=="")return null;
                    m["cipher"]=cred.ToLowerInvariant();m["password"]=ssPass;
                    if(Yes(Q(query,"uot","udp-over-tcp")))m["udp-over-tcp"]=true;
                    string plug=Q(query,"plugin");
                    if(plug!=""&&!Plugin(m,plug))return null;
                    break;
                case "vmess":
                    string cipher=Q(query,"scy","cipher","encryption");
                    if(cred.Contains(":")){
                        if(cred.StartsWith("tcp:",StringComparison.OrdinalIgnoreCase)||cred.StartsWith("ws:",StringComparison.OrdinalIgnoreCase)){
                            query["net"]=cred.Substring(0,cred.IndexOf(':'));
                            cred=cred.Substring(cred.IndexOf(':')+1);
                        }else{cipher=cred.Substring(0,cred.IndexOf(':'));cred=cred.Substring(cred.IndexOf(':')+1);}
                    }
                    if(cred=="")return null;
                    m["uuid"]=cred;m["cipher"]=cipher==""?"auto":cipher;
                    var aid=Q(query,"aid","alterId");
                    m["alterId"]=aid==""?0:Number(aid,0);
                    if(!StreamOptions(m,query,kind,false))return null;
                    break;
                case "vless":
                    m["uuid"]=cred;
                    string flow=Q(query,"flow");
                    if(flow=="xtls-rprx-vision-udp443")flow="xtls-rprx-vision";
                    Put(m,"flow",flow);
                    string crypt=Q(query,"encryption");
                    if(crypt!="none")Put(m,"encryption",crypt);
                    if(!StreamOptions(m,query,kind,false))return null;
                    break;
                case "trojan":
                    m["password"]=cred;
                    if(!StreamOptions(m,query,kind,false))return null;
                    break;
                case "anytls":
                    if(Q(query,"security")=="reality")return null;
                    m["password"]=cred;
                    TlsOptions(m,query,false);
                    Put(m,"client-fingerprint",Q(query,"fp","client-fingerprint"));
                    break;
                case "tuic":
                    string token=Q(query,"token");
                    if(cred.Contains(":")){
                        string pass=Tail(ref cred,':');
                        if(cred==""||pass=="")return null;
                        m["uuid"]=cred;m["password"]=pass;
                    }else if(cred!=""||token!="")m["token"]=cred!=""?cred:token;
                    else return null;
                    Put(m,"congestion-controller",Q(query,"congestion_control","congestion-controller","congestion"));
                    Put(m,"udp-relay-mode",Q(query,"udp_relay_mode","udp-relay-mode"));
                    if(Yes(Q(query,"disable_sni","disable-sni")))m["disable-sni"]=true;
                    if(Yes(Q(query,"reduce_rtt","reduce-rtt","zero_rtt_handshake")))m["reduce-rtt"]=true;
                    TlsOptions(m,query,false);
                    break;
                case "hysteria":
                case "hysteria2":
                    if(cred=="")cred=Q(query,"auth","password");
                    if(kind=="hysteria2"){
                        if(cred=="")return null;
                        m["password"]=cred;
                        Put(m,"obfs-password",Q(query,"obfs-password","obfs_password","obfsParam"));
                        var interval=Q(query,"hop-interval","hopInterval");
                        if(interval!="")m["hop-interval"]=Number(interval.TrimEnd('s'));
                    }else{
                        Put(m,"auth-str",cred);
                        Put(m,"protocol",Q(query,"protocol"));
                    }
                    Put(m,"ports",hops);Put(m,"obfs",Q(query,"obfs"));
                    Put(m,"up",Q(query,"upmbps","up_mbps","up"));
                    Put(m,"down",Q(query,"downmbps","down_mbps","down"));
                    TlsOptions(m,query,false);
                    break;
                case "http":
                case "socks5":
                    if(user!=""){
                        string login=user;
                        if(!login.Contains(":")){
                            login=cred;
                            if(!login.Contains(":")){
                                try{string pair=B64(login);if(pair.Contains(":"))login=pair;}catch(FormatException){}catch(DecoderFallbackException){}
                            }
                            Put(m,"password",Tail(ref login,':'));m["username"]=login;
                        }else{
                            string pw=Tail(ref login,':');
                            m["username"]=Decode(login);m["password"]=Decode(pw);
                        }
                    }
                    if(scheme=="https"||scheme=="socks5s"||Yes(Q(query,"tls","security"))){
                        m["tls"]=true;TlsOptions(m,query,false);
                    }
                    break;
            }
            return m;
        }catch(FormatException){return null;}
        catch(ArgumentException){return null;}
        catch(InvalidOperationException){return null;}
        catch(OverflowException){return null;}
    }

    static Map Ssr(string raw,string title){
        var q=Params(Tail(ref raw,'?'));
        if(raw.EndsWith("/"))raw=raw.Substring(0,raw.Length-1);
        var p=raw.Split(':');
        int offset=p.Length-5;
        if(offset<=0)return null;
        string remarks=Q(q,"remarks");
        if(title==""&&remarks!="")title=B64(remarks);
        var m=NewNode("ssr",string.Join(":",p,0,offset),p[offset],title);
        m["protocol"]=p[offset+1];m["cipher"]=p[offset+2];m["obfs"]=p[offset+3];m["password"]=B64(p[offset+4]);
        if((string)m["password"]=="")return null;
        if(Q(q,"obfsparam")!="")m["obfs-param"]=B64(Q(q,"obfsparam"));
        if(Q(q,"protoparam")!="")m["protocol-param"]=B64(Q(q,"protoparam"));
        return m;
    }
    static bool Plugin(Map m,string spec){
        var p=Params(Tail(ref spec,';'),';');
        var opts=new Map();
        switch(spec.ToLowerInvariant()){
            case "simple-obfs":case "obfs-local":case "obfs":
                m["plugin"]="obfs";string mode=Q(p,"obfs","mode");
                if(mode!="http"&&mode!="tls")return false;
                opts["mode"]=mode;Put(opts,"host",Q(p,"obfs-host","host"));
                break;
            case "v2ray-plugin":
                if(Q(p,"mode")!=""&&Q(p,"mode")!="websocket")return false;
                m["plugin"]="v2ray-plugin";opts["mode"]="websocket";
                Put(opts,"path",Q(p,"path"));Put(opts,"host",Q(p,"host"));
                opts["tls"]=Yes(Q(p,"tls"));opts["mux"]=Yes(Q(p,"mux"));
                break;
            default:return false;
        }
        m["plugin-opts"]=opts;
        return true;
    }
    static Map VmessJson(string json,string title){
        var j=new JavaScriptSerializer{MaxJsonLength=MaxLength,RecursionLimit=12};
        var v=j.DeserializeObject(json) as Map;
        if(v==null||v.Count>192)return null;
        var q=new Options(StringComparer.OrdinalIgnoreCase);
        foreach(var item in v){
            if(item.Value is string||item.Value is bool||item.Value is int||item.Value is long)
                q[item.Key]=Convert.ToString(item.Value,CultureInfo.InvariantCulture);
            else if(item.Key=="alpn"&&item.Value is object[] names)
                q[item.Key]=string.Join(",",names.OfType<string>());
        }
        if(title=="")title=Q(q,"ps","remarks","name");
        string id=Q(q,"id","uuid");if(id=="")return null;
        string cipher=Q(q,"scy","cipher","security");
        if(cipher==""||cipher=="tls"||cipher=="reality")cipher="auto";
        var m=NewNode("vmess",Q(q,"add","server","address"),Q(q,"port"),title);
        m["uuid"]=id;m["cipher"]=cipher;
        var aid=Q(q,"aid","alterId");
        m["alterId"]=aid==""?0:Number(aid,0);
        return StreamOptions(m,q,"vmess",true)?m:null;
    }
    static void TlsOptions(Map m,Options q,bool useServerName){
        string sni=Q(q,"sni","servername","server_name","peer","tls-host","tlsHost");
        Put(m,useServerName?"servername":"sni",sni);
        string alpn=Q(q,"alpn");
        if(alpn!="")m["alpn"]=Csv(alpn);
        if(Yes(Q(q,"allowInsecure","insecure","skip-cert-verify","allow_insecure")))m["skip-cert-verify"]=true;
        Put(m,"fingerprint",Q(q,"pinSHA256","pin-sha256","fingerprint"));
    }
    static bool StreamOptions(Map m,Options q,string kind,bool json){
        bool trojan=kind=="trojan";
        string security=Q(q,"tls","security").ToLowerInvariant();
        string pbk=Q(q,"pbk","publicKey","public-key");
        bool reality=security=="reality"||pbk!="";
        bool tls=Yes(security)||trojan||reality;
        if(!trojan)m["tls"]=tls;
        if(tls){
            TlsOptions(m,q,!trojan);
            string fp=Q(q,"fp","client-fingerprint");
            Put(m,"client-fingerprint",fp==""&&reality?"chrome":fp);
        }
        if(reality){
            if(pbk=="")return false;
            var opts=new Map{{"public-key",pbk}};
            Put(opts,"short-id",Q(q,"sid","shortId","short-id"));
            m["reality-opts"]=opts;
        }
        string packet=Q(q,"packetEncoding","packet-encoding","packet_encoding").ToLowerInvariant();
        if(kind=="vless"&&packet=="")packet="xudp";
        if(!trojan&&(packet=="xudp"||packet=="packetaddr"))m["packet-encoding"]=packet;
        string net=(json?Q(q,"net","network"):Q(q,"net","network","type","obfs")).ToLowerInvariant();
        string header=(json?Q(q,"type","headerType"):Q(q,"headerType")).ToLowerInvariant();
        if(net=="websocket"||net=="wss")net="ws";
        if(net=="none"||net=="raw"||net=="")net="tcp";
        if(net=="tcp"&&header=="http")net="http";
        if(net=="tcp")return true;
        bool upgrade=net=="httpupgrade"||net=="http-upgrade";
        if(upgrade)net="ws";
        if(trojan&&net!="ws"&&net!="grpc")return false;
        string host=Q(q,"host","obfsParam","wsHost","ws-host");
        string path=Q(q,"path","wsPath","ws-path");
        if(!json&&net=="http"&&tls)net="h2";
        if(net=="splithttp")net="xhttp";
        if(tls&&!m.ContainsKey(trojan?"sni":"servername")&&host!=""&&!host.Contains(":")&&!host.Contains(","))
            m[trojan?"sni":"servername"]=host;
        var o=new Map();
        switch(net){
            case "ws":
                if(path=="")path="/";
                string ed=Q(q,"ed","max-early-data");
                int pos=path.IndexOf("?ed=",StringComparison.Ordinal);
                if(pos>=0&&path.IndexOf('&',pos)<0){
                    ed=path.Substring(pos+4);path=path.Substring(0,pos);
                }
                if(ed!=""){
                    o["max-early-data"]=Number(ed,0);
                    string eh=Q(q,"eh","early-data-header-name");
                    o["early-data-header-name"]=eh==""?"Sec-WebSocket-Protocol":eh;
                }
                if(upgrade)o["v2ray-http-upgrade"]=true;
                o["path"]=path;
                if(host!="")o["headers"]=new Map{{"Host",host}};
                break;
            case "grpc":
                string service=Q(q,"serviceName","grpc-service-name","service_name");
                if(service=="")service=path.TrimStart('/');
                o["grpc-service-name"]=service;
                break;
            case "http":
                o["path"]=Csv(path==""?"/":path);
                if(host!="")o["headers"]=new Map{{"Host",Csv(host)}};
                break;
            case "h2":
                o["path"]=path==""?"/":path;
                if(host!="")o["host"]=Csv(host);
                break;
            case "xhttp":
                if(kind!="vless")return false;
                o["path"]=path==""?"/":path;
                Put(o,"mode",Q(q,"mode"));Put(o,"host",host);
                break;
            default:return false;
        }
        m["network"]=net;
        m[net+"-opts"]=o;
        return true;
    }
}
