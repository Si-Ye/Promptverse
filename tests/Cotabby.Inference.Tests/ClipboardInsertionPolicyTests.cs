using System.Reflection;
using Cotabby.App.Settings;
using Cotabby.Core.Focus;
using Cotabby.Core.Insertion;
using Cotabby.Win32.Insertion;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Inference.Tests;

public sealed class ClipboardInsertionPolicyTests
{
    [Fact]
    public void ExistingInsertionPreferenceIsSeparateFromModelContext()
    {
        var old = SettingsStore.Parse("""{"ClipboardContext":false}""");
        Assert.True(old.AllowClipboardPaste);
        var guarded = SettingsStore.Parse("""{"ClipboardContext":true,"AllowClipboardPaste":false}""");
        Assert.True(guarded.ClipboardContext);
        Assert.False(guarded.AllowClipboardPaste);
    }

    [Fact]
    public async Task StopWaitsForPendingRestoreAndBlocksNewWrites()
    {
        var inserter = new SendInputTextInserter(NullLogger<SendInputTextInserter>.Instance) { AllowClipboardPaste = false };
        var fake = new FocusedField
        {
            ProcessId = -1, ProcessName = "synthetic", CaretOffset = 0, Text = "",
            FieldRect = default, CaretRect = default, IsSecure = false, IsSingleLine = false,
        };
        Assert.Equal(SuggestionEdit.Stale, await inserter.ApplySuggestionAsync(fake, 1, "a\nb", _ => false));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var gate = (SemaphoreSlim)typeof(SendInputTextInserter).GetField("_gate", flags)!.GetValue(inserter)!;
        await gate.WaitAsync();
        var restore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        typeof(SendInputTextInserter).GetMethod("ReleaseAfter", flags)!.Invoke(inserter, [restore.Task]);
        var stopping = inserter.StopAsync();
        Assert.False(stopping.IsCompleted);
        restore.SetResult();
        await stopping.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(SuggestionEdit.Stale, await inserter.ApplySuggestionAsync(fake, 0, "short", _ => false));
    }
}
