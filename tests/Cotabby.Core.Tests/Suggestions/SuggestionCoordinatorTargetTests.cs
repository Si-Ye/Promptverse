using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorTargetTests : CoordinatorHarness
{
    private async Task Offer(bool stream = false)
    {
        Focus.Focus(Fields.Text("") with { WindowTitle = "Draft Alpha", FieldId = "editor", HelpText = "reply" });
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = stream };
        if (stream) Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => " world again.";
        Type("hello");
        await Shown(" world again.");
        Engine.Completion = _ => "";
    }

    [Theory]
    [InlineData("title", false)]
    [InlineData("title", true)]
    [InlineData("placeholder", false)]
    [InlineData("placeholder", true)]
    [InlineData("host", false)]
    [InlineData("host", true)]
    [InlineData("cleared", false)]
    [InlineData("selection", true)]
    [InlineData("offset", true)]
    [InlineData("stream", true)]
    [InlineData("tail", false)]
    public async Task SilentChange_ReturnsTheKeyBeforeLaterTyping(string change, bool all)
    {
        await Offer(stream: change == "stream");
        var field = Focus.Current!;
        Focus.Replace(change switch
        {
            "placeholder" => field with { HelpText = "message" },
            "host" => field with { HostIsPredicting = true },
            "cleared" => field with { Text = "", CaretOffset = 0 },
            "selection" => field with { HasSelection = true },
            "offset" => field with { CaretOffset = field.Text.Length + 1 },
            "tail" => field with { Text = "hello\nnext" },
            _ => field with { WindowTitle = "Draft Beta" },
        });
        string before = Focus.Current!.Text;
        var accept = all ? Backtick : Keys.Tab();
        Assert.True(Hook.Press(accept));
        Hook.Hit(Keys.Char('x'));
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal(before + (all ? "\u0060" : "\t") + "x", Focus.Current!.Text);
        Assert.Equal("", Overlay.Text);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public async Task Watch_DoesNotTreatExternalTruncationAsUnpublishedKeys(int removed)
    {
        Type("abcdefghij");
        await Shown(" world again");
        Focus.Replace(Fields.Text("abcdefghij"[..^removed]));
        await Task.Delay(400);
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Empty(Focus.Insertions);
        Assert.Empty(Overlay.Text);
    }

    [Theory]
    [InlineData("*Draft Alpha")]
    [InlineData("Draft Alpha (4)")]
    public async Task TitleDecoration_StillAccepts(string title)
    {
        await Offer();
        Focus.Replace(Focus.Current! with { WindowTitle = title });
        Assert.True(Hook.Press(Keys.Tab()));
        await HoldEnded();
        Assert.Equal("hello world", Focus.Current!.Text);
    }

    [Fact]
    public async Task LateTargetLossReturnsRapidKeysInTheirOriginalOrder()
    {
        await Offer();
        Focus.BeforeEdit = () => Focus.Replace(Focus.Current! with { WindowTitle = "Draft Beta" });
        Assert.True(Hook.Hit(Backtick));
        Hook.Hit(Keys.Tab());
        Hook.Hit(Keys.Char('x'));
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello\u0060\tx", Focus.Current!.Text);
    }

    [Fact]
    public async Task ARealOutstandingInsertMayPublishBeforeTheNextAccept()
    {
        await Offer();
        Focus.IgnoresEdits = true;
        Assert.True(Hook.Press(Keys.Tab()));
        Assert.True(Hook.Press(Keys.Tab()));
        await Eventually(() => Focus.Insertions.Count == 1, "the first insert was sent");
        await Task.Delay(95);
        Assert.Single(Focus.Insertions);
        Focus.IgnoresEdits = false;
        Focus.Append(" world");
        await HoldEnded();
        Assert.Equal("hello world again.", Focus.Current!.Text);
    }

    [Fact]
    public async Task Accept_WaitsForAnActuallyTypedKey()
    {
        await Offer();
        Hook.Press(Keys.Char(' '));
        await Shown("world again.");
        Assert.True(Hook.Press(Keys.Tab()));
        await Task.Delay(45);
        Assert.Empty(Focus.Insertions);
        Focus.Append(" ");
        await HoldEnded();
        Assert.Equal("hello world", Focus.Current!.Text);
    }

    [Fact]
    public async Task Watch_CannotForgetAnEditOncePublished()
    {
        await Offer();
        Hook.Hit(Keys.Char(' '));
        await Shown("world again.");
        await Eventually(() => Overlay.Field?.PrecedingText == "hello ", "the space was published");
        Focus.DeleteBack();
        Assert.True(Hook.Press(Keys.Tab()));
        await HoldEnded();
        Assert.Empty(Focus.Insertions);
    }

    [Fact]
    public async Task SameLongSuffix_DoesNotExcuseChangedBody()
    {
        string text = new string('a', 290) + " hello";
        Focus.Focus(Fields.Text(text[..^1]));
        Type("o");
        await Shown(" world again");
        Focus.Replace(Fields.Text("b" + text[1..]));
        Assert.True(Hook.Press(Keys.Tab()));
        await HoldEnded();
        Assert.Empty(Focus.Insertions);
    }
}
