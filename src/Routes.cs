using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace PcLink
{
    internal sealed class Preferences
    {
        public string Access { get; set; }
        public string Mode { get; set; }
        public string Direct { get; set; }
        public string Proxy { get; set; }
        public bool DefaultProxy { get; set; }
        public bool BypassLan { get; set; }
        public bool TcpOnly { get; set; }
        public int LocalPort { get; set; }

        public Preferences()
        {
            Access = "system";
            Mode = "smart";
            Direct = Proxy = "";
            BypassLan = DefaultProxy = true;
        }

        internal void Validate()
        {
            if (Access != "system" && Access != "local" && Access != "tun")
                throw new ArgumentException("请选择接入方式。");
            if (Mode != "global" && Mode != "smart" && Mode != "custom")
                throw new ArgumentException("请选择分流模式。");
            if (LocalPort != 0 && (LocalPort < 1024 || LocalPort > 65535))
                throw new ArgumentException("本地端口需为 1024 至 65535，填 0 表示自动分配。");
            Routes.Parse(this);
        }

        internal static Preferences Load(string dir)
        {
            var file = Path.Combine(dir, "routing.json");
            if (!File.Exists(file)) return new Preferences();
            if (new FileInfo(file).Length > 512 * 1024)
                throw new InvalidDataException("本地分流配置过大，请检查 routing.json。");
            var p = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(file, Encoding.UTF8));
            if (p == null) throw new InvalidDataException("无法读取本地分流配置，请检查 routing.json。");
            p.Direct = p.Direct ?? "";
            p.Proxy = p.Proxy ?? "";
            p.Validate();
            return p;
        }

        internal void Save(string dir)
        {
            Validate();
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "routing.json");
            var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(this), new UTF8Encoding(false));
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal string Explain(string input)
        {
            Validate();
            return Routes.Explain(this, input);
        }
    }

    internal static class Routes
    {
        internal sealed class Entry
        {
            internal string Host;
            internal byte[] Address;
            internal int Bits;
            internal bool ViaProxy;
            internal bool Contains(Entry other)
            {
                if (Host != null) return other.Host != null && (Host == other.Host ||
                    other.Host.EndsWith("." + Host, StringComparison.Ordinal));
                if (other.Address == null || other.Address.Length != Address.Length || Bits > other.Bits) return false;
                for (int i = 0; i * 8 < Bits; i++)
                {
                    int mask = 255 << Math.Max(0, (i+1) * 8 - Bits);
                    if (((Address[i] ^ other.Address[i]) & mask) != 0) return false;
                }
                return true;
            }
            public override string ToString()
            {
                if (Host != null) return Host;
                return new IPAddress(Address).ToString() + (Bits == Address.Length * 8 ? "" : "/" + Bits);
            }
        }

        // The same definitions drive the preview and the Xray route configuration.
        static readonly string[] LocalDomains = { "localhost", "local", "lan", "home.arpa" };
        static readonly string[] LocalNetworks = {
            "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
            "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/4", "255.255.255.255",
            "::", "::1", "fc00::/7", "fe80::/10", "ff00::/8" };
        static readonly Entry[] Local = LocalNetworks.Concat(LocalDomains).Select(x => Read(x, false)).ToArray();
        static readonly Lazy<China> Geo = new Lazy<China>(() => new China(AppDomain.CurrentDomain.BaseDirectory));

        static Entry Read(string raw, bool proxy)
        {
            var value = raw.Trim().ToLowerInvariant();
            var parts = value.Split('/');
            bool wildcard = value.StartsWith("*.", StringComparison.Ordinal) || value.StartsWith(".", StringComparison.Ordinal);
            string host = wildcard ? value.Substring(value[0] == '*' ? 2 : 1) : value;
            if (value.Length == 0 || value.Length > 300 || parts.Length > 2 || value.Contains("%") ||
                value.Contains("[") || value.Contains("]") || value.Any(char.IsWhiteSpace))
                throw new ArgumentException("请输入域名、IP 或网段，不要带协议、端口或路径。");
            IPAddress ip;
            if (IPAddress.TryParse(parts[0], out ip))
            {
                byte[] bytes = ip.GetAddressBytes();
                if ((bytes.Length == 4 && ip.ToString() != parts[0]) || (bytes.Length == 16 && ip.IsIPv4MappedToIPv6))
                    throw new ArgumentException("请用标准点分十进制填写 IPv4 地址。");
                int bits = bytes.Length * 8;
                if (parts.Length == 2 && (!Int32.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out bits)
                    || bits > bytes.Length * 8 || parts[1] != bits.ToString(CultureInfo.InvariantCulture)))
                    throw new ArgumentException("网段前缀长度无效，IPv4 用 0 至 32，IPv6 用 0 至 128。");
                for (int i = bits; i < bytes.Length * 8; i++)
                    if ((bytes[i/8] & (128 >> (i%8))) != 0)
                        throw new ArgumentException("网段请输入网络地址，例如 192.168.1.0/24。");
                return new Entry { Address = bytes, Bits = bits, ViaProxy = proxy };
            }
            if (parts.Length != 1 || host.Contains(":") || host.Length == 0 || host.StartsWith(".", StringComparison.Ordinal))
                throw new ArgumentException("域名请去掉协议、端口和路径。");
            if (host.EndsWith(".", StringComparison.Ordinal)) host = host.Substring(0, host.Length-1);
            try { host = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(host).ToLowerInvariant(); }
            catch (ArgumentException) { throw new ArgumentException("域名格式有误，请填写如 example.com 的域名。"); }
            if (host.Length == 0 || host.Length > 253 || IPAddress.TryParse(host, out ip) ||
                host.Split('.').Any(x => !Regex.IsMatch(x, @"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")) ||
                Regex.IsMatch(host, @"(?:^|\.)[0-9]+$"))
                throw new ArgumentException("域名或 IP 格式有误，请检查拼写。");
            return new Entry { Host = host, ViaProxy = proxy };
        }

        internal static List<Entry> Parse(Preferences p)
        {
            var entries = new List<Entry>();
            foreach (bool proxy in new[] { false, true })
            {
                string list = (proxy ? p.Proxy : p.Direct) ?? "";
                if (list.Length > 32000) throw new ArgumentException("每组规则最多 32000 个字符。");
                int n = 0;
                foreach (string item in list.Replace("\r\n", "\n").Split('\r', '\n', ',', '，'))
                {
                    n++;
                    if (String.IsNullOrWhiteSpace(item)) continue;
                    if (entries.Count >= 1024) throw new ArgumentException("直连与代理规则合计最多 1024 条。");
                    Entry e;
                    try { e = Read(item, proxy); }
                    catch (ArgumentException error) { throw new ArgumentException((proxy ? "代理" : "直连") + "第 " + n + " 项，" + error.Message); }
                    Entry conflict = entries.FirstOrDefault(x => x.ViaProxy != proxy && (x.Contains(e) || e.Contains(x)));
                    if (conflict != null) throw new ArgumentException("规则冲突，" + conflict + " 与 " + e + " 指向不同线路。请移除其中一条。");
                    if (p.Mode == "custom" && p.BypassLan && proxy && Local.Any(x => x.Contains(e)))
                        throw new ArgumentException(e + " 属于本地地址。请移除该代理规则或关闭局域网直连。");
                    if (!entries.Any(x => x.Contains(e))) entries.Add(e);
                }
            }
            return entries;
        }

        internal static string Explain(Preferences p, string input)
        {
            string value = (input ?? "").Trim();
            if (value.Length == 0) throw new ArgumentException("请输入要检查的域名或 IP。");
            Uri uri;
            if (Uri.TryCreate(value, UriKind.Absolute, out uri) &&
                (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) value = uri.DnsSafeHost;
            if (value.Contains("/") || value.StartsWith("*.",StringComparison.Ordinal) || value.StartsWith(".",StringComparison.Ordinal))
                throw new ArgumentException("预览需要一个具体域名或 IP。");
            var target = Read(value, false);
            if (p.BypassLan && Local.Any(e => e.Contains(target))) return "直连 · 局域网或本机地址";
            if (p.Mode == "global") return "代理 · 全局代理";
            if (p.Mode == "smart")
            {
                if (Geo.Value.Matches(target)) return target.Host == null ? "直连 · 中国大陆 IP" : "直连 · 国内域名";
                return "代理 · 未命中国内规则";
            }
            var found = Parse(p).FirstOrDefault(e => e.Contains(target));
            if (found == null) return (p.DefaultProxy ? "代理" : "直连") + " · 默认线路";
            return (found.ViaProxy ? "代理" : "直连") + " · " + found;
        }

        static void AddRules(List<object> rules, string tag, IEnumerable<string> domains, IEnumerable<string> networks)
        {
            var hosts = domains.Select(x => "domain:" + x).ToArray();
            var ips = networks.ToArray();
            // Conditions in one field rule are ANDed, so host / IP rules must be separate.
            if (hosts.Length > 0) rules.Add(new { type="field", domain=hosts, outboundTag=tag });
            if (ips.Length > 0) rules.Add(new { type="field", ip=ips, outboundTag=tag });
        }

        internal static object Config(Reply z, Preferences prefs, int httpPort, int socksPort, int probePort, int relayPort=0, bool shareTargets=false, int up=0, int down=0)
        {
            prefs.Validate();
            if(relayPort<0 || relayPort>65535)throw new ArgumentException("TCP 转接端口无效。");
            int[] ports = { httpPort, socksPort, probePort };
            if (ports.Distinct().Count()!=3 || ports.Any(v => v < 1 || v > 65535))
                throw new ArgumentException("本地端口冲突，请重新分配端口。");
            var rules = new List<object>();
            rules.Add(new { type="field", inboundTag=new[]{"verify"}, outboundTag="proxy" });
            if (prefs.BypassLan) AddRules(rules,"direct",LocalDomains,LocalNetworks);
            if (prefs.Mode == "smart")
            {
                rules.Add(new { type="field", domain=new[]{"geosite:cn"}, outboundTag="direct" });
                rules.Add(new { type="field", ip=new[]{"geoip:cn"}, outboundTag="direct" });
            }
            if (prefs.Mode == "custom")
            {
                var entries = Parse(prefs);
                foreach (bool proxy in new[]{true,false})
                {
                    var subset = entries.Where(e=>e.ViaProxy==proxy);
                    AddRules(rules,proxy ? "proxy":"direct",subset.Where(x=>x.Host!=null).Select(x=>x.Host),
                             subset.Where(x=>x.Address!=null).Select(x=>x.ToString()));
                }
            }
            var fallback = prefs.Mode == "custom" && !prefs.DefaultProxy ? "direct" : "proxy";
            rules.Add(new { type="field", network="tcp,udp", outboundTag=fallback });
            return new {
                log = shareTargets ? (object)new { loglevel="warning",access="" } : new { loglevel="none",access="none" },
                // AsIs uses the client-provided hostname or IP without a local DNS lookup per rule.
                routing = new { domainStrategy="AsIs", rules=rules },
                inbounds = new object[] {
                    new { tag="http", listen="127.0.0.1",port=httpPort,protocol="http",settings=new{} },
                    new { tag="socks",listen="127.0.0.1",port=socksPort,protocol="socks",
                          settings=new {auth="noauth",udp=true,ip="127.0.0.1"},
                          sniffing=new {enabled=prefs.Access=="tun",destOverride=new[]{"http","tls","quic"},routeOnly=true} },
                    new { tag="verify",listen="127.0.0.1",port=probePort,protocol="http",settings=new{} }
                },
                outbounds = new object[] {
                    new { tag="proxy",protocol="hysteria",settings=new {address=relayPort==0?z.address:"127.0.0.1",port=relayPort==0?z.port:relayPort,version=2},
                        streamSettings=new {network="hysteria",security="tls",tlsSettings=new{serverName=z.sni},
                         hysteriaSettings=new{version=2,auth=z.auth},
                         finalmask=new {udp=new object[0],quicParams=relayPort==0?(object)new{congestion="brutal",brutalUp="100mbps",brutalDown="100mbps"}:new{congestion="brutal",brutalUp=(up>0?Math.Min(100,up):4)+"mbps",brutalDown=(down>0?Math.Min(100,down):4)+"mbps"}}} },
                    new { tag="direct",protocol="freedom",settings=new{} }
                }
            };
        }

        // Read only the two small, version-pinned CN protobuf records. Preview never opens a network connection.
        sealed class China
        {
            readonly List<Entry> networks = new List<Entry>();
            readonly HashSet<string> suffix = new HashSet<string>(StringComparer.Ordinal);
            readonly HashSet<string> exact = new HashSet<string>(StringComparer.Ordinal);
            readonly List<Regex> patterns = new List<Regex>();

            internal China(string dir)
            {
                try
                {
                    var ip = Record(dir,"geoip.dat","4064cc58855d525b7f6b6bb0f9dbda5ec3776f5963b18bfe3d5ee28ef7248c16");
                    foreach (var cidr in ip)
                    {
                        int length;
                        var bytes = Fields(cidr,1,out length,2).Single();
                        networks.Add(new Entry { Address=bytes, Bits=length });
                    }
                    var site=Record(dir,"geosite.dat","06143a0ed0081d0a092f5cd50c4c50f7a04dd227f5ef79c98cde0777821983b4");
                    foreach (var row in site)
                    {
                        int kind;
                        var value=Encoding.UTF8.GetString(Fields(row,2,out kind,1).Single());
                        if (kind==2) suffix.Add(value);
                        else if (kind==3) exact.Add(value);
                        else if (kind==1) patterns.Add(new Regex(value,RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(50)));
                        else throw new InvalidDataException();
                    }
                }
                catch (Exception ex) { throw new InvalidDataException("分流数据不完整，请重新安装 sitsike。",ex); }
            }
            static List<byte[]> Record(string dir,string name,string digest)
            {
                var data=File.ReadAllBytes(Path.Combine(dir,name));
                using (var sha=SHA256.Create())
                    if (BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant()!=digest)
                        throw new InvalidDataException();
                int ignore;
                var cn=Fields(data,1,out ignore,0).Single();
                return Fields(cn,2,out ignore,0);
            }
            static int Var(byte[] data,ref int pos)
            {
                int value=0;
                for (int shift=0;shift<28;shift+=7)
                {
                    byte b=data[pos++];
                    value|=(b&127)<<shift;
                    if (b<128) return value;
                }
                throw new InvalidDataException();
            }
            static List<byte[]> Fields(byte[] data,int wanted,out int number,int numeric)
            {
                number=0;
                var rows=new List<byte[]>();
                for (int i=0;i<data.Length;)
                {
                    int key=Var(data,ref i), tag=key>>3;
                    int n=Var(data,ref i);
                    if ((key&7)==0) {if (tag==numeric) number=n;continue;}
                    if ((key&7)!=2 || n>data.Length-i) throw new InvalidDataException();
                    if (tag==wanted) {var row=new byte[n];Buffer.BlockCopy(data,i,row,0,n);rows.Add(row);}
                    i+=n;
                }
                return rows;
            }
            internal bool Matches(Entry e)
            {
                if (e.Host==null) return networks.Any(c=>c.Contains(e));
                string v=e.Host;
                if (exact.Contains(v) || patterns.Any(x=>x.IsMatch(v))) return true;
                while (true)
                {
                    if (suffix.Contains(v)) return true;
                    int i=v.IndexOf('.');
                    if (i<0) return false;
                    v=v.Substring(i+1);
                }
            }
        }
    }
}
