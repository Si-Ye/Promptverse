using System.Text;
using Cotabby.Core.Text;

namespace Cotabby.Core.Support;

/// <summary>Removes model-generated word separators where Chinese glyphs normally join.</summary>
internal static class CjkSpacing
{
    private const string Closing = "，、；：" + SentenceBoundaryClassifier.CjkSentenceTerminators
        + SentenceBoundaryClassifier.CjkClosingPunctuation;
    private const string Opening = "「『（【〈《｢";

    internal static string Normalize(string text, Grapheme? preceding)
    {
        if (text.AsSpan().IndexOfAny(' ', '\u00A0', '\u202F') < 0) return text;

        var graphemes = new GraphemeString(text);
        StringBuilder? result = null;
        int copied = 0;
        for (int start = 0; start < graphemes.Count;)
        {
            int next = start + graphemes.PrefixLength(IsModelSpace, start);
            if (next == start)
            {
                start++;
                continue;
            }

            Grapheme? previous = start > 0 ? graphemes[start - 1] : preceding;
            if (next < graphemes.Count && previous is { IsWhitespace: false } left && Joins(left, graphemes[next]))
            {
                result ??= new StringBuilder(text.Length);
                int offset = graphemes.Offset(start);
                result.Append(text.AsSpan(copied, offset - copied));
                copied = graphemes.Offset(next);
            }
            start = next;
        }
        return result is null ? text : result.Append(text.AsSpan(copied)).ToString();
    }

    // An output gap next to Han is confirmed only once the right-hand glyph arrives.
    internal static bool IsModelSpace(Grapheme value) => value.IsAnyOf(" \u00A0\u202F");

    internal static bool MayJoinNext(Grapheme value) =>
        ScalarSets.IsHan(value.Scalar) || value.IsAnyOf(Opening + Closing);

    private static bool Joins(Grapheme left, Grapheme right) => !right.IsWhitespace
        && (right.IsAnyOf(Closing) || left.IsAnyOf(Opening)
            || ScalarSets.IsHan(right.Scalar) && MayJoinNext(left)
            || right.IsAnyOf(Opening) && MayJoinNext(left));
}
