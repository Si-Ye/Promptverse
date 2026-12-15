using Cotabby.Core.Focus;
using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorPreeditTests : CoordinatorHarness
{
    private const string Start = "API v2 今天";
    private const string Tail = "\n原文 unchanged";
    private const string Answer = "我们继续核对剩余的任务。";
    private static readonly FocusedField Editor = Fields.Text(Start + Tail, "ChatGPT") with
    {
        FieldId = "editor", ClassName = "ProseMirror", ImeLanguageId = 0x0804, CaretOffset = Start.Length,
    };

    private static FocusedField At(string text) => Editor with
    {
        Text = Start + text + Tail, CaretOffset = Start.Length + text.Length, CaretRect = Editor.CaretRect with { X = 110 },
    };

    private async Task Begin(bool endpoint, string keys)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            UsesEndpoint = endpoint, ScreenContext = false, ClipboardContext = false, SurfaceContext = false,
            PredictAheadWhileTyping = false, DebounceMs = 20,
        };
        Engine.Completion = _ => Answer;
        Focus.Focus(Editor);
        foreach (char c in keys)
            Hook.Press(c == '\b' ? Keys.Special(KeyKind.Backspace, 8) : Keys.Char(c));
        await KeysHandled();
    }

    public static TheoryData<bool, string, string, string, char> DelayedCandidates()
    {
        var cases = new TheoryData<bool, string, string, string, char>();
        foreach (bool endpoint in new[] { false, true })
        {
            cases.Add(endpoint, "nihao", "ni'Ha", "ni'hao", ' ');
            cases.Add(endpoint, "nihao", "ni", "ni\u02bchao", ' ');
            cases.Add(endpoint, "nihaox\b", "ni'hao'x", "ni'hao'x", ' ');
            cases.Add(endpoint, "nihaq\bo", "ni'ha'q", "ni\u2009hao", '1');
            cases.Add(endpoint, "nihao", "你'hao", "你'hao", ' ');
            cases.Add(endpoint, "nihao", "ni'hao.", "ni'hao.", '.');
        }
        return cases;
    }

    [Theory]
    [MemberData(nameof(DelayedCandidates))]
    public async Task OnlyTheConvertedSpanMayAppearInARequest(
        bool endpoint, string keys, string first, string second, char commit)
    {
        await Begin(endpoint, keys);
        string result = commit == '.' ? "你好。" : "你好";
        Focus.Replace(At(first));
        int count = 0;
        Focus.ReadLayout = _ =>
        {
            int read = Interlocked.Increment(ref count);
            var live = At(read < 3 ? second : result);
            Focus.Replace(live);
            return live;
        };
        Hook.Press(Keys.Char(commit));
        await Settled();
        var request = Assert.Single(Engine.Requests);
        Assert.Equal(Start + result, request.Prefix);
        Assert.Equal(Tail, request.Suffix);
        Assert.Equal(Answer, Overlay.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [MemberData(nameof(DelayedCandidates))]
    public async Task RepeatedProvisionalReadsAreNeverCommitEvidence(
        bool endpoint, string keys, string first, string second, char commit)
    {
        await Begin(endpoint, keys);
        Focus.Replace(At(first));
        int count = 0;
        Focus.ReadLayout = _ => At(Interlocked.Increment(ref count) % 2 == 0 ? first : second);
        Hook.Press(Keys.Char(commit));
        await Settled();
        Assert.Empty(Engine.Requests);
        Assert.Empty(Overlay.Text);
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.InRange(count, 0, 4);
    }

    [Theory]
    [InlineData("foreign-roman")]
    [InlineData("foreign-han")]
    [InlineData("changed-prefix")]
    [InlineData("changed-tail")]
    [InlineData("different-field")]
    [InlineData("selection")]
    [InlineData("password")]
    [InlineData("title")]
    [InlineData("changed-after-han")]
    public async Task WaitingOnUncertainTextDoesNotAuthorizeAnotherEdit(string scenario)
    {
        await Begin(true, "nihao");
        Focus.Replace(At(scenario switch
        {
            "foreign-roman" => "draft",
            "foreign-han" => "我'hao",
            _ => "ni'ha",
        }));
        int count = 0;
        Focus.ReadLayout = _ =>
        {
            var live = At("你好");
            return scenario switch
            {
                "changed-prefix" => live with { Text = "XXX v2 今天你好" + Tail },
                "changed-tail" => live with { Text = Start + "你好\n新内容" },
                "different-field" => live with { FieldId = "another" },
                "selection" => live with { HasSelection = true },
                "password" => live with { IsSecure = true },
                "title" => live with { WindowTitle = "other" },
                "changed-after-han" => Interlocked.Increment(ref count) == 1
                    ? live with { CaretIsEstimated = true } : At("早安"),
                _ => live,
            };
        };
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("xi'", "xi'an", true, false)]
    [InlineData("xi'", "xi'an", true, true)]
    [InlineData("xi", "xi'an", true, false)]
    [InlineData("xi", "xi'an", true, true)]
    [InlineData("xy'", "xy'an", false, false)]
    [InlineData("xy", "xy'an", false, true)]
    [InlineData("xi'", "xi'xx", false, false)]
    public async Task OnlyAMatchingSeparatorInTheSameCompositionCanJoinSyllables(
        string initial, string combined, bool accepted, bool endpoint)
    {
        await Begin(endpoint, "xi");
        Focus.Replace(At(initial));
        Hook.Press(Keys.Char('\'') with { VirtualKey = 222 });
        await KeysHandled();
        if (!initial.EndsWith('\'')) Focus.Replace(At(initial + "'"));
        await Task.Delay(130);
        Assert.Empty(Engine.Requests);
        foreach (char c in "an") Hook.Press(Keys.Char(c));
        await KeysHandled();
        Focus.Replace(At(combined));
        int count = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref count) < 3) return current;
            Focus.Replace(At("西安"));
            return Focus.Current;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        if (accepted) Assert.Equal(Start + "西安", Assert.Single(Engine.Requests).Prefix);
        else Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("", "none", true)]
    [InlineData("n", "none", true)]
    [InlineData("ni", "none", true)]
    [InlineData("ni'", "none", true)]
    [InlineData("n", "title", false)]
    [InlineData("", "field", false)]
    [InlineData("n", "body", false)]
    public async Task ASeparatorCanArriveBeforeTheCachedSyllableIsComplete(
        string cached, string change, bool shouldShow)
    {
        await Begin(false, "ni");
        if (cached.Length > 0) Focus.Replace(At(cached));
        Hook.Press(Keys.Char('\'') with { VirtualKey = 222 });
        await KeysHandled();
        var next = change switch
        {
            "title" => Editor with { WindowTitle = "other" },
            "field" => Editor with { FieldId = "other" },
            _ => Editor,
        };
        string prefix = change == "body" ? "API v2 明天" : Start;
        FocusedField Snap(string text) => next with
        {
            Text = prefix + text + Tail, CaretOffset = prefix.Length + text.Length,
            CaretRect = Editor.CaretRect with { X = 90 },
        };
        Focus.Replace(Snap("ni'"));
        await Task.Delay(55);
        foreach (char c in "hao") Hook.Press(Keys.Char(c));
        await KeysHandled();
        Focus.Replace(Snap("ni'hao"));
        int count = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref count) < 3) return current;
            Focus.Replace(Snap("你好"));
            return Focus.Current;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        if (shouldShow) Assert.Equal(Start + "你好", Assert.Single(Engine.Requests).Prefix);
        else Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("can't")]
    [InlineData("it's")]
    public async Task OrdinaryApostrophesDoNotStartOrExtendPinyin(string english)
    {
        Focus.Focus(Fields.Text(""));
        Type(english);
        await Shown(" world again");
        Assert.Contains(Engine.Requests, r => r.Prefix == english);
    }

    [Theory]
    [InlineData("你好，世界！")]
    [InlineData("你好。")]
    [InlineData("你、好")]
    public async Task ConfirmedChinesePunctuationInAMixedDocumentIsPreserved(string text)
    {
        await Begin(false, "nihaoshijie");
        Focus.Replace(At(text));
        Hook.Press(Keys.Char(' '));
        await Settled();
        var request = Assert.Single(Engine.Requests);
        Assert.Equal(Start + text, request.Prefix);
        Assert.Equal(Tail, request.Suffix);
    }

    [Theory]
    [InlineData(false, "draft")]
    [InlineData(true, "draft")]
    [InlineData(false, "API测试")]
    [InlineData(true, "API测试")]
    public async Task ExplicitEnterKeepsEnglishAndMixedText(bool endpoint, string text)
    {
        await Begin(endpoint, "draft");
        Focus.Replace(At(text));
        Hook.Press(Keys.Special(KeyKind.Enter, 13));
        await Settled();
        Assert.Equal(Start + text, Assert.Single(Engine.Requests).Prefix);
    }
}
