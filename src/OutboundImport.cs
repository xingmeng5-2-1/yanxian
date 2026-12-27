using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

// Convert individual endpoints, not the input routing, DNS, inbound or file settings.
internal static class OutboundImport
{
    static object Get(Map m, string key)
    {
        object value;
        return m != null && m.TryGetValue(key, out value) ? value : null;
    }

    static Map Obj(Map m, string key) => Get(m,key) as Map;
    static string Scalar(object value)
    {
        if (value is string text) return text;
        if (value is int || value is long || value is decimal)
            return Convert.ToString(value,CultureInfo.InvariantCulture);
        return "";
    }
    static string S(Map m, string key) => Scalar(Get(m,key));
    static string First(params string[] options) => options.FirstOrDefault(x => !String.IsNullOrWhiteSpace(x)) ?? "";
    static int I(Map m, string key)
    {
        int v;
        return Int32.TryParse(S(m,key),NumberStyles.Integer,CultureInfo.InvariantCulture,out v) ? v : 0;
    }
    static bool Yes(Map m, string key)
    {
        var v=Get(m,key);
        if (v is bool flag) return flag;
        return String.Equals(Scalar(v),"true",StringComparison.OrdinalIgnoreCase) || Scalar(v)=="1";
    }
    static bool Has(Map m, string key) => Get(m,key)!=null;
    static void Put(Map m, string key, string value)
    {
        if (!String.IsNullOrEmpty(value)) m[key]=value;
    }
    static IEnumerable<object> Items(object value)
    {
        if (value is IEnumerable seq && !(value is string) && !(value is IDictionary))
        {
            foreach (var item in seq) yield return item;
        }
        else if (value!=null) yield return value;
    }
    static string[] Strings(object value, int limit=32) =>
        Items(value).Take(limit).Select(Scalar).Where(s=>s.Length!=0).ToArray();

    public static List<Map> Parse(Map root)
    {
        int skipped;
        return Parse(root,out skipped);
    }

    public static List<Map> Parse(Map root, out int skipped)
    {
        skipped=0;
        var result=new List<Map>();
        var entries=Items(Get(root,"outbounds") ?? Get(root,"outbound") ?? root);
        int budget=8192;
        foreach (var entry in entries)
        {
            if (--budget<0) { skipped++; break; }
            var src=entry as Map;
            string type=First(S(src,"protocol"),S(src,"type")).ToLowerInvariant();
            switch (type)
            {
                case "dns": case "direct": case "block": case "reject": case "freedom":
                case "blackhole": case "selector": case "urltest": case "loopback": case "balancer":
                    continue;
                case "shadowsocks": type="ss"; break;
                case "socks": type="socks5"; break;
                case "hy2": type="hysteria2"; break;
                case "https": type="http"; break;
                case "ss": case "vmess": case "vless": case "trojan": case "anytls":
                case "socks5": case "http": case "hysteria": case "hysteria2": case "tuic": break;
                default: skipped++; continue;
            }
            var stream=Obj(src,"streamSettings");
            if (S(src,"detour")!="" || S(Obj(src,"proxySettings"),"tag")!="" ||
                S(Obj(stream,"sockopt"),"dialerProxy")!="") { skipped++; continue; }
            bool xray=S(src,"protocol")!="";
            Map settings=Obj(src,"settings") ?? src;
            object servers=Get(settings,"vnext") ?? Get(settings,"servers") ?? settings;
            string label=First(S(src,"remarks"),S(src,"tag"),S(src,"name"),S(root,"remarks"));
            if (label=="proxy" || label=="out" || label=="proxy-out")
                label=First(S(root,"remarks"),label);
            int seen=0;
            foreach (var item in Items(servers))
            {
                if (--budget<0) break;
                Map server=item as Map;
                var users=Items(Get(server,"users")).OfType<Map>().DefaultIfEmpty(server);
                foreach (var user in users)
                {
                    if (--budget<0) break;
                    seen++;
                    Map node=ConvertOne(type,label,src,server,user,stream,xray);
                    if (node==null) { skipped++; continue; }
                    result.Add(node);
                }
            }
            if (seen==0) skipped++;
        }
        return result;
    }

