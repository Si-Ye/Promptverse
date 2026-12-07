using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public static class PackageNative
{
    [DllImport("kernel32.dll", SetLastError=true)] public static extern bool IsWow64Process2(IntPtr h, out ushort process, out ushort native);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool CloseDesktop(IntPtr desktop);
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindowsProc callback, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
    [DllImport("user32.dll", SetLastError=true)] public static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] private struct StartupInfo {
        public int cb; public string reserved, desktop, title; public int x,y,w,h,cx,cy,fill,flags; public short show,reservedBytes; public IntPtr reservedData,stdin,stdout,stderr;
    }
    [StructLayout(LayoutKind.Sequential)] private struct ProcessInfo { public IntPtr process,thread; public uint pid,tid; }
    public static int StartOnDesktop(string program, string arguments, string desktop) {
        var startup = new StartupInfo { cb=Marshal.SizeOf(typeof(StartupInfo)), desktop="WinSta0\\"+desktop };
        ProcessInfo process;
        if (!CreateProcess(program,new StringBuilder("\""+program+"\" "+arguments),IntPtr.Zero,IntPtr.Zero,false,0,IntPtr.Zero,Path.GetDirectoryName(program),ref startup,out process)) throw new Win32Exception(Marshal.GetLastWin32Error());
        CloseHandle(process.thread); CloseHandle(process.process); return (int)process.pid;
    }
    public static string WindowTitle(IntPtr hwnd) { var text=new StringBuilder(512); GetWindowText(hwnd,text,text.Capacity); return text.ToString(); }
    public static IntPtr FindWindow(int pid, IntPtr desktop) {
        IntPtr found=IntPtr.Zero;
        if (desktop==IntPtr.Zero) desktop=GetThreadDesktop(GetCurrentThreadId());
        EnumDesktopWindows(desktop,(window,unused)=>{ uint owner; GetWindowThreadProcessId(window,out owner); if(owner==pid && IsWindowVisible(window) && WindowTitle(window).Length>0) { found=window; return false; } return true; },IntPtr.Zero);
        return found;
    }
}
