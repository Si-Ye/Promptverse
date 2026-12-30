using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Overlay;
using Cotabby.Core.Support;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    /// <param name="streamed">True for a partial that later partials and the final answer may grow.</param>
    private void Present(
        string requestId, FinalCompletion completion, FocusedField field, int latencyMs, long sequence,
        long focusEpoch, CancellationToken ct, TypoCorrection? correction = null, PartialStream? streamed = null, bool prefetch = true)
    {
        // Completion can sit in the dispatcher after the worker has disposed its cancellation source.
        if (!InUiVisit(focusEpoch) || !MayShow(field))
        {
            if (IsStreaming(requestId)) EndStream(requestId, "the field is no longer available");
            return;
        }
        // The final answer of a streamed request takes over the suggestion its partials built.
        if (streamed is null && IsStreaming(requestId))
        {
            if (ct.IsCancellationRequested || _keySequence != sequence || _streaming!.Revoked
                || _focusIdentity.Length > 0 && FocusIdentity(field) != _focusIdentity)
                EndStream(requestId, "the final answer is stale");
            else ReplaceStream(completion, field, prefetch);
            return;
        }
        // A key handled after the work finished can no longer cancel it, so the sequence is checked too.
        if (ct.IsCancellationRequested || _session is not null || _keySequence != sequence) return;
        // Focus may have moved to another field in the same app while this was decided.
        if (_focusIdentity.Length > 0 && FocusIdentity(field) != _focusIdentity) return;

        var session = new SuggestionSession
        {
            RequestId = requestId,
            PredictedText = completion.Predicted,
            FirstOfferLength = completion.FirstOfferLength,
            ShowFollowingWords = _settings.ShowFollowingWords,
            AcceptPunctuationWithWord = _settings.AcceptPunctuationWithWord,
            Correction = correction,
        };
        string text = session.VisibleText;
        var preceding = field.PrecedingText;
        if (IsDismissed(field, text))
        {
            _logger.LogInformation("Request {ReqId} dropped because the user dismissed it here.", requestId);
            return;
        }
        // Only this editor can still be publishing its previous acceptance.
        if (_lastAcceptedTail is { } tail && tail.Identity == FocusIdentity(field)
            && AcceptanceChunker.IsStaleAcceptanceEcho(completion.Predicted, tail.Text, preceding, tail.PrecedingText))
        {
            Diagnostics.Record(InputSignal.Filtered);
            _logger.LogInformation("Request {ReqId} dropped as an echo of the last accepted chunk.", requestId);
            return;
        }
        var style = StyleFor(field, correction);
        if (style is null || !_overlay.Show(text, field.CaretRect, style.Value, field))
        {
            Diagnostics.Record(style is null ? InputSignal.NoCaret : InputSignal.NoLayout);
            ResetAcceptKeyState();
            _logger.LogInformation("Suggestion not shown req={ReqId} reason={Reason}", requestId,
                style is null ? "no safe caret position for inline text" : "no visible layout at the caret");
            return;
        }
        if (!InUiVisit(focusEpoch) || !MayShow(field))
        {
            _overlay.Hide();
            return;
        }
        if (streamed is not null && (!CompletionContentPolicy.HasWordContent(DrawnPrefix(text))
            || !TryPublishPreview(streamed, completion.Predicted)))
        {
            _overlay.Hide();
            return;
        }
        _lastAcceptedTail = null;

        _session = session;
        _sessionOffset = 0;
        _sessionField = field;
        // An unconfirmed preview must not return from the anchor cache.
        if (correction is null && streamed is null) _anchors.Record(FocusIdentity(field), preceding, completion.Predicted);
        _sessionAcceptedAny = false;
        _sessionPrefetched = false;
        _expectedPreceding = preceding;
        _streaming = streamed;
        PublishOffer(correction is null && _ownership is { } previous && MatchesContinuation(previous, field)
            ? new Handoff(previous.RequestId, previous.ExpiresAt, previous.AcceptWord) : null);
        if (correction is null) Metrics.RecordShown(latencyMs);
        Diagnostics.Record(InputSignal.Shown);
        _logger.LogInformation("Suggestion shown req={ReqId} latency={Ms}ms chars={Chars} style={Style}",
            requestId, latencyMs, text.Length, style);
        _logger.LogDebug("Suggestion text req={ReqId} \"{Text}\"", requestId, LogText.Escape(text));

        _ = WatchSessionAsync(requestId);
        // A partial is still growing, so the words after it are not known yet.
        if (streamed is null && prefetch) PrefetchContinuation(session, atOffer: true);

        // Consume the held key only in the first edit's target. A suggestion generated
        // for a different draft can never inherit the user's follow-up Tab.
        if (Interlocked.Exchange(ref _ownership, null) is { Hold: { } held } owned)
        {
            if (_offer is { } offer && CanInherit(offer, owned.RequestId))
                PostAccept(offer, all: false, isRepeat: true, held, CanSeeOffer(offer), Now(), inherited: true);
            else ReturnContinuationKey(held);
        }
    }

    /// <summary>
    /// Drops the suggestion when the caret leaves the place it was offered at. A click elsewhere in
    /// the same app raises no key and often no focus event, so the field is checked while it shows.
    /// </summary>
    private async Task WatchSessionAsync(string requestId)
    {
        bool failedBefore = false;
        long shownAt = _clock.GetTimestamp();
        while (!_disposed)
        {
            await Task.Delay(SessionWatchInterval(shownAt), _clock).ConfigureAwait(false);
            try
            {
                // A scroll can preserve text, caret offset and keyboard focus. Read the actual
                // drawing geometry too, including the provider's active caret and visible line.
                var live = _focus.Refresh(readHostText: true);
                var watching = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Post(() =>
                {
                    // A check that throws would otherwise leave this loop waiting forever.
                    try
                    {
                        bool current = _session?.RequestId == requestId;
                        if (current && live?.HostIsPredicting == true)
                        {
                            CancelSession("the app shows its own suggestion");
                            current = false;
                        }
                        else if (current && !IsStillAtOffer(live))
                        {
                            // A pending edit still owns its final read. Do not redraw
                            // at a half-published caret or treat it as an accept target.
                            if (!AwaitingInsertedCaret(live))
                            {
                                CancelSession("the caret left the suggestion");
                                current = false;
                            }
                        }
                        else if (current && live is not null)
                        {
                            var session = _session!;
                            var style = StyleFor(live, session.Correction);
                            if (style is null)
                            {
                                CancelSession("the suggestion has no trustworthy visible anchor");
                                current = false;
                            }
                            else if (_sessionField is { } previous && GeometryChanged(previous, live))
                            {
                                if (!_overlay.Show(session.VisibleText, live.CaretRect, style.Value, live))
                                {
                                    CancelSession("the suggestion no longer fits at the visible caret");
                                    current = false;
                                }
                                else
                                {
                                    _sessionField = live;
                                    PublishOffer();
                                }
                            }
                            else if (_overlay.IsObscured)
                            {
                                Diagnostics.Record(InputSignal.Obscured);
                                CancelSession("another window covers the suggestion", remember: false);
                                current = false;
                            }
                            else _sessionField = live;
                        }
                        watching.SetResult(current);
                    }
                    catch (Exception ex)
                    {
                        watching.SetException(ex);
                    }
                });
                if (!await watching.Task.ConfigureAwait(false)) return;
            }
            catch (Exception ex)
            {
                // The next check runs as usual, and ends the watch once the suggestion is gone.
                if (!failedBefore) _logger.LogWarning(ex, "Checking suggestion {ReqId} against the field failed.", requestId);
                failedBefore = true;
                Post(() =>
                {
                    if (_session?.RequestId == requestId) CancelSession("the visible anchor could not be refreshed");
                });
            }
        }
    }

    /// <summary>
    /// Every read of the field costs the host a round trip, so a suggestion nobody has typed near
    /// for a while is checked less often. A key, or a new suggestion, brings the checks back.
    /// </summary>
    private TimeSpan SessionWatchInterval(long shownAt)
    {
        long active = Math.Max(shownAt, Volatile.Read(ref _lastKeyAt));
        return TimeSpan.FromMilliseconds(
            _clock.GetElapsedTime(active) < SessionWatchIdleAfter ? SessionWatchMs : SessionWatchIdleMs);
    }

    // Chromium can publish exactly the just-inserted text while the caret is
    // still at its old end. Only the background watch may defer that observation.
    // Reanchoring after the edit and every subsequent accept still require the
    // real offset and unchanged suffix.
    private bool AwaitingInsertedCaret(FocusedField? live)
    {
        if (!_sessionAcceptedAny || _pendingInsertChars <= 0 || _sessionField is not { } before
            || live is null || live.HasSelection || live.IsSecure || live.HostIsPredicting || live.IsOffscreen
            || _clock.GetElapsedTime(Volatile.Read(ref _lastKeyAt)).TotalMilliseconds >= HostPublishCeilingMs)
            return false;

        return before.CaretOffset == before.Text.Length && live.CaretOffset == before.CaretOffset
            && live.Text.Length == before.Text.Length + _pendingInsertChars && live.Text == _expectedPreceding
            && live.Text.StartsWith(before.Text, StringComparison.Ordinal)
            && before.HasWebText && before.FieldId.Length > 0
            && !string.IsNullOrEmpty(before.BrowserDocumentKey) && before.IsSameField(live)
            && SameWebInput(before, live) && FocusIdentity(before) == FocusIdentity(live)
            && before.ForegroundWindowHandle == live.ForegroundWindowHandle
            && before.NativeWindowHandle == live.NativeWindowHandle
            && HasVisibleCaret(live) && IsAvailableIn(live) && StyleFor(live, null) is not null;
    }

    // The provider read is done off-thread. A focus or protection change can
    // still arrive while the dispatcher is waiting to paint this frame.
    private bool MayShow(FocusedField field) =>
        IsAvailableIn(field) && _focus.Current is { } live
        && FieldSafetyPolicy.SameTarget(field, live) && IsAvailableIn(live);

    private bool IsStillAtOffer(FocusedField? live) =>
        live is not null && _sessionField is { } offeredIn && TypingPrediction.IsSameCaretPlace(offeredIn, live)
        && IsAvailableIn(live)
        && (SuggestionSessionReconciler.IsPublished(_expectedPreceding, live.PrecedingText)
            || (_pendingInsertChars > 0 || _clock.GetElapsedTime(Volatile.Read(ref _lastKeyAt)).TotalMilliseconds < HostPublishCeilingMs)
                && SuggestionSessionReconciler.IsPublishing(offeredIn.PrecedingText, _expectedPreceding, live.PrecedingText));

    private static bool GeometryChanged(FocusedField before, FocusedField after) =>
        before.CaretRect != after.CaretRect || before.FieldRect != after.FieldRect
        || before.CaretLineRect != after.CaretLineRect || before.IsSingleLine != after.IsSingleLine
        || before.HostFontName != after.HostFontName || before.HostFontSizePt != after.HostFontSizePt
        || before.HostFontWeight != after.HostFontWeight || before.HostIsItalic != after.HostIsItalic
        || before.HostHasDarkBackground != after.HostHasDarkBackground;

    private bool IsDismissed(FocusedField field, string text) =>
        _dismissals.Suppresses(DismissalScope(field), field.PrecedingText, field.TrailingText, text, Now());

    private OverlayStyle? StyleFor(FocusedField field, TypoCorrection? correction) =>
        OverlayStylePolicy.StyleFor(_settings.DisplayMode, field, correction is not null);

    private string DrawnPrefix(string visible) =>
        _overlay.VisiblePrefixLength is { } length ? visible[..Math.Clamp(length, 0, visible.Length)] : visible;

    // Geometry changes, stream growth and a confirming final frame republish
    // the same session. Only an initial presentation can create a new link.
    private void PublishOffer() =>
        PublishOffer(_offer is { } prior && prior.RequestId == _session!.RequestId ? prior.Link : null);

    private void PublishOffer(Handoff? link)
    {
        var settings = _settings;
        var process = _sessionField?.ProcessName;
        var word = AcceptWordKeyFor(process);
        if (link is not null && (_sessionOffset != 0 || _sessionAcceptedAny
            || word != link.Word || _clock.GetTimestamp() >= link.ExpiresAt)) link = null;
        _offer = new Offer(
            _session!.RequestId,
            word,
            ShortcutResolver.AcceptAll(process, settings.ShortcutOverrides, settings.AcceptAll),
            _sessionOffset, DrawnPrefix(_session.VisibleText), link, _overlay.CapturePressVisibility(), _uiFocusEpoch);
    }

    private void ClearSession()
    {
        _session = null;
        _streaming = null;
        _sessionField = null;
        _offer = null;
        _overlay.Hide();
    }

    /// <param name="remember">
    /// Keep the suggestion so Backspace or retyping can bring it back, as upstream does with every
    /// suggestion it invalidates. A dismissed one is not kept.
    /// </param>
    private void CancelSession(string reason, bool remember = true, bool keepOwnership = false)
    {
        ForgetPendingInput();
        if (_session is not null) _logger.LogInformation("Suggestion cleared ({Reason}).", reason);
        if (remember && _streaming is null && _session is { Correction: null } dying && _sessionField is { } offeredIn)
        {
            _anchors.Record(FocusIdentity(offeredIn), _expectedPreceding, dying.PredictedText);
        }
        ResetAcceptKeyState(keepOwnership);
        ClearSession();
        _prediction = null;
        _work.Cancel();
        // Typing through to the end clears the session without coming here, which keeps its continuation.
        CancelPrefetch();
    }

    private void ResetAcceptKeyState(bool keepOwnership = false)
    {
        _doubleTap.Reset();
        if (!keepOwnership) ReleaseOwnership();
    }
}
