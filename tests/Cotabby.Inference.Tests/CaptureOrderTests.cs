using System.Reflection;
using Cotabby.Core.Focus;
using Cotabby.Win32.Focus;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Inference.Tests;

public class CaptureOrderTests
{
    [Fact]
    public void ACoalescedInterruptionRemainsVisibleOnTheReturnedSnapshot()
    {
        // Publish synthetic observations directly. This never subscribes to system UIA events.
        using var tracker = new UiaFocusTracker(NullLogger<UiaFocusTracker>.Instance);
        var publish = typeof(UiaFocusTracker).GetMethod("Publish", BindingFlags.Instance | BindingFlags.NonPublic)!;
        bool Accept(long sequence, FocusedField? field) =>
            (bool)publish.Invoke(tracker, [sequence, field, null])!;
        var a = new FocusedField
        {
            ProcessId = 7, ProcessName = "editor", FieldId = "body", Text = "draft", CaretOffset = 5,
            FieldRect = new(0, 0, 300, 40), CaretRect = new(55, 2, 1, 20),
            IsSingleLine = true, IsSecure = false, WindowTitle = "Notes"
        };
        Assert.True(Accept(1, a));
        var first = tracker.Current!;
        Assert.True(Accept(2, a with { WindowTitle = "*Notes", Text = "drafts", CaretOffset = 6 }));
        Assert.True(FieldSafetyPolicy.SameTarget(first, tracker.Current!));
        Assert.True(Accept(4, null));
        Assert.True(Accept(5, a));
        Assert.False(Accept(3, first));
        var returned = tracker.Current!;
        Assert.False(FieldSafetyPolicy.SameTarget(first, returned));
        Assert.True(Accept(6, a with { HelpText = "another purpose" }));
        Assert.NotEqual(returned.VisitId, tracker.Current!.VisitId);
    }

    [Fact]
    public void RefreshOvertakingAChangeCannotReuseTheOldVisit()
    {
        using var tracker = new UiaFocusTracker(NullLogger<UiaFocusTracker>.Instance);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var order = (CaptureOrder<FocusedField>)typeof(UiaFocusTracker).GetField("_current", flags)!.GetValue(tracker)!;
        var publish = typeof(UiaFocusTracker).GetMethod("Publish", flags)!;
        var a = new FocusedField
        {
            ProcessId = 9, ProcessName = "host", FieldId = "entry", Text = "hi", CaretOffset = 2,
            FieldRect = new(0, 0, 300, 40), CaretRect = new(55, 2, 1, 20),
            IsSingleLine = true, IsSecure = false, WindowTitle = "Notes"
        };
        bool Accept(long seq, FocusedField? field) => (bool)publish.Invoke(tracker, [seq, field, null])!;
        Assert.True(Accept(order.Begin(), a));
        var original = tracker.Current!;
        Assert.True(Accept(order.Begin(), a));
        Assert.Equal(original.VisitId, tracker.Current!.VisitId);
        long leaving = order.Begin();
        long back = order.Begin();
        Assert.True(Accept(back, a));
        Assert.False(Accept(leaving, null));
        Assert.NotEqual(original.VisitId, tracker.Current!.VisitId);
        Assert.False(FieldSafetyPolicy.SameTarget(original, tracker.Current!));
    }

    [Fact]
    public void ACaptureThatStartedEarlier_DoesNotReplaceALaterOne()
    {
        // A refresh starts on the old field, focus moves, and the focus event's capture finishes first.
        var order = new CaptureOrder<string>();
        long refresh = order.Begin();
        long focusEvent = order.Begin();
        Assert.True(order.TryPublish(focusEvent, "password field"));
        Assert.False(order.TryPublish(refresh, "old field"));
        Assert.Equal("password field", order.Current);
    }

    [Fact]
    public void CapturesFinishingInOrder_AreEachPublished()
    {
        var order = new CaptureOrder<string>();
        Assert.True(order.TryPublish(order.Begin(), "a"));
        Assert.True(order.TryPublish(order.Begin(), "b"));
        Assert.True(order.TryPublish(order.Begin(), null));
        Assert.Null(order.Current);
    }

    [Fact]
    public void Reset_DropsCapturesStillRunning()
    {
        var order = new CaptureOrder<string>();
        long running = order.Begin();
        order.Reset();
        Assert.False(order.TryPublish(running, "stale"));
        Assert.Null(order.Current);
        Assert.True(order.TryPublish(order.Begin(), "fresh"));
    }

    [Fact]
    public void Deliver_PassesOnEachCaptureInTurn()
    {
        var order = new CaptureOrder<string>();
        var seen = new List<string?>();
        long first = order.Begin();
        order.TryPublish(first, "a");
        order.Deliver(first, seen.Add);
        long second = order.Begin();
        order.TryPublish(second, "b");
        order.Deliver(second, seen.Add);
        Assert.Equal(["a", "b"], seen);
    }

    [Fact]
    public void Deliver_DropsACaptureOnceALaterOneWasPassedOn()
    {
        // Tracking starts and reads focus, a focus event's read finishes and is passed on, and
        // only then is the start's read passed on. Listeners must end with the event's field.
        var order = new CaptureOrder<string>();
        var seen = new List<string?>();
        long start = order.Begin();
        order.TryPublish(start, "old field");
        long focusEvent = order.Begin();
        order.TryPublish(focusEvent, "new field");

        order.Deliver(focusEvent, seen.Add);
        order.Deliver(start, seen.Add);

        Assert.Equal(["new field"], seen);
    }

    [Fact]
    public void Deliver_PassesOnTheLaterValueForAnEarlierCaptureNotYetOvertaken()
    {
        var order = new CaptureOrder<string>();
        var seen = new List<string?>();
        long start = order.Begin();
        order.TryPublish(start, "old field");
        order.TryPublish(order.Begin(), "new field");

        order.Deliver(start, seen.Add);

        Assert.Equal(["new field"], seen);
    }

    [Fact]
    public void Deliver_DropsACaptureStartedBeforeAReset()
    {
        var order = new CaptureOrder<string>();
        var seen = new List<string?>();
        long running = order.Begin();
        order.Reset();
        order.Deliver(running, seen.Add);
        Assert.Empty(seen);
    }
}
