using System;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Concurrent;
using System.Linq;
using System.Diagnostics;
namespace PcLink {
 class Stub : WebSocket {
   public volatile bool open=true;
   public int aborts;
   public readonly BlockingCollection<byte[]> writes=new BlockingCollection<byte[]>();
   public readonly BlockingCollection<Tuple<byte[],bool,WebSocketMessageType>> reads=new BlockingCollection<Tuple<byte[],bool,WebSocketMessageType>>();
   public override WebSocketState State {get { return open ? WebSocketState.Open : WebSocketState.Closed;}}
   public override void Abort(){open=false;Interlocked.Increment(ref aborts);reads.CompleteAdding();}
   public bool Batch;
   public override string SubProtocol{get{return Batch?"sitsike.batch.v1":null;}}
   public override string CloseStatusDescription{get{return null;}}
   public override WebSocketCloseStatus? CloseStatus{get{return null;}}
   public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus,string reason,CancellationToken token){throw new NotSupportedException();}
   public override Task CloseAsync(WebSocketCloseStatus closeStatus,string reason,CancellationToken token){throw new NotSupportedException();}
   public override void Dispose(){open=false;reads.CompleteAdding();}
   public override Task SendAsync(ArraySegment<byte> buffer,WebSocketMessageType type, bool end, CancellationToken token){
     if(type!=WebSocketMessageType.Binary||!end)throw new Exception();
     var b=new byte[buffer.Count];Buffer.BlockCopy(buffer.Array,buffer.Offset,b,0,b.Length);writes.Add(b);return Task.FromResult(0);
   }
   public override Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> bytes,CancellationToken token){
     return Task.Run(delegate{
        var m=reads.Take();
        Buffer.BlockCopy(m.Item1,0,bytes.Array,bytes.Offset,m.Item1.Length);
        return new WebSocketReceiveResult(m.Item1.Length,m.Item3,m.Item2);
     });
   }
   public void Push(byte[] b,bool end, WebSocketMessageType type=WebSocketMessageType.Binary){
     reads.Add(Tuple.Create(b,end,type));
   }
 }
 class Test {
   static void Check(bool ok,string n){if(!ok)throw new Exception(n);Console.WriteLine("PASS "+n);}
   const BindingFlags priv=BindingFlags.Instance|BindingFlags.NonPublic;
   static TcpRelay Make(Stub s){
       var t=typeof(TcpRelay);
       var x=(TcpRelay)Activator.CreateInstance(t,priv,null,new object[]{s},null);
       t.GetMethod("Start",priv).Invoke(x,null);
       return x;
   }
   static void Main(){
      Check(new WebProxy().IsBypassed(new Uri("https://example.invalid:2087")),"explicit empty proxy");
      using(var c=new ClientWebSocket()){
        c.Options.Proxy=new WebProxy();c.Options.UseDefaultCredentials=false;c.Options.SetRequestHeader("Authorization","Bearer fake");
        Check(c.Options.Proxy.IsBypassed(new Uri("https://example.invalid")),"framework supports required headers");
      }
      try{TcpRelay.Open("",CancellationToken.None).GetAwaiter().GetResult();throw new Exception();}catch(InvalidOperationException){Check(true,"reject empty auth");}
      try{TcpRelay.Open("fake",new CancellationToken(true)).GetAwaiter().GetResult();throw new Exception();}catch(OperationCanceledException){Check(true,"early cancellation");}
      int port;
      var mock=new Stub();
      using(var x=Make(mock))
      using(var local=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
      using(var second=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
         local.Client.ReceiveTimeout=4000;second.Client.ReceiveTimeout=100;
         port=x.Port;
         var end=new IPEndPoint(IPAddress.Loopback,port);
         Check(port>0 && x.Running,"open");
         try{using(var wrong=new UdpClient(end))throw new Exception();}catch(SocketException){Check(true,"exclusive");}
         byte[] packet=new byte[1400];new Random(50).NextBytes(packet);byte[] actual;
         local.Send(packet,packet.Length,end);
         Check(mock.writes.TryTake(out actual,3000)&&packet.SequenceEqual(actual),"packet boundaries and data");
         second.Send(new byte[]{123},1,end);
         local.Send(new byte[]{55},1,end);
         Check(mock.writes.TryTake(out actual,3000)&&actual.SequenceEqual(new byte[]{55})&&!mock.writes.TryTake(out actual,150),"first peer only");
         int ownedPort=((IPEndPoint)second.Client.LocalEndPoint).Port;
         int mine=Process.GetCurrentProcess().Id;
         Check(!TcpRelay.Owned(mine+1,ownedPort),"reject another process");
         Check(TcpRelay.Owned(mine,ownedPort),"recognize local process");
         x.BindCore(mine);
         second.Send(new byte[]{81},1,end);
         Check(mock.writes.TryTake(out actual,3000)&&actual.SequenceEqual(new byte[]{81}),"rebind after idle");
         local.Send(new byte[]{82},1,end);
         Check(mock.writes.TryTake(out actual,3000)&&actual.SequenceEqual(new byte[]{82}),"restore original local port");
         mock.Push(packet.Take(650).ToArray(),false);mock.Push(packet.Skip(650).ToArray(),true);
         IPEndPoint from=null;
         Check(local.Receive(ref from).SequenceEqual(packet)&&end.Equals(from),"fragment reassembly");
         var big=new byte[65507];new Random(21).NextBytes(big);local.Send(big,big.Length,end);
         Check(mock.writes.TryTake(out actual,3000)&&big.SequenceEqual(actual),"max upload");
         mock.Push(big,false);mock.Push(new byte[0],true);Check(local.Receive(ref from).SequenceEqual(big),"max download plus empty final continuation");
         mock.Push(new byte[65508],true);
         Check(SpinWait.SpinUntil(()=>!x.Running,2000),"reject oversized");
      }
      using(var n=new UdpClient(new IPEndPoint(IPAddress.Loopback,port)))Check(true,"released socket");
      var batch=new Stub{Batch=true};
      using(var x=Make(batch))
      using(var local=new UdpClient(new IPEndPoint(IPAddress.Loopback,0))){
         local.Client.ReceiveTimeout=3000;
         var dest=new IPEndPoint(IPAddress.Loopback,x.Port);
         local.Send(new byte[]{1},1,dest);byte[] b;
         Check(batch.writes.TryTake(out b,3000),"batch upload");
         batch.Push(new byte[]{0,2,17},false);
         batch.Push(new byte[]{18,0,1,19},true);
         IPEndPoint src=null;
         Check(local.Receive(ref src).SequenceEqual(new byte[]{17,18}),"first batch packet");
         Check(local.Receive(ref src).SequenceEqual(new byte[]{19}),"second batch packet");
         batch.Push(new byte[]{0,9,0},true);
         Check(SpinWait.SpinUntil(()=>!x.Running,2000),"reject partial batch");
      }
      using(var x=Make(new Stub())){
         Thread.Sleep(40);
         var watch=Stopwatch.StartNew();
         Parallel.For(0,20,i=>x.Dispose());
         Check(watch.ElapsedMilliseconds<1000&&!x.Running,"concurrent dispose during reads");
      }
      var s2=new Stub();
      using(var x=Make(s2)){
         s2.Push(new byte[]{1},true,WebSocketMessageType.Text);
         Check(SpinWait.SpinUntil(()=>!x.Running,2000),"reject text");
      }
      using(var x=Make(new Stub())){
         typeof(TcpRelay).GetField("sending",priv).SetValue(x,Stopwatch.GetTimestamp()-Stopwatch.Frequency*30);
         typeof(TcpRelay).GetMethod("CheckProgress",priv).Invoke(x,new object[]{null});
         Check(!x.Running,"write deadline");
      }
   }
 }
}
