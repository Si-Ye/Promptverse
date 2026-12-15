using Cotabby.Core.Support;
using Cotabby.Core.Text;

namespace Cotabby.Core.Suggestions;

/// <summary>
/// Decides which streamed text can show now. A streamed render must strictly extend what is
/// already on screen. The coordinator withdraws a suggestion when a later normalized
/// result no longer confirms its content.
/// </summary>
public static class StreamedGhostTextPolicy
{
    /// <summary>
    /// The partial without an unfinished last word. Accepting stops generation, so keeping "ag"
    /// from "world ag" would turn a fragment into the next word offered. Characters already
    /// shown are never taken back, and a closing quote completes the word it closes.
    /// </summary>
    public static string CompletedBufferedPrediction(string text, int visibleCharacterCount)
    {
        var graphemes = new GraphemeString(text);
        int visible = Math.Clamp(visibleCharacterCount, 0, graphemes.Count);
        int end = graphemes.Count;
        while (end > visible && CjkSpacing.IsModelSpace(graphemes[end - 1])) end--;
        if (end == 0 || !CjkSpacing.MayJoinNext(graphemes[end - 1])) end = graphemes.Count;
        if (visible >= end) return graphemes.Prefix(end);
        var last = graphemes[end - 1];
        if (!(last.IsLetter || last.IsNumber || last.Is('_') || CaretWordContext.IsConnector(last))) return graphemes.Prefix(end);

        int tokenStart = end;
        while (tokenStart > 0 && graphemes[tokenStart - 1] is { IsWhitespace: false, IsNewline: false }) tokenStart--;
        var first = graphemes[tokenStart];
        if ((last.Is('\'') && first.Is('\'')) || (last.Is('’') && first.Is('‘'))) return graphemes.Prefix(end);

        // A Chinese clause can be complete even when the next clause follows without a space.
        const string clauseEnds = "，、；：" + SentenceBoundaryClassifier.CjkSentenceTerminators;
        int completed = tokenStart;
        for (int i = end - 1; i >= tokenStart; i--)
        {
            if (!graphemes[i].IsAnyOf(clauseEnds)) continue;
            completed = i + 1;
            while (completed < end && graphemes[completed].IsAnyOf(SentenceBoundaryClassifier.ClosingPunctuation))
            {
                completed++;
            }
            break;
        }
        // A run of Han has no word spaces. After four complete elements a short
        // prefix can be read. Keep the last element buffered, since a variation
        // selector can still follow it. Grow in groups instead of flashing each token.
        int run = end;
        while (run > completed && ScalarSets.IsHan(graphemes[run - 1].Scalar)) run--;
        if (end - run >= 4 && end - visible >= 3) completed = end - 1;
        return graphemes.Prefix(Math.Max(visible, completed));
    }

    /// <summary>True when <paramref name="candidate"/> is longer than what shows and begins with it.</summary>
    public static bool IsRenderableExtension(string candidate, string? currentlyRendered)
    {
        if (candidate.Length == 0) return false;
        if (string.IsNullOrEmpty(currentlyRendered)) return true;
        return GraphemeString.CountOf(candidate) > GraphemeString.CountOf(currentlyRendered)
            && candidate.StartsWith(currentlyRendered, StringComparison.Ordinal);
    }
}
