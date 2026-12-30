using System.Diagnostics;
using Cotabby.Core.Focus;
using Cotabby.Core.Support;
using Cotabby.Core.Text;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    /// <summary>
    /// Partials of one streamed request. They arrive on the decode thread at token rate, so only
    /// the newest waits and at most one drain is queued on the UI context at a time.
    /// </summary>
    private sealed class PartialStream(
        string requestId, FocusedField field, SuggestionSettings settings, long sequence, long focusEpoch, Stopwatch elapsed,
        CancellationToken ct)
    {
        public string RequestId { get; } = requestId;
        public FocusedField Field { get; } = field;
        public SuggestionSettings Settings { get; } = settings;
        public long Sequence { get; } = sequence;
        public long FocusEpoch { get; } = focusEpoch;
        public Stopwatch Elapsed { get; } = elapsed;
        public CancellationToken Ct { get; } = ct;
        public FocusedField? BeforeCommit { get; init; }
        public readonly object Gate = new();
        public string? Pending;
        public volatile string Latest = "";
        public bool DrainQueued;
        public volatile bool Finished;
        public volatile bool Revoked;
        public volatile int Revision;

        /// <summary>What this stream shows, read by the checks off the UI context.</summary>
        public volatile string Rendered = "";
    }

    /// <summary>
    /// Takes the newest partial off the decode thread. Its checks run on the thread pool, like a
    /// final answer's: they consult the Windows spell checker, a COM object that must stay on the
    /// pool's threads, where every other check uses it. Only the render reaches the UI context.
    /// </summary>
    private void QueuePartial(PartialStream stream, string partial, int? retryOf = null)
    {
        lock (stream.Gate)
        {
            if (stream.Finished || stream.Revoked || stream.Ct.IsCancellationRequested
                || retryOf is not null && retryOf != stream.Revision) return;
            if (retryOf is null) stream.Revision++;
            if (!ConfirmsPreview(stream.Rendered, partial))
            {
                stream.Revoked = true;
                Post(() => EndStream(stream.RequestId, "the model retracted its preview"));
                return;
            }
            stream.Latest = partial;
            stream.Pending = partial;
            if (stream.DrainQueued) return;
            stream.DrainQueued = true;
        }
        ThreadPool.UnsafeQueueUserWorkItem(_ =>
            LogFailure(DrainPartialsAsync(stream), "Processing the latest streamed text"), null);
    }

    private static bool ConfirmsPreview(string preview, string text) =>
        text.AsSpan().TrimStart().StartsWith(preview.AsSpan().Trim(), StringComparison.Ordinal);

    // Measuring a new frame can overlap a retraction or a final answer.
    // Compare and publish under the same gate as the decoder, after layout
    // and before the keyboard hook can acquire this frame.
    private static bool TryPublishPreview(PartialStream stream, string text)
    {
        lock (stream.Gate)
        {
            // Finished stops new layout work. A frame already being measured
            // can hand off to a matching final answer without a blank in between.
            if (stream.Revoked || stream.Ct.IsCancellationRequested) return false;
            if (!ConfirmsPreview(text, stream.Latest))
            {
                stream.Revoked = true;
                return false;
            }
            stream.Rendered = text;
            return true;
        }
    }

    // Keep one layout read and its UI callback in flight. The decoder can
    // always replace Pending or revoke the preview while the UI is busy.
    private async Task DrainPartialsAsync(PartialStream stream)
    {
        while (true)
        {
            string partial;
            int revision;
            lock (stream.Gate)
            {
                if (stream.Pending is null || stream.Finished || stream.Revoked || stream.Ct.IsCancellationRequested)
                {
                    stream.Pending = null;
                    stream.DrainQueued = false;
                    return;
                }
                revision = stream.Revision;
                partial = stream.Pending;
                stream.Pending = null;
            }

            try
            {
                bool first = stream.Rendered.Length == 0;
                await CheckPartialAsync(stream, partial, revision).ConfigureAwait(false);
                // Give the first local preview time to paint before preparing
                // another layout. Neither retractions nor final answers wait here.
                if (first && stream.Rendered.Length != 0 && !stream.Settings.UsesEndpoint && !stream.Finished)
                    await Task.Delay(TimeSpan.FromMilliseconds(32), _clock, stream.Ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stream.Ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "A streamed partial of {ReqId} was skipped.", stream.RequestId);
            }
        }
    }

    private async Task CheckPartialAsync(PartialStream stream, string partial, int revision)
    {
        string rendered = stream.Rendered;
        string candidate = StreamedGhostTextPolicy.CompletedBufferedPrediction(partial, GraphemeString.CountOf(rendered));
        var range = stream.Settings.WordRange;
        candidate = SuggestionLengthPolicy.Trimmed(candidate, range.LowWords, range.HighWords, preview: true);
        if (!CompletionContentPolicy.HasWordContent(candidate)) return;
        if (CompletionFinalizer.Finalize(candidate, stream.Field, stream.Settings, _engine.SpacingIsExact, _typos)
            is not { } completion)
        {
            return;
        }
        // Upstream trims the unfinished word from the checked text, where the shown count is
        // measured. The trim above keeps the checks off a fragment, but the leading space they
        // decide can shift the raw text by one, so the checked text is trimmed again.
        if (completion.Predicted != candidate)
            completion = Trimmed(completion, GraphemeString.CountOf(rendered));
        if (!CompletionContentPolicy.HasWordContent(completion.Visible)) return;
        if (!StreamedGhostTextPolicy.IsRenderableExtension(completion.Predicted, rendered.Length > 0 ? rendered : null)) return;
        var live = _focus.Refresh(readHostText: true);
        var shown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try
            {
                ShowPartial(stream, partial, completion, live, revision);
                shown.SetResult();
            }
            catch (Exception ex) { shown.SetException(ex); }
        });
        await shown.Task.WaitAsync(stream.Ct).ConfigureAwait(false);
    }

    private static FinalCompletion Trimmed(FinalCompletion completion, int shownCount)
    {
        string predicted = StreamedGhostTextPolicy.CompletedBufferedPrediction(completion.Predicted, shownCount);
        if (predicted.Length == completion.Predicted.Length) return completion;
        return new FinalCompletion(
            completion.Visible.Length <= predicted.Length ? completion.Visible : predicted, predicted);
    }

    /// <summary>
    /// Shows a checked partial as a real, acceptable suggestion, so the user can take the first words
    /// the moment they appear. It only ever extends what shows.
    /// </summary>
    private void ShowPartial(PartialStream stream, string partial, FinalCompletion completion, FocusedField? live, int revision)
    {
        // A slow UIA read can span several tokens. A checked prefix is still useful
        // when each newer token only adds to it, never when it was revised away.
        if (!InUiVisit(stream.FocusEpoch)) return;
        if (revision != stream.Revision && !stream.Latest.StartsWith(partial, StringComparison.Ordinal)
            || stream.Revoked || stream.Finished
            || stream.Ct.IsCancellationRequested || _keySequence != stream.Sequence) return;
        bool growing = IsStreaming(stream.RequestId);
        if (_session is not null && !growing) return;
        // A newer partial may have been shown while this one was checked.
        if (!StreamedGhostTextPolicy.IsRenderableExtension(completion.Predicted, growing ? stream.Rendered : null)) return;
        var style = live is null ? null : StyleFor(live, correction: null);
        if (live is null || !MayShow(live) || !TypingPrediction.IsSameCaretPlace(stream.Field, live)
            || SuggestionSessionReconciler.ComparisonNormalized(live.PrecedingText)
                != SuggestionSessionReconciler.ComparisonNormalized(stream.Field.PrecedingText)
            || stream.BeforeCommit is { } before && ImeCaretStatus(before, live) != CommitCaret.Ready
            || style is null)
        {
            if (growing) CancelSession("the streamed suggestion lost its visible anchor");
            return;
        }
        var field = live;
        string identity = FocusIdentity(field);
        if (_focusIdentity.Length > 0 && identity != _focusIdentity) return;
        if (PausedReason() is not null) return;
        // Mid-word, nothing flashes up between two keys, as with a final answer. The partial is tried
        // again after the pause unless a newer one has arrived by then.
        double pause = _cadence.RemainingDelay(identity, field.PrecedingText, Now());
        if (pause > 0)
        {
            LogFailure(RetryPartialAsync(stream, partial, pause, revision), "Showing a streamed partial after the pause");
            return;
        }

        if (!growing)
        {
            Present(stream.RequestId, completion, field, (int)stream.Elapsed.ElapsedMilliseconds, stream.Sequence, stream.FocusEpoch, stream.Ct,
                streamed: stream);
            return;
        }
        if (IsDismissed(field, completion.Visible)) return;
        var grown = Grown(_session!, completion);
        if (!_overlay.Show(grown.VisibleText, field.CaretRect, style.Value, field))
        {
            CancelSession("the streamed suggestion has no visible layout");
            return;
        }
        if (!InUiVisit(stream.FocusEpoch) || !MayShow(field) || !TryPublishPreview(stream, completion.Predicted))
        {
            EndStream(stream.RequestId, "the stream changed during layout");
            return;
        }
        _session = grown;
        _sessionField = field;
        PublishOffer();
        _logger.LogDebug("Streamed suggestion req={ReqId} grew to {Chars} chars.", stream.RequestId, grown.VisibleText.Length);
    }

    private async Task RetryPartialAsync(PartialStream stream, string partial, double pauseSeconds, int revision)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(pauseSeconds), _clock, stream.Ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        QueuePartial(stream, partial, revision);
    }

    /// <summary>Clears a streamed suggestion that is still growing, once its request ends without a final answer.</summary>
    private void EndStream(string requestId, string reason)
    {
        if (_streaming?.RequestId != requestId) return;
        _streaming = null;
        if (_session?.RequestId != requestId) return;
        _logger.LogInformation("Suggestion cleared ({Reason}).", reason);
        ResetAcceptKeyState();
        ClearSession();
    }

    /// <summary>
    /// Swaps a streamed suggestion for the final answer, which was checked against the same text.
    /// An inconsistent answer withdraws the offer, including any still-hidden remainder.
    /// </summary>
    private void ReplaceStream(FinalCompletion completion, FocusedField field, bool prefetch)
    {
        if (_session is not { } current || _streaming is not { } stream) return;
        if (!completion.Predicted.StartsWith(current.PredictedText.TrimEnd(), StringComparison.Ordinal)
            || !completion.Visible.StartsWith(current.VisibleText.TrimEnd(), StringComparison.Ordinal)
            || IsDismissed(field, completion.Visible))
        {
            EndStream(current.RequestId, "the final answer did not confirm the preview");
            return;
        }
        _streaming = null;
        var final = Grown(current, completion);
        var style = StyleFor(field, correction: null);
        if (style is null || !_overlay.Show(final.VisibleText, field.CaretRect, style.Value, field)
            || !InUiVisit(stream.FocusEpoch) || !MayShow(field))
        {
            CancelSession("the finished suggestion has no visible layout");
            return;
        }
        _session = final;
        _sessionField = field;
        PublishOffer();
        _logger.LogDebug("Final answer req={ReqId} replaced the streamed suggestion ({Chars} chars).", final.RequestId, final.VisibleText.Length);
        if (prefetch) PrefetchContinuation(final, atOffer: true);
    }

    private bool IsStreaming(string requestId) => _streaming?.RequestId == requestId && _session?.RequestId == requestId;

    private static SuggestionSession Grown(SuggestionSession session, FinalCompletion completion) =>
        session with { PredictedText = completion.Predicted, FirstOfferLength = completion.FirstOfferLength };
}