    static Map ConvertOne(string type, string label, Map src, Map server, Map user, Map stream, bool xray)
    {
        string address=First(S(server,"server"),S(server,"address")).Trim();
        if (address.Length==0) return null;
        if (address.StartsWith("[") && address.EndsWith("]")) address=address.Substring(1,address.Length-2);
        int port=I(server,"server_port");
        if (port==0) port=I(server,"port");
        string ranges="";
        if (type=="hysteria2" || type=="hysteria")
        {
            var values=Strings(Get(server,"server_ports"),64);
            if (values.Length>0)
            {
                var parts=new List<string>();
                foreach (string raw in values)
                {
                    var pair=raw.Replace(':','-').Split('-');
                    int a,b;
                    if (pair.Length>2 || !int.TryParse(pair[0],out a) || !int.TryParse(pair[pair.Length-1],out b)
                        || a<1 || a>b || b>65535) return null;
                    parts.Add(a==b?a.ToString():a+"-"+b);
                    if (port==0) port=a;
                }
                ranges=String.Join(",",parts);
            }
        }
        if (address.Length==0 || port<1 || port>65535) return null;
        var n=new Map {
            {"type",type},{"name",First(label,address+":"+port)},{"server",address},{"port",port},
            {"udp",type!="http" && S(src,"network")!="tcp"}
        };
        string password=First(S(user,"password"),S(user,"pass"),S(server,"password"));
        string uuid=First(S(user,"id"),S(user,"uuid"));
        switch (type)
        {
            case "vmess": case "vless":
                if (uuid=="") return null;
                n["uuid"]=uuid;
                if (type=="vmess")
                {
                    n["cipher"]=First(S(user,"security"),S(user,"cipher"),"auto");
                    n["alterId"]=Has(user,"alter_id")?I(user,"alter_id"):I(user,"alterId");
                    if (Yes(user,"global_padding")) n["global-padding"]=true;
                    if (Yes(user,"authenticated_length")) n["authenticated-length"]=true;
                }
                else
                {
                    string flow=S(user,"flow");
                    if (flow=="xtls-rprx-vision-udp443") flow="xtls-rprx-vision";
                    if (flow!="" && flow!="xtls-rprx-vision") return null;
                    Put(n,"flow",flow);
                    string encryption=S(user,"encryption");
                    if (encryption!="none") Put(n,"encryption",encryption);
                }
                string packet=First(S(user,"packet_encoding"),S(src,"packet_encoding"),S(Obj(src,"mux"),"packetEncoding"));
                if (packet=="packetaddr" || packet=="xudp") n["packet-encoding"]=packet;
                else if (packet=="" && type=="vless" && !Has(src,"packet_encoding")) n["packet-encoding"]="xudp";
                break;
            case "socks5": case "http":
                string version=S(src,"version");
                if (type=="socks5" && version!="" && version!="5") return null;
                Put(n,"username",First(S(user,"user"),S(user,"username")));
                Put(n,"password",password);
                if (type=="http")
                {
                    var headers=Headers(Obj(src,"headers"),false);
                    if (headers.Count>0) n["headers"]=headers;
                }
                break;
            case "ss":
                string cipher=First(S(user,"method"),S(server,"method"),S(server,"cipher"));
                if (cipher=="" || (password=="" && cipher!="none" && cipher!="plain")) return null;
                n["cipher"]=cipher; n["password"]=password;
                if (!Plugin(n,server)) return null;
                var uot=Obj(server,"udp_over_tcp");
                if (Yes(server,"udp_over_tcp") || Yes(uot,"enabled"))
                {
                    n["udp-over-tcp"]=true;
                    if (I(uot,"version")==1) n["udp-over-tcp-version"]=1;
                }
                break;
            case "trojan": case "anytls":
                if (password=="") return null;
                n["password"]=password;
                break;
            case "hysteria2": case "hysteria":
                Put(n,"ports",ranges);
                int hop=Seconds(S(server,"hop_interval"));
                if (hop>0) n["hop-interval"]=hop;
                foreach (string key in new[]{"up","down"})
                {
                    int mbps=I(server,key+"_mbps");
                    if (mbps>0) n[key]=mbps+" Mbps";
                    else Put(n,key,S(server,key));
                }
                if (type=="hysteria2")
                {
                    if (password=="") return null;
                    n["password"]=password;
                    var obfs=Obj(server,"obfs");
                    if (obfs!=null)
                    {
                        Put(n,"obfs",S(obfs,"type"));
                        Put(n,"obfs-password",S(obfs,"password"));
                    }
                }
                else
                {
                    if (S(server,"auth_str")!="") n["auth-str"]=S(server,"auth_str");
                    else if (S(server,"auth")!="")
                    {
                        try {n["auth-str"]=new System.Text.UTF8Encoding(false,true).GetString(Convert.FromBase64String(S(server,"auth")));}
                        catch (FormatException) {return null;}
                        catch (System.Text.DecoderFallbackException) {return null;}
                    }
                    Put(n,"obfs",S(server,"obfs"));
                }
                break;
            case "tuic":
                if (uuid!="") { n["uuid"]=uuid; n["password"]=password; }
                else if (S(server,"token")!="") n["token"]=S(server,"token");
                else return null;
                Put(n,"congestion-controller",S(server,"congestion_control"));
                Put(n,"udp-relay-mode",S(server,"udp_relay_mode"));
                if (Yes(server,"zero_rtt_handshake")) n["reduce-rtt"]=true;
                int seconds=Seconds(S(server,"heartbeat"));
                if (seconds>0 && seconds<=3600) n["heartbeat-interval"]=seconds*1000;
                break;
        }
        if (!Tls(n,src,stream,type,xray)) return null;
        if (!Transport(n,src,stream,type,xray)) return null;
        return n;
    }

