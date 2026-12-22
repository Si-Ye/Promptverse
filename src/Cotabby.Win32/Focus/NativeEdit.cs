using Cotabby.Core.Focus;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Focus;

/// <summary>Read-only fallback for a standard Unicode EDIT whose provider lacks a selection range.</summary>
internal readonly record struct NativeEdit(nint Window, int ProcessId)
{
    private const uint Flags = SMTO_ABORTIFHUNG | 0x0020 | 0x0001; // ERRORONEXIT | BLOCK
    private const int MaximumLength = 16 * 1024;
    private const int TimeoutMs = 25;

    internal unsafe bool IsStandardEdit()
    {
        if (Window == 0 || GetWindowThreadProcessId(Window, out uint pid) == 0 || pid != ProcessId) return false;
        char* name = stackalloc char[32];
        int length = GetClassName(Window, name, 32);
        return new ReadOnlySpan<char>(name, length).Equals("Edit", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool WritableStyle(int style) => style != 0 && (style & (ES_PASSWORD | ES_READONLY)) == 0;

    // A Win32 drop-down's focused child can be an ordinary EDIT. UIA then exposes
    // ExpandCollapse on the parent, not on the element receiving our keys.
    internal unsafe bool HasExpandedChoices()
    {
        const uint Parent = 1, GetDroppedState = 0x0157;
        nint parent = GetAncestor(Window, Parent);
        if (parent == 0) return false;
        char* name = stackalloc char[32];
        int length = GetClassName(parent, name, 32);
        if (!new ReadOnlySpan<char>(name, length).Equals("ComboBox", StringComparison.OrdinalIgnoreCase)) return false;
        return GetWindowThreadProcessId(parent, out uint pid) == 0 || pid != ProcessId
            || SendMessageTimeout(parent, GetDroppedState, 0, 0, Flags, TimeoutMs, out var dropped) == 0
            || dropped != 0 || GetAncestor(Window, Parent) != parent;
    }

    internal bool IsCurrent()
    {
        var root = GetForegroundWindow();
        if (root == 0 || GetAncestor(Window, GA_ROOT) != root || !IsStandardEdit()
            || !IsWindowEnabled(Window) || !IsWindowVisible(Window) || !IsWindowUnicode(Window)
            || !WritableStyle(GetWindowLong(Window, GWL_STYLE))) return false;
        uint thread = GetWindowThreadProcessId(Window, out uint pid);
        return thread != 0 && pid == ProcessId && ImeState.FocusedWindow(thread) == Window
            && GetForegroundWindow() == root;
    }

    private bool Read(uint message, nint w, nint l, out nint result) =>
        SendMessageTimeout(Window, message, w, l, Flags, TimeoutMs, out result) != 0;

    internal unsafe (string Text, int Offset, bool Selected)? ReadSelection()
    {
        if (!IsCurrent() || !Read(0x000E, 0, 0, out var length) || length < 0 || length > MaximumLength
            || !Read(0x00B0, 0, 0, out var selection) || !IsCurrent()) return null;
        // One extra position detects growth. EM_GETSEL's packed offsets are
        // sufficient under the length cap. Changing selections are never guessed.
        int capacity = (int)length + 2;
        fixed (char* buffer = new char[capacity])
        {
            if (!Read(0x000D, capacity, (nint)buffer, out var size) || size != length
                || !Read(0x00B0, 0, 0, out var after) || after != selection || !IsCurrent()) return null;
            return Slice(new string(buffer, 0, (int)size), (int)selection & 0xffff, (int)selection >> 16 & 0xffff);
        }
    }

    internal static (string Text, int Offset, bool Selected)? Slice(string value, int start, int end)
    {
        if (value.Length > MaximumLength || start < 0 || end < start || end > value.Length
            || (start < value.Length && char.IsLowSurrogate(value[start]))
            || (end < value.Length && char.IsLowSurrogate(value[end]))) return null;
        var prefix = PrecedingTextReads.KeepEnd(value[..start]);
        string suffix = FieldReads.WithoutBrokenEnd(value.Substring(end, Math.Min(value.Length - end, UiaFocusTracker.MaxCharsAfterCaret)));
        return (prefix + suffix, prefix.Length, start != end);
    }
}
