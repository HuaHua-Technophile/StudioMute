using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace StudioMute;

sealed partial class SettingsWindow
{
    // Local\ is per Windows session. Portable directories have separate profiles.
    // An owned mutex, unlike a mere named handle, is recoverable after a crash.
    const string ActivationMessage = "StudioMute.ActivateSettings.v1";
    static readonly string OwnerKey = @"Local\StudioMute.Settings." + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Identity())));
    static string Identity(){
        using var user=WindowsIdentity.GetCurrent();
        var directory=File.Exists(Path.Combine(AppContext.BaseDirectory,"portable.flag"))
            ? Path.GetFullPath(AppContext.BaseDirectory).ToUpperInvariant() : "installed";
        return user.User!.Value+"|"+directory;
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint GetPropW(nint hwnd,string name);
    delegate bool EnumProc(nint window,nint context);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc visit,nint context);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint hwnd,uint msg,nint w,nint l);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint hwnd,int command);
    static readonly uint ActivateMessage=RegisterWindowMessageW(ActivationMessage);
    internal static Mutex? ClaimEditor(bool feedback){
        if(ActivateMessage==0)throw new InvalidOperationException("Window activation unavailable.");
        var gate=new Mutex(false,OwnerKey);
        var timer=Stopwatch.StartNew();
        bool sent=false;
        do{
            try{
                if(gate.WaitOne(0))return gate;
            }catch(AbandonedMutexException){return gate;}
            // The owner may still be building the first window. Do not create
            // another one on timeout, even when a modal dialog or a slow disk
            // delays startup.
            EnumWindows((hwnd,_)=>{
                if(GetPropW(hwnd,OwnerKey)==0)return true;
                sent=PostMessageW(hwnd,ActivateMessage,feedback?1:0,0);
                if(sent)SetForegroundWindow(hwnd);
                return !sent;
            },0);
            if(sent)break;
            Thread.Sleep(50);
        }while(timer.ElapsedMilliseconds<12000);
        if(!sent)App.TraceEvent("activation","owner busy");
        gate.Dispose();
        return null;
    }

    Subclass? activationProc;
    internal void PublishEditor(Mutex gate){
        var hwnd=WinRT.Interop.WindowNative.GetWindowHandle(this);
        activationProc=(window,message,w,l,id,data)=>{
            if(message!=ActivateMessage)return DefSubclassProc(window,message,w,l);
            // Do not manipulate XAML from inside the native window procedure.
            DispatcherQueue.TryEnqueue(()=>{
                if(closing)return;
                try{
                    if(WindowMinimized(hwnd))ShowWindow(hwnd,9); // SW_RESTORE
                    Activate();
                    SetForegroundWindow(hwnd);
                    if(w==1&&!confirming&&page!=Logs)Go(Logs);
                }catch(Exception ex){App.Log(ex,"activation");}
            });
            return 0;
        };
        if(!SetWindowSubclass(hwnd,activationProc,2,0)||!SetPropW(hwnd,OwnerKey,1))
            throw new InvalidOperationException("Cannot expose the settings window.");
        // The tray verifies the process image and user before taking this fast path.
        SetPropW(hwnd,ActivationMessage,(nint)ActivateMessage);
        Closed+=(_,_)=>{
            RemovePropW(hwnd,ActivationMessage);
            RemovePropW(hwnd,OwnerKey);
            RemoveWindowSubclass(hwnd,activationProc,2);
            gate.ReleaseMutex();
            gate.Dispose();
        };
    }
}