    static int Seconds(string text)
    {
        if (text.EndsWith("s",StringComparison.Ordinal)) text=text.Substring(0,text.Length-1);
        int v; return Int32.TryParse(text,out v) ? v : 0;
    }

    static bool Tls(Map n, Map src, Map stream, string type, bool xray)
    {
        string security=S(stream,"security").ToLowerInvariant();
        if (security!="" && security!="none" && security!="tls" && security!="reality") return false;
        var tls=xray ? Obj(stream,security=="reality"?"realitySettings":"tlsSettings") : Obj(src,"tls");
        var reality=Obj(tls,"reality");
        bool isReality=security=="reality" || Yes(reality,"enabled");
        bool enabled=xray ? security=="tls" || isReality : Yes(tls,"enabled") || isReality || Yes(src,"tls");
        if (S(src,"protocol")=="https" || S(src,"type")=="https") enabled=true;
        if (!enabled && type!="trojan" && type!="tuic" && type!="hysteria2" && type!="hysteria" && type!="anytls") return true;
        if (type=="ss") return false;
        // Do not turn pinned or mTLS-only profiles into ordinary, unpinned connections.
        foreach (string key in new[]{"certificate","certificate_path","certificate_public_key_sha256","client_certificate","client_certificate_path","client_key","client_key_path","pinnedPeerCertificateChainSha256","pinnedPeerCertificatePublicKeySha256","certificates"})
            if (Items(Get(tls,key)).Any(v=>!(v is string) || Scalar(v)!="")) return false;
        if (Yes(Obj(tls,"ech"),"enabled") || S(tls,"echConfigList")!="") return false;
        bool vm=type=="vmess" || type=="vless";
        if (vm || type=="http" || type=="socks5") n["tls"]=true;
        if (Yes(tls,"disable_sni"))
        {
            if (type!="tuic") return false;
            n["disable-sni"]=true;
        }
        else Put(n,vm?"servername":"sni",First(S(tls,"server_name"),S(tls,"serverName")));
        if (Yes(tls,"insecure") || Yes(tls,"allowInsecure")) n["skip-cert-verify"]=true;
        var alpn=Strings(Get(tls,"alpn"));
        if (alpn.Length>0) n["alpn"]=alpn;
        var utls=Obj(tls,"utls");
        string fp=Yes(utls,"enabled")?S(utls,"fingerprint"):S(tls,"fingerprint");
        if (isReality)
        {
            if (!vm && type!="trojan") return false;
            string key=First(S(reality,"public_key"),S(tls,"publicKey"),S(tls,"password"));
            if (key=="") return false;
            n["reality-opts"]=new Map {{"public-key",key},{"short-id",First(S(reality,"short_id"),S(tls,"shortId"))}};
            if (fp=="") fp="chrome";
        }
        if (fp!="none") Put(n,"client-fingerprint",fp);
        return true;
    }

