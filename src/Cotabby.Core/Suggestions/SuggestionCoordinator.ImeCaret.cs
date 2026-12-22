using System.Globalization;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Text;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    private enum CommitCaret { Ready, Missing, SuspectedLag, EmptyRead, EmptyText, PreviousText, OffsetLag, Preedit }
    private static readonly int[] CommitRetryMs = [30, 60, 120];

    // The hook sees the commit key before the editor replaces its romanized
    // composition. Backspace restores the previous transient signature. Never
    // retain the original letters. The commit check owns the detached steps.
    private Stack<PinyinKeys>? _pinyinSteps;
    private PinyinKeys _lastRemoved;
    private const int MaxPinyinSteps = 64;
    private ITimer? _compositionExpiry;
    private long _compositionVersion;
    private enum ClearCheck { Initial, Retried, Disqualified }
    private ClearCheck _clearCheck;
    private FocusedField? _observedClear;
    private bool _needsClearProof;
    private bool _documentBackspace;
    // A background trigger must not bypass an in-flight or inconclusive commit
    // check. A confirmed read, the next real key or a focus change supersedes it.
    private long _unconfirmedAt = -1;
    private bool WaitingForIme => _ime.IsComposing || _keySequence == _unconfirmedAt;

    private void ClearCompositionSnapshot()
    {
        _compositionVersion++;
        _compositionExpiry?.Dispose();
        _compositionExpiry = null;
        _compositionStart = null;
        _clearCheck = ClearCheck.Initial;
        _observedClear = null;
        _needsClearProof = false;
        _documentBackspace = false;
        _pinyinSteps = null;
        _lastRemoved = default;
    }

    private void ObserveIme(int languageId)
    {
        if (_ime.IsComposing && _ime.LanguageId != languageId)
        {
            ClearCompositionSnapshot();
            _ime.Reset();
        }
        _ime.Observe(languageId);
    }

    private void BeginComposition()
    {
        ClearCompositionSnapshot();
        _compositionStart = _focus.Current;
        if (!_ime.IsChinese || _compositionStart is not { IsSecure: false, HasSelection: false }) return;
        var version = _compositionVersion;
        _compositionExpiry = _clock.CreateTimer(_ =>
        {
            if (!_disposed) Post(() =>
            {
                if (_compositionVersion == version) ClearCompositionSnapshot();
            });
        }, null, TimeSpan.FromSeconds(15), Timeout.InfiniteTimeSpan);
    }

    private readonly record struct PinyinKeys(int Count, int Digest)
    {
        public PinyinKeys Add(char key) => Count >= 0 && char.IsAsciiLetter(key)
            ? new(Count + 1, HashCode.Combine(Digest, char.ToLowerInvariant(key))) : new(-1, 0);

        public static bool IsSeparator(char c) =>
            c is '\'' or '’' or 'ʼ' || char.GetUnicodeCategory(c) is UnicodeCategory.SpaceSeparator or UnicodeCategory.Format;

        public bool Matches(ReadOnlySpan<char> letters, PinyinKeys prefix = default)
        {
            if (Count <= 0) return false;
            foreach (char c in letters)
            {
                if (IsSeparator(c)) continue;
                if (!char.IsAsciiLetter(c)) return false;
                prefix = prefix.Add(c);
            }
            return prefix == this;
        }
    }

    // A page can clear its editor without a focus event. Only a fresh IME
    // refresh *during this composition* can disprove the stale nonempty baseline.
    // Never infer a clear from the replacement text seen after pressing Space.
    private void ObserveClearedInput(FocusedField? live, long sequence)
    {
        // A UIA composition is evidence for the in-flight spelling only. Do not
        // promote this temporary observation into a candidate for generation.
        if (live?.Capabilities.Composing == true)
            live = live with { Capabilities = live.Capabilities with { Composing = false } };
        if (_clearCheck == ClearCheck.Disqualified
            || _compositionStart is not { Text.Length: > 0, FieldId.Length: > 0 } before
            || _pinyinSteps is not { Count: > 0 } steps) return;
        if (before.HasBoundDocument)
        {
            ObserveDocumentClear(before, live, steps.Peek(), sequence);
            return;
        }
        if (string.IsNullOrEmpty(before.BrowserDocumentKey)) return;

        // A single unit published before the caret moves invalidates the cached
        // draft. It cannot establish an empty baseline, even if the new Han
        // happens to start with the entire old draft.
        bool firstOffset = live is { Text.Length: 1, CaretOffset: 0 } && steps.Count == 1;
        if (firstOffset) _needsClearProof = true;

        // Seeing a different target, an unsafe field or unrelated text even once
        // rules out recovery for this composition, including after switching back.
        if (live is null || before.CaretOffset != before.Text.Length
            || FocusIdentity(before) != _focusIdentity
            || InvalidCommitTarget(before, before) is not null || InvalidCommitTarget(before, live) is not null
            || !SameWebInput(before, live) || !IsAvailableIn(before) || !IsAvailableIn(live)
            || !HasVisibleCaret(before) || !HasVisibleCaret(live))
        {
            DisqualifyClear();
            return;
        }
        var keys = steps.Peek();
        var text = live.Text.AsSpan();
        if (live.CaretOffset != live.Text.Length)
        {
            // Chromium can expose just the first letter of its accessible name
            // at offset zero as preedit starts. A match permits waiting only.
            if (firstOffset && _clearCheck == ClearCheck.Initial && _observedClear is null
                && sequence == _keySequence && _lastRemoved == default && keys.Count == 1
                && before.Text != live.Label && !before.Text.EndsWith(live.Text, StringComparison.Ordinal)
                && (keys.Matches(text) || live.Label.Length is > 1 and <= 512
                    && text[0] == live.Label[0] && char.GetUnicodeCategory(text[0]) is
                        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter
                        or UnicodeCategory.TitlecaseLetter or UnicodeCategory.OtherLetter)) return;
            DisqualifyClear();
            return;
        }
        if (live.Text == before.Text && _observedClear is null && !_needsClearProof) return;

        // A later read must independently show an empty value or the complete
        // spelling. A name that happens to match the spelling is ambiguous.
        if (!text.IsEmpty && (_needsClearProof && (live.Text == live.Label || live.Text == live.HelpText)
            || text.Length > 2 * MaxPinyinSteps || !char.IsAsciiLetter(text[0]) || !char.IsAsciiLetter(text[^1])
            || text.StartsWith(before.Text, StringComparison.Ordinal)))
        {
            DisqualifyClear();
            return;
        }
        bool crossedKey = sequence != _keySequence;
        if (crossedKey || !text.IsEmpty && !keys.Matches(text))
        {
            // The editor and the UI queue can straddle a key. A one-key lead
            // or a read crossed by typing justifies one fresh read, never a clear.
            _observedClear = null;
            if (_clearCheck == ClearCheck.Initial && (crossedKey || !text.IsEmpty && keys.Matches(text[..^1])))
            {
                _clearCheck = ClearCheck.Retried;
                ReobserveIme(recheckClear: true);
            }
            else DisqualifyClear();
            return;
        }
        if (!text.IsEmpty && keys.Count < 2) return;

        // Keep the same target and measured position, never the preedit string.
        _observedClear = live with { Text = "", CaretOffset = 0, SampleText = null, SampleWidthPx = null };

        void DisqualifyClear()
        {
            _observedClear = null;
            _clearCheck = ClearCheck.Disqualified;
        }
    }

    // A replaced document tab can reuse the outer window. Only a complete empty editor
    // or this composition's exact spelling in the same inner control is evidence.
    private void ObserveDocumentClear(FocusedField before, FocusedField? live, PinyinKeys keys, long sequence)
    {
        if (live is null || before.NativeWindowHandle == 0 || before.ForegroundWindowHandle == 0
            || before.CaretOffset != before.Text.Length || FocusIdentity(before) != _focusIdentity
            || InvalidCommitTarget(before, before) is not null || InvalidCommitTarget(before, live) is not null
            || !before.MatchesBoundDocument(live) || !IsAvailableIn(before) || !IsAvailableIn(live))
        {
            _observedClear = null;
            _clearCheck = ClearCheck.Disqualified;
            return;
        }
        if (live.Text == before.Text && _observedClear is null) return;
        _observedClear = null;
        if (sequence != _keySequence || live.CaretOffset != live.Text.Length || keys.Count < 1) return;
        if (live.Text.Length != 0 && (keys.Count < 2 || !keys.Matches(live.Text)
            || live.Text.StartsWith(before.Text, StringComparison.Ordinal))) return;
        _observedClear = live with { Text = "", CaretOffset = 0, SampleText = null, SampleWidthPx = null };
    }

    private static bool SameWebInput(FocusedField before, FocusedField live) =>
        before.ProcessName == live.ProcessName && before.ImeLanguageId == live.ImeLanguageId
        && before.Label == live.Label && before.AutomationId == live.AutomationId;

    private static bool HasVisibleCaret(FocusedField field) => !field.CaretIsEstimated
        && FieldReads.IsUsableCaret(FieldReads.NormalizeCaret(field.CaretRect), field.FieldRect);

    // The hook may precede the host edit by a whole syllable. The cached snapshot
    // can still be the baseline or an earlier step of this same composition.
    // Keeping it open never posts a prediction. Conversion must still be verified.
    private bool CanContinuePinyin()
    {
        if (_pinyinSteps is not { Count: > 0 } steps || (_observedClear ?? _compositionStart) is not { } before
            || before.FieldId.Length == 0 || _focus.Current is not { } live
            || steps.Peek().Count <= 0 || live.ImeLanguageId != before.ImeLanguageId
            || InvalidCommitTarget(before, live) is not null)
            return false;
        if (before.Text == live.Text && before.CaretOffset == live.CaretOffset) return true;
        if (CommittedInsertion(before, live) is not { } insertion || insertion.End != live.CaretOffset) return false;
        var text = live.Text.AsSpan(insertion.Start, insertion.End - insertion.Start);
        foreach (var step in steps)
            if (step.Matches(text)) return true;
        return false;
    }

    // Signatures can justify waiting for another read, never submitting the text.
    // Take ownership of the existing bounded stack until the commit check finishes.
    private sealed class PinyinSelection(Stack<PinyinKeys>? steps, PinyinKeys removed, bool afterClear, bool latin = false)
    {
        public bool AfterClear => afterClear;
        public bool Latin => latin;
        public bool MatchesSpelling(string text) => steps is { Count: > 0 } && steps.Peek().Matches(text);
        public int Count => steps is { Count: > 0 } ? steps.Peek().Count : 0;

        public bool CanWait(ReadOnlySpan<char> pending, int converted)
        {
            if (steps is not { Count: > 0 } || Count <= 0) return false;
            if (!pending.IsEmpty && char.IsPunctuation(pending[^1])) pending = pending[..^1];
            int letters = 0;
            foreach (char c in pending)
            {
                if (char.IsAsciiLetter(c)) letters++;
                else if (!PinyinKeys.IsSeparator(c)) return false;
            }
            if (letters == 0) return false;

            // UIA may lag by several letters or still show the last undone spelling.
            if (converted == 0)
            {
                if (removed.Count == letters && removed.Matches(pending)) return true;
                foreach (var step in steps)
                    if (step.Count == letters) return step.Matches(pending);
                return false;
            }

            // Part of the phrase has converted. Verify the remaining letters against
            // the suffix of the same input without retaining the original keys.
            int consumed = Count - letters;
            if (consumed < converted) return false;
            foreach (var step in steps)
                if (step.Count == consumed) return steps.Peek().Matches(pending, step);
            return false;
        }
    }

    // Only the newly inserted span is judged. Existing bilingual text on either
    // side of it and explicit Enter commits do not go through candidate selection.
    private static int ConvertedHanCount(GraphemeString inserted)
    {
        int count = 0;
        foreach (var element in inserted)
        {
            if (ScalarSets.IsHan(element.Scalar)) count++;
            else if (!element.IsAnyOf("，。！？、；：…,.!?;:")) return 0;
        }
        return count;
    }

    private static string? InvalidCommitTarget(FocusedField before, FocusedField live)
    {
        if (live.IsSecure) return "Password";
        if (live.HasSelection) return "Selection";
        if (live.IsOffscreen) return "Offscreen";
        if (live.HostIsPredicting) return "HostPrediction";
        if (!before.IsSameField(live)) return "FieldChanged";
        if (before.HelpText != live.HelpText) return "HelpChanged";
        if (FocusIdentity(before) != FocusIdentity(live)) return "TitleChanged";
        return null;
    }

    // Text, offset and drawing bounds can be published in separate UIA reads. Pin the first
    // real insertion, never follow it into a different edit, and never use the pre-commit text.
    private async Task<FocusedField?> ReadCommittedCaretAsync(PredictionWork work, FocusedField? committed, CancellationToken ct)
    {
        var before = work.Wait.Baseline;
        if (before is null || InvalidCommitTarget(before, before) is not null || before.CaretOffset != before.PrecedingLength)
        {
            LogImeCaret(work, before, "NotChecked", "InvalidBaseline", 0);
            return null;
        }

        CommitCaret? first = null;
        FocusedField? observed = null;
        string? convertedPrefix = null;
        // Read zero is the lightweight publish poll. Subsequent reads require real layout.
        for (int reads = 0; ; reads++)
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref _keySequence) != work.Sequence) return null;
            var live = reads == 0 ? committed : _focus.Refresh(readHostText: true);
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref _keySequence) != work.Sequence) return null;

            FocusedField? Reject(string reason)
            {
                LogImeCaret(work, before, first?.ToString() ?? "NotChecked", reason, reads);
                return null;
            }

            CommitCaret status;
            if (live is null) status = CommitCaret.EmptyRead;
            else if (InvalidCommitTarget(before, live) is { } reason) return Reject(reason);
            else if (work.Pinyin is { AfterClear: true } && (!SameWebInput(before, live) || !IsAvailableIn(live)
                || before.HasBoundDocument && !before.MatchesBoundDocument(live)))
                return Reject("InputChanged");
            else if (live.Capabilities.Composing) status = CommitCaret.Preedit;
            else if (live.Text.Length == 0) status = CommitCaret.EmptyText;
            else if (live.Text == before.Text && live.CaretOffset == before.CaretOffset) status = CommitCaret.PreviousText;
            else
            {
                if (observed is not null && live.Text != observed.Text) return Reject("TextChanged");
                if (CommittedInsertion(before, live) is not { } insertion) return Reject("NotInsertion");
                var (start, end) = insertion;
                var added = new GraphemeString(live.Text[start..end]);
                if (convertedPrefix is not null && !added.Text.StartsWith(convertedPrefix, StringComparison.Ordinal))
                    return Reject("TextChanged");
                int han = ConvertedHanCount(added);
                if (work.Pinyin is { Latin: true } latin)
                {
                    if (!latin.MatchesSpelling(added.Text)) return Reject("UnconfirmedLatin");
                    if (live.CaretOffset != end && live.CaretOffset != before.CaretOffset) return Reject("OffsetChanged");
                    // The Enter key can arrive while UIA still exposes the IME's
                    // syllable separators. Only wait for that exact spelling.
                    // No preedit text can become the prompt, even at the deadline.
                    if (added.Text.Length != latin.Count)
                    {
                        status = CommitCaret.Preedit;
                    }
                    else
                    {
                        observed ??= live;
                        status = live.CaretOffset == end ? ImeCaretStatus(before, live) : CommitCaret.OffsetLag;
                    }
                }
                else if (work.Pinyin is { } pinyin && han == 0)
                {
                    // Repeated romanized text, even when different from the final
                    // key signature, does not prove that conversion has finished.
                    int leadingHan = added.PrefixLength(g => ScalarSets.IsHan(g.Scalar));
                    if (!pinyin.CanWait(added.Text.AsSpan(added.Offset(leadingHan)), leadingHan))
                        return Reject("UnconfirmedConversion");
                    convertedPrefix = added.Prefix(leadingHan);
                    status = CommitCaret.Preedit;
                    first ??= status;
                }
                else
                {
                    if ((convertedPrefix is not null || work.Pinyin is { AfterClear: true } || ReplacesComposerBreak(before, live))
                        && (han == 0 || han > (work.Pinyin?.Count ?? 0)))
                        return Reject("UnconfirmedConversion");
                    observed ??= live;
                    // The window can advance by the entire commit, leaving the same offset.
                    if (live.CaretOffset == end) status = ImeCaretStatus(before, live);
                    else if (live.CaretOffset == before.CaretOffset) status = CommitCaret.OffsetLag;
                    else return Reject("OffsetChanged");
                }
            }
            if (reads == 0) continue;
            first ??= status;
            if (status == CommitCaret.Ready)
            {
                string outcome = first switch
                {
                    CommitCaret.Ready => "Ready",
                    CommitCaret.SuspectedLag => "RecoveredLag",
                    _ => "Recovered" + first,
                };
                LogImeCaret(work, live, first.ToString()!, outcome, reads);
                return live;
            }
            if (reads > CommitRetryMs.Length)
                return Reject(status == CommitCaret.SuspectedLag ? "UnconfirmedLag" : status.ToString());
            await Task.Delay(TimeSpan.FromMilliseconds(CommitRetryMs[reads - 1]), _clock, ct).ConfigureAwait(false);
        }
    }

    private static CommitCaret ImeCaretStatus(FocusedField? before, FocusedField live)
    {
        if (!HasVisibleCaret(live))
            return CommitCaret.Missing;
        if (before is not null && CommittedInsertion(before, live)?.End != live.CaretOffset)
        {
            return CommitCaret.SuspectedLag;
        }
        if (before is not null && !before.HasSelection && !before.CaretIsEstimated && !before.CaretRect.IsEmpty
            && before.IsSameField(live) && live.CaretSource != CaretGeometrySource.UiaAdjacentText
            && Math.Abs(before.CaretRect.X - live.CaretRect.X) <= 1 && Math.Abs(before.CaretRect.Y - live.CaretRect.Y) <= 1)
        {
            // An editor that scrolls horizontally can keep the caret at the same pixel. It is only
            // confirmed as stale when a later read for the same text reports the new position.
            return CommitCaret.SuspectedLag;
        }
        return CommitCaret.Ready;
    }

    private static (int Start, int End)? CommittedInsertion(FocusedField before, FocusedField after)
    {
        if (before.HasSelection || after.HasSelection) return null;
        if (ReplacesComposerBreak(before, after)) return (0, after.Text.Length);
        int start = before.PrecedingLength;
        // Derive the proposed new offset from the unchanged suffix, independently of
        // the provider's possibly lagging offset.
        int end = after.Text.Length - (before.Text.Length - start);
        if (end <= 0 || !after.Text.AsSpan(end).SequenceEqual(before.Text.AsSpan(start))) return null;
        var oldPrefix = before.Text.AsSpan(0, start);
        var newPrefix = after.Text.AsSpan(0, end);
        if (end > start && newPrefix.StartsWith(oldPrefix)) return (start, end);

        // TextPattern retains exactly the last window before the caret, minus a
        // dangling low surrogate at the left edge. Only consider a small commit
        // against a nearly complete window and verify *all* retained UTF-16 units.
        const int window = SuggestionRequestFactory.MaxPrefixChars;
        const int maxShiftedCommit = 256;
        if (end != window && end != window - 1) return null;
        for (int added = Math.Max(1, window - start + 1); added <= maxShiftedCommit; added++)
        {
            int cut = start + added - window;
            bool removesLowSurrogate = char.IsLowSurrogate(oldPrefix[cut]);
            if (removesLowSurrogate != (end == window - 1)) continue;
            if (removesLowSurrogate) cut++;
            if (oldPrefix[cut..].SequenceEqual(newPrefix[..^added])) return (end - added, end);
        }
        return null;
    }

    private static bool ReplacesComposerBreak(FocusedField before, FocusedField after) =>
        before.SingleBreakValueConfirmed && FieldReads.MayHaveComposerBreak(before)
        && before.IsSameField(after) && before.ProcessName == after.ProcessName && after.HasWebText
        && !after.Text.AsSpan().EndsWith(before.Text, StringComparison.Ordinal);

    private void LogImeCaret(PredictionWork work, FocusedField? field, string first, string outcome, int reads) =>
        _logger.LogInformation("IME caret app={App} req={ReqId} first={First} outcome={Outcome} reads={Reads} source={Source}",
            field?.ProcessName ?? "unknown", work.RequestId, first, outcome, reads, field?.CaretSource ?? CaretGeometrySource.Unknown);
}
