using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using System.Linq;
using System.Threading;

// Windows service entry point runs only from an administrator-owned installation.
// The audio program and its UI must run in the selected user's interactive session.
sealed class Startup : ServiceBase {
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
    // Portable builds must not replace an installed copy's login registration.
    static readonly string ValueName=LoginName();
    static string LoginName(){
        if(!File.Exists(Path.Combine(Path.GetDirectoryName(Self),"portable.flag")))return "StudioMute.Login";
        using(var h=System.Security.Cryptography.SHA256.Create()){
            var key=h.ComputeHash(Encoding.UTF8.GetBytes(Self.ToUpperInvariant()));
            return "StudioMute.P."+BitConverter.ToString(key,0,6).Replace("-","");
        }
    }
    static string Sid {get{return WindowsIdentity.GetCurrent().User.Value;}}
    static string NameFor(string sid){return ValueName+"."+sid;}
    static string Self {get{return typeof(Startup).Assembly.Location;}}
    static string Core {get{return Path.Combine(Path.GetDirectoryName(Self),"studiomute-core.exe");}}
    static string Quote(string s){return "\""+s+"\"";}
    static string Pack(string path){return Convert.ToBase64String(Encoding.Unicode.GetBytes(path));}
    static dynamic Tasks(){
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));
        service.Connect();
        return service;
    }
    static dynamic Existing(dynamic folder,string name){
        try{return folder.GetTask(name);}
        catch(FileNotFoundException){return null;}
        catch(COMException e){if(e.ErrorCode==unchecked((int)0x80070002))return null;throw;}
    }
    static string ReadRun(){return Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,ValueName,null) as string;}
    static string ServicePath(string sid){
        return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\"+NameFor(sid),"ImagePath",null) as string;
    }
    static int State(){
        string r=ReadRun(), s=ServicePath(Sid);
        dynamic t=Existing(Tasks().GetFolder("\\"),NameFor(Sid));
        int n=0;
        if(r!=null){n|=1;if(r.EndsWith(" setup"))n|=8;}
        if(t!=null){n|=2;if(((string)t.Definition.Actions.Item(1).Arguments).EndsWith(" setup"))n|=8;}
        if(s!=null){n|=4;if(s.EndsWith(" setup"))n|=8;}
        return n;
    }
    static void SetTask(string role){
        dynamic scheduler=Tasks(), def=scheduler.NewTask(0);
        def.RegistrationInfo.Description="StudioMute login launcher";
        def.Principal.UserId=Sid;def.Principal.LogonType=3;def.Principal.RunLevel=0;
        def.Settings.DisallowStartIfOnBatteries=false;def.Settings.StopIfGoingOnBatteries=false;
        def.Settings.ExecutionTimeLimit="PT0S";def.Settings.StartWhenAvailable=true;
        dynamic trigger=def.Triggers.Create(9);trigger.UserId=Sid;
        dynamic a=def.Actions.Create(0);a.Path=Self;a.Arguments="launch "+role;
        a.WorkingDirectory=Path.GetDirectoryName(Self);
        scheduler.GetFolder("\\").RegisterTaskDefinition(NameFor(Sid),def,6,Sid,null,3,null);
    }
    static void ChangeService(bool add,string role) {
        var p=new ProcessStartInfo(Self,(add?"install ":"remove ")+Sid+" "+role){UseShellExecute=true,Verb="runas"};
        using(var process=Process.Start(p)){process.WaitForExit();if(process.ExitCode!=0)throw new Exception("service");}
    }
    static int Apply(string mode,string role){
        int target=Array.IndexOf(new[]{"none","registry","task","-","service"},mode);
        if(target<0||target==3)return 32;
        int current=State();
        if(target!=0&&!File.Exists(Core))return 33;
        if(target==1 && (Quote(Self)+" launch "+role).Length>259)return 34;
        string oldRun=ReadRun(),oldService=ServicePath(Sid),name=NameFor(Sid);
        dynamic folder=Tasks().GetFolder("\\");
        string oldTask=(current&2)!=0?(string)folder.GetTask(name).Xml:null;
        bool touchedService=false, touchedRun=false, touchedTask=false;
        try{
            if(target==4){ChangeService(true,role);touchedService=true;}
            if(target==1 || oldRun!=null){
                using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
                    if(target==1)k.SetValue(ValueName,Quote(Self)+" launch "+role);
                    else k.DeleteValue(ValueName,false);
                }
                touchedRun=true;
            }
            if(target==2){SetTask(role);touchedTask=true;}
            else if(oldTask!=null){folder.DeleteTask(name,0);touchedTask=true;}
            if(target!=4 && oldService!=null){ChangeService(false,role);touchedService=true;}
            if(State()!=(target|(target!=0 && role=="setup"?8:0)))throw new Exception("startup verification failed");
            return 0;
        }catch{
            if(touchedRun)using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
                if(oldRun==null)k.DeleteValue(ValueName,false);else k.SetValue(ValueName,oldRun);
            }
            if(touchedTask){
                if(oldTask==null)folder.DeleteTask(name,0);
                else folder.RegisterTask(name,oldTask,6,Sid,null,3,null);
            }
            if(touchedService)ChangeService(oldService!=null,oldService!=null && oldService.EndsWith(" setup")?"setup":"serve");
            throw;
        }
    }
    static void Sc(string args){
        using(var p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"sc.exe"),args){
            CreateNoWindow=true,UseShellExecute=false})){
            p.WaitForExit();if(p.ExitCode!=0)throw new Exception("SC "+p.ExitCode);
        }
    }
    static void StopService(string name){
        using(var sc=new ServiceController(name)){
            if(sc.Status==ServiceControllerStatus.Stopped)return;
            if(sc.Status!=ServiceControllerStatus.StopPending)sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped,TimeSpan.FromSeconds(12));
        }
    }
    static void StartService(string name){
        using(var sc=new ServiceController(name)){
            sc.Start();
            sc.WaitForStatus(ServiceControllerStatus.Running,TimeSpan.FromSeconds(12));
        }
    }
    static void DeleteCopy(string path){
        for(int i=0;;i++){
            try{File.Delete(path);return;}
            catch(IOException){if(i==19)throw;}
            catch(UnauthorizedAccessException){if(i==19)throw;}
            Thread.Sleep(150);
        }
    }
    static void SetImage(string name,string image,bool create){
        Sc((create?"create ":"config ")+name+" start= auto binPath= "+Quote(image.Replace("\"","\\\"")));
    }
    static void Admin(bool add,string sid,string role){
        if(new SecurityIdentifier(sid).Value!=sid || sid!=Sid)throw new UnauthorizedAccessException();
        string name=NameFor(sid),old=ServicePath(sid);
        string dir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),name);
        string path=Path.Combine(dir,"StudioMute.Startup.exe");
        if(old!=null&&!old.StartsWith(Quote(path)+" service "+sid+" ",StringComparison.OrdinalIgnoreCase))throw new Exception("foreign service");
        if(Directory.Exists(dir)&&(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)throw new IOException("unexpected service directory");
        if(!add){
            if(old==null)return;
            StopService(name);
            Sc("delete "+name);
            DeleteCopy(path);
            if(Directory.Exists(dir)&&Directory.GetFileSystemEntries(dir).Length==0)Directory.Delete(dir);
            return;
        }
        string line=Quote(path)+" service "+sid+" "+Pack(Core)+" "+role;
        if(old==null && Directory.Exists(dir))throw new IOException("existing service directory");
        bool copied=false,created=false,stopped=false;
        try{
            if(old==null){
                Directory.CreateDirectory(dir);
                File.Copy(Self,path,false);
                copied=true;
            }else{
                StopService(name);
                stopped=true;
            }
            SetImage(name,line,old==null);
            created=old==null;
            StartService(name);
        }catch{
            if(created){StopService(name);Sc("delete "+name);}
            if(stopped){StopService(name);SetImage(name,old,false);StartService(name);}
            if(copied)DeleteCopy(path);
            if(old==null&&Directory.Exists(dir)&&Directory.GetFileSystemEntries(dir).Length==0)Directory.Delete(dir);
            throw;
        }
    }
    readonly string owner,exe,operation;
    Startup(string sid,string path,string role){
        // The SCM copy lives in a folder named after the service and has no portable.flag.
        ServiceName=Path.GetFileName(Path.GetDirectoryName(Self));CanHandleSessionChangeEvent=true;owner=sid;exe=path;operation=role;
    }
    [DllImport("wtsapi32.dll")]static extern bool WTSQueryUserToken(int session,out IntPtr token);
    [DllImport("userenv.dll")]static extern bool CreateEnvironmentBlock(out IntPtr env,IntPtr token,bool inherit);
    [DllImport("userenv.dll")]static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("kernel32.dll")]static extern bool CloseHandle(IntPtr h);
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct SI{
        public int cb;public string reserved,desktop,title;
        public int x,y,w,h,cx,cy,fill,flags;public short show,count;
        public IntPtr bytes,input,output,error;
    }
    [StructLayout(LayoutKind.Sequential)]struct PI{public IntPtr process,thread;public int pid,tid;}
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateProcessAsUser(IntPtr token,string app,StringBuilder cmd,IntPtr pa,IntPtr ta,bool inherit,uint flags,IntPtr env,string cwd,ref SI si,out PI pi);
    protected override void OnSessionChange(SessionChangeDescription change){
        if(change.Reason!=SessionChangeReason.SessionLogon)return;
        IntPtr token,env;
        if(!WTSQueryUserToken(change.SessionId,out token))return;
        try{
            using(var identity=new WindowsIdentity(token))if(identity.User.Value!=owner)return;
            if(!CreateEnvironmentBlock(out env,token,false))return;
            try {
                var si=new SI{cb=Marshal.SizeOf(typeof(SI)),desktop=@"winsta0\default"};PI pi;
                if(CreateProcessAsUser(token,exe,new StringBuilder(Quote(exe)+" "+operation),IntPtr.Zero,IntPtr.Zero,false,0x08000400,env,Path.GetDirectoryName(exe),ref si,out pi)){
                    CloseHandle(pi.process);CloseHandle(pi.thread);
                }else EventLog.WriteEntry("StudioMute launch failed: "+Marshal.GetLastWin32Error(),EventLogEntryType.Error);
            }finally{DestroyEnvironmentBlock(env);}
        }finally{CloseHandle(token);}
    }
    static int Main(string[] a){
        try{
            if(a.Length==1&&a[0]=="get")return State();
            if(a.Length<2)return 32;
            string role=a.Last();if(role!="serve"&&role!="setup")return 32;
            if(a.Length==2&&a[0]=="launch"){
                using(var p=Process.Start(new ProcessStartInfo(Core,role){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Core)})){}
                return 0;
            }
            if(a.Length==3&&a[0]=="set")return Apply(a[1],role);
            if(a.Length==3&&(a[0]=="install"||a[0]=="remove")){Admin(a[0]=="install",a[1],role);return 0;}
            if(a.Length==4&&a[0]=="service"){Run(new Startup(a[1],Encoding.Unicode.GetString(Convert.FromBase64String(a[2])),role));return 0;}
            return 32;
        }catch(Exception e){Console.Error.WriteLine(e.Message);return 40;}
    }
}

