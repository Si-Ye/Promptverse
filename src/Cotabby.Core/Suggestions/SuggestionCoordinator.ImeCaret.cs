using Cotabby.Core.Focus;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    private enum CommitCaret { Ready, Missing, SuspectedLag }
    private const int CommitCaretReads = 3;

    /// <summary>Once the commit's text is visible, allow up to two more polls for its coordinates.</summary>
    private async Task<FocusedField?> ReadCommittedCaretAsync(PredictionWork work, FocusedField committed, CancellationToken ct)
    {
        var before = work.Wait.Baseline;
        if (before is null || !before.IsSameField(committed) || FocusIdentity(before) != FocusIdentity(committed)
            || committed.HasSelection || committed.IsSecure)
        {
            LogImeCaret(work, before ?? committed, "NotChecked", "FocusOrTextChanged", 0);
            return null;
        }

        CommitCaret first = default;
        int? expectedOffset = CommittedInsertionOffset(before, committed);
        long started = _clock.GetTimestamp();
        for (int reads = 1; ; reads++)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref _keySequence) != work.Sequence) return null;

            var live = _focus.Refresh(readHostText: true);
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref _keySequence) != work.Sequence) return null;
            if (live is null || live.IsSecure || live.HasSelection || !committed.IsSameField(live)
                || FocusIdentity(committed) != FocusIdentity(live) || committed.Text != live.Text
                || (live.CaretOffset != committed.CaretOffset && live.CaretOffset != expectedOffset))
            {
                LogImeCaret(work, committed, reads == 1 ? "NotChecked" : first.ToString(), "FocusOrTextChanged", reads);
                return null;
            }

            var status = ImeCaretStatus(before, live);
            if (reads == 1) first = status;
            if (status == CommitCaret.Ready)
            {
                string outcome = first switch
                {
                    CommitCaret.Missing => "RecoveredMissing",
                    CommitCaret.SuspectedLag => "RecoveredLag",
                    _ => "Ready",
                };
                LogImeCaret(work, live, first.ToString(), outcome, reads);
                return live;
            }

            if (reads == CommitCaretReads || _clock.GetElapsedTime(started).TotalMilliseconds >= HostPublishPollMs * (CommitCaretReads - 1))
            {
                LogImeCaret(work, live, first.ToString(), status == CommitCaret.Missing ? "Missing" : "UnconfirmedLag", reads);
                // A stale logical offset changes what the request would continue. Wait for the
                // next real key rather than generating against this mismatched range.
                return expectedOffset is { } target && live.CaretOffset != target
                    ? null : live with { CaretIsEstimated = true };
            }
            await Task.Delay(TimeSpan.FromMilliseconds(HostPublishPollMs), _clock, ct).ConfigureAwait(false);
        }
    }

    private static CommitCaret ImeCaretStatus(FocusedField? before, FocusedField live)
    {
        if (live.CaretIsEstimated || live.CaretRect.IsEmpty) return CommitCaret.Missing;
        if (before is not null && CommittedInsertionOffset(before, live) is { } expected && live.CaretOffset != expected)
        {
            return CommitCaret.SuspectedLag;
        }
        if (before is not null && !before.HasSelection && !before.CaretIsEstimated && !before.CaretRect.IsEmpty
            && before.IsSameField(live) && live.CaretSource != CaretGeometrySource.UiaAdjacentText
            && before.CaretOffset < live.CaretOffset && live.PrecedingText.StartsWith(before.PrecedingText, StringComparison.Ordinal)
            && Math.Abs(before.CaretRect.X - live.CaretRect.X) <= 1 && Math.Abs(before.CaretRect.Y - live.CaretRect.Y) <= 1)
        {
            // An editor that scrolls horizontally can keep the caret at the same pixel. It is only
            // confirmed as stale when a later read for the same text reports the new position.
            return CommitCaret.SuspectedLag;
        }
        return CommitCaret.Ready;
    }

    private static int? CommittedInsertionOffset(FocusedField before, FocusedField after)
    {
        int added = after.Text.Length - before.Text.Length;
        if (added <= 0 || before.HasSelection) return null;
        int start = before.PrecedingLength;
        int end = start + added;
        return after.Text.AsSpan(0, start).SequenceEqual(before.Text.AsSpan(0, start))
            && after.Text.AsSpan(end).SequenceEqual(before.Text.AsSpan(start)) ? end : null;
    }

    private void LogImeCaret(PredictionWork work, FocusedField? field, string first, string outcome, int reads) =>
        _logger.LogInformation("IME caret app={App} req={ReqId} first={First} outcome={Outcome} reads={Reads} source={Source}",
            field?.ProcessName ?? "unknown", work.RequestId, first, outcome, reads, field?.CaretSource ?? CaretGeometrySource.Unknown);
}
