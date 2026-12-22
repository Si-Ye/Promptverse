using Cotabby.Core.Context;

namespace Cotabby.Core.Focus;

/// <summary>
/// The arithmetic of reading a field's text and caret line, kept apart from the accessibility
/// calls so it can be tested.
/// </summary>
public static class FieldReads
{
    /// <summary>
    /// Chromium can expose an empty editor's accessible name or an embedded object
    /// character as the entire text after the caret. Both can also be real content,
    /// so an independent, explicitly empty value is required.
    /// </summary>
    public static FocusedField WithoutEmptyWebHint(FocusedField field, Func<bool> confirmsEmpty) =>
        WithoutEmptyWebHint(field, confirmsEmpty, null);

    public static FocusedField WithoutEmptyWebHint(FocusedField field, Func<bool> confirmsEmpty,
        Func<int, string?>? readDocument)
    {
        if (field.CaretOffset != 0 || field.HasSelection || field.IsSecure || field.IsOffscreen
            || field.HostIsPredicting || string.IsNullOrWhiteSpace(field.Text)
            || !field.Capabilities.WebText) return field;
        bool unnamedObject = field.Text == "\uFFFC" && field.Label.Length == 0 && field.HelpText.Length == 0;
        if (unnamedObject || field.Text == field.Label || field.Text == field.HelpText)
            return confirmsEmpty() ? field with { Text = "" } : field;

        // A Chromium range split at the caret can return only the first code unit
        // of a longer accessible name. A prefix is a reason to check, never to erase.
        if (field.Text.Length != 1 || field.FieldId.Length == 0 || readDocument is null) return field;
        int CandidateLength(string hint) =>
            hint.Length is > 1 and <= 512 && hint[0] == field.Text[0] ? hint.Length : 0;
        int name = CandidateLength(field.Label), help = CandidateLength(field.HelpText);
        int length = Math.Max(name, help);
        if (length == 0 || !confirmsEmpty()) return field;
        // Ask for one extra unit so a longer real document cannot look like an exact match.
        string? document = readDocument(length + 1);
        if (document is null || !(name > 0 && document == field.Label || help > 0 && document == field.HelpText))
            return field;
        return confirmsEmpty() ? field with { Text = "" } : field;
    }

    /// <summary>
    /// A blank ProseMirror composer in the desktop app can expose a single break at
    /// offset zero. Keep the actual text in the snapshot, even if ValuePattern agrees.
    /// Only a verified IME commit in this same field may account for its disappearance.
    /// </summary>
    public static bool MayHaveComposerBreak(FocusedField field) =>
        field.Text is "\n" or "\r" && field.CaretOffset == 0 && field.FieldId.Length > 0
        && !field.HasSelection && !field.IsSecure && !field.IsOffscreen && !field.HostIsPredicting
        && field.Capabilities.WebText && field.ClassName.Split(' ').Contains("ProseMirror");

    public static bool ContainsLine(ScreenRect field, ScreenRect line) =>
        !field.IsEmpty && !line.IsEmpty && double.IsFinite(field.Right) && double.IsFinite(field.Bottom)
        && line.X >= field.X - 1 && line.Y >= field.Y - 1
        && line.Right <= field.Right + 1 && line.Bottom <= field.Bottom + 1;

    /// <summary>Two sources agree on the insertion column but disagree on glyph height.
    /// A card can avoid the entire line when its measured final character also agrees.</summary>
    public static FocusedField WithLineBand(FocusedField field, ScreenRect native, ScreenRect last)
    {
        var caret = field.CaretRect;
        var line = field.CaretLineRect;
        if (field.IsSecure || field.HasSelection || field.IsOffscreen || field.CaretIsEstimated
            || field.Capabilities.Composing || field.HostIsPredicting || native.Height < 6 || native.Width > native.Height
            || !IsUsableCaret(native, field.FieldRect) || !IsUsableCaret(caret, field.FieldRect)
            || Math.Abs(caret.Height - native.Height) <= 2) return field;
        if (Math.Abs(native.X - caret.X) > 2 || Math.Abs(native.Y - caret.Y) > 2)
            return field with { CaretIsEstimated = true, CaretSource = CaretGeometrySource.Unknown };
        if (!ContainsLine(field.FieldRect, line) || !ContainsLine(line, last)
            || Math.Abs(line.Y - caret.Y) > 2 || Math.Abs(line.Right - caret.X) > 2
            || Math.Abs(last.Right - caret.X) > 2 || Math.Abs(last.Y - line.Y) > 2
            || Math.Abs(last.Bottom - line.Bottom) > 2 || Math.Max(native.Bottom, caret.Bottom) > line.Bottom + 2)
            return field with { CaretIsEstimated = true, CaretSource = CaretGeometrySource.Unknown };
        double top = Math.Min(line.Y, Math.Min(caret.Y, native.Y));
        double bottom = Math.Max(line.Bottom, Math.Max(caret.Bottom, native.Bottom));
        return field with
        {
            CaretRect = new(caret.X, top, 1, bottom - top),
            CaretSource = CaretGeometrySource.LineBand,
        };
    }

