using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Cotabby.Core.Focus;
using Microsoft.Extensions.Logging;

namespace Cotabby.Core.Suggestions;

public sealed partial class SuggestionCoordinator
{
    // Only a fingerprint survives the load. The request and its optional context are built
    // from a fresh read on the normal work queue, never from a saved piece of the draft.
    private sealed record PendingInput(long Sequence, long SubmittedAt, long Epoch, int Offset, byte[] Fingerprint);
    private PendingInput? _pendingInput;
    private long _loadEpoch;
    private static readonly TimeSpan InputLifetime = TimeSpan.FromSeconds(15);

    private static byte[] Fingerprint(FocusedField field)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string value in new[] { field.FieldId, field.HelpText, FocusIdentity(field) })
        {
            hash.AppendData(BitConverter.GetBytes(value.Length));
            hash.AppendData(MemoryMarshal.AsBytes(value.AsSpan()));
        }
        hash.AppendData(MemoryMarshal.AsBytes(field.Text.AsSpan()));
        return hash.GetHashAndReset();
    }

    private void ForgetPendingInput()
    {
        Interlocked.Increment(ref _loadEpoch);
        _pendingInput = null;
    }

    private void DeferUntilModelReady(PredictionWork work, FocusedField field, CancellationToken ct)
    {
        if (work.Retry is not null || work.Settings.UsesEndpoint || ct.IsCancellationRequested
            || !IsAvailableIn(field) || field.CaretOffset != field.PrecedingLength) return;
        var pending = new PendingInput(work.Sequence, work.SubmittedAt, work.Epoch, field.CaretOffset, Fingerprint(field));
        Post(() =>
        {
            if (ct.IsCancellationRequested || !MayResume(pending)) return;
            _pendingInput = pending;
            // Publication may have won the race with this UI callback.
            if (_engine.IsModelReady) ResumePendingInput();
        });
    }

    /// <summary>Called by the host for a finished local load, including failure or cancellation.</summary>
    public void LocalModelLoadCompleted(bool succeeded) => Post(() =>
    {
        if (!succeeded) ForgetPendingInput();
        else ResumePendingInput();
    });

    private bool MayResume(PendingInput pending) =>
        !_disposed && pending.Sequence == Interlocked.Read(ref _keySequence)
        && pending.Epoch == Volatile.Read(ref _loadEpoch) && !_settings.UsesEndpoint
        && _clock.GetElapsedTime(pending.SubmittedAt) < InputLifetime
        && PausedReason() is null;

    private void ResumePendingInput()
    {
        var pending = _pendingInput;
        _pendingInput = null;
        if (pending is null || !MayResume(pending) || _session is not null || !_engine.IsModelReady
            || _ime.IsComposing || InlineCaptureActive?.Invoke() == true) return;
        _logger.LogDebug("Rechecking the last input after local model load.");
        SchedulePrediction(typed: null, retry: pending);
    }

    private FocusedField? ReadPendingInput(PendingInput pending)
    {
        var field = _focus.Refresh(readHostText: true);
        if (field is null || !MayResume(pending) || !_engine.IsModelReady || !IsAvailableIn(field)
            || field.HostIsPredicting || field.CaretOffset != pending.Offset
            || StyleFor(field, correction: null) is null
            || !Fingerprint(field).AsSpan().SequenceEqual(pending.Fingerprint)) return null;
        return field;
    }
}
