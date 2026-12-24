using System;
using System.Threading;
using System.Net;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading.Tasks;
#if UPDATE_OLD_CLIENT
[assembly: AssemblyVersion("2.2.1.0")]
#else
[assembly: AssemblyVersion("2.2.2.0")]
#endif
namespace PcLink {
 static class OnlineTest{
   static void Main(){
    ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
    if(!Updater.Enabled)throw new InvalidOperationException("Configure your own deployment and public key first.");
    var check=Updater.Check(CancellationToken.None).GetAwaiter().GetResult();
#if UPDATE_OLD_CLIENT
    if(check==null||check.Version!="2.2.2")throw new Exception("expected 2.2.2");
    Console.WriteLine("new version "+check.Version+" bytes "+check.Size);
    string name=Updater.Download(check,new Percent(),CancellationToken.None).GetAwaiter().GetResult();
    using(var file=File.OpenRead(name))Updater.VerifyInstaller(check,file);
    Console.WriteLine("download and recheck passed. No installation started.");
#else
    if(check!=null)throw new Exception("unexpected update");
    Console.WriteLine("current 2.2.2. no duplicated update.");
#endif
   }
   class Percent:IProgress<int>{
    public void Report(int n){if(n%20==0)Console.WriteLine(n+"%");}
   }
 }
}
