using System.Diagnostics;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Spelling;
using Cotabby.Core.Support;
using Cotabby.Core.Support.Output;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    /// <summary>Gives up on a prediction typing moved past and asks again for the live text.</summary>
    private void RestartPrediction(TypingPrediction prediction, string reason) => Post(() =>
    {
        if (_prediction != prediction) return;
        _logger.LogDebug("Prediction restarted: {Reason}.", reason);
        SchedulePrediction(typed: null);
    });

    /// <param name="requiresTextChange">Wait until the text differs from the baseline, as after a correction.</param>
    private void SchedulePrediction(char? typed, bool requiresTextChange = false, bool chineseImeCommit = false,
        PendingInput? retry = null, PinyinSelection? pinyin = null, FocusedField? atPress = null)
    {
        if (!chineseImeCommit && WaitingForIme) return;
        CancelPrewarm();
        _pendingInput = null;
        _prediction = null;
        var work = new PredictionWork(
            NewRequestId("req_"), _settings,
            new PublishWait(_publishBaseline, _expectedDelta, typed, requiresTextChange, _publishAwaitsChange),
            _keySequence, _clock.GetTimestamp(), chineseImeCommit)
        {
            Epoch = _loadEpoch, FocusEpoch = _uiFocusEpoch, Retry = retry, Continuation = _ownership, Pinyin = pinyin, AtPress = atPress,
        };
        // The debounce runs alongside the wait for the host to show the key, not after it.
        LogFailure(_work.Submit(ct => PredictAsync(work, ct), TimeSpan.Zero), "Request " + work.RequestId);
    }

    /// <summary>What one prediction was asked with, taken on the UI context when it was scheduled.</summary>
    /// <param name="Sequence">The key count at that moment.</param>
    /// <param name="SubmittedAt">When it was scheduled, as a timestamp of the coordinator's clock.</param>
    private sealed record PredictionWork(
        string RequestId, SuggestionSettings Settings, PublishWait Wait, long Sequence, long SubmittedAt, bool ChineseImeCommit)
    {
        public long Epoch { get; init; }
        public long FocusEpoch { get; set; }
        public FocusedField? AtPress { get; init; }
        public PendingInput? Retry { get; init; }
        public AcceptKeyOwnership? Continuation { get; init; }
        public PinyinSelection? Pinyin { get; set; }
    }

    private async Task PredictAsync(PredictionWork work, CancellationToken ct)
    {
        var (requestId, settings, _, sequence, _, _) = work;
        TypingPrediction? prediction = null;
        PartialStream? stream = null;
        bool presented = false;
        try
        {
            if (await ReadyFieldAsync(work, ct).ConfigureAwait(false) is not { } field) return;

            var stopwatch = Stopwatch.StartNew();
            string text;
            if (await TakePrefetchedAsync(field, work.FocusEpoch, ct).ConfigureAwait(false) is { } prefetched)
            {
                text = prefetched;
                _logger.LogDebug("Request {ReqId} answered by the prefetched continuation.", requestId);
            }
            else
            {
                // An endpoint is billed per request, so it gets no lookahead.
                if (settings.PredictAheadWhileTyping && !settings.UsesEndpoint) prediction = StartTypingPrediction(field, sequence, ct);
                if (settings.StreamWhileGenerating)
                    stream = new PartialStream(requestId, field, settings, sequence, work.FocusEpoch, stopwatch, ct)
                    {
                        BeforeCommit = work.ChineseImeCommit ? work.Wait.Baseline : null,
                    };
                bool waitingForModel = !_engine.IsModelReady;
                var observation = Diagnostics.Recording ? new SuggestionRequest.FilterObservation() : null;
                text = await GenerateForAsync(work, field, prediction, stream, ct, observation).ConfigureAwait(false);
                if (!ct.IsCancellationRequested)
                    Diagnostics.Record(text.Length != 0 ? InputSignal.Response
                        : observation?.Filtered == true ? InputSignal.Filtered : InputSignal.EmptyResponse);
                if (waitingForModel && text.Length == 0) DeferUntilModelReady(work, field, ct);
                if (stream is not null)
                {
                    // Once the answer is known, even a delayed UI callback must not accept a
                    // contradicted tail. A key that already froze the stream owns its preview.
                    lock (stream.Gate)
                    {
                        stream.Finished = true;
                        if (!ct.IsCancellationRequested && (stream.Revoked || !ConfirmsPreview(stream.Rendered, text)))
                        {
                            stream.Revoked = true;
                            return;
                        }
                        // A UI callback can already be inside layout. It may publish
                        // only the part also confirmed by this final answer.
                        stream.Latest = text;
                    }
                }
                // A cancelled request says nothing about how fast the engine is.
                if (!ct.IsCancellationRequested) UpdateDebounce(settings, (int)stopwatch.ElapsedMilliseconds);
            }
            int latencyMs = (int)stopwatch.ElapsedMilliseconds;
            ct.ThrowIfCancellationRequested();
            presented = await DeliverAsync(work, field, text, prediction, latencyMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Diagnostics.Record(InputSignal.RequestFailed);
            _logger.LogWarning(ex, "Request {ReqId} failed.", requestId);
        }
        finally
        {
            // Present, if posted, runs first. If no usable answer claimed the key,
            // release it immediately instead of waiting out the ownership window.
            if (work.Continuation is { } owner && !ct.IsCancellationRequested)
                Post(() => ReleaseOwnership(owner.RequestId));
            if (stream is not null)
            {
                lock (stream.Gate)
                {
                    stream.Finished = true;
                    if (!presented && !ct.IsCancellationRequested) stream.Revoked = true;
                }
                // A streamed suggestion the final answer did not confirm goes away with it.
                if (!presented) Post(() => EndStream(requestId, "the final answer was dropped"));
            }
            // A finished request keeps no keys. Keys it kept for an answer that was then dropped
            // still need a request of their own.
            if (prediction?.Close() is { Length: > 0 } && !presented && !ct.IsCancellationRequested)
            {
                RestartPrediction(prediction, "the answer was dropped after keys were kept");
            }
            else if (prediction is not null)
            {
                Post(() =>
                {
                    if (_prediction == prediction) _prediction = null;
                });
            }
        }
    }

    /// <summary>
    /// Reads the field once the host shows the keys, then runs the checks a request passes before
    /// it generates, in order. Returns the field to generate for, or null when the request ends
    /// here, after logging why or answering without the engine.
    /// </summary>
    private async Task<FocusedField?> ReadyFieldAsync(PredictionWork work, CancellationToken ct)
    {
        var (requestId, settings, wait, sequence, submittedAt, _) = work;
        FocusedField? field;
        bool gaveUp;
        try
        {
            (field, gaveUp) = work.Retry is not null
                ? (null, false)
                : await WaitForHostPublishAsync(wait, work.ChineseImeCommit, ct).ConfigureAwait(false);
            if (work.ChineseImeCommit)
            {
                if (gaveUp) LogImeCaret(work, wait.Baseline, "NotChecked", "CommitNotObserved", 0);
                else field = await ReadCommittedCaretAsync(work, field, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            // Preedit evidence is never needed for context collection or generation.
            work.Pinyin = null;
        }
        long readAt = _clock.GetTimestamp();
        if (gaveUp)
        {
            Diagnostics.Record(work.ChineseImeCommit ? InputSignal.CommitMissing : InputSignal.NoText);
            // A replacement the host never showed must not be corrected again from the old
            // text. The next real key asks again, and a queued accept is released now.
            _logger.LogDebug("Request {ReqId} abandoned: the edit never showed in the field.", requestId);
            Post(() =>
            {
                if (_keySequence != sequence) return;
                ResetAcceptKeyState();
                CancelPrefetch();
            });
            return null;
        }
        // Whatever is left of the quiet time after a key, once the host has shown it. A key in
        // the meantime cancels this work, so a fast typist still starts no generation per key.
        var quiet = _work.Debounce - _clock.GetElapsedTime(submittedAt);
        if (quiet > TimeSpan.Zero) await Task.Delay(quiet, _clock, ct).ConfigureAwait(false);
        if (work.Retry is { } pending)
        {
            field = ReadPendingInput(pending);
            readAt = _clock.GetTimestamp();
            ct.ThrowIfCancellationRequested();
        }
        if (work.Continuation is { } owner && (field is null || !MatchesContinuation(owner, field))) return null;
        if (!StillFocused(work.FocusEpoch)) return null;
        if (field is null)
        {
            RecordHistory(null);
            Diagnostics.Record(work.ChineseImeCommit ? InputSignal.CommitMissing : InputSignal.NoFocus);
            _logger.LogDebug("Request {ReqId} skipped: no supported field has focus.", requestId);
            return null;
        }
        // A single editor can navigate without a focus notification. Its own identity
        // update retires the old epoch. Finish that update before collecting context,
        // but never adopt the epoch of an unrelated focus event (even away and back).
        var incoming = FocusIdentity(field);
        var prior = _focusIdentity;
        var adoption = prior.Length > 0 && prior != incoming
            ? new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously)
            : null;
        // An ordinary keystroke may be the first evidence of a silently changed
        // control. Require both that key's target and a new off-thread provider check.
        bool moved = adoption is not null && !prior.StartsWith(ScreenContextSource.EditorPrefix(field), StringComparison.Ordinal);
        if (moved && (work.AtPress is not { } source || !FieldSafetyPolicy.SameTarget(source, field)
            || work.Continuation is not null || !IsAvailableIn(field) || !_focus.ConfirmsSafety(field)))
            return null;
        Post(() =>
        {
            long confirmed = -1;
            try
            {
                if (adoption is not null)
                {
                    if (ct.IsCancellationRequested || _keySequence != sequence || !StillFocused(work.FocusEpoch)) return;
                    if (_focus.Current is not { } now || !FieldSafetyPolicy.SameContext(field, now)) return;
                    AdoptIdentity(field, readAt);
                    if (_focusIdentity != incoming || !StillFocused(_uiFocusEpoch)) return;
                    confirmed = _uiFocusEpoch;
                }
                if (_keySequence == sequence)
                {
                    SetPublishBaseline(field);
                    if (work.ChineseImeCommit && !ct.IsCancellationRequested) _unconfirmedAt = -1;
                }
                ObserveIme(field.ImeLanguageId);
                _closedField = ReferenceEquals(settings, _settings) && IsClosedWhateverIsTyped(field, settings)
                    ? new ClosedField(FocusIdentity(field), readAt)
                    : null;
            }
            finally { adoption?.TrySetResult(confirmed); }
        });
        if (adoption is not null)
        {
            long confirmed = await adoption.Task.WaitAsync(ct).ConfigureAwait(false);
            if (confirmed < 0 || !StillFocused(confirmed)) return null;
            work.FocusEpoch = confirmed;
        }
        if (HistoryRecorder is { RecordingEnabled: true })
        {
            bool current = _focus.ConfirmsSafety(field) && StillFocused(work.FocusEpoch) && !ct.IsCancellationRequested;
            RecordHistory(current ? field : null);
            if (!current) return null;
        }
        if (field.Capabilities.Composing || field.ImeLanguageId != 0 && _ime.IsComposing)
        {
            Diagnostics.Record(InputSignal.Composing);
            _logger.LogDebug("Request {ReqId} skipped: the input method is composing.", requestId);
            return null;
        }

        TrackScreen(field, settings);
        if (SuggestionAvailability.DisabledReason(settings, field) is { } reason)
        {
            if (Diagnostics.Recording && field.ProcessId != Environment.ProcessId)
                Diagnostics.Record(!FieldSafetyPolicy.Allows(field) ? InputSignal.Protected
                    : field.HasSelection ? InputSignal.Selection : field.IsOffscreen ? InputSignal.Offscreen : InputSignal.Excluded);
            _logger.LogDebug("Request {ReqId} skipped: {Reason}", requestId, reason);
            return null;
        }
        if (field.HostIsPredicting)
        {
            Diagnostics.Record(InputSignal.HostSuggestion);
            _logger.LogDebug("Request {ReqId} skipped: the app shows its own suggestion.", requestId);
            return null;
        }
        if (!SuggestionAvailability.HasTextToContinue(field))
        {
            Diagnostics.Record(InputSignal.NoText);
            _logger.LogDebug("Request {ReqId} skipped: nothing to continue.", requestId);
            return null;
        }

        Diagnostics.Record(InputSignal.TextReady);
        if (work.ChineseImeCommit) Diagnostics.Record(InputSignal.Committed);
        string preceding = field.PrecedingText;
        if (await HandleTypoAsync(requestId, settings, field, sequence, work.FocusEpoch, ct).ConfigureAwait(false)) return null;
        // A completion inside a token would duplicate or splice what follows the caret.
        if (!SuggestionRequestFactory.ShouldGenerate(preceding, field.TrailingText, settings.SuggestWithinWords))
        {
            Diagnostics.Record(InputSignal.Filtered);
            _logger.LogDebug("Request {ReqId} skipped: the caret is inside a word or token.", requestId);
            return null;
        }
        if (await TryRestoreAnchorAsync(requestId, settings, field, sequence, work.FocusEpoch, ct).ConfigureAwait(false))
        {
            _logger.LogDebug("Request {ReqId} answered by a remembered suggestion.", requestId);
            return null;
        }
        if (!_engine.IsReady)
        {
            Diagnostics.Record(InputSignal.EngineWaiting);
            DeferUntilModelReady(work, field, ct);
            _logger.LogDebug("Request {ReqId} skipped: the engine is not ready.", requestId);
            return null;
        }
        return field;
    }

    /// <summary>
    /// True when the field is closed to suggestions for a reason no typing changes, such as its
    /// app, a terminal or a password field: it would be closed with no text and nothing selected.
    /// </summary>
    private static bool IsClosedWhateverIsTyped(FocusedField field, SuggestionSettings settings) =>
        !field.Capabilities.Composing &&
        // Viewport visibility can change without a key or focus event. It is not a stable
        // reason to close this field to future typing after the user scrolls back.
        SuggestionAvailability.DisabledReason(settings, field with { Text = "", CaretOffset = 0, HasSelection = false, IsOffscreen = false })
            is not null;

    /// <summary>True when the focused field was last read closed whatever is typed, recently enough to trust.</summary>
    private bool FocusStaysClosed() =>
        _closedField is { } closed && closed.Identity == _focusIdentity
        && _clock.GetElapsedTime(closed.ReadAt) < ClosedFieldRecheck;

    /// <summary>
    /// Lets keys typed while this request generates keep it going instead of starting over. Null
    /// when a newer request has already taken its place.
    /// </summary>
    private TypingPrediction? StartTypingPrediction(FocusedField field, long sequence, CancellationToken ct)
    {
        // Set from the pool. Each new request clears it on the UI context first, so a
        // request cancelled meanwhile must not put its own back over the newer one's.
        var created = new TypingPrediction(field, sequence, ct);
        if (Interlocked.CompareExchange(ref _prediction, created, null) is not null) return null;
        if (!ct.IsCancellationRequested) return created;
        Interlocked.CompareExchange(ref _prediction, null, created);
        return null;
    }

    /// <summary>Generates for the field, handing each partial to the lookahead and the stream when there are any.</summary>
    private Task<string> GenerateForAsync(
        PredictionWork work, FocusedField field, TypingPrediction? predicting,
        PartialStream? streaming, CancellationToken ct, SuggestionRequest.FilterObservation? observation)
    {
        var (requestId, settings, _, _, _, _) = work;
        Action<string>? onPartial = predicting is null && streaming is null ? null : partial =>
        {
            if (predicting is not null && !predicting.Receive(partial, final: false))
            {
                RestartPrediction(predicting, "the model left what was typed");
            }
            if (streaming is not null) QueuePartial(streaming, partial);
        };
        var request = BuildRequest(field, requestId, settings, work.FocusEpoch, ct);
        if (request is null) return Task.FromResult("");
        if (observation is not null) request = request with { Observation = observation };
        // Bound editing waits for the accepted text to publish before requesting a
        // continuation. It still runs ahead of the user's next input. Preserve
        // the same compatible checkpoint as an earlier local prefetch would.
        if (work.Continuation is not null && field.HasBoundDocument && !settings.UsesEndpoint)
            request = request with { IsContinuationPrefetch = true };
        _logger.LogDebug(
            "Request {ReqId} context: screen={Screen} clipboard={Clipboard} history={History} surface={Surface}",
            requestId, request.ScreenContext.Length, request.ClipboardContext.Length,
            request.HistoryExamples.Count, request.SurfaceLines.Count);
        return GenerateAsync(request, ct, onPartial, keepLocalPartialOnTimeout: !settings.UsesEndpoint, mainRequest: true);
    }

    /// <summary>
    /// Shows an answer once typing pauses and the field still holds the text it continues, less
    /// the keys the lookahead kept. True when it went to the UI context to be shown.
    /// </summary>
    private async Task<bool> DeliverAsync(
        PredictionWork work, FocusedField field, string text, TypingPrediction? prediction, int latencyMs,
        CancellationToken ct)
    {
        var (requestId, settings, _, sequence, _, _) = work;
        if (prediction is not null && !prediction.Receive(text, final: true))
        {
            RestartPrediction(prediction, "the prediction does not cover what was typed");
            return false;
        }
        if (text.Length == 0 && CaretWordContext.UnfinishedWord(field.PrecedingText) is null) return false;
        if (text.Length > 0 && !CompletionContentPolicy.HasWordContent(text))
        {
            Diagnostics.Record(InputSignal.Filtered);
            return false;
        }

        if (await AwaitDeliveryAsync(requestId, field, prediction, sequence, ct).ConfigureAwait(false) is not { } delivery)
        {
            Diagnostics.Record(InputSignal.TargetChanged);
            return false;
        }
        var (live, typedAhead, shownAt) = delivery;
        if (work.ChineseImeCommit && ImeCaretStatus(work.Wait.Baseline, live) != CommitCaret.Ready)
        {
            live = live with { CaretIsEstimated = true };
        }
        if (typedAhead.Length > 0)
        {
            text = text[typedAhead.Length..];
            if (string.IsNullOrWhiteSpace(text))
            {
                RestartPrediction(prediction!, "typing used up the prediction");
                return false;
            }
            if (!SuggestionRequestFactory.ShouldGenerate(live.PrecedingText, live.TrailingText, settings.SuggestWithinWords)) return false;
            // The request checked its answer against the text after the caret, but not what is
            // left of it once the typed keys are taken off.
            if (TrailingDuplicationFilter.DuplicatesTrailingText(text, live.TrailingText)) return false;
            _logger.LogDebug("Request {ReqId} kept through {Count} typed characters.", requestId, typedAhead.Length);
        }
        // An unusable result mid-word may still offer a local word ending.
        if (CompletionFinalizer.Finalize(text, live, settings, _engine.SpacingIsExact, _typos) is not { } visible)
        {
            if (text.Length != 0) Diagnostics.Record(InputSignal.Filtered);
            _logger.LogInformation("Request {ReqId} dropped by the final presentation checks.", requestId);
            return false;
        }

        // Suggestions may have been paused, or battery saver turned on, while this generated.
        if (PausedReason() is { } paused)
        {
            _logger.LogInformation("Request {ReqId} dropped: {Reason}", requestId, paused);
            return false;
        }

        if (!StillFocused(work.FocusEpoch)) return false;
        Post(() =>
        {
            if (!InUiVisit(work.FocusEpoch)) return;
            Present(requestId, visible, live, latencyMs, shownAt, work.FocusEpoch, ct, prefetch: work.Retry is null);
            // A key kept after the field was read changed the text this answer was checked against.
            if (_keySequence != shownAt && _session is null && !ct.IsCancellationRequested) SchedulePrediction(typed: null);
        });
        return true;
    }

    /// <summary>
    /// Takes on a new window title or placeholder of the focused field, which can change with no
    /// focus event, as when a chat app switches conversations in the same composer. What was
    /// offered or remembered for the old conversation is dropped, as upstream does.
    /// </summary>
    /// <param name="readAt">When <paramref name="field"/> was read, as a timestamp of the clock.</param>
    private void AdoptIdentity(FocusedField field, long readAt)
    {
        string identity = FocusIdentity(field);
        if (_focusIdentity.Length == 0 || identity == _focusIdentity) return;
        // A request that read the field before the current identity was taken may carry the
        // title from before it, and must not switch back to it.
        if (readAt < _identityReadAt) return;
        lock (_focusGate)
        {
            if (!StillFocused(_uiFocusEpoch)) return;
            _eventTarget = identity;
            _uiFocusEpoch = Interlocked.Increment(ref _focusEpoch);
        }
        _logger.LogInformation("The focused editor or its document changed.");
        _focusIdentity = identity;
        _identityReadAt = readAt;
        if (_session is not null)
        {
            ResetAcceptKeyState();
            ClearSession();
        }
        CancelPrefetch();
        _clipboard?.Clear();
        _screen?.Stop();
        _anchors.Clear();
    }

    /// <summary>
    /// Shows again a recent suggestion the text before the caret is on the way to, with no
    /// generation, after the same checks a fresh answer passes against the field as it is now.
    /// False leaves the request to generate as usual.
    /// </summary>
    private async Task<bool> TryRestoreAnchorAsync(
        string requestId, SuggestionSettings settings, FocusedField field, long sequence, long focusEpoch, CancellationToken ct)
    {
        string identity = FocusIdentity(field);
        if (_anchors.Remainder(identity, field.PrecedingText) is not { Length: > 0 } remainder) return false;
        if (TrailingDuplicationFilter.DuplicatesTrailingText(remainder, field.TrailingText)) return false;
        // Mid-word, a restore waits for a pause like a fresh answer, so it goes the usual way.
        if (_cadence.RemainingDelay(identity, field.PrecedingText, Now()) > 0) return false;
        if (CompletionFinalizer.Finalize(remainder, field, settings, _engine.SpacingIsExact, _typos) is not { } completion)
        {
            return false;
        }
        if (PausedReason() is not null) return false;
        // Like upstream, a dismissed restore is generated afresh. The dismissals live on the UI context.
        var dismissed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() => dismissed.SetResult(IsDismissed(field, completion.Visible)));
        if (await dismissed.Task.WaitAsync(ct).ConfigureAwait(false)) return false;
        // The read the checks used skipped the host's font and caret line, which drawing needs.
        var live = _focus.Refresh(readHostText: true);
        if (live is null || !TypingPrediction.IsSameCaretPlace(field, live)
            || SuggestionSessionReconciler.ComparisonNormalized(live.PrecedingText)
                != SuggestionSessionReconciler.ComparisonNormalized(field.PrecedingText))
        {
            return false;
        }
        Post(() => Present(requestId, completion, live, latencyMs: 0, sequence, focusEpoch, ct));
        return true;
    }

    /// <param name="awaitsChange">
    /// The keys since <paramref name="field"/> change the text in ways a count cannot follow, so the
    /// next read waits for the text, field or caret to differ from it.
    /// </param>
    private void SetPublishBaseline(FocusedField? field, int delta = 0, bool awaitsChange = false)
    {
        _publishBaseline = field;
        _expectedDelta = delta;
        _publishAwaitsChange = awaitsChange && field is not null;
    }

    /// <summary>Asks for a suggestion against the field as it is now, with no typed keys to wait for.</summary>
    private void PredictFromFreshRead()
    {
        SetPublishBaseline(null);
        SchedulePrediction(typed: null);
    }

    /// <summary>What a request waits for before it reads the field.</summary>
    /// <param name="RequiresTextChange">Wait until the text differs from the baseline, as after a correction, or give up.</param>
    /// <param name="AwaitsChange">Wait until the text, field or caret differs from the baseline, or read it anyway.</param>
    private readonly record struct PublishWait(
        FocusedField? Baseline, int Delta, char? Typed, bool RequiresTextChange, bool AwaitsChange);

    private static string NewRequestId(string prefix) => prefix + Guid.NewGuid().ToString("N")[..8];

    // Only the generating thread may call this. Confirm before collecting context;
    // verify the visit again after readers, which can block or re-enter the host.
    private SuggestionRequest? BuildRequest(FocusedField field, string requestId, SuggestionSettings settings,
        long epoch, CancellationToken ct)
    {
        bool ValidVisit() => !ct.IsCancellationRequested && ReferenceEquals(_settings, settings)
            && StillFocused(epoch) && _focus.Current is { } live && IsAvailableIn(live)
            && (ReferenceEquals(field, live) || FieldSafetyPolicy.SameTarget(field, live))
            && StillFocused(epoch);

        bool Recheck() => ValidVisit() && _focus.ConfirmsSafety(field) && ValidVisit();

        if (!IsAvailableIn(field) || !Recheck()) return null;
        string? clipboard = null;
        IReadOnlyList<string>? history = null;
        if (settings.ClipboardContext && _clipboard is not null)
        {
            clipboard = _clipboard.For(field);
            if (!ValidVisit()) return null;
        }
        if (!settings.UsesEndpoint && History is { } provider)
        {
            history = provider.HistoryExamples(field, false);
            if (!ValidVisit()) return null;
        }
        var screen = settings.ScreenContext ? _screen?.For(field) : null;
        if (!ValidVisit()) return null;
        return SuggestionRequestFactory.Build(field, requestId, settings, clipboard, history, screen) with
        {
            LocalOnly = !settings.UsesEndpoint,
            // The transport rechecks target metadata after prompt construction and credential lookup.
            BeforeSend = settings.UsesEndpoint ? Recheck : null,
        };
    }

    /// <summary>Paces the next request by how long the engine just took.</summary>
    private void UpdateDebounce(SuggestionSettings settings, int? lastLatencyMs) =>
        _work.Debounce = TimeSpan.FromMilliseconds(
            DebouncePolicy.Milliseconds(lastLatencyMs, settings.DebounceMs, settings.UsesEndpoint));

    /// <summary>
    /// Runs the typo gate on the word just committed. Returns true when the gate
    /// replaced the completion with a suppression, an offer or an automatic fix.
    /// </summary>
    private async Task<bool> HandleTypoAsync(
        string requestId, SuggestionSettings settings, FocusedField field, long sequence, long focusEpoch, CancellationToken ct)
    {
        if (_typos is null) return false;
        string preceding = field.PrecedingText;
        var advice = _typos.Advise(preceding, settings.SpellingDictionaries, settings.Typos);
        var decision = advice.Decision;
        switch (decision.Action)
        {
            case TypoGateAction.Proceed:
                return false;

            case TypoGateAction.ApplyCorrection when advice.Replacement is not null:
                if (_lastAutoFixedText == preceding) return true;
                // A key typed after this request was scheduled has a request of its own, which makes
                // the fix. Marking the text here would make that request skip it as already done.
                if (Interlocked.Read(ref _keySequence) != sequence) return true;
                _lastAutoFixedText = preceding;
                ct.ThrowIfCancellationRequested();
                await ApplyCorrectionAsync(
                    new TypoCorrection(decision.Word!, decision.CorrectedWord!), requiresTrailingSpace: true,
                    field, requestId, focusEpoch, keySequence: sequence).ConfigureAwait(false);
                return true;

            case TypoGateAction.OfferCorrection:
                var correction = new TypoCorrection(decision.Word!, decision.CorrectedWord!);
                Post(() => Present(
                    requestId, new FinalCompletion(decision.CorrectedWord!), field, latencyMs: 0, sequence, focusEpoch, ct, correction));
                return true;

            default:
                return true;
        }
    }

    /// <returns>The field, and GaveUp when an edit that had to show never did.</returns>
    private async Task<(FocusedField? Field, bool GaveUp)> WaitForHostPublishAsync(
        PublishWait wait, bool chineseImeCommit, CancellationToken ct)
    {
        int waited = 0;
        int interval = HostPublishFirstPollMs;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var field = _focus.Refresh();
            if (field is null) return (null, false);
            // A commit can publish its text before the logical offset moves. In that case the
            // preceding text still looks unchanged, but there is already new text to anchor.
            // A longer replacement in the same native document can satisfy the old
            // length delta before the space that triggered this request arrives.
            bool missingSpace = !chineseImeCommit && wait.Typed == ' ' && field.HasBoundDocument
                && !EndsWithTyped(field.PrecedingText, ' ');
            bool published = chineseImeCommit && wait.Baseline is { } composingIn
                ? InvalidCommitTarget(composingIn, field) is not null
                    || SuggestionSessionReconciler.ComparisonNormalized(field.Text)
                    != SuggestionSessionReconciler.ComparisonNormalized(composingIn.Text)
                : !missingSpace && HasPublished(field, wait, waited);
            if (published) return (field, false);
            // Upstream abandons a replacement the host did not show rather than read the old text.
            if (waited >= HostPublishCeilingMs)
                return (field, missingSpace || wait.RequiresTextChange && wait.Baseline is not null);
            await Task.Delay(TimeSpan.FromMilliseconds(interval), _clock, ct).ConfigureAwait(false);
            waited += interval;
            interval = HostPublishPollMs;
        }
    }

    private static bool HasPublished(FocusedField field, PublishWait wait, int waited)
    {
        var (baseline, delta, typed, requiresTextChange, awaitsChange) = wait;
        var preceding = field.PrecedingText;
        bool textChanged = baseline is not null
            && SuggestionSessionReconciler.ComparisonNormalized(preceding)
                != SuggestionSessionReconciler.ComparisonNormalized(baseline.PrecedingText);
        if (requiresTextChange && baseline is not null) return textChanged;
        if (awaitsChange && baseline is not null)
        {
            // Like upstream, the read is taken once the text, the field or the caret moved on from
            // the snapshot at the key. A key typed after that must also have arrived.
            // Forward Delete changes only the text after the caret.
            bool moved = !field.IsSameField(baseline) || field.CaretOffset != baseline.CaretOffset
                || field.HasSelection != baseline.HasSelection
                || SuggestionSessionReconciler.ComparisonNormalized(field.TrailingText)
                    != SuggestionSessionReconciler.ComparisonNormalized(baseline.TrailingText);
            return (textChanged || moved) && (typed is not { } t || EndsWithTyped(preceding, t));
        }
        if (baseline is null || baseline.ProcessId != field.ProcessId)
        {
            // With nothing to count against, the typed character itself is the evidence. A dead key
            // can make the host insert an accented form of it, which then waits out the ceiling.
            return typed is { } c ? EndsWithTyped(preceding, c) : waited > 0;
        }

        int expected = baseline.PrecedingText.Length + delta;
        return delta switch
        {
            > 0 => preceding.Length >= expected,
            < 0 => preceding.Length <= expected,
            _ => true,
        };
    }

    private static bool EndsWithTyped(string preceding, char c) =>
        preceding.EndsWith(c) || (c == ' ' && preceding.EndsWith('\u00A0'));

    /// <summary>
    /// Waits for a pause in typing and for the host to show what was typed during generation, then
    /// reads the field the answer is shown against. Null drops the answer, after asking again when
    /// the typing it kept could not be confirmed.
    /// </summary>
    private async Task<(FocusedField Live, string TypedAhead, long Sequence)?> AwaitDeliveryAsync(
        string requestId, FocusedField field, TypingPrediction? prediction, long requestSequence, CancellationToken ct)
    {
        string? pausedFor = null;
        while (true)
        {
            var (typed, sequence) = prediction?.Progress ?? ("", requestSequence);
            string expected = field.PrecedingText + typed;
            // Mid-word, a result waits for a pause a little longer than the recent gap between
            // letters, so it does not flash up between two keys. Cancellation still owns the wait.
            if (pausedFor != expected)
            {
                pausedFor = expected;
                double pause = _cadence.RemainingDelay(FocusIdentity(field), expected, Now());
                if (pause > 0)
                {
                    await Task.Delay(TimeSpan.FromSeconds(pause), _clock, ct).ConfigureAwait(false);
                    continue;
                }
            }

            // Generation took a while. Show the suggestion only if the text it continues is still there,
            // in the same field, with the same text after the caret and nothing selected.
            var live = _focus.Refresh(readHostText: true);
            ct.ThrowIfCancellationRequested();
            if (live is not null && !live.HostIsPredicting && TypingPrediction.IsSameCaretPlace(field, live)
                && SuggestionSessionReconciler.ComparisonNormalized(live.PrecedingText)
                    == SuggestionSessionReconciler.ComparisonNormalized(expected))
            {
                if (prediction is null || prediction.Progress == (typed, sequence)) return (live, typed, sequence);
                continue;
            }
            if (prediction is null || typed.Length == 0 || live?.HostIsPredicting == true)
            {
                _logger.LogInformation("Request {ReqId} dropped because the field changed during generation.", requestId);
                return null;
            }
            if (live is null || !prediction.Accepts(live) || prediction.Expiration(live) <= Now())
            {
                RestartPrediction(prediction, "the field did not show what was typed");
                return null;
            }
            await Task.Delay(TimeSpan.FromMilliseconds(TypedAheadPollMs), _clock, ct).ConfigureAwait(false);
        }
    }

    private async Task<string> GenerateAsync(
        SuggestionRequest request, CancellationToken ct, Action<string>? onPartial = null, bool keepLocalPartialOnTimeout = false, bool mainRequest = false)
    {
        using var watchdog = new CancellationTokenSource(GenerationWatchdog, _clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, watchdog.Token);
        string latestPartial = "";
        // Apply the same precaution to engines supplying their own normalized callbacks
        // and to the watchdog fallback. Never carry suspect text into an early accept.
        var context = ContextEchoGuard.Prepare(string.Join('\n',
            new[] { request.LanguageInstruction, request.ScreenContext, request.Suffix }.Concat(request.SurfaceLines)), "");
        Action<string>? receivePartial = keepLocalPartialOnTimeout || onPartial is not null ? partial =>
        {
            string safe = ContextEchoGuard.TrimPending(partial, context);
            Volatile.Write(ref latestPartial, safe);
            onPartial?.Invoke(safe);
        } : null;

        string generated;
        try
        {
            if (linked.IsCancellationRequested) return "";
            if (!request.LocalOnly && !request.CanSendToEndpoint()) return "";
            if (mainRequest) Diagnostics.Record(InputSignal.Requested);
            generated = await _engine.GenerateAsync(request, linked.Token, receivePartial).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            generated = "";
        }

        // Typing or moving focus cancels the whole request. A generation deadline can still leave
        // a usable local prefix, which goes through the normal focus and presentation checks.
        if (ct.IsCancellationRequested) return "";
        if (!watchdog.IsCancellationRequested) return generated;

        if (generated.Length == 0 && keepLocalPartialOnTimeout)
        {
            generated = StreamedGhostTextPolicy.CompletedBufferedPrediction(Volatile.Read(ref latestPartial), 0).TrimEnd();
        }
        _logger.LogWarning("Request {ReqId} hit the watchdog with {Chars} completed characters.", request.RequestId, generated.Length);
        return generated;
    }
}
