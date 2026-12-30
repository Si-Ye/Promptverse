using System.Globalization;
using System.Text;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Insertion;
using Cotabby.Core.Suggestions;
using Cotabby.Win32.Focus;
using static Cotabby.Win32.Interop.NativeMethods;

namespace Cotabby.Win32.Insertion;

internal interface INotepadEditor
{
    bool IsCurrent();
    bool Matches(string expected);
    int? ReadCaret();
    bool Insert(string text);
    bool Type(string text);
}

/// <summary>One undoable insertion in the existing Windows 11 Notepad document.</summary>
internal static class NotepadEdit
{
    internal static bool Handles(FocusedField target, int deleteCount, string text) =>
        target.HasBoundDocument && target.ClassName == "RichEditD2DPT" && deleteCount == 0 && text.Length != 0 && SyntheticKeys.CanType(text);

    // RichEdit can undo only the final combining run of a mixed-script
    // EM_REPLACESEL. Keep the original Unicode keystrokes for such marks,
    // without normalizing the text or trying a second transport on failure.
    internal static bool NeedsKeys(string text) => text.EnumerateRunes().Any(r =>
        r.Value is not (>= 0xfe00 and <= 0xfe0f or >= 0xe0100 and <= 0xe01ef)
        && Rune.GetUnicodeCategory(r) is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark);

    internal static SuggestionEdit Apply(FocusedField target, string text, Func<FocusedField?> refresh,
        Func<FocusedField, bool> stillCurrent, INotepadEditor editor)
    {
        bool attempted = false;
        try
        {
            if (!Handles(target, 0, text) || target.ProcessId <= 0 || target.FieldId.Length == 0 || target.FieldId.Contains('|')
                || !SameEditor(target, target)
                || target.NativeWindowHandle == 0 || target.ForegroundWindowHandle == 0 || target.WindowTitle.Length == 0
                || text.Any(char.IsControl) || text.EnumerateRunes().Any(r => r == Rune.ReplacementChar)
                || !editor.IsCurrent() || refresh() is not { } live || !stillCurrent(live)
                || !SameEditor(target, live)) return SuggestionEdit.Stale;

            // A bounded UIA window cannot be compared to a whole-document WM_GETTEXT.
            // In that case check the absolute selection delta and let the coordinator
            // verify the shifted window before crediting the edit or continuing it.
            bool clippedHead = live.PrecedingLength >= PrecedingTextReads.Kept - 1;
            bool clipped = clippedHead || live.TrailingText.Length >= UiaFocusTracker.MaxCharsAfterCaret - 1;
            bool type = NeedsKeys(text);
            if (!editor.IsCurrent() || editor.ReadCaret() is not { } start || !MatchesOffset(live, start, clippedHead)
                || !stillCurrent(live) || !editor.IsCurrent()) return SuggestionEdit.Stale;

            // Bracket the body read with the same collapsed selection. These
            // separate cross-process checks cannot be atomic with the edit.
            if (clipped)
            {
                if (refresh() is not { } window || !SameEditor(live, window) || !stillCurrent(window))
                    return SuggestionEdit.Stale;
            }
            else if (!editor.Matches(live.Text)) return SuggestionEdit.Stale;
            if (!editor.IsCurrent() || editor.ReadCaret() != start || !editor.IsCurrent()) return SuggestionEdit.Stale;

            // An unchanged offset does not prove the text stayed put. Finish with
            // a fresh UIA snapshot covering text, selection and field identity.
            if (!clipped && !editor.Matches(live.Text)) return SuggestionEdit.Stale;
            if (!editor.IsCurrent() || refresh() is not { } confirmed || !SameEditor(live, confirmed)
                || !editor.IsCurrent() || !stillCurrent(confirmed)) return SuggestionEdit.Stale;

            // A timeout is ambiguous. From here on the accept key has been used,
            // and no failure can authorize another edit or a synthetic key replay.
            attempted = true;
            if (type) return editor.Type(text) ? SuggestionEdit.Submitted : SuggestionEdit.Failed;
            if (!editor.Insert(text) || !editor.IsCurrent() || editor.ReadCaret() != start + text.Length
                || !clipped && !editor.Matches(live.Text.Insert(live.CaretOffset, text))
                || !editor.IsCurrent()) return SuggestionEdit.Failed;
            return SuggestionEdit.Submitted;
        }
        catch (Exception)
        {
            return attempted ? SuggestionEdit.Failed : SuggestionEdit.Stale;
        }
    }

