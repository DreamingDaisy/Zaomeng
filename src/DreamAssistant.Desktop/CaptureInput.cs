using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using DreamAssistant.Core;

namespace DreamAssistant.Desktop;

// Foreground capture controls and optional, time-bounded horizontal steps.
internal sealed class CaptureInput : IDisposable
{
    public enum ActionKey : ushort { Pet=0x55, Ordinary=0x57, WithItem=0x53, Jump=0x4B, Attack=0x4A }
    private const int Hotkey = 0x5141;
    private readonly HwndSource source;
    private readonly Action toggle;
    public bool Registered { get; }
    private nint focus;
    private string? caption;
    private readonly object stepLock=new();
    private System.Threading.Timer? stepTimer;
    private ushort held;
    private int releaseAttempts;
    private bool disposed;

    public CaptureInput(Window owner, Action toggle)
    {
        this.toggle=toggle;
        source=HwndSource.FromHwnd(new WindowInteropHelper(owner).Handle);
        Registered=RegisterHotKey(source.Handle,Hotkey,0x4000,0x77);
        if (Registered) source.AddHook(Receive);
    }

    private nint Receive(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if (message==0x0312 && w==Hotkey) { handled=true; toggle(); }
        return 0;
    }

    public nint Game(bool bind=false)
    {
        nint window=GetForegroundWindow();
        if (window==0 || window==source.Handle) return 0;
        var title=new StringBuilder(512);
        if (GetWindowText(window,title,title.Capacity)==0 || !CaptureSequence.IsGame(title.ToString())) return 0;
        uint thread = GetWindowThreadProcessId(window,out var pid);
        var info=new GuiInfo { Size=Marshal.SizeOf<GuiInfo>() };
        if (thread==0 || pid==Environment.ProcessId || !GetGUIThreadInfo(thread,ref info) ||
            info.Focus==0 || info.Active!=window || info.Caret!=0 || info.MenuOwner!=0 || info.Capture!=0) return 0;
        if (bind && caption==null) { focus=info.Focus; caption=title.ToString(); }
        return info.Focus==focus && caption==title.ToString() ? window : 0;
    }

    public bool Press(nint expected, ActionKey key)
    {
        lock (stepLock) if (disposed || held!=0) return false;
        if (!Registered || expected==0 || !Enum.IsDefined(key)) return false;
        foreach (int vk in new[]{0x10,0x11,0x12,0x5b,0x5c,0x1b,0x41,0x44,0x57,0x53,0x55,0x4A,0x4B})
            if (GetAsyncKeyState(vk)<0) return false;
        if (Game()!=expected) return false;
        Input down = new() { Type=1, Payload=new() { Code=(ushort)key } };
        Input up=down; up.Payload.Flags=2;
        if (GetForegroundWindow()!=expected) return false;
        var sent=SendInput(2,[down,up],Marshal.SizeOf<Input>());
        if (sent==1) SendInput(1,[up],Marshal.SizeOf<Input>());
        return sent==2;
    }

    // Keep the down key out of mount capture and template navigation.
    public bool Descend(nint expected,CaptureSpecies target)
    {
        if(target.Mount || !CaptureSpecies.All.Contains(target) || !Registered || expected==0)return false;
        lock(stepLock)
        {
            if(disposed || held!=0 || Game()!=expected)return false;
            foreach(int key in new[]{1,2,4,0x10,0x11,0x12,0x5b,0x5c,0x1b,0x41,0x44,0x57,0x53,0x55,0x4A,0x4B})
                if(GetAsyncKeyState(key)<0)return false;
            Input down=new(){Type=1,Payload=new(){Code=0x53}};
            Input jump=new(){Type=1,Payload=new(){Code=0x4B}};
            Input up=down;up.Payload.Flags=2;
            Input jumpUp=jump;jumpUp.Payload.Flags=2;
            if(Game()!=expected || GetForegroundWindow()!=expected)return false;
            int size=Marshal.SizeOf<Input>();
            uint sent=SendInput(4,[down,jump,jumpUp,up],size);
            if(sent==2)SendInput(1,[jumpUp],size);
            if(sent is >0 and <4)SendInput(1,[up],size);
            return sent==4;
        }
    }

