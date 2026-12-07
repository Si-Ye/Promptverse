namespace Cotabby.Core.Focus;

/// <summary>
/// The arithmetic of reading a field's text and caret line, kept apart from the accessibility
/// calls so it can be tested.
/// </summary>
public static class FieldReads
{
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
