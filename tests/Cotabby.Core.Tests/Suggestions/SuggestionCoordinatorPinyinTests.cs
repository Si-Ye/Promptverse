using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorPinyinTests : CoordinatorHarness
{
    private readonly CompositionClock _time;

    public SuggestionCoordinatorPinyinTests() : this(new CompositionClock()) { }

    private SuggestionCoordinatorPinyinTests(CompositionClock time) : base(clock: time) => _time = time;

    private sealed class CompositionClock : TimeProvider
    {
        public ITimer? Expiry { get; private set; }
        public TaskCompletionSource Fired { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            if (dueTime != TimeSpan.FromSeconds(15)) return System.CreateTimer(callback, state, dueTime, period);
            return Expiry = System.CreateTimer(arg =>
            {
                callback(arg);
                Fired.TrySetResult();
            }, state, Timeout.InfiniteTimeSpan, period);
        }
    }

    private static FocusedField Editor(string prefix, string tail = "") =>
        Fields.Text(prefix + tail, "ChatGPT") with
        {
            Capabilities = new(SelectionSource.AutomationRange, WebText: true),
            FieldId = "composer", ClassName = "tiptap ProseMirror", ImeLanguageId = 0x0804, CaretOffset = prefix.Length,
        };

    private static FocusedField Published(FocusedField field, string prefix, string tail = "") =>
        field with
        {
            Text = prefix + tail, CaretOffset = prefix.Length, CaretRect = field.CaretRect with { X = 120 },
            SingleBreakValueConfirmed = false,
        };

    private async Task Compose(FocusedField before, string letters)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false, PredictAheadWhileTyping = false,
        };
        Engine.Completion = _ => "继续记录。";
        Focus.Focus(before);
        foreach (char c in letters) Hook.Press(Keys.Char(c));
        await KeysHandled();
    }

    [Theory]
    [InlineData("henhao", false, "")]
    [InlineData("hen'hao", false, "")]
    [InlineData("hen hao", true, "\n保留")]
    [InlineData("hen’hao", true, "")]
    public async Task OnlyConfirmedHanReachesTheEngine(string composition, bool changesOnFirstLayout, string tail)
    {
        const string start = "你好世界今天天气";
        var field = Editor(start, tail);
        await Compose(field, "henhao");
        Focus.Replace(Published(field, start + composition, tail));
        var committed = Published(field, start + "很好", tail);
        int reads = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref reads) == (changesOnFirstLayout ? 1 : 3))
            {
                Focus.Replace(committed);
                return committed;
            }
            return current;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        var request = Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_"));
        Assert.Equal(start + "很好", request.Prefix);
        Assert.Equal(tail, request.Suffix);
        Assert.Equal("继续记录。", Overlay.Text);
        Assert.DoesNotContain(Log.Entries, line => line.Message.Contains("henhao") || line.Message.Contains(composition));
    }

    [Theory]
    [InlineData("\n", "")]
    [InlineData("\r", "")]
    [InlineData("\n", "\n")]
    public async Task AConfirmedComposerBreakMayDisappearOrStayAfterTheFirstCommit(string original, string tail)
    {
        var before = Editor("", original) with { SingleBreakValueConfirmed = true };
        await Compose(before, "nihao");
        Focus.Replace(Published(before, "你好", tail));
        Hook.Press(Keys.Char(' '));
        await Settled();
        var request = Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_"));
        Assert.Equal("你好", request.Prefix);
        Assert.Equal(tail, request.Suffix);
        Assert.Equal("继续记录。", Overlay.Text);
    }

    [Theory]
    [InlineData("missing-value")]
    [InlineData("other-app")]
    [InlineData("unknown-field")]
    [InlineData("other-field")]
    [InlineData("other-title")]
    [InlineData("selection")]
    [InlineData("two-lines")]
    [InlineData("body")]
    [InlineData("latin")]
    [InlineData("partial")]
    public async Task ANewlineInAnOrdinaryDocumentCannotBeReplacedAsAnEmptyComposer(string reason)
    {
        var before = Editor("", "\n") with { SingleBreakValueConfirmed = true };
        before = reason switch
        {
            "missing-value" => before with { SingleBreakValueConfirmed = false },
            "other-app" => before with { ProcessName = "notepad", Capabilities = default },
            "unknown-field" => before with { FieldId = "" },
            "selection" => before with { HasSelection = true },
            "two-lines" => before with { Text = "\n\n" },
            "body" => before with { Text = "甲\n", CaretOffset = 1 },
            _ => before,
        };
        await Compose(before, "nihao");
        var committed = Published(before, "你好");
        Focus.Replace(reason switch
        {
            "other-field" => committed with { FieldId = "other" },
            "other-title" => committed with { WindowTitle = "other" },
            "latin" => Published(before, "hello"),
            "partial" => committed with { CaretOffset = 1 },
            _ => committed,
        });
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("unpublished")]
    [InlineData("selection")]
    [InlineData("prefix")]
    [InlineData("tail")]
    [InlineData("foreign")]
    [InlineData("renamed")]
    [InlineData("next-key")]
    public async Task TransientPinyinDoesNotAuthorizeADifferentEdit(string change)
    {
        var before = Editor("今天", "\n保留");
        await Compose(before, "nihao");
        var composing = Published(before, change == "foreign" ? "今天draft" : "今天ni'hao", "\n保留");
        Focus.Replace(composing);
        var after = Published(before, "今天你好", "\n保留");
        Focus.ReadLayout = current => change switch
        {
            "unpublished" or "next-key" => current,
            "selection" => after with { HasSelection = true },
            "prefix" => after with { Text = "明天你好\n保留" },
            "tail" => after with { Text = "今天你好\n不同" },
            "renamed" => after with { HelpText = "different" },
            _ => after,
        };
        Hook.Press(Keys.Char(' '));
        if (change == "next-key")
        {
            await Eventually(() => Focus.HostTextReads > 0, "the pending composition was observed");
            Hook.Press(Keys.Char('x'));
        }
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task ABackspaceOnTheLastLetterDoesNotExposeAStillPendingComposition()
    {
        var field = Editor("今天");
        await Compose(field, "nihaox");
        Hook.Press(Keys.Special(KeyKind.Backspace, 0x08));
        await KeysHandled();
        Focus.Replace(Published(field, "今天ni'hao"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Theory]
    [InlineData(' ', "你好")]
    [InlineData(',', "你好，")]
    [InlineData('.', "你好。")]
    [InlineData('1', "你好")]
    public async Task CorrectedPinyinWaitsForTheConversionIncludingItsPunctuation(char commitKey, string result)
    {
        var field = Editor("今天");
        await Compose(field, commitKey == '1' ? "nihaq" : "nihaox");
        Hook.Press(Keys.Special(KeyKind.Backspace, 0x08));
        if (commitKey == '1') Hook.Press(Keys.Char('o'));
        await KeysHandled();
        Focus.Replace(Published(field, "今天ni'hao"));
        int reads = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref reads) < 3) return current;
            var committed = Published(field, "今天" + result);
            Focus.Replace(committed);
            return committed;
        };
        Hook.Press(Keys.Char(commitKey));
        await Settled();
        Assert.Equal("今天" + result, Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_")).Prefix);
        Assert.DoesNotContain(Engine.Requests, r => r.Prefix.Contains("ni'hao"));
        Assert.Equal("继续记录。", Overlay.Text);
    }

    [Fact]
    public async Task ASlidingWindowDoesNotPublishPinyinAsACommit()
    {
        const int limit = SuggestionRequestFactory.MaxPrefixChars;
        string prefix = new string('甲', limit - 2) + "今天";
        var before = Editor(prefix);
        await Compose(before, "nihao");
        Focus.Replace(Published(before, prefix[6..] + "ni'hao"));
        int reads = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref reads) < 2) return current;
            var committed = Published(before, prefix[2..] + "你好");
            Focus.Replace(committed);
            return committed;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        Assert.Equal("继续记录。", Overlay.Text);
        Assert.EndsWith("今天你好", Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_")).Prefix);
    }

    [Theory]
    [InlineData("mode")]
    [InlineData("lost")]
    [InlineData("pause")]
    [InlineData("overflow")]
    [InlineData("timeout")]
    public async Task DiscardingACompositionAlsoDisposesItsExpiry(string reason)
    {
        var field = Editor("今天");
        await Compose(field, "nihao");
        var expiry = Assert.IsAssignableFrom<ITimer>(_time.Expiry);
        switch (reason)
        {
            case "mode": Focus.Focus(field with { ImeLanguageId = 0 }); break;
            case "lost": Focus.Focus(null); break;
            case "pause": Coordinator.Settings = Coordinator.Settings with { Enabled = false }; break;
            case "overflow": foreach (char c in new string('a', 60)) Hook.Press(Keys.Char(c)); break;
            case "timeout":
                Assert.True(expiry.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan));
                await _time.Fired.Task.WaitAsync(TimeSpan.FromSeconds(5));
                break;
        }
        await KeysHandled();
        Assert.False(expiry.Change(TimeSpan.FromDays(1), Timeout.InfiniteTimeSpan));
        if (reason == "pause") Coordinator.Settings = Coordinator.Settings with { Enabled = true };
        if (reason is "timeout" or "overflow" or "pause")
        {
            Focus.Replace(Published(field, "今天ni'hao"));
            Hook.Press(Keys.Char(' '));
        }
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task EnterStillCommitsAnEnglishWord()
    {
        var before = Editor("今天");
        await Compose(before, "draft");
        Focus.Replace(Published(before, "今天draft"));
        Hook.Press(Keys.Special(KeyKind.Enter, 0x0d));
        await Settled();
        Assert.Contains(Engine.Requests, request => request.Prefix == "今天draft");
    }
}
