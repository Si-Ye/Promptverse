using Cotabby.App.Inline;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Insertion;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotabby.Inference.Tests;

/// <summary>Exercise the handoff between the real controller and an in-memory editor. No system hooks.</summary>
public sealed class InlineCommitTests
{
    private sealed class Commit(Host host) : InlineCaptureController(host, host, host, NullLogger.Instance)
    {
        public void Connect() => Subscribe();
        public Task Submit() => QueueReplacement(host.Current!, "/2+2", "4", "test", field =>
        {
            var callback = host.Checking;
            host.Checking = null;
            callback?.Invoke();
            return FieldSafetyPolicy.Allows(field);
        });
        protected override void OnKeyEvent(object? sender, KeyEventArgs args) { }
        protected override void OnFocusChanged(object? sender, FocusedField? field) { }
        protected override void OnDispose() { }
    }

    private sealed class Host : IKeyboardHook, IKeyHold, IFocusTracker, ITextInserter
    {
        public FocusedField? Current { get; set; } = new()
        {
            ProcessId = 10, ProcessName = "editor", FieldId = "box", Text = "go /2+2", CaretOffset = 7,
            FieldRect = new(0, 0, 300, 40), CaretRect = new(55, 2, 1, 20),
            IsSingleLine = true, IsSecure = false, WindowTitle = "Notes", VisitId = 42
        };
        public event EventHandler<FocusedField?>? FocusChanged;
        public event EventHandler<KeyEventArgs>? KeyEvent { add { } remove { } }
        public Func<int, IKeyPressSnapshot?>? CaptureHeldPress { set { } }
        public int Returns, Releases, Attempts;
        public TimeSpan? Remaining { get; set; } = KeyHold.MaxHold;
        public Action? WhileWaiting { get; set; }
        public Action? Checking { get; set; }
        public Action? StartingHold { get; set; }
        public SuggestionEdit Outcome { get; set; } = SuggestionEdit.Applied;
        public void Notify(FocusedField? field) => FocusChanged?.Invoke(this, Current = field);
        public FocusedField? Refresh(bool readHostText = false) => Current;
        public void Start() { }
        public void Stop() { }
        public void Dispose() { }
        public void GiveBackKey() => Returns++;
        public void Release() => Releases++;
        public IKeyHold BeginHold()
        {
            StartingHold?.Invoke();
            return this;
        }
        public Task<bool> InsertAsync(FocusedField f, string text, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> ReplaceAsync(FocusedField f, int count, string text, CancellationToken ct) => throw new NotSupportedException();

        public Task<SuggestionEdit> ApplyDuringFocusAsync(FocusedField f, int count, string text,
            Func<bool> sameVisit, Func<FocusedField, bool> valid)
        {
            WhileWaiting?.Invoke();
            if (!sameVisit() || !valid(Current!)) return Task.FromResult(SuggestionEdit.Stale);
            Attempts++;
            return Task.FromResult(Outcome);
        }
    }

    [Theory]
    [InlineData(true, "same", 1, 0)]
    [InlineData(false, "same", 1, 0)]
    [InlineData(true, "away", 0, 0)]
    [InlineData(false, "away", 0, 0)]
    [InlineData(false, "newVisit", 0, 0)]
    [InlineData(false, "protected", 0, 0)]
    [InlineData(false, "changed", 0, 1)]
    public async Task NotificationAtHandoff(bool beforeHold, string change, int attempts, int returns)
    {
        using var host = new Host();
        using var owner = new Commit(host);
        owner.Connect();
        var before = host.Current!;
        void Interrupt()
        {
            switch (change)
            {
                case "same": host.Notify(before with { }); break;
                case "away": host.Notify(null); host.Notify(before); break;
                case "newVisit": host.Notify(before with { VisitId = 43 }); break;
                case "protected": host.Notify(before with { IsSecure = true }); host.Notify(before); break;
                case "changed": host.Notify(before with { Text = "changed" }); break;
            }
        }
        if (beforeHold) host.Checking = Interrupt;
        else host.StartingHold = Interrupt;
        await owner.Submit();
        Assert.Equal(attempts, host.Attempts);
        Assert.Equal(returns, host.Returns);
        Assert.Equal(1, host.Releases);
    }

    [Theory]
    [InlineData("normal", 1, 0)]
    [InlineData("duplicate", 1, 0)]
    [InlineData("changed", 0, 1)]
    [InlineData("late", 0, 1)]
    [InlineData("tooLateToReturn", 0, 0)]
    [InlineData("return", 0, 0)]
    [InlineData("protected", 0, 0)]
    [InlineData("failed", 1, 0)]
    [InlineData("submitted", 1, 0)]
    public async Task DecideExactlyOnceBeforeFirstWrite(string action, int attempts, int returns)
    {
        using var host = new Host();
        using var owner = new Commit(host);
        owner.Connect();
        var before = host.Current!;
        host.WhileWaiting = () =>
        {
            switch (action)
            {
                case "duplicate": host.Notify(before with { }); break;
                case "changed": host.Current = before with { Text = "to /2+2" }; break;
                case "late": host.Remaining = TimeSpan.FromMilliseconds(40); break;
                case "tooLateToReturn": host.Remaining = TimeSpan.Zero; break;
                case "return": host.Notify(null); host.Notify(before); break;
                case "protected": host.Notify(before with { IsSecure = true }); break;
                case "failed": host.Outcome = SuggestionEdit.Failed; break;
                case "submitted": host.Outcome = SuggestionEdit.Submitted; break;
            }
        };
        await owner.Submit();
        Assert.Equal(attempts, host.Attempts);
        Assert.Equal(returns, host.Returns);
        Assert.Equal(1, host.Releases);
    }
}
