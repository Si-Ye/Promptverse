using Cotabby.Core.Context;
using Cotabby.Core.Focus;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorWindowBindingTests : CoordinatorHarness
{
    private static FocusedField Editor() => Fields.Text("", "SampleEditor", singleLine: true) with
    {
        FieldId = "draft|ControlType.Edit", ClassName = "Edit", Label = "Draft",
        AutomationId = "draft", WindowTitle = "Draft", ForegroundWindowHandle = 101, NativeWindowHandle = 102,
    };

    [Theory]
    [InlineData(201, 202)]
    [InlineData(201, 102)]
    [InlineData(101, 202)]
    [InlineData(101, 0)]
    [InlineData(0, 102)]
    public void BothWindowHandlesArePartOfTheFieldIdentity(long root, int edit)
    {
        var offered = Editor();
        var live = offered with { ForegroundWindowHandle = root, NativeWindowHandle = edit };
        Assert.False(offered.IsSameField(live));
        Assert.False(live.IsSameField(offered));
        Assert.NotEqual(ScreenContextSource.IdentityOf(offered), ScreenContextSource.IdentityOf(live));
    }

    [Theory]
    [InlineData(201, 202, false)]
    [InlineData(101, 202, false)]
    [InlineData(201, 102, false)]
    [InlineData(101, 0, false)]
    [InlineData(0, 102, false)]
    [InlineData(201, 202, true)]
    [InlineData(101, 202, true)]
    [InlineData(201, 102, true)]
    [InlineData(101, 0, true)]
    [InlineData(0, 102, true)]
    public async Task ALookalikeEditorCannotReceiveTheOffer(long root, int edit, bool inInserter)
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = false, PredictAheadWhileTyping = false };
        Focus.Focus(Editor());
        await KeysHandled();
        Coordinator.Diagnostics.Start();
        Type("hello");
        await Shown(" world again");
        var other = Focus.Current! with { ForegroundWindowHandle = root, NativeWindowHandle = edit };
        int moved = 0;
        void Switch()
        {
            if (Interlocked.Exchange(ref moved, 1) == 0) Focus.Replace(other);
        }
        if (inInserter) Focus.BeforeEdit = Switch;
        else Focus.ReadLayout = current =>
        {
            if (Overlay.Text.Length != 0) return current;
            Switch();
            return other;
        };
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Equal(1, moved);
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello`", Focus.Current!.Text); // Only the original physical key was returned.
        Assert.Contains(Coordinator.Diagnostics.Snapshot(), s => s.Signal == InputSignal.KeyReturned);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task VirtualEditorAlsoKeepsTheOriginalNativeKeyboardTarget()
    {
        Focus.Focus(Editor() with { NativeWindowHandle = 0, KeyboardFocusHandle = 500 });
        await KeysHandled();
        Type("hello");
        await Shown(" world again");
        Focus.BeforeEdit = () => Focus.Replace(Focus.Current! with { KeyboardFocusHandle = 501 });
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello`", Focus.Current!.Text);
    }

    [Fact]
    public async Task AnAcceptedTailDoesNotSilenceADifferentEditorWithTheSameDraft()
    {
        Coordinator.Settings = Coordinator.Settings with { PredictAheadWhileTyping = false, UsesEndpoint = true };
        Engine.Completion = r => r.Prefix == "hello" ? " world again" : "";
        Focus.Focus(Editor());
        await KeysHandled();
        Type("hello");
        await Shown(" world again");
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Single(Focus.Insertions);
        Focus.Focus(Editor() with { FieldId = "second" });
        await KeysHandled();
        Type("hello");
        await Settled();
        Assert.Equal(" world again", Overlay.Text);
        Assert.Single(Focus.Insertions);
    }

    [Fact]
    public void MovingAWindowIsNotAChangeOfEditor()
    {
        var field = Editor() with { KeyboardFocusHandle = 102 };
        var moved = field with { FieldRect = new(50, 20, 490, 45), CaretRect = new(75, 25, 1, 20) };
        Assert.True(field.IsSameField(moved));
        Assert.Equal(ScreenContextSource.IdentityOf(field), ScreenContextSource.IdentityOf(moved));
    }
}
