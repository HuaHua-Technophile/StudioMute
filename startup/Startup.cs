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
    // Exit status for "get": registry/task/service = 1/2/4, setup role = 8.
    // Keep the method and role available for repair even if Windows disabled it.
    const int Inactive=16;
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
    static bool Belongs(string command,string prefix){
        return String.Equals(command,prefix+" serve",StringComparison.OrdinalIgnoreCase)
            || String.Equals(command,prefix+" setup",StringComparison.OrdinalIgnoreCase);
    }
    static string ReadRun(){
        object raw=Registry.GetValue(@"HKEY_CURRENT_USER\"+RunKey,ValueName,null);
        if(raw!=null&&!Belongs(raw as string,Quote(Self)+" launch"))
            throw new InvalidOperationException("Another program owns the StudioMute login name.");
        return raw as string;
    }
    static string ServiceDirectory(string sid){
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),NameFor(sid));
    }
    static string ServicePrefix(string sid){
        return Quote(Path.Combine(ServiceDirectory(sid),"StudioMute.Startup.exe"))+" service "+sid+" "+Pack(Core);
    }
    static string ServicePath(string sid){
        object raw=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\"+NameFor(sid),"ImagePath",null);
        if(raw!=null){
            // The service command contains a Base64-encoded path. Comparing the
            // encoded text case-insensitively could accept a different account path.
            var command=raw as string;
            var prefix=Quote(Path.Combine(ServiceDirectory(sid),"StudioMute.Startup.exe"))+" service "+sid+" ";
            if(command==null || !command.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected StudioMute service registration.");
            var fields=command.Substring(prefix.Length).Split(' ');
            if(fields.Length!=2 || (fields[1]!="serve" && fields[1]!="setup") ||
                !String.Equals(Encoding.Unicode.GetString(Convert.FromBase64String(fields[0])),Core,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected StudioMute service registration.");
        }
        return raw as string;
    }
    static string ValidateTask(dynamic t){
        if(t.Definition.Actions.Count!=1)throw new InvalidOperationException("Unexpected number of task actions.");
        dynamic a=t.Definition.Actions.Item(1);
        if(a.Type!=0||!String.Equals((string)a.Path,Self,StringComparison.OrdinalIgnoreCase)
                ||!Belongs((string)a.Arguments,"launch"))
            throw new InvalidOperationException("Another program owns the StudioMute task name.");
        return (string)a.Arguments;
    }
    static bool IsLoginAccount(string user){
        if(String.IsNullOrWhiteSpace(user))return false;
        if(user.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase))
            return String.Equals(user,Sid,StringComparison.OrdinalIgnoreCase);
        try{
            return ((SecurityIdentifier)new NTAccount(user).Translate(typeof(SecurityIdentifier))).Value==Sid;
        }catch(ArgumentException){return false;}
        catch(IdentityNotMappedException){return false;}
        catch(SystemException){return false;} // e.g. domain controller unavailable
    }
    static bool EnabledLogonTask(dynamic task){
        if(!task.Enabled)return false;
        dynamic definition=task.Definition;
        if(definition.Principal.LogonType!=3)return false;
        // A registered task can still skip login on battery or after expiry.
        // Our launcher never requests extra conditions or a validity window.
        dynamic conditions=definition.Settings;
        if(conditions.DisallowStartIfOnBatteries || conditions.StopIfGoingOnBatteries ||
                conditions.RunOnlyIfIdle || conditions.RunOnlyIfNetworkAvailable)return false;
        dynamic triggers=definition.Triggers;
        if(triggers.Count!=1)return false;
        dynamic trigger=triggers.Item(1);
        return trigger.Type==9 && trigger.Enabled && IsLoginAccount((string)trigger.UserId)
            && String.IsNullOrEmpty((string)trigger.StartBoundary)
            && String.IsNullOrEmpty((string)trigger.EndBoundary);
    }
    static bool AutomaticService(string sid){
        object start=Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\"+NameFor(sid),"Start",null);
        return start is int && (int)start==2 &&
            File.Exists(Path.Combine(ServiceDirectory(sid),"StudioMute.Startup.exe"));
    }
    static int State(bool checkEnabled){
        string r=ReadRun(), s=ServicePath(Sid);
        dynamic t=Existing(Tasks().GetFolder("\\"),NameFor(Sid));
        int n=0;
        if(r!=null){n|=1;if(r.EndsWith(" setup"))n|=8;}
        if(t!=null){
            n|=2;
            if(((string)ValidateTask(t)).EndsWith(" setup"))n|=8;
            // A trigger can be repaired. A different principal may own the
            // task, so never overwrite or remove it, even during uninstall.
            if(!IsLoginAccount((string)t.Definition.Principal.UserId)){
                if(!checkEnabled)throw new InvalidOperationException("Unexpected StudioMute task account.");
                n|=Inactive;
            }else if(checkEnabled && !EnabledLogonTask(t))n|=Inactive;
        }
        if(s!=null){
            n|=4;
            if(s.EndsWith(" setup"))n|=8;
            if(checkEnabled && !AutomaticService(Sid))n|=Inactive;
        }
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
        // Ownership checks still apply. A disabled registration may be
        // removed or explicitly repaired by the current user.
        int current=State(false);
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
            if(State(true)!=(target|(target!=0 && role=="setup"?8:0)))throw new Exception("startup verification failed");
            return 0;
        }catch(Exception failure){
            // Restore each changed registration independently. Failed task restoration
            // must not prevent removal of a newly installed service.
            var errors=new System.Collections.Generic.List<Exception>{failure};
            if(touchedService)try{ChangeService(oldService!=null,oldService!=null && oldService.EndsWith(" setup")?"setup":"serve");}
            catch(Exception e){errors.Add(e);}
            if(touchedRun)try{
                using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
                    if(oldRun==null)k.DeleteValue(ValueName,false);else k.SetValue(ValueName,oldRun);
                }
            }catch(Exception e){errors.Add(e);}
            if(touchedTask)try{
                if(oldTask==null)folder.DeleteTask(name,0);
                else folder.RegisterTask(name,oldTask,6,Sid,null,3,null);
            }catch(Exception e){errors.Add(e);}
            if(errors.Count>1)throw new AggregateException("Startup rollback incomplete.",errors);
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
    static bool WasRunning(string name){
        using(var sc=new ServiceController(name)){
            switch(sc.Status){
                case ServiceControllerStatus.Running:return true;
                case ServiceControllerStatus.Stopped:return false;
                default:throw new InvalidOperationException("Service state is changing. Retry later.");
            }
        }
    }
    static void CheckServiceDirectory(string dir,string path){
        if(Directory.Exists(dir) && Directory.GetFileSystemEntries(dir).Any(p=>
            !String.Equals(p,path,StringComparison.OrdinalIgnoreCase) || !File.Exists(p)))
            throw new IOException("Unexpected service directory contents.");
    }
    static void RemoveRegistered(string name,string dir,string path,bool running){
        // Keep SCM ownership until the image and its dedicated directory are gone.
        // A locked image must remain retryable, including during install rollback.
        bool hadDir=Directory.Exists(dir);
        CheckServiceDirectory(dir,path);
        byte[] previous=File.Exists(path)?File.ReadAllBytes(path):null;
        bool removedImage=false,removedDir=false;
        StopService(name);
        try{
            if(previous!=null){DeleteCopy(path);removedImage=true;}
            if(hadDir){Directory.Delete(dir);removedDir=true;}
            Sc("delete "+name);
        }catch{
            if(removedDir){
                if(Directory.Exists(dir))throw new IOException("Service directory replaced.");
                Directory.CreateDirectory(dir);
            }
            if(hadDir && (File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Unexpected service directory.");
            if(removedImage)WriteHelper(path,previous);
            if(running)StartService(name);
            throw;
        }
    }
    static void Admin(bool add,string sid,string role){
        if(new SecurityIdentifier(sid).Value!=sid || sid!=Sid ||
                !new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new UnauthorizedAccessException();
        string name=NameFor(sid),old=ServicePath(sid),dir=ServiceDirectory(sid);
        string path=Path.Combine(dir,"StudioMute.Startup.exe");
        if(Directory.Exists(dir)&&(File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Unexpected service directory.");
        if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Unexpected service image.");
        if(!add){
            if(old==null)return;
            RemoveRegistered(name,dir,path,WasRunning(name));
            return;
        }
        string line=ServicePrefix(sid)+" "+role;
        if(old==null && Directory.Exists(dir))throw new IOException("Existing service directory.");
        CheckServiceDirectory(dir,path);
        bool created=false,stopped=false,replace=false,running=old!=null && WasRunning(name);
        byte[] previous=null;
        try{
            // Only the SCM helper is installed into Program Files. Never point
            // the service image at the mutable per-user or portable directory.
            byte[] image=File.ReadAllBytes(Self);
            if(old==null){
                Directory.CreateDirectory(dir);
            }else{
                StopService(name);
                stopped=true;
                if(File.Exists(path))previous=File.ReadAllBytes(path);
            }
            if(previous==null||!image.SequenceEqual(previous)){
                if(previous!=null)DeleteCopy(path);
                replace=true;
                WriteHelper(path,image);
            }
            SetImage(name,line,old==null);
            created=old==null;
            StartService(name);
        }catch{
            if(created){RemoveRegistered(name,dir,path,false);throw;}
            if(replace){
                DeleteCopy(path);
                if(previous!=null)WriteHelper(path,previous);
            }
            if(stopped){SetImage(name,old,false);if(running)StartService(name);}
            if(old==null&&Directory.Exists(dir)&&Directory.GetFileSystemEntries(dir).Length==0)Directory.Delete(dir);
            throw;
        }
    }
    static void WriteHelper(string path,byte[] contents){
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            stream.Write(contents,0,contents.Length);
            stream.Flush(true);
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
            if(a.Length==1&&a[0]=="get")return State(true);
            if(a.Length<2)return 32;
            // Explicit, idempotent tray launch. This action never modifies login registration.
            if(a.Length==2 && a[0]=="launch" && a[1]=="ensure"){
                var info=new ProcessStartInfo(Core,"ensure"){
                    UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Core)
                };
                using(var p=Process.Start(info)){
                    return p.WaitForExit(20000) && p.ExitCode==0 ? 0 : 40;
                }
            }
            string role=a.Last();if(role!="serve"&&role!="setup")return 32;
            if(a.Length==2&&a[0]=="launch"){
                using(var p=Process.Start(new ProcessStartInfo(Core,role){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Path.GetDirectoryName(Core)})){}
                return 0;
            }
            if(a.Length==3&&a[0]=="set"){
                // HKCU, Task Scheduler and SCM entries are shared by all of this
                // user's sessions, including an SSH or remote desktop session.
                using(var gate=new Mutex(false,@"Global\"+NameFor(Sid)+".Apply")){
                    try{if(!gate.WaitOne(0))return 36;}
                    catch(AbandonedMutexException){}
                    try{return Apply(a[1],role);}finally{gate.ReleaseMutex();}
                }
            }
            if(a.Length==3&&(a[0]=="install"||a[0]=="remove")){Admin(a[0]=="install",a[1],role);return 0;}
            if(a.Length==4&&a[0]=="service"){Run(new Startup(a[1],Encoding.Unicode.GetString(Convert.FromBase64String(a[2])),role));return 0;}
            return 32;
        }catch(Exception e){Console.Error.WriteLine(e.GetType().Name);return 40;}
    }
}
