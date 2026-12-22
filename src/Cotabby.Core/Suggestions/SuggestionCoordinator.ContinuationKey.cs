using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    private void OwnAcceptKeyBriefly(FocusedField field, string requestId, string expected)
    {
        ReleaseOwnership();
        _ownership = new AcceptKeyOwnership(requestId, AcceptWordKeyFor(field.ProcessName),
            _clock.GetTimestamp() + (long)(PostExhaustionWindow.TotalSeconds * _clock.TimestampFrequency),
            field, expected, _uiFocusEpoch);
        LogFailure(ExpireOwnershipAsync(requestId), "Ending the continuation key wait");
    }

    // Stay below the hook's hard hold limit, even if the UI or the host stops responding.
    private async Task ExpireOwnershipAsync(string requestId)
    {
        await Task.Delay(PostExhaustionWindow, _clock).ConfigureAwait(false);
        ReleaseOwnership(requestId);
    }

    private bool MatchesContinuation(AcceptKeyOwnership owner, FocusedField live) =>
        StillFocused(owner.FocusEpoch) && TypingPrediction.IsSameCaretPlace(owner.Field, live)
        && SuggestionSessionReconciler.IsPublished(owner.Expected, live.PrecedingText);

    private bool CanInherit(Offer offer, string parentId) =>
        StillFocused(offer.FocusEpoch) && offer.Link is { } link && offer.ContinuationOf == parentId && offer.Offset == 0
        && offer.AcceptWord == link.Word && _clock.GetTimestamp() < link.ExpiresAt;

    // Attach the key on the hook thread. Presentation, cancellation and expiry compete
    // for the same immutable record. Only the winner can consume or return its hold.
    private void QueueContinuationKey(AcceptKeyOwnership owner, IKeyHold hold)
    {
        if (!StillFocused(owner.FocusEpoch))
        {
            ReturnContinuationKey(hold);
            return;
        }
        var queued = owner with { Hold = hold };
        if (owner.Hold is not null || !ReferenceEquals(Interlocked.CompareExchange(ref _ownership, queued, owner), owner))
        {
            // The UI may have published this exact successor while BeginHold was
            // collecting the key. Only that offer can inherit the pending press.
            if (owner.Hold is null && _clock.GetTimestamp() < owner.ExpiresAt
                && _offer is { } offer && CanInherit(offer, owner.RequestId))
                PostAccept(offer, all: false, isRepeat: true, hold, CanSeeOffer(offer), Now(), inherited: true);
            else ReturnContinuationKey(hold);
            return;
        }

        // While a decode is parked a click can silently move the target. Do not hold
        // subsequent typing until the deadline when a fresh read can disprove it now.
        _ = Task.Run(() =>
        {
            if (!ReferenceEquals(_ownership, queued)) return;
            try
            {
                var live = _focus.Refresh(readHostText: true);
                if (live is not null && UsableTarget(owner.Field, live, null)
                    && (MatchesContinuation(owner, live)
                        || SuggestionSessionReconciler.IsPublishing(owner.Field.PrecedingText, owner.Expected, live.PrecedingText)
                        || SuggestionSessionReconciler.IsPublished(owner.Field.PrecedingText, live.PrecedingText))) return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not verify the target of the continuation key.");
            }
            ReleaseOwnership(queued.RequestId);
        });
    }

    private void ReleaseOwnership(string? requestId = null)
    {
        while (_ownership is { } owner && (requestId is null || owner.RequestId == requestId))
        {
            if (!ReferenceEquals(Interlocked.CompareExchange(ref _ownership, null, owner), owner)) continue;
            if (owner.Hold is { } held) ReturnContinuationKey(held);
            return;
        }
    }

    private void ReturnContinuationKey(IKeyHold hold)
    {
        try { GiveBackAcceptKey(hold, "the continuation could not use it"); }
        finally { hold.Release(); }
    }
}