    public bool Step(nint expected,int direction,bool hop=false)
    {
        if (!Registered || expected==0 || direction is not (-1 or 1) || Game()!=expected) return false;
        foreach (int vk in new[]{0x10,0x11,0x12,0x5b,0x5c,0x1b,0x41,0x44,0x57,0x53,0x55,0x4A,0x4B})
            if (GetAsyncKeyState(vk)<0) return false;
        lock (stepLock)
        {
            if (disposed || held!=0 || GetForegroundWindow()!=expected) return false;
            stepTimer??=new System.Threading.Timer(_=>ReleaseStep(),null,Timeout.Infinite,Timeout.Infinite);
            ushort code=(ushort)(direction<0 ? 0x41 : 0x44);
            Input down = new() { Type=1,Payload=new() { Code=code } };
            Input jump=new() { Type=1,Payload=new() { Code=(ushort)ActionKey.Jump } };
            Input release=jump; release.Payload.Flags=2;
            Input[] events=hop ? [down,jump,release] : [down];
            if(Game()!=expected) return false;
            uint count=SendInput((uint)events.Length,events,Marshal.SizeOf<Input>());
            if(count==0)return false;
            held=code;
            releaseAttempts=0;
            if(count!=events.Length)
            {
                if(count==2) SendInput(1,[release],Marshal.SizeOf<Input>());
                ReleaseStep();
                return false;
            }
            if (stepTimer.Change(110,Timeout.Infinite)) return true;
            ReleaseStep();
            return false;
        }
    }

    public bool Enter(nint expected,EntryPoint point)
    {
        if (disposed || !Registered || expected==0 || Game()!=expected ||
            !GetClientRect(expected,out var rect) || rect.Right!=point.ClientWidth || rect.Bottom!=point.ClientHeight ||
            !double.IsFinite(point.X) || !double.IsFinite(point.Y) || point.X is <=0 or >=1 || point.Y is <=0 or >=1) return false;
        foreach (int vk in new[]{1,2,4,0x10,0x11,0x12,0x5b,0x5c,0x1b})
            if (GetAsyncKeyState(vk)<0) return false;
        int x=rect.Right/20,y=rect.Bottom/8;
        var pixel=new ScreenPoint { X=x+(int)(point.X*(rect.Right-2*x)),Y=y+(int)(point.Y*(rect.Bottom-2*y)) };
        if (!ClientToScreen(expected,ref pixel) || GetAncestor(WindowFromPoint(pixel),2)!=expected ||
            Game()!=expected || !SetCursorPos(pixel.X,pixel.Y)) return false;
        if (!GetCursorPos(out var observed) || pixel.X!=observed.X || pixel.Y!=observed.Y ||
            GetAncestor(WindowFromPoint(observed),2)!=expected || Game()!=expected) return false;
        Input down=new() { Type=0,Payload=new() { Padding=new() { Flags=2 } } };
        Input up=new() { Type=0,Payload=new() { Padding=new() { Flags=4 } } };
        var sent=SendInput(2,[down,up],Marshal.SizeOf<Input>());
        if (sent==1) SendInput(1,[up],Marshal.SizeOf<Input>());
        return sent==2;
    }

    private void ReleaseStep()
    {
        lock (stepLock)
        {
            if (held==0) return;
            Input up=new() { Type=1,Payload=new() { Code=held,Flags=2 } };
            if (SendInput(1,[up],Marshal.SizeOf<Input>())==1) held=0;
            else if (!disposed && ++releaseAttempts<3) stepTimer?.Change(25,Timeout.Infinite);
        }
    }
    public void Dispose()
    {
        lock (stepLock)
        {
            if (disposed) return;
            disposed=true;
            stepTimer?.Dispose();
            ReleaseStep();
        }
        if (!Registered) return;
        UnregisterHotKey(source.Handle,Hotkey);
        source.RemoveHook(Receive);
    }

    [StructLayout(LayoutKind.Sequential)] private struct GuiInfo
    {
        internal int Size,Flags;
        internal nint Active,Focus,Capture,MenuOwner,MoveSize,Caret;
        internal int Left,Top,Right,Bottom;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Input { internal uint Type; internal Payload Payload; }
    [StructLayout(LayoutKind.Explicit)] private struct Payload
    {
        [FieldOffset(0)] internal ushort Code;
        [FieldOffset(4)] internal uint Flags;
        [FieldOffset(0)] internal Mouse Padding;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Mouse { internal int X,Y,Data,Flags,Time; internal nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] private struct ScreenPoint { internal int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { internal int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetClientRect(nint hwnd,out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint hwnd,ref ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(ScreenPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd,uint flag);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out ScreenPoint point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint hwnd,StringBuilder value,int length);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count,Input[] inputs,int size);
}
