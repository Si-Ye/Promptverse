using Cotabby.Core.Focus;
using Cotabby.Core.Insertion;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;
using Cotabby.Win32.Clipboard;
using Cotabby.Win32.Focus;
using Microsoft.Extensions.Logging;

namespace Cotabby.Win32.Insertion;

/// <summary>
/// <see cref="ITextInserter"/> that types short single-line text as Unicode keystrokes and pastes
/// everything else through the clipboard.
/// </summary>
/// <remarks>
/// Long keystroke bursts drop characters in many hosts. Notepad accepts only about the first ten
/// of forty before its input queue overflows. A paste goes through the host's own paste handler,
/// which inserts any length at once.
/// <para>
/// The paste saves the formats on the clipboard that <see cref="ClipboardFormatPolicy"/> keeps,
/// writes the suggestion, sends any backspaces and Ctrl+V, and later puts the saved content back.
/// The restore waits long enough for a slow host to read the clipboard, and it is skipped when
/// anything else wrote to the clipboard meanwhile, so a copy the user made in that time is kept.
/// When the clipboard cannot be read, saved within its limits or written, single-line text is
/// typed in short bursts instead and multi-line text is not inserted, since typing a line break as
/// Enter could send a chat message. The clipboard is swapped before any backspace, so then nothing
/// is deleted either.
/// </para>
/// <para>
/// Before every batch of keys the foreground window is checked against the target field, so
/// keys never land in a window the user switched to.
/// </para>
/// </remarks>
public sealed class SendInputTextInserter : ITextInserter
{
    private readonly ILogger<SendInputTextInserter> _logger;
    private readonly ClipboardTextReader? _clipboardContext;
    private readonly IFocusTracker? _focus;

    // Held from the first key of an insertion until its clipboard restore, so the next paste
    // never saves the suggestion as the user's clipboard.
    private readonly SemaphoreSlim _gate = new(1, 1);
    // Owned by the active edit under _gate, including its paste or repair waits.
    private Func<bool>? _sameVisit;
    private bool _sent;
    private bool _targetLost;
    private bool VisitIsCurrent => !_stopped && (_sameVisit?.Invoke() ?? true);
    private volatile bool _stopped;
    private volatile bool _allowClipboardPaste = true;

    public bool AllowClipboardPaste
    {
        get => _allowClipboardPaste;
        set => _allowClipboardPaste = value;
    }

    /// <summary>The gate remains held until any outstanding paste has restored the clipboard.</summary>
    public async Task StopAsync()
    {
        _stopped = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
    }

    /// <param name="clipboardContext">Told about every paste, so it does not take one for a copy by the user.</param>
    /// <param name="focus">Reads the field after a typed edit, so keys the host dropped can be sent again.</param>
    public SendInputTextInserter(
        ILogger<SendInputTextInserter> logger, ClipboardTextReader? clipboardContext = null, IFocusTracker? focus = null)
    {
        _logger = logger;
        _clipboardContext = clipboardContext;
        _focus = focus;
    }

    /// <summary>How long a typed edit gets to show in the field before it is checked.</summary>
    private const int VerifyTimeoutMs = 300;
    private const int VerifyPollMs = 30;

    /// <summary>Lets the host apply the deletes before the replacement text arrives.</summary>
    private const int DeleteSettleMs = 40;

    /// <summary>Lets the host see the clipboard update before the paste.</summary>
    private const int ClipboardSettleMs = 15;

    /// <summary>
    /// How long the host gets to read the clipboard after Ctrl+V before the user's content goes
    /// back. Notepad and Electron need under 100 ms, but a busy or remote host can take far longer.
    /// </summary>
    private const int RestoreSettleMs = 500;

    private const int RestoreAttempts = 3;
    private const int RestoreRetryMs = 150;

    /// <summary>Pause between typed bursts, so the host's input queue drains.</summary>
    private const int BurstGapMs = 20;

    /// <summary>Pause between the backspaces of a replacement.</summary>
    private const int BackspaceSpacingMs = 4;

    public async Task<bool> ReplaceAsync(FocusedField target, int deleteCount, string text, CancellationToken ct) =>
        await ReplaceCoreAsync(target, deleteCount, text, ct, null).ConfigureAwait(false) == SuggestionEdit.Applied;

