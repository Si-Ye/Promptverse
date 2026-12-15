using System.Globalization;
using System.Text;
using Cotabby.Core.Text;

namespace Cotabby.Core.Overlay;

/// <summary>
/// Splits inline ghost text into the rows it is drawn on. Ported from the macOS <c>GhostTextLayout</c>.
/// </summary>
/// <remarks>
/// The first row runs from the caret to the band's right edge and later rows take the whole band,
/// as the host's own text would wrap. A host that offers one row (a single-line field, or text
/// after the caret that a second row would cover) gets the head that fits before any line break.
/// A null result means there is no drawable suggestion at this anchor.
/// </remarks>
public static class GhostRowLayout
{
    /// <summary>Upper bound on how many rows can be drawn over the host.</summary>
    public const int MaximumRows = 6;

    /// <param name="Text">The suggestion still to show.</param>
    /// <param name="FirstRowWidth">Room from the caret to the band's right edge.</param>
    /// <param name="BandWidth">Room for each later row, or null when the host offers one row only.</param>
    /// <param name="KeycapWidth">Room the accept-key hint takes after the text, or 0 when hidden.</param>
    /// <param name="RightToLeft">Right-to-left text, which is drawn on one row ending at the caret.</param>
    /// <param name="RowLimit">Number of visible rows the host has room for, including the caret row.</param>
    public readonly record struct Input(
        string Text, double FirstRowWidth, double? BandWidth, double KeycapWidth = 0, bool RightToLeft = false,
        int RowLimit = MaximumRows);

    /// <param name="Rows">Each row's text, line breaks left out. The first is empty when no word fits at the caret.</param>
    /// <param name="IsTruncated">True when only the head of the text fit in the available rows.</param>
    /// <param name="ShowsKeycap">False when the hint was dropped to make room for the text.</param>
    public sealed record Result(IReadOnlyList<string> Rows, bool IsTruncated, bool ShowsKeycap)
    {
        public int VisibleLength { get; init; }
    }

    public static Result? Make(Input input, Func<string, double> width)
    {
        var layout = Rows(input, width, 0);
        // The hint may use space only when the complete one-row suggestion fits alongside it.
        if (input.KeycapWidth <= 0 || layout is not { IsTruncated: false, Rows.Count: 1 }) return layout;
        var withKeycap = Rows(input with { RowLimit = 1 }, width, input.KeycapWidth);
        return withKeycap is { IsTruncated: false } ? withKeycap : layout;
    }

    private static Result? Rows(Input input, Func<string, double> width, double keycap)
    {
        string text = input.Text;
        bool showsKeycap = keycap > 0;
        if (input.RowLimit <= 0 || string.IsNullOrWhiteSpace(text)) return null;
        if (input.RightToLeft)
        {
            if (NewlineAt(text, 0) < text.Length) return null;
            string row = text.TrimEnd();
            return new Result([row], row.Length < text.Length, showsKeycap) { VisibleLength = row.Length };
        }
        var first = SingleRow(text, input.FirstRowWidth - keycap, width, showsKeycap);
        if (first is { IsTruncated: false } || input.RowLimit == 1 || input.BandWidth is not { } band) return first;

        var rows = new List<string>();
        int start = 0;
        double budget = input.FirstRowWidth;
        int rowLimit = Math.Min(input.RowLimit, MaximumRows);
        while (start < text.Length && rows.Count < rowLimit)
        {
            int end = Break(text, start, budget, width, allowWordSplit: rows.Count > 0);
            bool atNewline = end < text.Length && text[end] is '\r' or '\n';
            if (end == start && !atNewline)
            {
                // The caret row may stay empty once, as when the host moves a word that does not
                // fit to the next line. An empty later row means the band is too narrow for a word.
                if (rows.Count > 0) break;
                rows.Add("");
                budget = band;
                continue;
            }
            rows.Add(text[start..end]);
            start = atNewline ? SkipNewline(text, end) : end;
            budget = band;
        }
        // 'start' is the scan cursor for the next row. A line break belongs to that
        // row only once its contents have actually been drawn. Preserve interior offsets,
        // including CRLF, indentation and spaces at a soft wrap.
        int visible = text.AsSpan(0, start).TrimEnd().Length;
        if (visible == 0) return first;
        while (string.IsNullOrWhiteSpace(rows[^1])) rows.RemoveAt(rows.Count - 1);
        rows[^1] = rows[^1].TrimEnd();
        return new Result(rows, visible < text.Length, false) { VisibleLength = visible };
    }

