using Cotabby.Core.Focus;

namespace Cotabby.Core.Insertion;

/// <summary>
/// Inserts text into the focused field.
/// </summary>
public interface ITextInserter
{
    /// <summary>
    /// Insert <paramref name="text"/> at the caret of <paramref name="target"/>.
    /// Returns false if the insertion was rejected. Implementations must tolerate a second
    /// call while the first is still in flight, because accepts can arrive in quick succession.
    /// </summary>
    Task<bool> InsertAsync(FocusedField target, string text, CancellationToken ct);

    /// <summary>
    /// Delete <paramref name="deleteCount"/> UTF-16 units before the caret and insert
    /// <paramref name="text"/> in their place.
    /// </summary>
    Task<bool> ReplaceAsync(FocusedField target, int deleteCount, string text, CancellationToken ct);

    /// <summary>Take ownership at the final validation, after waiting for the edit lock.
    /// A transport with additional waits must defer tryStart until the first actual send.</summary>
    Task<SuggestionEdit> ApplyTriggerAsync(FocusedField target, int deleteCount, string text,
        Func<bool> sameVisit, Func<FocusedField, bool> stillCurrent, Func<bool> tryStart) =>
        ApplyDuringFocusAsync(target, deleteCount, text, sameVisit, live => stillCurrent(live) && tryStart());

    /// <summary>Bind an edit to one continuous visit to an editor. An asynchronous
    /// transport also checks the visit after waiting and between separate sends.</summary>
    Task<SuggestionEdit> ApplyDuringFocusAsync(FocusedField target, int deleteCount, string text,
        Func<bool> sameVisit, Func<FocusedField, bool> stillCurrent) =>
        sameVisit() ? ApplySuggestionAsync(target, deleteCount, text, live => sameVisit() && stillCurrent(live))
                    : Task.FromResult(SuggestionEdit.Stale);

    /// <summary>
    /// Apply a freshly checked suggestion. An inserter which queues edits or prepares a paste
    /// must check again after the wait, before sending any keys. Only a proven no-op returns
    /// Stale. A failed edit may have sent some of its keys already.
    /// </summary>
    async Task<SuggestionEdit> ApplySuggestionAsync(
        FocusedField target, int deleteCount, string text, Func<FocusedField, bool> stillCurrent)
    {
        if (!stillCurrent(target)) return SuggestionEdit.Stale;
        bool sent = deleteCount == 0
            ? await InsertAsync(target, text, CancellationToken.None).ConfigureAwait(false)
            : await ReplaceAsync(target, deleteCount, text, CancellationToken.None).ConfigureAwait(false);
        return sent ? SuggestionEdit.Applied : SuggestionEdit.Failed;
    }
}

/// <summary>Submitted needs fresh publication evidence. Only Stale guarantees no attempted write.</summary>
public enum SuggestionEdit { Applied, Stale, Failed, Submitted }