    public Task<SuggestionEdit> ApplySuggestionAsync(
        FocusedField target, int deleteCount, string text, Func<FocusedField, bool> stillCurrent) =>
        ReplaceCoreAsync(target, deleteCount, text, CancellationToken.None, stillCurrent);

    public Task<SuggestionEdit> ApplyDuringFocusAsync(FocusedField target, int deleteCount, string text,
        Func<bool> sameVisit, Func<FocusedField, bool> stillCurrent) =>
        ReplaceCoreAsync(target, deleteCount, text, CancellationToken.None,
            live => sameVisit() && stillCurrent(live), sameVisit);

    public Task<SuggestionEdit> ApplyTriggerAsync(FocusedField target, int deleteCount, string text,
        Func<bool> sameVisit, Func<FocusedField, bool> stillCurrent, Func<bool> tryStart) =>
        ReplaceCoreAsync(target, deleteCount, text, CancellationToken.None, stillCurrent, sameVisit, tryStart);

    private async Task<SuggestionEdit> ReplaceCoreAsync(
        FocusedField target, int deleteCount, string text, CancellationToken ct, Func<FocusedField, bool>? stillCurrent,
        Func<bool>? sameVisit = null, Func<bool>? tryStart = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        _sameVisit = sameVisit;
        _sent = false;
        _targetLost = false;
        Task? restore = null;
        try
        {
            if (!FieldSafetyPolicy.Allows(target) || !VisitIsCurrent || !AllowClipboardPaste && SyntheticKeys.HasLineBreak(text))
                return SuggestionEdit.Stale;
            // Bypass both the keystroke burst and its drop-repair heuristic.
            // An uncertain window-message outcome must never fall back to typing.
            // Keep the established package restriction for the privileged native
            // replacement path. Other editors use the verified keyboard route.
            if (stillCurrent is not null && NotepadEdit.Handles(target, deleteCount, text)
                && ProcessNames.IsPackagedNotepad(target.ProcessId))
            {
                var result = NotepadEdit.Apply(target, text, () => _focus?.Refresh(readHostText: true),
                    stillCurrent, new NotepadEditor(target, sameVisit));
                _logger.LogInformation("Inserter (Notepad {Method}) chars={Chars} result={Result}",
                    NotepadEdit.NeedsKeys(text) ? "unicode" : "EM_REPLACESEL", text.Length, result);
                return result;
            }
            bool stale = false;
            bool ConfirmTarget()
            {
                try
                {
                    if (_focus?.Refresh(readHostText: true) is { } live && FieldSafetyPolicy.SameTarget(target, live)
                        && stillCurrent!(live)) return true;
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "The suggestion target could not be confirmed.");
                }
                stale = true;
                return false;
            }
            if (stillCurrent is not null && !ConfirmTarget()) return SuggestionEdit.Stale;
            string? before = stillCurrent is null ? ReadPreceding(target) : target.PrecedingText;
            if (before is not null && !EditRepair.StillBeforeCaret(target.PrecedingText, deleteCount, before))
            {
                _logger.LogInformation("Edit skipped: the text before the caret changed since it was planned.");
                return SuggestionEdit.Stale;
            }
            // The count is in UTF-16 units, and a host takes an emoji or a line break with one key.
            int backspaces = EditRepair.BackspacesFor(before ?? target.PrecedingText, deleteCount);
            // A paste saves the clipboard first, which can take a second. A key typed meanwhile
            // would be deleted in place of the planned text, so the check runs again before the backspaces.
            bool StillPlanned() => stillCurrent is not null ? ConfirmTarget()
                : before is null || deleteCount <= 0 || ReadPreceding(target) is not { } now
                || EditRepair.StillBeforeCaret(target.PrecedingText, deleteCount, now);
            if (tryStart is not null)
            {
                // A hold expiring between successive Backspaces must never leave a
                // partially erased trigger. Only attempt a bounded, single batch.
                // OS acceptance of that batch is not proof of a host write. No retry.
                if (text.Length == 0 || backspaces is <= 0 or > SyntheticKeys.MaxTypedChars)
                    return SuggestionEdit.Stale;
                bool submitted;
                if (SyntheticKeys.CanType(text))
                {
                    submitted = StillPlanned() && Send(target,
                        () => KeySender.ReplaceTrigger(backspaces, text), "trigger", tryStart);
                }
                else
                {
                    if (!AllowClipboardPaste) return SuggestionEdit.Stale;
                    (submitted, restore) = await PasteAsync(target, backspaces, text, StillPlanned, ct, tryStart)
                        .ConfigureAwait(false);
                }
                return submitted ? SuggestionEdit.Submitted : _sent ? SuggestionEdit.Failed : SuggestionEdit.Stale;
            }

            (bool inserted, restore) = await EditLockedAsync(target, backspaces, text, StillPlanned, ct).ConfigureAwait(false);
            // A failed clipboard preparation can also lead to a pending key burst.
            // The Notepad document is checked by the coordinator without replay.
            bool verifyOnly = stillCurrent is not null && target.HasBoundDocument && deleteCount == 0;
            if (inserted && restore is null && !verifyOnly)
                await RepairAsync(target, before, deleteCount, text, ct).ConfigureAwait(false);
            if (inserted) return SuggestionEdit.Applied;
            return !_sent && (stale || _targetLost || !VisitIsCurrent) ? SuggestionEdit.Stale : SuggestionEdit.Failed;
        }
        finally
        {
            _sameVisit = null;
            ReleaseAfter(restore);
        }
    }

    public Task<bool> InsertAsync(FocusedField target, string text, CancellationToken ct) =>
        string.IsNullOrEmpty(text) ? Task.FromResult(true) : ReplaceAsync(target, 0, text, ct);

    /// <summary>
    /// Sends backspaces one per call, a moment apart, then lets the host apply them. A burst of
    /// them sent in one call was seen to lose a key in Windows 11 Notepad, which left a character
    /// the edit meant to remove. False when the target lost the keyboard on the way.
    /// </summary>
    private async Task<bool> SendBackspacesAsync(FocusedField target, int count, CancellationToken ct)
    {
        if (count <= 0) return true;
        for (int i = 0; i < count; i++)
        {
            if (!Send(target, () => KeySender.SendBackspaces(1), "backspaces")) return false;
            if (i < count - 1) await Task.Delay(BackspaceSpacingMs, ct).ConfigureAwait(false);
        }
        await Task.Delay(DeleteSettleMs, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>The text before the caret of the target field now, or null when it cannot be read.</summary>
    private string? ReadPreceding(FocusedField target)
    {
        try
        {
            return _focus?.Refresh(readHostText: target.BrowserDocumentKey is not null) is { } field
                && TypingPrediction.IsSameCaretPlace(target, field) ? field.PrecedingText : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Checks a typed edit once the host has had time to show it, and sends the keys it dropped. Only
    /// typed edits are checked: a paste arrives whole or not at all, and the clipboard is busy.
    /// </summary>
    private async Task RepairAsync(FocusedField target, string? before, int deleteCount, string text, CancellationToken ct)
    {
        if (before is null) return;
        string expected = before[..Math.Max(0, before.Length - deleteCount)] + text;
        string? live = null;
        for (int waited = 0; waited <= VerifyTimeoutMs; waited += VerifyPollMs)
        {
            await Task.Delay(VerifyPollMs, ct).ConfigureAwait(false);
            if (!VisitIsCurrent) return;
            live = ReadPreceding(target);
            if (live is null) return;
            // The edit is there, possibly followed by what the user typed since.
            if (SuggestionSessionReconciler.SpaceNormalized(live)
                .StartsWith(SuggestionSessionReconciler.SpaceNormalized(expected), StringComparison.Ordinal))
            {
                return;
            }
        }
        if (live is null || EditRepair.Plan(before, deleteCount, text, live) is not { } plan) return;

        _logger.LogWarning(
            "The host dropped keys from an edit. Sending {Backspaces} backspaces and {Chars} chars again.",
            plan.Backspaces, plan.Text.Length);
        if (!await SendBackspacesAsync(target, plan.Backspaces, ct).ConfigureAwait(false)) return;
        if (plan.Text.Length > 0 && SyntheticKeys.CanType(plan.Text)) Send(target, () => KeySender.SendText(plan.Text), "text");
    }

    /// <summary>Releases the gate now, or once a pending clipboard restore has finished.</summary>
    private void ReleaseAfter(Task? restore)
    {
        if (restore is null)
        {
            _gate.Release();
            return;
        }
        _ = restore.ContinueWith(_ => _gate.Release(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Deletes before the caret and inserts, with the gate held. A paste also returns its pending
    /// clipboard restore.
    /// </summary>
    /// <param name="stillPlanned">False when the text the backspaces delete changed since the edit was planned.</param>
    private async Task<(bool Inserted, Task? Restore)> EditLockedAsync(
        FocusedField target, int backspaces, string text, Func<bool> stillPlanned, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(text)) return (await SendBackspacesAsync(target, backspaces, ct).ConfigureAwait(false), null);
        ct.ThrowIfCancellationRequested();

        // The text itself is logged at Debug only, so the default log never holds it.
        bool typed = SyntheticKeys.CanType(text);
        bool paste = !typed && AllowClipboardPaste;
        _logger.LogInformation(
            "Inserter ({Path}) {Len} chars target.pid={Pid} target.proc={Proc}",
            typed ? "unicode" : paste ? "clipboard paste" : "unicode bursts", text.Length, target.ProcessId, target.ProcessName);
        _logger.LogDebug("Inserter text \"{Text}\" hex={Hex}", LogText.Escape(text), LogText.Hex(text));

        if (typed)
        {
            if (!await SendBackspacesAsync(target, backspaces, ct).ConfigureAwait(false)) return (false, null);
            return (Send(target, () => KeySender.SendText(text), "text"), null);
        }
        if (paste) return await PasteAsync(target, backspaces, text, stillPlanned, ct).ConfigureAwait(false);
        if (SyntheticKeys.HasLineBreak(text) || !stillPlanned()) return (false, null);
        if (!await SendBackspacesAsync(target, backspaces, ct).ConfigureAwait(false)) return (false, null);
        return (await TypeInBurstsAsync(target, text, ct).ConfigureAwait(false), null);
    }

    /// <summary>
    /// Swaps the clipboard before anything is deleted, so an edit whose text cannot be pasted
    /// leaves the field as it was.
    /// </summary>
    private async Task<(bool Inserted, Task? Restore)> PasteAsync(
        FocusedField target, int backspaces, string text, Func<bool> stillPlanned, CancellationToken ct,
        Func<bool>? tryStart = null)
    {
        if (!VisitIsCurrent || !ForegroundTarget.Holds(target))
        {
            _logger.LogInformation("Paste skipped: the target field no longer has the keyboard.");
            return (false, null);
        }

        _clipboardContext?.BeginOwnWrite();
        ClipboardSnapshot? saved = null;
        uint ownSequence = 0;
        bool wrote = await Task.Run(() => AllowClipboardPaste && CanSendTo(target)
            && ClipboardSwap.TryReplaceWithText(text, out saved, out ownSequence))
            .ConfigureAwait(false);
        if (!wrote)
        {
            _clipboardContext?.EndOwnWrite(restored: true);
            if (_targetLost || tryStart is not null) return (false, null);
            _logger.LogWarning("Clipboard could not be read or written, so the suggestion is not pasted.");
            // Text with a line break cannot be typed either, so nothing is deleted for it.
            if (SyntheticKeys.HasLineBreak(text)) return (false, null);
            if (!stillPlanned()) return (false, null);
            if (!await SendBackspacesAsync(target, backspaces, ct).ConfigureAwait(false)) return (false, null);
            return (await TypeInBurstsAsync(target, text, ct).ConfigureAwait(false), null);
        }

        if (backspaces > 0 && !stillPlanned())
        {
            _logger.LogInformation("Paste skipped: the text before the caret changed while the clipboard was saved.");
            return (false, RestoreClipboardAsync(saved!, ownSequence, settle: false));
        }

        // From here the restore always runs, even when the paste is cancelled or fails, so the
        // suggestion never stays on the user's clipboard.
        bool pasted;
        try
        {
            if (tryStart is not null)
            {
                await Task.Delay(ClipboardSettleMs, ct).ConfigureAwait(false);
                pasted = stillPlanned() && Send(target, () => KeySender.ReplaceTrigger(backspaces, null), "trigger paste", tryStart);
            }
            else
            {
                pasted = await SendBackspacesAsync(target, backspaces, ct).ConfigureAwait(false);
                if (pasted)
                {
                    await Task.Delay(ClipboardSettleMs, ct).ConfigureAwait(false);
                    pasted = (backspaces > 0 || stillPlanned()) && Send(target, KeySender.SendPaste, "paste");
                }
            }
        }
        catch
        {
            await RestoreClipboardAsync(saved!, ownSequence, settle: false).ConfigureAwait(false);
            throw;
        }
        // Not awaited: the caller goes on while the host reads the clipboard, and the gate stays
        // held until the restore is done. Nothing was pasted when the send failed, so the restore
        // then runs at once.
        return (pasted, RestoreClipboardAsync(saved!, ownSequence, settle: pasted));
    }

    private async Task RestoreClipboardAsync(ClipboardSnapshot saved, uint ownSequence, bool settle)
    {
        bool ownTextGone = false;
        uint? restoredSequence = null;
        try
        {
            if (settle) await Task.Delay(RestoreSettleMs).ConfigureAwait(false);
            for (int attempt = 1; attempt <= RestoreAttempts; attempt++)
            {
                uint sequence = 0;
                var outcome = await Task.Run(() => ClipboardSwap.TryRestore(saved, ownSequence, out sequence))
                    .ConfigureAwait(false);
                if (outcome == ClipboardRestoreOutcome.ChangedSince)
                {
                    _logger.LogInformation("Clipboard changed after the paste, so it was left as it is.");
                    ownTextGone = true;
                    return;
                }
                if (outcome == ClipboardRestoreOutcome.Restored)
                {
                    ownTextGone = true;
                    restoredSequence = sequence;
                    return;
                }
                // A restore that failed part way changed the clipboard itself, so the retry expects that.
                if (sequence != 0)
                {
                    ownSequence = sequence;
                    ownTextGone = true;
                }
                if (attempt < RestoreAttempts) await Task.Delay(RestoreRetryMs).ConfigureAwait(false);
            }
            _logger.LogWarning("Clipboard restore failed.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Clipboard restore failed.");
        }
        finally
        {
            _clipboardContext?.EndOwnWrite(ownTextGone, restoredSequence, saved.IsPrivate);
        }
    }

    /// <summary>
    /// Types single-line text in short bursts when it cannot be pasted. Multi-line text is left
    /// out: a line break would have to be sent as Enter, which submits forms and sends messages.
    /// </summary>
    private async Task<bool> TypeInBurstsAsync(FocusedField target, string text, CancellationToken ct)
    {
        if (SyntheticKeys.HasLineBreak(text)) return false;
        bool first = true;
        foreach (var burst in SyntheticKeys.Bursts(text))
        {
            if (!first)
            {
                await Task.Delay(BurstGapMs, ct).ConfigureAwait(false);
                if (_stopped || _focus?.Refresh(readHostText: true) is not { } current
                    || !TypingPrediction.IsSameCaretPlace(target, current)) return false;
            }
            first = false;
            if (!Send(target, () => KeySender.SendText(burst), "text")) return false;
        }
        return true;
    }

    // The gate serializes edits. A target can acquire a different purpose while
    // waiting for a key burst or clipboard preparation without changing HWND.
    private bool CanSendTo(FocusedField target)
    {
        if (!_targetLost && VisitIsCurrent && ForegroundTarget.Holds(target)
            && (_focus is null || _focus.ConfirmsSafety(target)) && VisitIsCurrent)
            return true;
        _targetLost = true;
        return false;
    }

    /// <summary>Sends one batch if the target still has the keyboard. False when it did not go out whole.</summary>
    private bool Send(FocusedField target, Func<bool> send, string what, Func<bool>? tryStart = null)
    {
        if (!CanSendTo(target) || tryStart is not null && !tryStart())
        {
            _logger.LogInformation("Inserter stopped before {What}: the target field no longer has the keyboard.", what);
            return false;
        }
        _sent = true;
        if (send()) return true;
        _logger.LogWarning("SendInput did not take all {What} keys.", what);
        return false;
    }
}
