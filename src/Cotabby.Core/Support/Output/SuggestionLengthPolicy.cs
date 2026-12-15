using System.Globalization;
using System.Text;
using Cotabby.Core.Text;

namespace Cotabby.Core.Support;

/// <summary>
/// Keeps every suggestion inside the user's word-count preset so consecutive ghosts read as the same
/// kind of thing. <see cref="DecodeStopPolicy"/> holds the lower bound during decoding. This policy
/// handles the top. Text past the maximum is cut at a word boundary, and a clause boundary inside the
/// window is preferred so the ghost ends where a reader would pause.
/// </summary>
public static class SuggestionLengthPolicy
{
    /// <summary>Punctuation after which a suggestion may end early inside the window.</summary>
    private const string ClauseBoundaries = ",;:.!?—–，；：。！？、";

    /// <summary>
    /// Returns <paramref name="text"/> trimmed to at most <paramref name="maximum"/> words, leading
    /// whitespace preserved. When at least <paramref name="minimum"/> words fit before a clause
    /// boundary inside the window, the text ends there.
    /// </summary>
    public static string Trimmed(string text, int minimum, int maximum, bool preview = false)
    {
        if (maximum <= 0) return text;
        var words = Units(text);
        if (!preview && words.Count <= maximum) return text;

        // Prefer a clause boundary between the minimum and the maximum word, latest first.
        // A preview must not offer the tail a longer decode would later discard.
        for (int index = Math.Min(maximum, words.Count) - 1; index >= Math.Max(minimum, 1) - 1; index--)
        {
            if (GraphemeString.LastOf(text[words[index]]) is { } last && last.IsAnyOf(ClauseBoundaries))
            {
                return text[..words[index].End];
            }
        }
        return words.Count <= maximum ? text : text[..words[maximum - 1].End];
    }

    /// <summary>
    /// English uses whitespace-delimited words; Han text uses whole text elements so a sentence
    /// without spaces still obeys the length preset. Marks bind to the unit before them.
    /// This is a display budget, independent of the platform's word-breaking for Tab acceptance.
    /// </summary>
    internal static List<Range> Units(string text)
    {
        var graphemes = new GraphemeString(text);
        var units = new List<Range>();
        int start = -1;
        bool hanUnit = false;
        for (int i = 0; i < graphemes.Count; i++)
        {
            var g = graphemes[i];
            // An opening mark (including a leading Chinese comma) costs no extra
            // word. The original prefix slice still includes it with the following word.
            bool opener = Rune.GetUnicodeCategory(g.Scalar) is UnicodeCategory.OpenPunctuation
                or UnicodeCategory.InitialQuotePunctuation;
            bool han = ScalarSets.IsHan(g.Scalar);
            bool boundary = g.IsWhitespace || han || opener || hanUnit && !g.IsPunctuation;
            if (start >= 0 && boundary)
            {
                units.Add(graphemes.Offset(start)..graphemes.Offset(i));
                start = -1;
            }
            if (g.IsWhitespace) { hanUnit = false; continue; }
            if (g.IsPunctuation && start < 0) continue;
            if (start < 0) { start = i; hanUnit = han; }
        }
        if (start >= 0) units.Add(graphemes.Offset(start)..text.Length);
        return units;
    }
}
