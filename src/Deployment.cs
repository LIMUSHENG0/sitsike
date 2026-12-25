using System;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace PcLink
{
    // An unconfigured checkout compiles for offline UI and regression tests only.
    // Supply deployment identity in the ignored Deployment.local.cs partial class.
    internal static partial class Deployment
    {
        internal static readonly string Host, ServerIPv4, ExitIPv4, LocationName, BaseUrl, SocketUrl;
        internal static readonly int HttpsPort, UdpPort;
        internal static readonly bool IsConfigured;

        static partial void Configure(ref string host, ref string server, ref string exit,
                                      ref int httpsPort, ref int udpPort, ref string name);

        static Deployment()
        {
            string host = "vpn.example.invalid", server = "192.0.2.1", exit = "", name = "自建线路";
            int httpsPort = 2087, udpPort = 54501;
            Configure(ref host, ref server, ref exit, ref httpsPort, ref udpPort, ref name);
            host = (host ?? "").Trim().ToLowerInvariant();
            if (String.IsNullOrEmpty(exit)) exit = server;
            IsConfigured = ValidHost(host) && PublicIPv4(server) && PublicIPv4(exit)
                && httpsPort >= 1024 && httpsPort <= 65535 && udpPort >= 1024 && udpPort <= 65535;
            Host = IsConfigured ? host : "vpn.example.invalid";
            ServerIPv4 = IsConfigured ? server : "192.0.2.1";
            ExitIPv4 = IsConfigured ? exit : ServerIPv4;
            HttpsPort = IsConfigured ? httpsPort : 2087;
            UdpPort = IsConfigured ? udpPort : 54501;
            LocationName = IsConfigured && !String.IsNullOrWhiteSpace(name) ? name : "自建线路";
            var origin = Host + ":" + HttpsPort + "/yunqiao/";
            BaseUrl = "https://" + origin;
            SocketUrl = "wss://" + origin + "api/stream";
        }

        static bool ValidHost(string host)
        {
            return !String.IsNullOrWhiteSpace(host) && host.Length <= 253 && !host.EndsWith(".invalid", StringComparison.Ordinal)
                && !host.EndsWith(".localhost", StringComparison.Ordinal)
                && !Regex.IsMatch(host, @"\.\d+\z")
                && Regex.IsMatch(host, @"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z");
        }

        static bool PublicIPv4(string value)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(value, out ip) || ip.AddressFamily != AddressFamily.InterNetwork
                || ip.ToString() != value) return false;
            var a = ip.GetAddressBytes();
            return a[0] != 0 && a[0] != 10 && a[0] != 127 && a[0] < 224
                && !(a[0] == 100 && a[1] >= 64 && a[1] <= 127)
                && !(a[0] == 169 && a[1] == 254)
                && !(a[0] == 172 && a[1] >= 16 && a[1] <= 31)
                && !(a[0] == 192 && (a[1] == 168 || (a[1] == 0 && (a[2] == 0 || a[2] == 2))))
                && !(a[0] == 198 && (a[1] == 18 || a[1] == 19 || (a[1] == 51 && a[2] == 100)))
                && !(a[0] == 203 && a[1] == 0 && a[2] == 113);
        }

        // Trust only the authenticated control service. A node receives a short-lived
        // connection grant, never a user's password, session or updater traffic.
        internal static bool AcceptNode(int id, string host, string address, int port)
        {
            if (!IsConfigured || id < 0) return false;
            if (id <= 1) return host == Host && address == ServerIPv4 && port == UdpPort;
            return ValidHost(host) && PublicIPv4(address) && port >= 1024 && port <= 65535;
        }

        internal static Uri StreamEndpoint(string host)
        {
            RequireConfigured();
            if (!ValidHost(host)) throw new InvalidOperationException("服务域名格式无效。");
            return new UriBuilder("wss", host, HttpsPort, "/yunqiao/api/stream").Uri;
        }

        internal static void RequireConfigured()
        {
            if (!IsConfigured)
                throw new InvalidOperationException("当前为未配置的开源版，请先配置服务域名和公网地址并重新编译。");
        }
    }
}