    /// <summary>A provider can report a vertical insertion point as a zero-width text range.</summary>
    public static ScreenRect NormalizeCaret(ScreenRect caret) =>
        caret is { Width: 0, Height: > 0 } ? caret with { Width = 1 } : caret;

    /// <summary>Extrapolates only from a measured edge on the caret's visible left-to-right line.</summary>
    public static ScreenRect CaretFromAdjacentText(ScreenRect before, ScreenRect after, ScreenRect line, ScreenRect field)
    {
        if (field.IsEmpty || line.IsEmpty) return ScreenRect.Empty;
        if ((!before.IsEmpty && !IsOnCaretLine(before, line)) || (!after.IsEmpty && !IsOnCaretLine(after, line)))
        {
            return ScreenRect.Empty;
        }
        // Both sides should meet. A large gap or a wrap makes the insertion edge ambiguous.
        if (!before.IsEmpty && !after.IsEmpty && Math.Abs(before.Right - after.X) > 3) return ScreenRect.Empty;
        var glyph = after.IsEmpty ? before : after;
        if (glyph.IsEmpty) return ScreenRect.Empty;
        double x = after.IsEmpty ? before.Right : after.X;
        var caret = new ScreenRect(x, glyph.Y, 1, glyph.Height);
        return IsUsableCaret(caret, field) ? caret : ScreenRect.Empty;
    }

    /// <summary>A drawable insertion point inside the reported field, when bounds are available.</summary>
    public static bool IsUsableCaret(ScreenRect caret, ScreenRect field) =>
        !caret.IsEmpty && double.IsFinite(caret.X) && double.IsFinite(caret.Y)
        && double.IsFinite(caret.Right) && double.IsFinite(caret.Bottom)
        && (field.IsEmpty || caret.X >= field.X - 1 && caret.X <= field.Right + 1
            && caret.Y + caret.Height / 2 >= field.Y && caret.Y + caret.Height / 2 <= field.Bottom);

    /// <summary>
    /// The smallest rect holding all of <paramref name="rects"/>, or empty when they cover no
    /// width. Each rect counts as the host reported it, one with no width or height too.
    /// </summary>
    public static ScreenRect Union(ReadOnlySpan<ScreenRect> rects)
    {
        double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
        foreach (var r in rects)
        {
            left = Math.Min(left, r.X);
            top = Math.Min(top, r.Y);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }
        return right > left ? new ScreenRect(left, top, right - left, bottom - top) : ScreenRect.Empty;
    }

    /// <summary>True when the two rects share some area. Rects that only touch do not.</summary>
    public static bool Overlaps(ScreenRect a, ScreenRect b) =>
        a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    /// <summary>
    /// True when text whose painted bounds are <paramref name="text"/> sits on the caret's line:
    /// its top is within half a line of the caret's. Text that wrapped onto lines above reaches
    /// higher. With no caret rect, any painted text counts.
    /// </summary>
    public static bool IsOnCaretLine(ScreenRect text, ScreenRect caret) =>
        !text.IsEmpty && (caret.IsEmpty || Math.Abs(text.Y - caret.Y) < Math.Max(caret.Height, 1) * 0.5);

    /// <summary>
    /// <paramref name="text"/> without a high surrogate at its end, which a read cut short at a
    /// character count can leave without its pair.
    /// </summary>
    public static string WithoutBrokenEnd(string text) =>
        text.Length > 0 && char.IsHighSurrogate(text[^1]) ? text[..^1] : text;

    /// <summary>
    /// <paramref name="text"/> without a low surrogate at its start, which keeping only the end of
    /// a longer text can leave without its pair.
    /// </summary>
    public static string WithoutBrokenStart(string text) =>
        text.Length > 0 && char.IsLowSurrogate(text[0]) ? text[1..] : text;
}
