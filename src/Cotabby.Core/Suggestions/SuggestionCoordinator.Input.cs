using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Support;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    private void OnFocusChanged(object? sender, FocusedField? field)
    {
        bool unavailable = field is null || field.ProcessId <= 0 || field.HasSelection || field.HostIsPredicting
            || field.IsOffscreen || !FieldSafetyPolicy.Allows(field);
        var next = unavailable ? null : FocusIdentity(field!);
        long epoch;
        lock (_focusGate)
        {
            if (next is null || next != _eventTarget)
                Interlocked.Increment(ref _focusEpoch);
            _eventTarget = next;
            epoch = _focusEpoch;
        }
        Post(() =>
        {
            if (!StillFocused(epoch)) return;
            bool interrupted = _uiFocusEpoch != epoch;
            _uiFocusEpoch = epoch;
            RecordHistory(field);
            int pid = field?.ProcessId ?? 0;
            string previousIdentity = _focusIdentity;
            _focusIdentity = field is null ? "" : FocusIdentity(field);
            if (previousIdentity != _focusIdentity) _unconfirmedAt = -1;
            _identityReadAt = _clock.GetTimestamp();
            _closedField = null;
            if (interrupted || previousIdentity != _focusIdentity || unavailable)
            {
                _ime.Reset();
                ClearCompositionSnapshot();
                _clipboard?.Clear();
                _screen?.Stop();
                if (!unavailable) PrewarmField(field);
                else
                {
                    CancelPrewarm();
                    ForgetPendingInput();
                }
            }
            ObserveIme(field?.ImeLanguageId ?? 0);
            TrackScreen(field);
            bool sameHost = pid != 0 && (_focusedPid == 0 || pid == _focusedPid);
            _focusedPid = pid;
            // An unnamed editor can change conversations without changing its process.
            bool sameField = previousIdentity.Length == 0 || previousIdentity == _focusIdentity;
            if (!interrupted && !unavailable && sameHost && sameField && (_sessionField is null || _sessionField.IsSameField(field!))) return;
            SetPublishBaseline(null);
            CancelSession("focus moved");
            CancelPrefetch();
            _anchors.Clear();
        });
    }

    // A second down may wait behind the first edit without ever being raised.
    // Bind it to this frame here, before KeyHold queues the event. Modifier
    // matching still runs when the preceding modifier events have been delivered.
    private IKeyPressSnapshot? CaptureHeldPress(int virtualKey)
    {
        if (virtualKey == 0) return null;
        var owner = _ownership;
        if (_offer is { } offer)
        {
            if (offer.AcceptWord.VirtualKey != virtualKey && offer.AcceptAll.VirtualKey != virtualKey) return null;
            double time = Now();
            // The first edit may advance the session during the check. Keep
            // exactly what this key saw; replay validates the current request.
            return new HeldAcceptance(offer, VisibleWhenPressed(offer), time);
        }
        // The previous offer can be retired between the two volatile reads.
        // Its continuation owner is published before that retirement.
        owner ??= _ownership;
        return owner is not null && owner.AcceptWord.VirtualKey == virtualKey && _clock.GetTimestamp() < owner.ExpiresAt
            ? new HeldContinuation(owner.RequestId, owner.ExpiresAt) : null;
    }

    private void OnKeyEvent(object? sender, KeyEventArgs args)
    {
        var ev = args.Event;
        if (!ev.IsKeyDown || args.Suppress) return;
        Volatile.Write(ref _lastKeyAt, _clock.GetTimestamp());

        if (InlineCaptureActive?.Invoke() == true)
        {
            Post(() =>
            {
                ClearCompositionSnapshot();
                CancelSession("inline capture active");
            });
            return;
        }

        // Presentation publishes the new offer before retiring its predecessor's
        // ownership. Read in the opposite order so the handoff has no gap.
        var ownership = _ownership;
        var current = _offer;
        if (current is null) ownership ??= _ownership;
        var held = args.HeldPress as HeldAcceptance;
        // An unbound replay must not acquire a suggestion that appeared later.
        bool fresh = !ev.IsReplay && args.HeldPress is null;
        // Only a completed suggestion may pass a word press to its own continuation.
        // A clipped frame with an unpublished tail still belongs to the same request.
        string? followUp = args.HeldPress switch
        {
            HeldContinuation owner when _clock.GetTimestamp() < owner.ExpiresAt => owner.RequestId,
            HeldAcceptance { Visible: true } down when down.Offer.AcceptWord.Matches(ev)
                && Now() - down.PressedAt <= PostExhaustionWindow.TotalSeconds => down.Offer.RequestId,
            _ => null,
        };
        if (current is null && ownership is not null && (fresh || followUp == ownership.RequestId)
            && ownership.AcceptWord.Matches(ev) && _clock.GetTimestamp() < ownership.ExpiresAt)
        {
            args.Suppress = true;
            QueueContinuationKey(ownership, _hook.BeginHold());
            return;
        }
        if (followUp is not null && current is not null && CanInherit(current, followUp) && current.AcceptWord.Matches(ev))
        {
            args.Suppress = true;
            bool visible = CanSeeOffer(current);
            PostAccept(current, all: false, isRepeat: true, _hook.BeginHold(), visible, Now(), inherited: true);
            return;
        }
        var offer = held?.Offer ?? (fresh ? current : null);
        if (offer is not null)
        {
            bool word = offer.AcceptWord.Matches(ev);
            bool all = !word && offer.AcceptAll.Matches(ev);
            if (word || all)
            {
                // Check the published frame before starting a hold. A cover can
                // disappear while the dispatcher is busy, or even during BeginHold.
                double pressedAt = held?.PressedAt ?? Now();
                bool visible = held is null ? CanSeeOffer(offer)
                    : held.Visible && current is not null && current.RequestId == offer.RequestId
                        && current.AcceptWord == offer.AcceptWord && current.AcceptAll == offer.AcceptAll
                        && CanSeeOffer(current);
                // Suppressing here is the only way to eat the key before the host sees it.
                args.Suppress = true;
                // Upstream inserts inside its event tap, so the next key always lands after the
                // accepted text. Here the hook holds every key typed from now on until it has.
                var hold = _hook.BeginHold();
                PostAccept(offer, all, ev.IsRepeat, hold, visible, pressedAt);
                return;
            }
        }

        var notice = new InputNotice(ev, ev.Kind == KeyKind.Character ? _focus.Current : null);
        if (SynchronizationContext.Current == _ui) HandleEvent(notice);
        else _ui.Post(_handleEvent, notice);
    }

    private bool VisibleWhenPressed(Offer offer)
    {
        try { return StillFocused(offer.FocusEpoch) && offer.VisibleAtPress() && StillFocused(offer.FocusEpoch); }
        catch (Exception) { return false; }
    }

    // Reanchoring republishes the offer. Check the request and bindings here;
    // AcceptablePrefix intersects the two actual frames after any advances.
    private bool CanSeeOffer(Offer offer) =>
        VisibleWhenPressed(offer) && _offer is { } current && current.RequestId == offer.RequestId
        && current.AcceptWord == offer.AcceptWord && current.AcceptAll == offer.AcceptAll;

    // Kept out of OnKeyEvent so its locals are not captured, which would allocate on every hook callback.
    private void PostAccept(Offer offer, bool all, bool isRepeat, IKeyHold hold, bool visibleAtPress,
        double pressedAt, bool inherited = false) => Post(() =>
    {
        Diagnostics.Record(InputSignal.AcceptPressed);
        if (!inherited && visibleAtPress && StillFocused(offer.FocusEpoch) && !all
            && _session is null && _ownership is { } owner && owner.RequestId == offer.RequestId)
        {
            QueueContinuationKey(owner, hold);
            return;
        }
        try
        {
            if (!StillFocused(offer.FocusEpoch))
            {
                Diagnostics.Record(InputSignal.TargetChanged);
                GiveBackAcceptKey(hold, "focus left the offered editor");
            }
            else if (!visibleAtPress)
            {
                Diagnostics.Record(InputSignal.Obscured);
                GiveBackAcceptKey(hold, "the offer was not visible at key down");
                if (_session?.RequestId == offer.RequestId)
                    CancelSession("the offer was covered at key down", remember: false);
            }
            else if (_session?.RequestId != offer.RequestId)
                GiveBackAcceptKey(hold, "the offered request has ended");
            else if (inherited && (offer.Link is not { } link || _offer is not { } live
                || !ReferenceEquals(live.Link, link) || !CanInherit(live, link.ParentId)
                || AcceptWordKeyFor(_sessionField?.ProcessName) != link.Word))
                GiveBackAcceptKey(hold, "the continuation was consumed or expired");
            else Accept(all, isRepeat, hold, offer, pressedAt);
        }
        finally
        {
            // Accept chains its edit synchronously, so the keys typed since go to the host once
            // that edit has been sent.
            Chain(() =>
            {
                hold.Release();
                return Task.CompletedTask;
            });
        }
    });

    private sealed record InputNotice(KeyboardEvent Key, FocusedField? AtPress);

    private void HandleEvent(InputNotice notice)
    {
        var ev = notice.Key;
        if (ev.Kind == KeyKind.Other)
        {
            // Any key between two accept presses breaks the pair. Modifiers alone do not.
            if (!KeyClassifier.IsModifier(ev.VirtualKey)) _doubleTap.Reset();
            // Switching the input method's mode commits what it was composing.
            if (ImeCompositionTracker.IsModeKey(ev.VirtualKey) && PausedReason() is null) HoldsForComposition(ev);
            return;
        }

        ResetAcceptKeyState();

        if (PausedReason() is { } reason)
        {
            _logger.LogDebug("Key ignored: {Reason}", reason);
            ClearCompositionSnapshot();
            CancelSession(reason);
            return;
        }

        TrackForHostPublish(ev);
        if (HoldsForComposition(ev))
        {
            Diagnostics.Record(InputSignal.Composing);
            _logger.LogDebug("Key held for the input method (language {Language}, composing {Composing}).", _ime.LanguageId, _ime.IsComposing);
            return;
        }
        _cadence.Record(_focusIdentity, ev.Kind == KeyKind.Character ? ev.Character.ToString() : "", Now());

        // A key posted before EndStream can reach the dispatcher after the decode has
        // withdrawn its answer. Do not let Advance detach and preserve a revoked tail.
        if (_streaming is { Revoked: true }) CancelSession("the stream retracted its offer", remember: false);
        if (_session is { } session)
        {
            // Like upstream, Enter and shortcuts that do not edit turn the suggestion down as Escape does.
            if (SuggestionAvailability.Dismisses(ev) && _sessionField is { } dismissedIn)
            {
                _dismissals.Record(
                    DismissalScope(dismissedIn), dismissedIn.PrecedingText, dismissedIn.TrailingText,
                    session.VisibleText, Now());
            }

            var result = SuggestionSessionReconciler.Apply(session, ev);
            switch (result.Outcome)
            {
                case SuggestionSessionReconciler.Outcome.Ignore:
                    return;
                case SuggestionSessionReconciler.Outcome.Advance when result.Next is { VisibleText.Length: > 0 } next:
                    // Typing freezes a streamed suggestion, so the rest of its answer could only be
                    // dropped. Its generation would hold the engine for nothing.
                    if (IsStreaming(session.RequestId)) _work.Cancel();
                    _session = next;
                    _sessionOffset += session.PredictedText.Length - next.PredictedText.Length;
                    _streaming = null;
                    _expectedPreceding += ev.Character;
                    if (!_overlay.Update(next.VisibleText)) _offer = null;
                    else PublishOffer();
                    LogFailure(ReanchorAsync(next.RequestId, HostPublishPollMs), "Moving the suggestion to the caret");
                    PrefetchContinuation(next);
                    return;
                case SuggestionSessionReconciler.Outcome.Advance:
                    // Typed through to the end, so a prefetched continuation may be about to answer.
                    ClearSession();
                    _work.Cancel();
                    break;
                default:
                    // A turned-down suggestion is not worth bringing back.
                    CancelSession("typing invalidated the suggestion", remember: !SuggestionAvailability.Dismisses(ev));
                    CancelPrefetch();
                    break;
            }
        }
        else if (KeepsPrediction(ev))
        {
            _logger.LogDebug("Key kept by the running prediction.");
            return;
        }
        else if (SuggestionAvailability.ClearsSuggestion(ev))
        {
            _work.Cancel();
        }

        if (SuggestionAvailability.SchedulesPrediction(ev))
        {
            // Reading the field again could not change the answer until focus or settings change.
            if (FocusStaysClosed()) _logger.LogDebug("Key asks for no suggestion: the field is closed whatever is typed.");
            else SchedulePrediction(ev.Kind == KeyKind.Character ? ev.Character : null, atPress: notice.AtPress);
        }
        else
        {
            _logger.LogDebug("Key {Kind} asks for no suggestion.", ev.Kind);
        }
    }

    private void TrackForHostPublish(KeyboardEvent ev)
    {
        ForgetPendingInput();
        // Read off the UI context before an automatic typo fix.
        Interlocked.Increment(ref _keySequence);
        if (ev.HasNonShiftModifier || ev.Kind is not (KeyKind.Character or KeyKind.Backspace))
        {
            // Enter, navigation and shortcuts change the text in ways a count cannot predict, so the
            // read waits for the field to move on from how it looked at the key.
            SetPublishBaseline(_focus.Current, awaitsChange: true);
        }
        else if (ev.Kind == KeyKind.Character)
        {
            _expectedDelta++;
        }
        else if (ev.Kind == KeyKind.Backspace)
        {
            _expectedDelta--;
        }
    }

    /// <summary>
    /// Holds Cotabby back while an input method composes text the app has not received yet. A
    /// suggestion would continue text that is about to change, and accepting one would land in
    /// the middle of the composition. Committing the composition asks for a suggestion again.
    /// </summary>
    private bool HoldsForComposition(KeyboardEvent ev)
    {
        bool wasComposing = _ime.IsComposing;
        bool separator = wasComposing && _ime.IsChinese && ev.Kind == KeyKind.Character
            && ev.Character == '\'' && !ev.HasNonShiftModifier && CanContinuePinyin();
        bool committed = _ime.Key(ev, separator);
        if (_ime.IsComposing)
        {
            // The field as it was before the composition. Reads while composing bring the composed
            // text into the tracker's snapshot, and a commit that leaves the text as it is would
            // then look like no change at all.
            if (!wasComposing) BeginComposition();
            bool retyped = false;
            if (_ime.IsChinese && _compositionStart is { IsSecure: false, HasSelection: false })
            {
                if (ev.Kind == KeyKind.Backspace)
                {
                    _observedClear = null;
                    _pinyinSteps?.TryPop(out _lastRemoved);
                    _documentBackspace = _compositionStart.HasBoundDocument && _compositionStart.Text.Length > 0;
                }
                else if (ev.Kind == KeyKind.Character)
                {
                    retyped = _documentBackspace;
                    _documentBackspace = false;
                    var steps = _pinyinSteps ??= new Stack<PinyinKeys>();
                    if (steps.Count >= MaxPinyinSteps) ClearCompositionSnapshot();
                    else
                    {
                        steps.TryPeek(out var previous);
                        // The separator occupies a Backspace step but contributes no letter.
                        steps.Push(separator ? previous : previous.Add(ev.Character));
                        if (steps.Count == MaxPinyinSteps) _lastRemoved = default;
                    }
                }
            }
            if (_session is not null) CancelSession("the input method is composing");
            _prediction = null;
            _work.Cancel();
            ReobserveIme(recheckClear: retyped);
            return true;
        }
        var start = _needsClearProof ? null : _compositionStart;
        // Enter explicitly commits Latin text. Space, punctuation and candidate
        // numbers can leave romanized preedit text visible for a few more reads.
        bool nativeEnter = ev.Kind == KeyKind.Enter && _observedClear?.HasBoundDocument == true;
        var pinyin = committed && _ime.IsChinese && (ev.Kind == KeyKind.Character || nativeEnter)
            ? new PinyinSelection(_pinyinSteps, _lastRemoved, _observedClear is not null, nativeEnter) : null;
        if (pinyin is { AfterClear: true }) start = _observedClear;
        if (pinyin is not null) _unconfirmedAt = _keySequence;
        ClearCompositionSnapshot();
        if (!committed) return false;
        // A pause, timeout or overflow discarded the evidence for this composition.
        if (_ime.IsChinese && start is null) return true;
        // The commit replaces the composition in the field, which a key count cannot follow.
        SetPublishBaseline(start ?? _focus.Current, awaitsChange: true);
        SchedulePrediction(typed: null, requiresTextChange: _ime.IsChinese, chineseImeCommit: _ime.IsChinese, pinyin: pinyin);
        return true;
    }

    /// <summary>
    /// Reads the input method's mode again while keys are held for it. No request runs then, and
    /// a request is what normally reads it, so the hold would last until Enter or Escape after the
    /// user turned the input method off with the mouse or the language bar.
    /// </summary>
    /// <remarks>
    /// The focus tracker only reads the whole field, so a burst of composing keys shares one read
    /// per <see cref="ImeReobserveInterval"/>. A raced web clear or a bound document
    /// correction can advance the pending read without starting a parallel read.
    /// </remarks>
    private void ReobserveIme(bool recheckClear = false)
    {
        if (_imeReadWakeup is { } pending)
        {
            if (recheckClear) pending.TrySetResult();
            return;
        }
        var wakeup = _imeReadWakeup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        long version = _compositionVersion;
        var wait = recheckClear ? TimeSpan.FromMilliseconds(CommitRetryMs[0])
            : ImeReobserveInterval - _clock.GetElapsedTime(_imeObservedAt);
        _ = Task.Run(async () =>
        {
            FocusedField? field = null;
            long sequence = -1;
            try
            {
                if (wait > TimeSpan.Zero)
                {
                    var delay = Task.Delay(wait, _clock);
                    if (await Task.WhenAny(delay, wakeup.Task).ConfigureAwait(false) == wakeup.Task)
                        await Task.Delay(TimeSpan.FromMilliseconds(CommitRetryMs[0]), _clock).ConfigureAwait(false);
                }
                sequence = Interlocked.Read(ref _keySequence);
                if (!recheckClear || version == Interlocked.Read(ref _compositionVersion))
                    field = _focus.Refresh();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Reading the input method state failed.");
            }
            Post(() =>
            {
                _imeReadWakeup = null;
                _imeObservedAt = _clock.GetTimestamp();
                if (_ime.IsComposing && version == _compositionVersion)
                    ObserveClearedInput(field, sequence);
                // A read already inside UIA when the corrected key arrived cannot
                // attest to that spelling. Request one new observation before commit.
                if (_ime.IsComposing && wakeup.Task.IsCompleted && _compositionStart?.HasBoundDocument == true
                    && (version != _compositionVersion || sequence != _keySequence))
                    ReobserveIme(recheckClear: true);
                if (field is not null && FocusIdentity(field) == _focusIdentity) ObserveIme(field.ImeLanguageId);
            });
        });
    }

    /// <summary>
    /// A typed letter the running generation agrees with keeps it going instead of starting over,
    /// so the suggestion is ready when the user pauses.
    /// </summary>
    private bool KeepsPrediction(KeyboardEvent ev) =>
        ev.Kind == KeyKind.Character && !ev.HasNonShiftModifier
        && !CommitsWordForTypoCheck(ev.Character)
        && _prediction is { } prediction && prediction.Append(ev.Character.ToString(), Now(), _keySequence);

    private bool CommitsWordForTypoCheck(char character) =>
        _typos is not null && _settings.Typos.SuppressCompletionsOnTypo && _prediction is { } prediction
        && (char.IsWhiteSpace(character) || char.IsPunctuation(character))
        // A matching space must still commit the word to the spelling gate. Keeping the old
        // prediction here would bypass that gate and make the correction depend on decode timing.
        && CaretWordContext.CommittedWordIn(prediction.Field.PrecedingText + prediction.Typed + character) is not null;

    /// <summary>Keeps screen capture running for a field suggestions may appear in, and stops it everywhere else.</summary>
    private void TrackScreen(FocusedField? field, SuggestionSettings? settings = null)
    {
        if (_screen is not { } screen) return;
        settings ??= _settings;
        if (field is null || !settings.ScreenContext || field.IsSecure || !IsAvailableIn(field))
        {
            screen.Stop();
            return;
        }
        screen.Track(field, settings.UsesEndpoint);
    }

    /// <summary>
    /// A field focused with text already in it gets its first suggestion once the screen has been
    /// read, so that suggestion can use it. Like upstream, a later change of the screen text asks
    /// again too: a chat app can show another conversation with the same title and field, and a
    /// suggestion or an answer built on the old screen must not outlive it.
    /// </summary>
    private void OnScreenExcerptChanged(FocusedField field) => Post(() =>
    {
        if (_disposed || FocusIdentity(field) != _focusIdentity || WaitingForIme) return;
        // Upstream asks again on every change of the screen text. A window whose text keeps changing
        // on its own, such as a clock, a feed or a game beside the field, then generates every few
        // seconds while nobody types, and each answer replaces the last. So after the first read
        // of a field, changed screen text asks again at most once until the next key.
        if (_screenReadIdentity != _focusIdentity)
        {
            _screenReadIdentity = _focusIdentity;
        }
        else if (Volatile.Read(ref _keySequence) == _screenRegeneratedAt)
        {
            _logger.LogDebug("The screen text changed again with no key since the last change; the suggestion stays.");
            return;
        }
        else
        {
            _screenRegeneratedAt = Volatile.Read(ref _keySequence);
        }
        // A quick second press after the last chunk still goes to the continuation asked for below.
        CancelSession("the screen text changed", remember: false, keepOwnership: true);
        CancelPrefetch();
        _anchors.Clear();
        // The read waits for keys the app has not shown yet, as the request they started would
        // have, so it does not continue text the user has already typed past.
        SchedulePrediction(typed: null);
    });
}
