using Cotabby.Core.Focus;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Text;

namespace Cotabby.Core.Context;

/// <summary>
/// Decides which copied text, if any, may go into a prompt. An accepted verdict is reused while
/// the host and the clipboard stay the same, which keeps the head of the prompt stable for the
/// engine. A rejected one is checked again, because more typing can make it relevant.
/// </summary>
public sealed class ClipboardContextSource(IClipboardReader reader, TimeProvider clock)
{
    // Predictions overlap briefly when one replaces another, so the filter and its memo share a lock.
    private sealed class Visit(TimeProvider clock)
    {
        internal readonly ClipboardRelevanceFilter Filter = new(clock);
        internal Verdict? Cached;
    }

    private Visit _visit = new(clock);

    /// <summary>A verdict holds for the field it was judged in. Another field judges the clipboard against its own text.</summary>
    private sealed record Verdict(FocusedField Field, uint SequenceNumber, string Text);

    // The dispatcher must never wait for a clipboard read to finish.
    public void Clear() => Interlocked.Exchange(ref _visit, new Visit(clock));

    public string? For(FocusedField field)
    {
        var visit = Volatile.Read(ref _visit);
        lock (visit)
        {
            if (visit != Volatile.Read(ref _visit) || !FieldSafetyPolicy.Allows(field))
            {
                visit.Cached = null;
                return null;
            }
            uint sequence = reader.SequenceNumber;
            if (visit.Cached is { } verdict && FieldSafetyPolicy.SameTarget(verdict.Field, field) && verdict.SequenceNumber == sequence)
            {
                // A stable sequence avoids a second OS read, not the expiry or relevance check.
                var filtered = visit.Filter.Filter(verdict.Text, sequence, SuggestionRequestFactory.Prefix(field));
                return visit == Volatile.Read(ref _visit) ? filtered : null;
            }

            string copied = ScalarSets.TrimWhitespaceAndNewlines(reader.ReadText() ?? "");
            string? relevant = visit.Filter.Filter(
                copied.Length == 0 ? null : copied, sequence, SuggestionRequestFactory.Prefix(field));
            visit.Cached = relevant is null ? null : new Verdict(field, sequence, relevant);
            return visit == Volatile.Read(ref _visit) ? relevant : null;
        }
    }
}
