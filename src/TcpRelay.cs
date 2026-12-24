using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PcLink
{
    // One WSS connection per lease. Hysteria's TLS and authentication are still
    // end to end. Neither the frame nor the request selects an upstream target.
    internal sealed class TcpRelay : IDisposable
    {
        const int MaxDatagram = 65507;
        const string BatchProtocol = "sitsike.batch.v1";
        static readonly Uri Endpoint = new Uri(Deployment.SocketUrl);
        readonly WebSocket stream;
        readonly UdpClient udp;
        readonly Timer timer;
        volatile IPEndPoint peer;
        volatile int owner;
        internal void BindCore(int pid){if(pid<=0)throw new ArgumentException();owner=pid;}

        [DllImport("iphlpapi.dll", ExactSpelling=true)]
        static extern uint GetExtendedUdpTable(IntPtr table, ref int bytes, bool sorted, int family, int tableClass, uint reserved);

        // The QUIC transport can release and rebind its source port when idle.
        // Validate a new local source against this session's child process.
        internal static bool Owned(int pid,int port){
            if(pid<=0)return false;
            foreach(int family in new[]{23,2}){
                int length=0;
                GetExtendedUdpTable(IntPtr.Zero,ref length,false,family,1,0);
                if(length<4||length>16777216)continue;
                IntPtr p=Marshal.AllocHGlobal(length);
                try{
                    if(GetExtendedUdpTable(p,ref length,false,family,1,0)!=0)continue;
                    int stride=family==23?28:12;
                    int count=Math.Min(Marshal.ReadInt32(p),(length-4)/stride);
                    for(int i=0;i<count;i++){
                        int offset=4+i*stride+stride-8;
                        if(Marshal.ReadInt32(p,offset+4)==pid &&
                            (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(p,offset))==port)return true;
                    }
                }finally{Marshal.FreeHGlobal(p);}
            }
            return false;
        }
#if SITS_TEST
        internal int changed,received,sent;
#endif
        long sending, assembling;
        int stopped;

        internal int Port { get; private set; }
        internal bool Running
        {
            get
            {
                if (Volatile.Read(ref stopped) != 0) return false;
                try { return stream.State == WebSocketState.Open; }
                catch (ObjectDisposedException) { return false; }
            }
        }

        internal static async Task<TcpRelay> Open(string auth, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (auth == null || auth.Length != 43 ||
                !System.Text.RegularExpressions.Regex.IsMatch(auth, @"\A[A-Za-z0-9_-]{43}\z"))
                throw new InvalidOperationException("备用线路授权无效，请重新连接。");

            Deployment.RequireConfigured();
            ClientWebSocket ws = null;
            TcpRelay relay = null;
            try
            {
                ws = new ClientWebSocket();
                // An explicit empty proxy bypasses all destinations, including
                // when the application later installs its own local proxy.
                ws.Options.Proxy = new WebProxy();
                ws.Options.UseDefaultCredentials = false;
                ws.Options.AddSubProtocol(BatchProtocol);
                ws.Options.SetBuffer(64*1024,16*1024);
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.Options.SetRequestHeader("Authorization", "Bearer " + auth);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    timeout.CancelAfter(TimeSpan.FromSeconds(12));
                    try
                    {
                        await ws.ConnectAsync(Endpoint, timeout.Token).ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                    }
                    catch (Exception)
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (timeout.IsCancellationRequested)
                            throw new TimeoutException("备用线路连接超时，请检查网络能否访问 TCP "+Deployment.HttpsPort+"。");
                        throw;
                    }
                }
                if (ws.State != WebSocketState.Open) throw new WebSocketException();
                relay = new TcpRelay(ws);
                relay.Start();
                return relay;
            }
            catch (Exception error)
            {
                if (relay != null) relay.Dispose();
                else if (ws != null) CloseStream(ws);
                cancel.ThrowIfCancellationRequested();
                if (error is TimeoutException) throw;
                if (error is SocketException) throw new InvalidOperationException("无法建立本机备用线路端口。");
                // Transport exceptions and headers must never reach the UI or logs.
                throw new InvalidOperationException("备用线路未建立，请检查网络是否允许 HTTPS 和 WebSocket 连接。");
            }
        }

        TcpRelay(WebSocket socket)
        {
            stream = socket;
            udp = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                udp.ExclusiveAddressUse = true;
                udp.Client.ReceiveBufferSize = 2 * 1024 * 1024;
                udp.Client.SendBufferSize = 512 * 1024;
                udp.Client.SendTimeout = 3000;
                udp.Client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                Port = ((IPEndPoint)udp.Client.LocalEndPoint).Port;
                timer = new Timer(CheckProgress, null, 5000, 5000);
            }
            catch { udp.Close(); throw; }
        }

        void Start()
        {
            // Exactly one outstanding WebSocket send and one receive are allowed.
            Task.Run(() => Pump(true));
            Task.Run(() => Pump(false));
        }

        async Task Pump(bool outgoing)
        {
            try
            {
                if (outgoing) await Upload().ConfigureAwait(false);
                else await Download().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closing either socket also interrupts the other pending pump.
                // The session health check observes the stopped state.
            }
            finally { Dispose(); }
        }

        async Task Upload()
        {
            while (Running)
            {
                var packet = await udp.ReceiveAsync().ConfigureAwait(false);
                var source = packet.RemoteEndPoint;
                if (packet.Buffer.Length == 0 || packet.Buffer.Length > MaxDatagram ||
                    !IPAddress.Loopback.Equals(source.Address) || source.Port == Port) continue;
                if (peer == null || !peer.Equals(source)) {
                    if(owner==0 ? peer!=null : !Owned(owner,source.Port)) continue;
#if SITS_TEST
                    if(peer!=null)changed++;
#endif
                    peer=source;
                }
#if SITS_TEST
                sent++;
#endif
                Interlocked.Exchange(ref sending, Stopwatch.GetTimestamp());
                await stream.SendAsync(new ArraySegment<byte>(packet.Buffer),
                    WebSocketMessageType.Binary, true, CancellationToken.None).ConfigureAwait(false);
                Interlocked.Exchange(ref sending, 0);
            }
        }

        async Task Download()
        {
            // Keep one extra byte so an exact-size message may end in an empty
            // continuation frame, while an oversized message is rejected.
            bool packed=stream.SubProtocol==BatchProtocol;
            int max=packed?84*1024:MaxDatagram;
            var buffer = new byte[max + 1];
            int used = 0;
            while (Running)
            {
                var part = await stream.ReceiveAsync(
                    new ArraySegment<byte>(buffer, used, buffer.Length - used),
                    CancellationToken.None).ConfigureAwait(false);
                if (part.MessageType != WebSocketMessageType.Binary) return;
                used += part.Count;
                if (used > max) return;
                if (!part.EndOfMessage)
                {
                    Interlocked.CompareExchange(ref assembling, Stopwatch.GetTimestamp(), 0);
                    continue;
                }
                Interlocked.Exchange(ref assembling, 0);
                var target = peer;
                if (used == 0 || target == null) return;
                if(packed){
                    int pos=0;
                    while(pos<used){
                        if(pos+2>used)return;
                        int n=buffer[pos]*256+buffer[pos+1];pos+=2;
                        if(n<1 || n>MaxDatagram || n>used-pos)return;
                        if(udp.Client.SendTo(buffer,pos,n,SocketFlags.None,target)!=n)return;
                        pos+=n;
                    }
                }else if (udp.Send(buffer, used, target) != used) return;
#if SITS_TEST
                received++;
#endif
                used = 0;
            }
        }

        void CheckProgress(object state)
        {
            // No deadline on an idle connection. Bound only stalled writes and
            // unfinished messages without allocating a new timer per packet.
            long now = Stopwatch.GetTimestamp(), limit = 20 * Stopwatch.Frequency;
            long send = Interlocked.Read(ref sending), partial = Interlocked.Read(ref assembling);
            if ((send != 0 && now - send > limit) || (partial != 0 && now - partial > limit))
                Dispose();
        }

        static void CloseStream(WebSocket socket)
        {
            // A peer reset must not interrupt disposal of the owning session.
            try { socket.Abort(); } catch (Exception) { }
            try { socket.Dispose(); } catch (Exception) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref stopped, 1) != 0) return;
            timer.Dispose();
            try { udp.Close(); } catch (SocketException) { }
            CloseStream(stream);
        }
    }
}
