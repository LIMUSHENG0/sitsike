"""Compile the production lease code against an in-memory WinINET substitute.
Does not link the Windows proxy reader or writer. Each run uses fresh test files.
"""
from pathlib import Path
import os,subprocess,tempfile
here=Path(__file__).resolve().parent
before=(here.parent/'src/SystemProxy.cs').read_text(encoding='utf-8-sig').split("private static class WinInet\n")
assert len(before)==2
code=before[0]+r'''
    static class WinInet {
        public static Settings State;
        public static bool FailOnce;
        public static int Writes;
        internal static void EnsurePerUser(){}
        internal static Settings Read(){return State;}
        internal static void Write(Settings target){
            Writes++;
            if(FailOnce) {
                FailOnce=false;
                State=new Settings{Flags=target.Flags,Server=target.Server,Bypass=State.Bypass,Pac=State.Pac};
                throw new InvalidOperationException("simulated partial write");
            }
            State=target;
        }
    }
    static void Require(bool ok,string detail){
        if(!ok)throw new Exception(detail);
        Console.WriteLine("PASS "+detail);
    }
    static void Denied(SystemProxy p) {
        try{p.Enable(44444);throw new Exception("Expected guard");}
        catch(InvalidOperationException){}
    }
    static void Main(){
        string dir=Environment.CurrentDirectory;
        Settings other=new Settings{Flags=3,Server="127.0.0.1:20808",Bypass="*.internal",Pac=""};
        Settings start=new Settings{Flags=9,Server="",Bypass="",Pac=""};
        var p=new SystemProxy(dir);
        WinInet.State=other;Denied(p);p.Restore();
        Require(p.HasExistingProxy() && WinInet.Writes==0 && WinInet.State.Same(other),"other proxy left intact");
        WinInet.State=new Settings{Flags=5,Server="",Bypass="",Pac="https://example.invalid/test.pac"};
        Denied(p);Require(p.HasExistingProxy()&&WinInet.Writes==0,"PAC untouched");
        WinInet.State=start;
        p.Enable(44444);
        Require(p.IsOurs() && WinInet.State.Bypass.Contains("192.168.*") && WinInet.State.Server.Contains("https=127.0.0.1:44444"),"apply with LAN exceptions");
        p.Restore();Require(WinInet.State.Same(start)&& !File.Exists(p.journal),"restore before disconnect");
        p.Enable(44444,false);
        Require(WinInet.State.Bypass=="","LAN bypass disabled");
        new SystemProxy(dir).Restore();Require(WinInet.State.Same(start),"next launch recovers abandoned lease");
        p.Enable(44444);WinInet.State=other;int count=WinInet.Writes;
        p.Restore();Require(!File.Exists(p.journal)&&WinInet.State.Same(other)&&count==WinInet.Writes,"preserve external changes");
        WinInet.State=start;WinInet.FailOnce=true;
        Denied(p);Require(WinInet.State.Same(start)&& !File.Exists(p.journal),"recover partial write");
        WinInet.State=new Settings{Flags=1,Server="",Bypass="*.work.example;localhost",Pac=""};
        p.Enable(44444);Require(WinInet.State.Bypass=="*.work.example;localhost","preserve existing bypass list");
        p.Restore();
        var stale=new Settings{Flags=1,Server="",Bypass="*;*.work.example;localhost",Pac=""};
        WinInet.State=stale;
        p.Enable(44444,true,true);
        Require(!WinInet.State.Bypass.Contains("example") && !WinInet.State.Bypass.StartsWith("*;") &&
                WinInet.State.Bypass.Contains("192.168.*"),"global ignores old exceptions, retains LAN");
        p.Restore();Require(WinInet.State.Same(stale),"global restores original exclusions");
        p.Enable(44444,false,true);
        Require(WinInet.State.Bypass=="","strict global with LAN disabled");
        new SystemProxy(dir).Restore();
        Require(WinInet.State.Same(stale),"global recovery after restart");
    }
  }
}
'''
assert 'DllImport' not in code and 'InternetSetOption' not in code and 'Registry.' not in code
with tempfile.TemporaryDirectory(prefix='mock-proxy-',dir=here) as tmp:
    path=Path(tmp)
    (path/'Mock.cs').write_text(code,encoding='utf-8-sig')
    compiler=Path(os.environ['WINDIR'])/'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    subprocess.run([str(compiler),'/nologo','/target:exe','/platform:x64','/r:System.Security.dll','Mock.cs'],cwd=path,check=True)
    subprocess.run([str(path/'Mock.exe')],cwd=path,check=True)
