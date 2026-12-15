using System.Globalization;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Insertion;
using Cotabby.Core.Spelling;
using Cotabby.Core.Support;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    /// <param name="hold">The hook's hold on keys typed after the accept key, which can give the key back.</param>
    private void Accept(bool all, bool isRepeat, IKeyHold hold, Offer atPress)
    {
        if (_session is not { } session || _sessionField is not { } field)
        {
            GiveBackAcceptKey(hold, "no suggestion was left to accept");
            return;
        }

        var settings = _settings;
        if (_streaming is { Revoked: true })
        {
            EndStream(session.RequestId, "the stream retracted its offer");
            GiveBackAcceptKey(hold, "the stream retracted its offer");
            return;
        }
        string visible = AcceptablePrefix(session, atPress);
        if (string.IsNullOrWhiteSpace(visible) || session.Correction is not null && visible.Length != session.VisibleText.Length)
        {
            CancelSession("the visible offer was lost", remember: false);
            GiveBackAcceptKey(hold, "no usable text was left to accept");
            return;
        }
        // Freeze a live preview on the UI thread before cancelling its work. A
        // late cancellation on the hook thread could cancel the next request.
        if (_streaming is not null)
        {
            _streaming = null;
            _work.Cancel();
        }
        if (session.Correction is { } correction)
        {
            ClearSession();
            // Keep the key for a moment so a quick second press accepts the next suggestion
            // instead of reaching the host as a Tab.
            if (TypoCorrectionReplacementPlanner.Plan(field.PrecedingText, correction.Word,
                    correction.CorrectedWord, requiresTrailingSpace: false) is { } fix)
                OwnAcceptKeyBriefly(field, session.RequestId, field.PrecedingText[..^fix.DeletingUtf16Count] + fix.ReplacementText);
            Chain(() => ApplyCorrectionAsync(correction, requiresTrailingSpace: false, field, session.RequestId, hold: hold));
            return;
        }

        bool doubleTapApplies = settings.DoubleTapAcceptsAll
            && !isRepeat
            && !ShortcutResolver.OverridesAcceptAll(field.ProcessName, settings.ShortcutOverrides);
        double now = Now();
        if (!all && doubleTapApplies && _doubleTap.ConsumeDoubleTap(session.RequestId, now))
        {
            all = true;
        }
        _doubleTap.Reset();

        string chunk = all
            ? visible
            : settings.Granularity == AcceptanceGranularity.Phrase
                ? AcceptanceChunker.NextPhrase(visible, settings.AcceptPunctuationWithWord)
                : AcceptanceChunker.NextChunk(visible, settings.AcceptPunctuationWithWord);
        if (chunk.Length == 0) chunk = visible;
        if (settings.AddSpaceAfterAccept) chunk = AcceptanceChunker.ConsumingTrailingSpace(chunk, visible);

        var next = session.Advancing(chunk.Length);
        bool exhausted = next.IsExhausted;
        bool firstChunk = !_sessionAcceptedAny;

        string expected = _expectedPreceding;
        string insertion = AcceptanceChunker.InsertionChunk(chunk, expected);
        if (exhausted && settings.AddSpaceAfterAccept) insertion = AcceptanceChunker.AppendingTrailingSpace(insertion);
        var accepted = new AcceptedChunk(
            session.RequestId, field, expected, chunk, insertion, exhausted, firstChunk, _keySequence, hold);
        _expectedPreceding = expected + insertion;
        _pendingInsertChars += insertion.Length;
        // The next key is counted against a read taken before this insertion.
        if (_publishBaseline is not null) _expectedDelta += insertion.Length;

        if (exhausted)
        {
            ClearSession();
            // Keep owning the accept key so a fast follow-up press is queued for the
            // continuation instead of leaking into the host. Only when a continuation will be asked for.
            if (SuggestionRequestFactory.ShouldGenerate(_expectedPreceding, settings.SuggestWithinWords))
            {
                OwnAcceptKeyBriefly(field, session.RequestId, _expectedPreceding);
            }
        }
        else
        {
            _session = next;
            _sessionOffset += chunk.Length;
            _sessionAcceptedAny = true;
            // The next chunk may only fit after the host has moved the caret.
            if (!_overlay.Update(next.VisibleText)) _offer = null;
            else PublishOffer();
            if (!all && doubleTapApplies) _doubleTap.RecordWordAccept(session.RequestId, now);
        }

        Chain(() => InsertAcceptedAsync(accepted));
    }

    // A queued reflow can widen or narrow the ghost. Intersect the two actual frames,
    // accounting for matching keys or earlier accepts already consumed on the dispatcher.
    private string AcceptablePrefix(SuggestionSession session, Offer atPress)
    {
        string visible = DrawnPrefix(session.VisibleText);
        int advanced = _sessionOffset - atPress.Offset;
        if (advanced < 0 || advanced >= atPress.Drawn.Length) return "";
        int limit = visible.AsSpan().CommonPrefixLength(atPress.Drawn.AsSpan(advanced));
        if (limit == session.PredictedText.Length) return visible;
        // A new token may extend the last old glyph with a selector or combining mark.
        int end = 0;
        while (end < limit)
        {
            int next = end + StringInfo.GetNextTextElementLength(session.PredictedText.AsSpan(end));
            if (next > limit) break;
            end = next;
        }
        return visible[..end];
    }

    /// <summary>Runs edits of the field one after another on the thread pool.</summary>
    private void Chain(Func<Task> edit) =>
        _insertChain = _insertChain.ContinueWith(_ => edit(), TaskScheduler.Default).Unwrap();

    /// <summary>One accept, decided on the UI context and carried out on the thread pool.</summary>
    private sealed record AcceptedChunk(
        string RequestId, FocusedField OfferedIn, string ExpectedPreceding, string Chunk, string Insertion,
        bool Exhausted, bool FirstChunk, long KeySequence, IKeyHold? Hold);

    private bool UsableTarget(FocusedField offered, FocusedField live, TypoCorrection? correction) =>
        !_disposed && TypingPrediction.IsSameCaretPlace(offered, live) && IsAvailableIn(live)
        && (offered.IsNotepadDocument ? offered.MatchesNotepadEditor(live) : !live.IsNotepadDocument)
        && StyleFor(live, correction) is not null;

    private Task<SuggestionEdit> ApplyEditAsync(FocusedField field, int deleteCount, string text, TypoCorrection? correction,
        long? sequence = null) =>
        _inserter.ApplySuggestionAsync(field, deleteCount, text, live =>
            (!field.IsNotepadDocument || sequence is null || Interlocked.Read(ref _keySequence) == sequence)
            && UsableTarget(field, live, correction)
            && SuggestionSessionReconciler.IsPublished(field.PrecedingText, live.PrecedingText));

    private async Task<FocusedField?> ReadAcceptTargetAsync(AcceptedChunk accepted)
    {
        var offered = accepted.OfferedIn;
        long started = _clock.GetTimestamp();
        for (int waited = 0; ; waited += TypedAheadPollMs)
        {
            var field = _focus.Refresh(readHostText: true);
            if (offered.IsNotepadDocument && (_clock.GetElapsedTime(started).TotalMilliseconds > HostPublishCeilingMs
                || accepted.KeySequence != Interlocked.Read(ref _keySequence))) return null;
            if (field is null || !UsableTarget(offered, field, null)) return null;
            if (SuggestionSessionReconciler.IsPublished(accepted.ExpectedPreceding, field.PrecedingText)) return field;
            if (waited >= HostPublishCeilingMs || !SuggestionSessionReconciler.IsPublishing(
                    offered.PrecedingText, accepted.ExpectedPreceding, field.PrecedingText)) return null;
            offered = field;
            await Task.Delay(TimeSpan.FromMilliseconds(TypedAheadPollMs), _clock).ConfigureAwait(false);
        }
    }

    private async Task InsertAcceptedAsync(AcceptedChunk accepted)
    {
        try
        {
            // Each word was checked against the ones before it landing, so once one fails the rest
            // of the same suggestion would land with a gap.
            if (Volatile.Read(ref _abandonedAccept) == accepted.RequestId)
            {
                GiveBackAcceptKey(accepted.Hold, "an earlier word of the suggestion was not accepted");
                return;
            }

            // The text goes where the caret is, so it is only sent if the caret is still where the
            // suggestion was shown.
            FocusedField? field;
            try { field = await ReadAcceptTargetAsync(accepted).ConfigureAwait(false); }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "The visible anchor could not be checked before accepting.");
                AbandonAccept(accepted, "the visible anchor could not be checked before the accept");
                GiveBackAcceptKey(accepted.Hold, "the visible anchor could not be checked before the accept");
                return;
            }
            if (field is null)
            {
                AbandonAccept(accepted, "the caret left the suggestion before the accept");
                GiveBackAcceptKey(accepted.Hold, "the caret left the suggestion before the accept");
                return;
            }

            // Notepad can acknowledge input before publishing it, even when two
            // characters eventually arrive in the wrong order. Do not speculate
            // on that unverified draft or let the next Tab act on it.
            if (!field.IsNotepadDocument && accepted.Exhausted && accepted.Insertion.Length > 0)
            {
                Post(() =>
                {
                    if (_keySequence == accepted.KeySequence && _ownership?.RequestId == accepted.RequestId)
                        PrefetchAfterAccept(field, accepted.ExpectedPreceding + accepted.Insertion, accepted.RequestId);
                });
            }
            var edit = accepted.Insertion.Length == 0 ? SuggestionEdit.Stale
                : await ApplyEditAsync(field, 0, accepted.Insertion, null, accepted.KeySequence).ConfigureAwait(false);
            if (edit is not (SuggestionEdit.Applied or SuggestionEdit.Submitted))
            {
                AbandonAccept(accepted, "insertion failed");
                if (edit == SuggestionEdit.Stale) GiveBackAcceptKey(accepted.Hold, "the target changed before insertion");
                return;
            }
            if (field.IsNotepadDocument || edit == SuggestionEdit.Submitted)
            {
                var receipt = accepted with
                {
                    OfferedIn = field,
                    ExpectedPreceding = field.PrecedingText + accepted.Insertion,
                };
                if (await ReadAcceptTargetAsync(receipt).ConfigureAwait(false) is null)
                {
                    _logger.LogWarning("The editor did not confirm the insertion for {ReqId}.", accepted.RequestId);
                    AbandonAccept(accepted, "the editor did not confirm the exact insertion");
                    return;
                }
            }
            Metrics.RecordAccepted(accepted.Chunk, accepted.FirstChunk);
            _logger.LogInformation(
                "Accepted req={ReqId} chars={Chars} exhausted={Exhausted}",
                accepted.RequestId, accepted.Insertion.Length, accepted.Exhausted);
            _logger.LogDebug(
                "Accepted text req={ReqId} \"{Inserted}\"", accepted.RequestId, LogText.Escape(accepted.Insertion));

            if (accepted.Exhausted)
            {
                Post(() =>
                {
                    _lastAcceptedTail = new AcceptedTail(accepted.Chunk, field.PrecedingText);
                    // A key typed since then already counted this insertion and asked for its own prediction.
                    if (_keySequence != accepted.KeySequence) return;
                    SetPublishBaseline(field, accepted.Insertion.Length);
                    SchedulePrediction(typed: null);
                });
                return;
            }

            await ReanchorAsync(accepted.RequestId, PostInsertSettleMs).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Accept failed for {ReqId}.", accepted.RequestId);
            AbandonAccept(accepted, "accept failed");
        }
        finally
        {
            Post(() => _pendingInsertChars -= accepted.Insertion.Length);
        }
    }

    private void AbandonAccept(AcceptedChunk accepted, string reason)
    {
        Volatile.Write(ref _abandonedAccept, accepted.RequestId);
        WithdrawOffer(accepted.RequestId, reason);
    }

    private void WithdrawOffer(string requestId, string reason)
    {
        // Release the hook's ownership before the hold replays a second Tab, even on a busy UI.
        ReleaseOwnership(requestId);
        if (_offer is { } offer && offer.RequestId == requestId)
            Interlocked.CompareExchange(ref _offer, null, offer);
        Post(() =>
        {
            // A newer suggestion may already show, and this failure says nothing about it.
            if (_session is { } current && current.RequestId != requestId) return;
            CancelSession(reason, remember: false);
        });
    }

    /// <summary>
    /// Hands the accept key to the host after all, when the accept inserted nothing. Upstream
    /// passes the key through then, so a Tab the suggestion did not use still moves focus or
    /// indents. Keys typed after it are still held, so it reaches the host ahead of them.
    /// </summary>
    /// <remarks>
    /// A failed insertion keeps the key: it may have typed part of the text before it failed.
    /// </remarks>
    private void GiveBackAcceptKey(IKeyHold? hold, string reason)
    {
        if (hold is null) return;
        _logger.LogDebug("Accept key given back to the host: {Reason}.", reason);
        hold.GiveBackKey();
    }

    /// <summary>
    /// Swaps the typo for its fix. The edit is planned against the live text, and once it starts
    /// it is not cancelled, because a cancelled edit would leave the word deleted. An offered fix is
    /// only applied in the field it was offered in, still holding the text it was offered for.
    /// </summary>
    /// <param name="keySequence">For an automatic fix, the key it was decided after. A later key skips it.</param>
    /// <param name="hold">For an offered fix, the hook's hold behind its accept key, which gets the key back when nothing is fixed.</param>
    private async Task ApplyCorrectionAsync(
        TypoCorrection correction, bool requiresTrailingSpace, FocusedField offered, string requestId,
        long? keySequence = null, IKeyHold? hold = null)
    {
        bool attempted = false;
        bool applied = false;
        try
        {
            if (_focus.Refresh(readHostText: true) is not { } field || !UsableTarget(offered, field, correction)
                || !SuggestionSessionReconciler.IsPublished(offered.PrecedingText, field.PrecedingText)) return;
            var plan = TypoCorrectionReplacementPlanner.Plan(
                field.PrecedingText, correction.Word, correction.CorrectedWord, requiresTrailingSpace);
            if (plan is not { } fix) return;
            // The user kept typing after the word: deleting it now would take their new keys with it.
            if (keySequence is { } decidedAt && Interlocked.Read(ref _keySequence) != decidedAt) return;
            attempted = true;
            var edit = await ApplyEditAsync(field, fix.DeletingUtf16Count, fix.ReplacementText, correction).ConfigureAwait(false);
            if (edit != SuggestionEdit.Applied)
            {
                attempted = edit != SuggestionEdit.Stale;
                _logger.LogInformation("The typo fix could not be applied.");
                return;
            }
            applied = true;
            // The edit publishes asynchronously. Predicting before it lands could offer the same fix again.
            Post(() =>
            {
                SetPublishBaseline(field);
                SchedulePrediction(typed: null, requiresTextChange: true);
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Applying a correction failed.");
        }
        finally
        {
            if (!applied && keySequence is null)
            {
                WithdrawOffer(requestId, "the correction was not applied");
                if (!attempted) GiveBackAcceptKey(hold, "the word to correct changed");
            }
        }
    }

    /// <summary>Moves the ghost to the caret once the host has published an insert or a typed key.</summary>
    private async Task ReanchorAsync(string requestId, int settleMs)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(settleMs), _clock).ConfigureAwait(false);
        var after = _focus.Refresh(readHostText: true);
        RecordHistory(after);
        Post(() =>
        {
            if (_session is not { } live || live.RequestId != requestId) return;
            if (after is null || !IsStillAtOffer(after))
            {
                CancelSession("the remainder has no usable caret", remember: false);
                return;
            }
            var style = StyleFor(after, live.Correction);
            if (style is null || !_overlay.Show(live.VisibleText, after.CaretRect, style.Value, after))
            {
                CancelSession("the remainder has no visible layout at the new caret");
                return;
            }
            _sessionField = after;
            PublishOffer();
        });
    }
}