    static Map Headers(Map input, bool multi)
    {
        var h=new Map(StringComparer.OrdinalIgnoreCase);
        if (input==null) return h;
        foreach (var pair in input.Take(64))
        {
            if (pair.Key.Length==0 || pair.Key.Length>128 || pair.Key.Any(c=>c<33 || c>126 || c==':')) continue;
            var values=Strings(pair.Value,16).Where(v=>v.Length<=8192 && !v.Any(char.IsControl)).ToArray();
            if (values.Length!=0) h[pair.Key]=multi ? (object)values : values[0];
        }
        return h;
    }

    static bool Transport(Map n, Map src, Map stream, string type, bool xray)
    {
        var t=Obj(src,"transport");
        string net=(xray?S(stream,"network"):S(t,"type")).ToLowerInvariant();
        if (net=="" || net=="tcp" || net=="raw")
        {
            var hdr=Obj(Obj(stream,"rawSettings") ?? Obj(stream,"tcpSettings"),"header");
            string kind=S(hdr,"type");
            if (kind=="" || kind=="none") return true;
            if (kind!="http") return false;
            net="http"; t=Obj(hdr,"request");
        }
        else if (xray) t=Obj(stream,net+"Settings") ?? Obj(stream,net=="h2"?"httpSettings":net=="xhttp"?"splithttpSettings":net+"Settings");
        bool ws=net=="ws" || net=="httpupgrade";
        if (type!="vmess" && type!="vless" && !(type=="trojan" && (ws || net=="grpc"))) return false;
        var opts=new Map();
        var hosts=Strings(Get(t,"host"));
        var paths=Strings(Get(t,"path"));
        string path=paths.Length>0?paths[0]:"/";
        if (net=="http" && ((xray && S(stream,"network")=="http") || (!xray && Yes(n,"tls")))) net="h2";
        switch (net)
        {
            case "ws": case "httpupgrade":
                var hdr=Headers(Obj(t,"headers"),false);
                if (hosts.Length!=0) hdr["Host"]=hosts[0];
                if (hdr.Count>0) opts["headers"]=hdr;
                opts["path"]=path;
                int early=Math.Max(I(t,"max_early_data"),I(t,"maxEarlyData"));
                if (early>0) opts["max-early-data"]=early;
                Put(opts,"early-data-header-name",First(S(t,"early_data_header_name"),S(t,"earlyDataHeaderName")));
                if (net=="httpupgrade") opts["v2ray-http-upgrade"]=true;
                net="ws";
                break;
            case "grpc":
                opts["grpc-service-name"]=First(S(t,"service_name"),S(t,"serviceName"));
                break;
            case "http":
                var headers=Headers(Obj(t,"headers"),true);
                if (hosts.Length!=0) headers["Host"]=hosts;
                if (headers.Count!=0) opts["headers"]=headers;
                opts["path"]=paths.Length>0?paths:new[]{"/"};
                Put(opts,"method",S(t,"method"));
                break;
            case "h2":
                if (hosts.Length!=0) opts["host"]=hosts;
                opts["path"]=path; break;
            case "splithttp": case "xhttp":
                if (type!="vless" || Obj(t,"downloadSettings")!=null || Obj(Obj(t,"extra"),"downloadSettings")!=null) return false;
                net="xhttp"; opts["path"]=path;
                if (hosts.Length!=0) opts["host"]=hosts[0];
                Put(opts,"mode",S(t,"mode"));
                break;
            default: return false;
        }
        n["network"]=net;
        n[net+"-opts"]=opts;
        return true;
    }

    // Only translate the options for the core's built-in adapters.
    static bool Plugin(Map n, Map server)
    {
        string name=S(server,"plugin");
        if (name=="") return true;
        if (name=="obfs-local" || name=="simple-obfs") name="obfs";
        if (name!="obfs" && name!="v2ray-plugin") return false;
        var opts=new Map();
        foreach (string part in S(server,"plugin_opts").Split(';').Take(64))
        {
            int pos=part.IndexOf('=');
            string k=(pos<0?part:part.Substring(0,pos)).Trim();
            string v=pos<0?"true":part.Substring(pos+1);
            if (k=="obfs") k="mode";
            if (k=="obfs-host") k="host";
            if (k=="host" || k=="mode" || k=="path") Put(opts,k,v);
            if (k=="tls" || k=="mux") opts[k]=v=="true" || v=="1";
        }
        if (name=="v2ray-plugin" && !opts.ContainsKey("mode")) opts["mode"]="websocket";
        n["plugin"]=name; n["plugin-opts"]=opts;
        return true;
    }
}
