using System.Runtime.InteropServices;
using Cotabby.Core.Focus;

namespace Cotabby.Win32.Focus;

/// <summary>Read-only TextPattern2 interop. WPF exposes only the first text pattern.</summary>
internal static class UiaActiveCaret
{
    private const int TextPattern2Id = 10024;
    private static readonly Guid AutomationClass = new("E22AD333-B25F-460C-83D0-0581107395C9");
    private static readonly Guid TextPattern2 = typeof(ITextPattern2).GUID;
    [ThreadStatic] private static IAutomation? _client;

    internal static ScreenRect Read(int[] runtimeId)
    {
        try
        {
            _client ??= (IAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(AutomationClass, throwOnError: true)!)!;
            if (_client.GetFocusedElement(out var element) < 0 || element is null
                || element.GetRuntimeId(out var actualId) < 0 || !runtimeId.AsSpan().SequenceEqual(actualId)
                || element.GetCurrentPatternAs(TextPattern2Id, TextPattern2, out var pattern) < 0 || pattern is null
                || pattern.GetCaretRange(out int active, out var caret) < 0 || active == 0 || caret is null)
            {
                return ScreenRect.Empty;
            }

            // Keep the logical caret read and the geometry on the same selection. A provider can
            // expose a different insertion point while switching controls or finalizing a selection.
            if (pattern.GetSelection(out var selections) < 0 || selections is null
                || selections.GetLength(out int count) < 0 || count != 1
                || selections.GetElement(0, out var selection) < 0 || selection is null
                || caret.Compare(selection, out int sameRange) < 0 || sameRange == 0
                || caret.GetBoundingRectangles(out var bounds) < 0 || bounds is not { Length: 4 })
            {
                return ScreenRect.Empty;
            }
            return FieldReads.NormalizeCaret(new ScreenRect(bounds[0], bounds[1], bounds[2], bounds[3]));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException)
        {
            return ScreenRect.Empty;
        }
    }

    // The skipped slots and interface IDs are from the Windows SDK UIAutomationClient.idl.
    [ComImport, Guid("30CBE57D-D9D0-452A-AB13-7AC5AC4825EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAutomation
    {
        void _VtblGap1_5();
        [PreserveSig] int GetFocusedElement(out IElement? element);
    }

    [ComImport, Guid("D22108AA-8AC5-49A5-837B-37BBB3D7591E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IElement
    {
        void _VtblGap1_1();
        [PreserveSig] int GetRuntimeId([MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_I4)] out int[]? id);
        void _VtblGap2_9();
        [PreserveSig] int GetCurrentPatternAs(int pattern, in Guid iid, out ITextPattern2? value);
    }

    [ComImport, Guid("506A921A-FCC9-409F-B23B-37EB74106872"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextPattern2
    {
        void _VtblGap1_2();
        [PreserveSig] int GetSelection(out ITextRangeArray? selection);
        void _VtblGap2_4();
        [PreserveSig] int GetCaretRange(out int active, out ITextRange? range);
    }

    [ComImport, Guid("A543CC6A-F4AE-494B-8239-C814481187A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextRange
    {
        void _VtblGap1_1();
        [PreserveSig] int Compare(ITextRange range, out int same);
        void _VtblGap2_5();
        [PreserveSig] int GetBoundingRectangles(
            [MarshalAs(UnmanagedType.SafeArray, SafeArraySubType = VarEnum.VT_R8)] out double[]? rectangles);
    }

    [ComImport, Guid("CE4AE76A-E717-4C98-81EA-47371D028EB6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITextRangeArray
    {
        [PreserveSig] int GetLength(out int count);
        [PreserveSig] int GetElement(int index, out ITextRange? range);
    }
}
