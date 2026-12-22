using System.Runtime.InteropServices;
using System.Diagnostics;
using Cotabby.Core.Focus;
using Cotabby.Win32.Interop;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Focus;

/// <summary>Compare top-level window geometry, without reading screen pixels or titles.</summary>
public static partial class OverlayOcclusion
{
    private const uint First = 0, Next = 2;
    private const int ExtendedStyle = -20, Layered = 0x80000;
    private const uint Alpha = 2;
    private const int Cloaked = 14;

    /// <summary>Capture only native handles and geometry. No WPF references cross threads.</summary>
    public static Func<bool> CapturePressVisibility(nint root, nint overlay, ScreenRect caret)
    {
        if (root == 0 || overlay == 0 || !GetWindowRect(overlay, out var frame)) return static () => false;
        var bounds = Rect(frame);
        return () => VisibleAtPress(root, overlay, caret, bounds);
    }

    private static bool VisibleAtPress(nint root, nint overlay, ScreenRect caret, ScreenRect bounds)
    {
        // Low-level hook: no dispatcher, provider calls, hit-test messages, DWM
        // queries or region creation. Uncertain bounds and timeouts return the key.
        long deadline = Stopwatch.GetTimestamp() + Stopwatch.Frequency / 250;
        if (bounds.IsEmpty || GetForegroundWindow() != root || !IsWindowVisible(overlay)
            || !GetWindowRect(overlay, out var actual) || Rect(actual) != bounds) return false;
        nint window = GetWindow(root, First);
        for (int count = 0; window != 0 && count < 128; count++, window = GetWindow(window, Next))
        {
            if (Stopwatch.GetTimestamp() >= deadline) return false;
            if (window == root) return GetForegroundWindow() == root;
            if (window == overlay || !IsWindowVisible(window)) continue;
            if (!GetWindowRect(window, out var outer)) return false;
            if (Intersects(caret, bounds, Rect(outer)) && !ScreenCaptureNative.IsIconic(window)) return false;
        }
        return false;
    }

    /// <summary>Use the proposed bounds before placing and the actual HWND at watch and accept time.</summary>
    public static bool IsObscured(FocusedField field, nint overlay, ScreenRect? proposed = null)
    {
        var root = (nint)field.ForegroundWindowHandle;
        if (root == 0) return field.ProcessId != 0;
        if (overlay == 0 || GetForegroundWindow() != root) return true;
        var caret = field.CaretRect;
        var hit = WindowFromPoint(new POINT { x = (int)caret.X, y = (int)(caret.Y + caret.Height / 2) });
        if (GetAncestor(hit, GA_ROOT) != root) return true;

        if (proposed is not { } bounds)
        {
            if (!IsWindowVisible(overlay) || !GetWindowRect(overlay, out var position)) return true;
            bounds = Rect(position);
        }
        if (bounds.IsEmpty) return true;

        // Walk only the windows above the host. Never count our click-through
        // overlay itself. A changing window list must not leave us spinning or
        // permit an accept without having found the original foreground window.
        nint window = GetWindow(root, First);
        for (int count = 0; window != 0 && count < 512; count++, window = GetWindow(window, Next))
        {
            if (window == root) return GetForegroundWindow() != root;
            if (window == overlay || !IsWindowVisible(window)) continue;
            if (!GetWindowRect(window, out var outer)) return true;
            if (Intersects(caret, bounds, Rect(outer)) && Covers(window, outer, caret, bounds)) return true;
        }
        return true;
    }

    internal static bool Intersects(ScreenRect caret, ScreenRect bounds, ScreenRect other) =>
        !other.IsEmpty && ((!caret.IsEmpty && FieldReads.Overlaps(caret, other))
            || (!bounds.IsEmpty && FieldReads.Overlaps(bounds, other)));

    private static ScreenRect Rect(RECT r) => new(r.Left, r.Top, r.Width, r.Height);

    private static bool Covers(nint window, RECT outer, ScreenRect caret, ScreenRect bounds)
    {
        if (ScreenCaptureNative.IsIconic(window) || (DwmGetCloaked(window, Cloaked, out int cloaked, sizeof(int)) == 0
            && cloaked != 0)) return false;
        if ((GetWindowLong(window, ExtendedStyle) & Layered) != 0
            && GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags)
            && (flags & Alpha) != 0 && alpha == 0) return false;
        // Exclude invisible resize borders and holes in explicitly shaped windows.
        if (ScreenCaptureNative.DwmGetWindowAttribute(window, ScreenCaptureNative.DWMWA_EXTENDED_FRAME_BOUNDS,
            out var frame, Marshal.SizeOf<RECT>()) == 0 && frame.Width > 0 && frame.Height > 0
            && !Intersects(caret, bounds, Rect(frame))) return false;
        var region = CreateRectRgn(0, 0, 0, 0);
        if (region == 0) return true;
        try
        {
            // No explicit region (ERROR) means the window is rectangular.
            return GetWindowRgn(window, region) == 0 || InRegion(region, outer, caret) || InRegion(region, outer, bounds);
        }
        finally { ScreenCaptureNative.DeleteObject(region); }
    }

    private static bool InRegion(nint region, RECT origin, ScreenRect area)
    {
        var rect = new RECT
        {
            Left = (int)Math.Floor(area.X) - origin.Left, Top = (int)Math.Floor(area.Y) - origin.Top,
            Right = (int)Math.Ceiling(area.Right) - origin.Left, Bottom = (int)Math.Ceiling(area.Bottom) - origin.Top,
        };
        return RectInRegion(region, in rect);
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static partial int DwmGetCloaked(nint hwnd, int attribute, out int value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetLayeredWindowAttributes(nint hwnd, out uint color, out byte alpha, out uint flags);

    [LibraryImport("user32.dll")]
    private static partial int GetWindowRgn(nint window, nint region);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateRectRgn(int left, int top, int right, int bottom);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RectInRegion(nint region, in RECT rect);
}
