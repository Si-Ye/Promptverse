using System.Runtime.InteropServices;
using Cotabby.Core.Focus;
using Cotabby.Win32.Interop;

namespace Cotabby.Win32.Focus;

/// <summary>
/// Reads whether the foreground app's input method is converting into its native script. Windows
/// keeps another process's composition string private, but every input method answers these
/// queries through its default window, which works across processes.
/// </summary>
internal static partial class ImeState
{
    private const uint WM_IME_CONTROL = 0x0283;
    private const int IMC_GETCONVERSIONMODE = 0x0001;
    private const int IMC_GETOPENSTATUS = 0x0005;
    private const int IME_CMODE_NATIVE = 0x0001;
    private const uint QueryTimeoutMs = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret;
        public NativeMethods.RECT rcCaret;
    }

    /// <summary>The input method's language when it is open in native mode, otherwise 0.</summary>
    public static int ConvertingLanguage()
    {
        try
        {
            IntPtr foreground = NativeMethods.GetForegroundWindow();
            if (foreground == IntPtr.Zero) return 0;
            uint thread = NativeMethods.GetWindowThreadProcessId(foreground, out _);
            int language = (int)(NativeMethods.GetKeyboardLayout(thread).ToInt64() & 0xFFFF);
            // Only East Asian input methods compose. Other layouts report native mode too.
            // Checked first, so other layouts skip the two messages to the input method.
            if ((language & 0x3FF) is not (0x04 or 0x11 or 0x12)) return 0;

            IntPtr focus = FocusedWindow(thread);
            if (focus == IntPtr.Zero) focus = foreground;

            IntPtr imeWindow = ImmGetDefaultIMEWnd(focus);
            if (imeWindow == IntPtr.Zero) return 0;
            if (Query(imeWindow, IMC_GETOPENSTATUS) is not { } open || open == 0) return 0;
            if (Query(imeWindow, IMC_GETCONVERSIONMODE) is not { } mode || (mode & IME_CMODE_NATIVE) == 0) return 0;
            return language;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    internal static IntPtr FocusedWindow(uint thread)
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        return thread != 0 && GetGUIThreadInfo(thread, ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    /// <summary>Only use the system caret belonging to the active editor itself.</summary>
    internal static ScreenRect EditorCaret(FocusedField field)
    {
        var editor = (nint)field.NativeWindowHandle;
        var window = (nint)field.ForegroundWindowHandle;
        if (editor == 0 || window == 0 || NativeMethods.GetForegroundWindow() != window
            || NativeMethods.GetAncestor(editor, NativeMethods.GA_ROOT) != window) return default;
        uint thread = NativeMethods.GetWindowThreadProcessId(editor, out uint pid);
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (thread == 0 || pid != field.ProcessId || !GetGUIThreadInfo(thread, ref info)
            || info.hwndFocus != editor || info.hwndCaret != editor || info.hwndActive != window) return default;
        var origin = new NativeMethods.POINT { x = info.rcCaret.Left, y = info.rcCaret.Top };
        if (!ClientToScreen(editor, ref origin) || NativeMethods.GetForegroundWindow() != window) return default;
        return new ScreenRect(origin.x, origin.y, info.rcCaret.Width, info.rcCaret.Height);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClientToScreen(nint window, ref NativeMethods.POINT point);

    private static long? Query(IntPtr imeWindow, int command) =>
        NativeMethods.SendMessageTimeout(
            imeWindow, WM_IME_CONTROL, (IntPtr)command, IntPtr.Zero, NativeMethods.SMTO_ABORTIFHUNG, QueryTimeoutMs,
            out IntPtr result) == IntPtr.Zero
            ? null
            : result.ToInt64();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetGUIThreadInfo(uint threadId, ref GUITHREADINFO info);

    [LibraryImport("imm32.dll")]
    private static partial IntPtr ImmGetDefaultIMEWnd(IntPtr hwnd);
}