    private static Result? SingleRow(string text, double budget, Func<string, double> width, bool showsKeycap)
    {
        int end = Break(text, 0, budget, width, allowWordSplit: true);
        while (end > 0 && char.IsWhiteSpace(text[end - 1])) end--;
        return end == 0 ? null : new Result([text[..end]], end < text.Length, showsKeycap) { VisibleLength = end };
    }

    /// <summary>
    /// The furthest soft break before the next line break whose text fits <paramref name="budget"/>,
    /// or <paramref name="start"/> when the first segment does not fit. Spaces at a break hang past
    /// the edge, as they do in the host.
    /// </summary>
    private static int Break(string text, int start, double budget, Func<string, double> width, bool allowWordSplit)
    {
        int limit = NewlineAt(text, start);
        if (start == limit || width(text[start..limit].TrimEnd()) <= budget) return limit;

        int best = start;
        int withinWord = start;
        for (int left = start; left < limit;)
        {
            int right = left + StringInfo.GetNextTextElementLength(text.AsSpan(left, limit - left));
            if (right == limit) break;
            bool softBreak = CanBreakBetween(text, left, right);
            if (softBreak || allowWordSplit)
            {
                if (width(text[start..right].TrimEnd()) > budget) break;
                if (softBreak) best = right;
                else if (!char.IsWhiteSpace(text[right]) && !KeepsTogether(text, left, right)) withinWord = right;
            }
            left = right;
        }
        return text.AsSpan(start, best - start).Trim().IsEmpty ? Math.Max(best, withinWord) : best;
    }

    private const string CjkStops = "、，。．：；！？…";

    private static bool CanBreakBetween(string text, int left, int right)
    {
        if (char.IsWhiteSpace(text[right])) return false;
        if (char.IsWhiteSpace(text[left])) return true;

        Rune.DecodeFromUtf16(text.AsSpan(left), out var before, out _);
        Rune.DecodeFromUtf16(text.AsSpan(right), out var after, out _);
        if (!ScalarSets.IsHan(before) && !ScalarSets.IsHan(after) && !ScalarSets.IsAnyOf(before, CjkStops)) return false;
        return !KeepsTogether(before, after);
    }

    private static bool KeepsTogether(string text, int left, int right)
    {
        Rune.DecodeFromUtf16(text.AsSpan(left), out var before, out _);
        Rune.DecodeFromUtf16(text.AsSpan(right), out var after, out _);
        return KeepsTogether(before, after);
    }

    private static bool KeepsTogether(Rune before, Rune after) =>
        // Keep opening marks with the next grapheme and closing marks with the previous one.
        Rune.GetUnicodeCategory(before) is UnicodeCategory.OpenPunctuation or UnicodeCategory.InitialQuotePunctuation
            || Rune.GetUnicodeCategory(after) is UnicodeCategory.ClosePunctuation or UnicodeCategory.FinalQuotePunctuation
            || ScalarSets.IsAnyOf(after, CjkStops + ",.;:!?%％‰")
            || before.Value is 0x2060 or 0xFEFF || after.Value is 0x2060 or 0xFEFF;

    private static int NewlineAt(string text, int start)
    {
        int at = text.AsSpan(start).IndexOfAny('\r', '\n');
        return at < 0 ? text.Length : start + at;
    }

    private static int SkipNewline(string text, int at) =>
        text[at] == '\r' && at + 1 < text.Length && text[at + 1] == '\n' ? at + 2 : at + 1;
}
