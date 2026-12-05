using System.Runtime.InteropServices;
using System.Windows.Threading;
namespace SparkSay;

// A dedicated dictation key: only the selected right Ctrl is reserved. Other
// keyboard input is passed through immediately, not stored or inspected.
internal sealed class DedicatedCtrlKey : IDisposable
{
    private const int RightCtrl = 0xA3;
    private readonly Dispatcher dispatcher;
    private readonly Action<bool> edge;
    private readonly KeyboardProc callback;
    private nint hook;
    private bool down, armed, disposed;
    internal DedicatedCtrlKey(Dispatcher dispatcher, Action<bool> edge)
    {
        this.dispatcher=dispatcher; this.edge=edge; callback=OnKey;
        armed=(GetAsyncKeyState(RightCtrl)&0x8000)==0;
        hook=SetWindowsHookEx(13,callback,GetModuleHandle(null),0);
        if(hook==0)throw new InvalidOperationException("Cannot reserve Right Ctrl");
    }
    private nint OnKey(int code,nint message,nint data)
    {
        if(code<0||disposed||Marshal.ReadInt32(data)!=RightCtrl)return CallNextHookEx(hook,code,message,data);
        // Ignore injected events, including SparkSay's own standard text input.
        if((Marshal.ReadInt32(data,8)&0x10)!=0)return CallNextHookEx(hook,code,message,data);
        bool press=message==0x100||message==0x104;
        bool release=message==0x101||message==0x105;
        if(!armed)
        {
            if(release)armed=true;
            return CallNextHookEx(hook,code,message,data);
        }
        if(!press&&!release)return CallNextHookEx(hook,code,message,data);
        if(press&&!down){down=true;dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(!disposed)edge(true);}));}
        if(release&&down){down=false;dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(!disposed)edge(false);}));}
        return 1;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        if(hook!=0){UnhookWindowsHookEx(hook);hook=0;}
    }
    private delegate nint KeyboardProc(int code,nint message,nint data);
    [DllImport("user32.dll",SetLastError=true)] private static extern nint SetWindowsHookEx(int id,KeyboardProc callback,nint module,uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook,int code,nint message,nint data);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}