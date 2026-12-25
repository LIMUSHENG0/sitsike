using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace PcLink
{
    // An optional adapter. No UAC prompt, persistent service, or system proxy changes.
    internal sealed class Tun : IDisposable
    {
        private const string ImageHash = "3B05BED4DCBFCAF2CEA3DE786486D8BCC0354582B104A31DB67C3A7C27FF9B2C";
        private const string Adapter = "sitsike OSS TUN";
        private readonly object gate = new object();
        private Process service;
        private SafeFileHandle job;
        private bool disposed;
        private volatile bool ready;

        internal static bool IsAdministrator
        {
            get
            {
                using (var identity = WindowsIdentity.GetCurrent())
                    return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            }
        }

        internal bool Running
        {
            get { lock(gate) return !disposed && ready && service!=null && !service.HasExited; }
        }

        internal static string Config(int socksPort, string remoteAddress, bool bypassLan, bool smartMode)
        {
            if (socksPort < 1024 || socksPort > 65535) throw new ArgumentOutOfRangeException("socksPort");
            IPAddress server;
            if (!IPAddress.TryParse(remoteAddress, out server) || IPAddress.IsLoopback(server))
                throw new ArgumentException("TUN 线路地址无效。");
            string dir = AppDomain.CurrentDomain.BaseDirectory;
            var upstream = server.ToString() + (server.AddressFamily==AddressFamily.InterNetwork ? "/32" : "/128");
            var exceptions = new List<string> {upstream,"127.0.0.0/8","::1/128","169.254.0.0/16","fe80::/10","224.0.0.0/4","ff00::/8"};
            if (Deployment.IsConfigured && remoteAddress != Deployment.ServerIPv4)
                exceptions.Add(Deployment.ServerIPv4 + "/32");
            // Leave the adapter's own DNS IPs reachable inside the TUN. LAN bypass is
            // done with a routing rule below the DNS handler, not a broad OS exclusion.
            var rules = new List<object> {
                new { port=53, action="hijack-dns" },
                new { ip_cidr=exceptions, action="route", outbound="direct" },
                new { process_path_regex=new [] {
                    "(?i)^"+Regex.Escape(Path.Combine(dir,"xray.exe"))+"$",
                    "(?i)^"+Regex.Escape(Path.Combine(dir,"sing-box.exe"))+"$",
                    "(?i)^"+Regex.Escape(Path.Combine(dir,"sitsike.exe"))+"$"
                }, action="route", outbound="direct" }
            };
            if (bypassLan) rules.Add(new {ip_is_private=true,action="route",outbound="direct"});
            rules.Add(new {action="sniff",sniffer=new[]{"http","tls","quic"},timeout="300ms"});
            rules.Add(new {port=Deployment.HttpsPort,domain=Deployment.Host,action="route",outbound="direct"});
            // SOCKS5 has no ICMP transport. Do not let pings suggest the relay was tested.
            rules.Add(new {network="icmp",action="reject"});
            var dnsRules = new List<object> { new {domain=Deployment.Host, action="route",server="control"} };
            if (smartMode) dnsRules.Add(new {domain_suffix=new [] {".cn",".xn--fiqs8s",".xn--fiqz9s"},action="route",server="control"});
            var cfg = new {
                log = new {level="info",timestamp=false},
                dns = new {
                    servers = new object[] {
                        new {type="https",tag="tunnel",server="1.1.1.1",tls=new {enabled=true,server_name="cloudflare-dns.com"},detour="through-xray"},
                        new {type="https",tag="control",server="223.5.5.5",tls=new {enabled=true,server_name="dns.alidns.com"}}
                    }, rules=dnsRules, final="tunnel", reverse_mapping=true
                },
                inbounds = new[] {
                    new { type="tun", tag="tun-in", interface_name=Adapter,
                          address=new[]{"172.29.254.1/30","fd83:7321:5109::1/126"},
                          mtu=1400, stack="mixed", auto_route=true, strict_route=true,
                          dns_mode="hijack", route_exclude_address=exceptions }
                },
                outbounds = new object[] {
                    new {type="socks",tag="through-xray",server="127.0.0.1",server_port=socksPort,version="5",inet4_bind_address="127.0.0.1"},
                    new {type="direct",tag="direct"}
                },
                route = new { auto_detect_interface=true, default_domain_resolver="control", rules=rules, final="through-xray" }
            };
            return new JavaScriptSerializer().Serialize(cfg);
        }

        private static bool HasAdapter(bool mustBeUp)
        {
            foreach(var item in NetworkInterface.GetAllNetworkInterfaces())
                if (String.Equals(item.Name, Adapter, StringComparison.OrdinalIgnoreCase) &&
                    (!mustBeUp || item.OperationalStatus==OperationalStatus.Up)) return true;
            return false;
        }

        private void Launch(string config)
        {
            if (!IsAdministrator)
                throw new InvalidOperationException("请退出 sitsike 后右键选择“以管理员身份运行”，或改用系统代理或本地代理。");
            if (HasAdapter(false))
                throw new InvalidOperationException("已有同名 TUN 网卡，请先关闭其他 sitsike 实例再试。");
            string dir=AppDomain.CurrentDomain.BaseDirectory;
            string exe=Path.Combine(dir,"sing-box.exe");
            if(!File.Exists(exe)) throw new InvalidOperationException("缺少 TUN 组件，请重新安装 sitsike。");
            using(var file=File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                using(var sha=SHA256.Create())
                    if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-","")!=ImageHash)
                        throw new InvalidOperationException("TUN 组件版本不匹配，请重新安装 sitsike。");
                lock(gate)
                {
                    if(disposed)throw new ObjectDisposedException("Tun");
                    if(service!=null)throw new InvalidOperationException("TUN 正在运行。");
                    job=Native.Create();
                    service=Native.StartBox(exe,config,job,false,delegate{ready=true;});
                }
            }
        }

        // The exact same console and pipe setup, but sing-box check cannot activate an adapter.
        internal static bool CheckConfig(string exe,string config)
        {
            using(var testJob=Native.Create())
            using(var process=Native.StartBox(exe,config,testJob,true,delegate{}))
                return process.WaitForExit(8000) && process.ExitCode==0;
        }

        internal async Task Start(int socksPort, string remoteAddress, bool bypassLan, bool smartMode=false)
        {
            string config=Config(socksPort,remoteAddress,bypassLan,smartMode);
            try
            {
                await Task.Run(delegate{Launch(config);}).ConfigureAwait(false);
                for(int attempt=0;attempt<100;attempt++)
                {
                    lock(gate) if(disposed || service==null || service.HasExited)break;
                    if(Running && HasAdapter(true))return;
                    await Task.Delay(150).ConfigureAwait(false);
                }
                throw new InvalidOperationException("无法启用 TUN 网卡，请检查管理员权限和其他 VPN 是否冲突，或改用系统代理。");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            Process p;
            SafeFileHandle owned;
            lock(gate)
            {
                if(disposed)return;
                disposed=true;
                p=service;service=null;
                owned=job;job=null;
            }
            try
            {
                // sing-box handles an interrupt by closing Wintun and its DNS settings.
                if (p!=null && !p.HasExited && Native.TryInterrupt(p)) p.WaitForExit(2400);
            }
            catch(InvalidOperationException) { }
            finally
            {
                if(owned!=null)owned.Dispose();
                if(p!=null)
                {
                    try
                    {
                        if(!p.WaitForExit(500)){p.Kill();p.WaitForExit(1200);}
                    }
                    catch(InvalidOperationException) { }
                    finally {p.Dispose();}
                }
            }
        }

        internal static class Native
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct JobLimits
            {
                public long ProcessTime,JobTime;
                public uint Flags;
                public UIntPtr MinMemory,MaxMemory;
                public uint Active;
                public UIntPtr Affinity;
                public uint Priority,Scheduling;
                public ulong ReadOps,WriteOps,OtherOps,ReadBytes,WriteBytes,OtherBytes;
                public UIntPtr ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
            private static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool SetInformationJobObject(SafeFileHandle job,int kind,ref JobLimits limits,int size);
            [DllImport("kernel32.dll",SetLastError=true)]
            internal static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
            internal static SafeFileHandle Create()
            {
                var handle=CreateJobObject(IntPtr.Zero,null);
                var limits=new JobLimits{Flags=0x2000}; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                if(handle.IsInvalid || !SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf(typeof(JobLimits))))
                {
                    handle.Dispose();
                    throw new InvalidOperationException("无法创建 TUN 进程退出保护。");
                }
                return handle;
            }

            // .NET Framework cannot combine a hidden, private console with redirected
            // streams in ProcessStartInfo. Only the two named pipe ends are inherited.
            [StructLayout(LayoutKind.Sequential)]
            private struct StartupInfoEx
            {
                public int Size;
                public IntPtr Reserved,Desktop,Title;
                public int X,Y,Width,Height,CharsX,CharsY,Fill,Flags;
                public short ShowWindow,ReservedCount;
                public IntPtr ReservedData,Input,Output,Error,Attributes;
            }
            [StructLayout(LayoutKind.Sequential)]
            private struct Child
            {
                public IntPtr ProcessHandle,ThreadHandle;
                public int ProcessId,ThreadId;
            }
            [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
            private static extern bool CreateProcessW(string file,StringBuilder command,IntPtr processAttributes,
                IntPtr threadAttributes,bool inherit,uint flags,IntPtr environment,string directory,
                ref StartupInfoEx startup,out Child child);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,uint flags,ref UIntPtr size);
            [DllImport("kernel32.dll",SetLastError=true)]
            private static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,UIntPtr which,
                IntPtr value,UIntPtr size,IntPtr previous,IntPtr result);
            [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
            [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);

            private static Process LaunchConsole(string exe,bool check,IntPtr input,IntPtr output)
            {
                var options=new StartupInfoEx {
                    Size=Marshal.SizeOf(typeof(StartupInfoEx)),Flags=0x101,ShowWindow=0,
                    Input=input,Output=output,Error=output
                };
                UIntPtr cb=UIntPtr.Zero;
                InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref cb);
                if(cb==UIntPtr.Zero)throw new System.ComponentModel.Win32Exception();
                options.Attributes=Marshal.AllocHGlobal(checked((int)cb.ToUInt64()));
                var ends=Marshal.AllocHGlobal(IntPtr.Size*2);
                bool initialized=false;
                try
                {
                    Marshal.WriteIntPtr(ends,0,input);
                    Marshal.WriteIntPtr(ends,IntPtr.Size,output);
                    initialized=InitializeProcThreadAttributeList(options.Attributes,1,0,ref cb);
                    if(!initialized || !UpdateProcThreadAttribute(options.Attributes,0,(UIntPtr)0x20002,
                        ends,(UIntPtr)(IntPtr.Size*2),IntPtr.Zero,IntPtr.Zero))
                        throw new System.ComponentModel.Win32Exception();
                    Child child;
                    var cmd=new StringBuilder("\""+exe+"\" "+(check?"check":"run")+" --disable-color -c stdin");
                    const uint PrivateConsole=0x10, ExtendedInfo=0x80000;
                    if(!CreateProcessW(exe,cmd,IntPtr.Zero,IntPtr.Zero,true,PrivateConsole|ExtendedInfo,
                        IntPtr.Zero,Path.GetDirectoryName(exe),ref options,out child))
                        throw new System.ComponentModel.Win32Exception();
                    try{return Process.GetProcessById(child.ProcessId);}
                    finally {CloseHandle(child.ThreadHandle);CloseHandle(child.ProcessHandle);}
                }
                finally
                {
                    if(initialized)DeleteProcThreadAttributeList(options.Attributes);
                    Marshal.FreeHGlobal(ends);
                    Marshal.FreeHGlobal(options.Attributes);
                }
            }

            internal static Process StartBox(string exe,string config,SafeFileHandle job,bool check,Action started)
            {
                using(var input=new AnonymousPipeServerStream(PipeDirection.Out,HandleInheritability.Inheritable))
                {
                    var output=new AnonymousPipeServerStream(PipeDirection.In,HandleInheritability.Inheritable);
                    Process p=null;
                    try
                    {
                        p=LaunchConsole(exe,check,input.ClientSafePipeHandle.DangerousGetHandle(),
                            output.ClientSafePipeHandle.DangerousGetHandle());
                        input.DisposeLocalCopyOfClientHandle();
                        output.DisposeLocalCopyOfClientHandle();
                        if(!AssignProcessToJobObject(job,p.Handle))
                            throw new InvalidOperationException("无法设置 TUN 进程退出保护，未启动虚拟网卡。");
                        // Drain the combined stream without recording any DNS or connection details.
                        Task.Run(delegate{
                            try
                            {
                                using(var reader=new StreamReader(output,Encoding.UTF8))
                                {
                                    string line;
                                    while((line=reader.ReadLine())!=null)
                                        if(line.Contains("sing-box started ("))started();
                                }
                            }
                            catch(IOException){}
                            catch(ObjectDisposedException){}
                        });
                        var data=Encoding.UTF8.GetBytes(config);
                        input.Write(data,0,data.Length);
                        return p;
                    }
                    catch
                    {
                        output.Dispose();
                        if(p!=null)
                        {
                            try{if(!p.HasExited)p.Kill();}
                            catch(InvalidOperationException){}
                            finally{p.Dispose();}
                        }
                        throw;
                    }
                }
            }

            [DllImport("kernel32.dll")] private static extern bool AttachConsole(int process);
            [DllImport("kernel32.dll")] private static extern uint GetConsoleProcessList([Out] int[] processes,uint count);
            [DllImport("kernel32.dll")] private static extern bool SetConsoleCtrlHandler(IntPtr handler,bool add);
            [DllImport("kernel32.dll")] private static extern bool GenerateConsoleCtrlEvent(uint signal,uint group);
            [DllImport("kernel32.dll")] private static extern bool FreeConsole();

            internal static bool TryInterrupt(Process child)
            {
                // Only attach to this child. No signal is sent to shared consoles.
                if(!AttachConsole(child.Id))return false;
                try
                {
                    var ids=new int[4];
                    int self;
                    using(var me=Process.GetCurrentProcess())self=me.Id;
                    if(GetConsoleProcessList(ids,(uint)ids.Length)!=2 || child.HasExited ||
                        !((ids[0]==self && ids[1]==child.Id)||(ids[1]==self && ids[0]==child.Id)))return false;
                    if(!SetConsoleCtrlHandler(IntPtr.Zero,true))return false;
                    return GenerateConsoleCtrlEvent(0,0);
                }
                finally {FreeConsole();}
            }
        }
    }
}