    private static bool SameEditor(FocusedField target, FocusedField live) =>
        target.MatchesBoundDocument(live) && TypingPrediction.IsSameCaretPlace(target, live)
        && live.Text == target.Text && live.CaretOffset == target.CaretOffset;

    private static bool MatchesOffset(FocusedField field, int position, bool clipped)
    {
        // RichEdit counts a paragraph break as one character, while the UIA
        // provider can represent it by a CR LF pair.
        int offset = field.PrecedingText.Replace("\r\n", "\r").Length;
        return clipped ? position >= offset : position == offset;
    }
}

/// <summary>Bound to handles captured from the original UIA field and foreground window.</summary>
internal sealed class NotepadEditor(FocusedField field, Func<bool>? sameVisit = null) : INotepadEditor
{
    private readonly nint _editor = field.NativeWindowHandle;
    private readonly nint _root = (nint)field.ForegroundWindowHandle;
    private const uint MessageFlags = SMTO_ABORTIFHUNG | 0x0020 | 0x0001; // ERRORONEXIT | BLOCK
    private const uint ReadTimeoutMs = 50;

    public unsafe bool IsCurrent()
    {
        if (sameVisit?.Invoke() == false || _root == 0 || _editor == 0
            || GetForegroundWindow() != _root || GetAncestor(_editor, GA_ROOT) != _root)
            return false;
        uint thread = GetWindowThreadProcessId(_root, out uint owner);
        if (thread == 0 || owner != field.ProcessId || GetWindowThreadProcessId(_editor, out uint pid) == 0 || pid != owner
            || !ProcessNames.IsPackagedNotepad(field.ProcessId) || !IsWindowEnabled(_editor) || !IsWindowVisible(_editor)
            || !IsWindowUnicode(_editor)) return false;
        int style = GetWindowLong(_editor, GWL_STYLE);
        if (style == 0 || (style & (ES_READONLY | ES_PASSWORD)) != 0) return false;
        char* name = stackalloc char[64];
        int length = GetClassName(_editor, name, 64);
        return new ReadOnlySpan<char>(name, length).SequenceEqual("RichEditD2DPT")
            && TryWindowTitle(_root, out var title)
            && ScreenContextSource.TitleKey(title) == ScreenContextSource.TitleKey(field.WindowTitle)
            && ImeState.FocusedWindow(thread) == _editor && GetForegroundWindow() == _root;
    }

    public unsafe int? ReadCaret()
    {
        // EM_GETSEL's packed result cannot represent offsets past 65535.
        uint start = uint.MaxValue, end = uint.MaxValue;
        return SendMessageTimeout(_editor, 0x00B0, (nint)(&start), (nint)(&end), MessageFlags, ReadTimeoutMs, out _) != 0
            && start == end && start <= int.MaxValue ? (int)start : null;
    }

    public unsafe bool Matches(string expected)
    {
        // Include one extra character beyond the possible CRLF expansion, plus NUL.
        string canonical = expected.Replace("\r\n", "\n").Replace('\r', '\n');
        int capacity = canonical.Length + canonical.AsSpan().Count('\n') + 2;
        fixed (char* buffer = new char[capacity])
        {
            if (SendMessageTimeout(_editor, 0x000D, capacity, (nint)buffer, MessageFlags, ReadTimeoutMs, out var read) == 0
                || read < 0 || read >= capacity - 1) return false;
            return new string(buffer, 0, (int)read).Replace("\r\n", "\n").Replace('\r', '\n') == canonical;
        }
    }

    public unsafe bool Insert(string text)
    {
        if (sameVisit?.Invoke() == false) return false;
        // EM_REPLACESEL has no result value. TRUE requests undo. Verify separately.
        fixed (char* value = text)
            return SendMessageTimeout(_editor, 0x00C2, 1, (nint)value, MessageFlags, 200, out _) != 0;
    }

    public bool Type(string text) => sameVisit?.Invoke() != false && KeySender.SendText(text);
}
