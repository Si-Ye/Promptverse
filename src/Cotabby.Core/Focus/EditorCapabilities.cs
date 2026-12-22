namespace Cotabby.Core.Focus;

/// <summary>How the current selection was proved. A writable ValuePattern alone is insufficient.</summary>
public enum SelectionSource { Unknown, AutomationRange, NativeEdit }

/// <summary>Facts for one capture, independent of executable name. No fact authorizes a write.</summary>
public readonly record struct EditorCapabilities(
    SelectionSource Selection, bool WebText = false, bool Composing = false, bool NativeSelection = false)
{
    public static bool RichEditClass(string? name) =>
        string.Equals(name, "RichEditD2DPT", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "RichEdit20W", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "RICHEDIT50W", StringComparison.OrdinalIgnoreCase);

    // This only enables stricter synchronization. Native editing still requires
    // independent HWND, protocol, permission, selection and body checks.
    public static bool HasBoundDocument(FocusedField field) =>
        field.NativeWindowHandle != 0 && field.ForegroundWindowHandle != 0
        && (field.Capabilities.NativeSelection || RichEditClass(field.ClassName))
        && (field.KeyboardFocusHandle == 0 || field.KeyboardFocusHandle == field.NativeWindowHandle);

    public static bool SameDocument(FocusedField first, FocusedField live) =>
        first.IsSameField(live) && HasBoundDocument(first) && HasBoundDocument(live)
        && first.ClassName == live.ClassName && first.Label == live.Label
        && first.AutomationId == live.AutomationId && first.ImeLanguageId == live.ImeLanguageId
        && !live.CaretIsEstimated && FieldReads.IsUsableCaret(FieldReads.NormalizeCaret(live.CaretRect), live.FieldRect);

    public static bool CanMeasureSystemCaret(FocusedField field) =>
        field.NativeWindowHandle != 0 && field.NativeWindowHandle == field.KeyboardFocusHandle
        && field.ForegroundWindowHandle != 0;
}
