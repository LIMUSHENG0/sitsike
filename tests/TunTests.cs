using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.Web.Script.Serialization;
using System.Collections.Generic;
namespace PcLink
{
    internal static class TunTests
    {
        // Offline only. Never launches the relay, changes adapters, or contacts a server.
        public static int Main(string[] args)
        {
            var exe=Path.GetFullPath(args.Length>0?args[0]:@"payload\sing-box.exe");
            foreach(var smart in new[]{false,true})
            foreach(var lan in new[]{false,true})
            {
                var config=Tun.Config(39309,"192.0.2.1",lan,smart);
                var decoded=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(config);
                if(!decoded.ContainsKey("dns") || !decoded.ContainsKey("route") ||
                    !config.Contains("192.0.2.1/32") || !config.Contains("hijack-dns") ||
                    !config.Contains("xray") || config.Contains("ip_is_private")!=lan ||
                    config.Contains("domain_suffix")!=smart)throw new InvalidDataException();
                using(var p=Process.Start(new ProcessStartInfo(exe,"check --disable-color -c stdin"){
                    WorkingDirectory=Path.GetDirectoryName(exe),UseShellExecute=false,
                    CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardError=true}))
                {
                    var bytes=Encoding.UTF8.GetBytes(config);
                    p.StandardInput.BaseStream.Write(bytes,0,bytes.Length);
                    p.StandardInput.Close();
                    if(!p.WaitForExit(8000)){p.Kill();return 2;}
                    var msg=p.StandardError.ReadToEnd();
                    if(msg.Length>0)Console.WriteLine(msg);
                    if(p.ExitCode!=0)return 1;
                    Console.WriteLine("Config passed. LAN={0} smart={1}",lan,smart);
                }
                if(!Tun.CheckConfig(exe,config))return 5;
                Console.WriteLine("Isolated console and stdin check passed.");
            }
            using(var tun=new Tun())if(tun.Running)return 3;
            bool validation=false;
            try {Tun.Config(0,"192.0.2.1",true,false);}
            catch(ArgumentException){validation=true;}
            return validation?0:4;
        }
    }
}
