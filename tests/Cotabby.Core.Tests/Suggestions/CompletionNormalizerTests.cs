using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;
using Cotabby.Core.Support.Output;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class CompletionNormalizerTests
{
    private static CompletionNormalizer ShortWithScreen(string screen) => new("",
        SuggestionRequestFactory.Build(Fields.Text("记录："), "r", SuggestionSettings.Default with
        {
            WordRange = new(2, 4), AllowMultiLine = true,
        }) with { ScreenContext = screen });

    [Theory]
    [InlineData("春天花园里的花已经开放许多蜜蜂飞舞", true)]
    [InlineData("春天花园里的花已经开放许多蜜蜂飞舞", false)]
    [InlineData("Quarterly budget review with Priya on Thursday at the office", true)]
    [InlineData("Quarterly budget review with Priya on Thursday at the office", false)]
    public void ALengthStopCannotTurnAnUnconfirmedScreenCopyIntoAShortAnswer(string screen, bool stream)
    {
        var normalizer = ShortWithScreen(screen);
        bool stop = false;
        var partials = new List<string>();
        var report = normalizer.Reporter(stream ? partials.Add : null, () => stop = true);
        for (int i = 1; i <= screen.Length; i++)
        {
            report(screen[..i]);
            Assert.False(stop);
        }
        Assert.Empty(partials);
        Assert.Empty(normalizer.Normalize(screen).Text);
    }

    [Fact]
    public void PendingCopyAfterAGenuinePrefixHoldsOnlyTheUncertainWords()
    {
        const string screen = "春天花园里的花已经开放许多蜜蜂飞舞";
        var normalizer = ShortWithScreen(screen);
        var partials = new List<string>();
        bool stop = false;
        var report = normalizer.Reporter(partials.Add, () => stop = true);
        report("稍后\n春天花园");
        Assert.False(stop);
        Assert.Equal("稍后", Assert.Single(partials));
        report("稍后\n" + screen);
        Assert.Equal("稍后", normalizer.Normalize("稍后\n" + screen).Text);
    }

    [Theory]
    [InlineData("春天花园里的花已经开放许多蜜蜂飞舞", "春天花园", "新开了店")]
    [InlineData("Quarterly budget review with Priya on Thursday", "Quarterly budget review with", " Sam")]
    public void AWordBeyondTheLimitCanDisproveTheEcho(string screen, string shared, string different)
    {
        var normalizer = ShortWithScreen(screen);
        var partials = new List<string>();
        bool stop = false;
        var report = normalizer.Reporter(partials.Add, () => stop = true);
        report(shared);
        Assert.False(stop);
        Assert.Empty(partials);
        report(shared + different);
        Assert.True(stop);
        Assert.Equal(shared, Assert.Single(partials));
        Assert.Equal(shared, normalizer.Normalize(shared + different).Text);
    }

    [Fact]
    public void ChangingCounterValuesCannotBypassTheScreenLineCheck()
    {
        var normalizer = ShortWithScreen("Page 1 of 4 total 100");
        const string copied = "Page 3 of 4 total 120";
        var partials = new List<string>();
        bool stop = false;
        var report = normalizer.Reporter(partials.Add, () => stop = true);
        for (int i = 1; i <= copied.Length; i++) report(copied[..i]);
        Assert.False(stop);
        Assert.Empty(partials);
        Assert.Empty(normalizer.Normalize(copied).Text);
    }

    [Fact]
    public void AShortScreenNameStillWorksInTheFinalAnswer()
    {
        var normalizer = ShortWithScreen("Quarterly budget review with Priya on Thursday");
        Assert.Equal("budget review with Priya", normalizer.Normalize("budget review with Priya").Text);
    }

    [Fact]
    public void ACopyStartingOutsideTheVisibleBudgetDoesNotHoldAnAlreadySafePrefix()
    {
        var normalizer = ShortWithScreen("春天花园里的花已经开放许多蜜蜂飞舞");
        bool stop = false;
        normalizer.Reporter(null, () => stop = true)("我们出发春天");
        Assert.True(stop);
        Assert.Equal("我们出发", normalizer.Normalize("我们出发春天").Text);
    }

    [Fact]
    public void ReporterWaitsForEvidenceTheLastHanWordIsCompleteBeforeStoppingDecode()
    {
        var request = SuggestionRequestFactory.Build(Fields.Text("准备"), "r", SuggestionSettings.Default with
        {
            WordRange = new(2, 4),
        });
        var normalizer = new CompletionNormalizer("", request);
        bool stopped = false;
        var report = normalizer.Reporter(null, () => stopped = true);
        report("，今天去𠀀");
        report("，今天去𠀀\uFE00。");
        Assert.False(stopped);
        report("，今天去𠀀\uFE00。明");
        Assert.True(stopped);
        Assert.Equal("，今天去𠀀\uFE00。", normalizer.Normalize("，今天去𠀀\uFE00。明").Text);
    }

    [Fact]
    public void LaterFilteringRetractsANonemptyPartialAndLeavesNoBareMark()
    {
        var request = SuggestionRequestFactory.Build(Fields.Text("请记录"), "r", SuggestionSettings.Default with
        {
            Languages = ["Simplified Chinese", "English"],
        });
        var normalizer = new CompletionNormalizer("", request);
        var partials = new List<string>();
        var report = normalizer.Reporter(partials.Add);
        report("。The user");
        report("。" + request.LanguageInstruction);
        Assert.Empty(partials);
        report("写得更自然。");
        report("");
        Assert.Equal(["写得更自然。", ""], partials);
        Assert.Empty(normalizer.Normalize("。The user usually writes in").Text);
        Assert.Equal("写得更自然。", normalizer.Normalize("写得更自然。The user usually writes").Text);
    }

    [Fact]
    public void AnUnfinishedPromptEchoCannotStopDecodingAtTheDisplayLimit()
    {
        var request = SuggestionRequestFactory.Build(Fields.Text("明天我们一起去公园"), "r",
            SuggestionSettings.Default with { WordRange = new(2, 4) });
        var partials = new List<string>();
        bool stopped = false;
        var report = new CompletionNormalizer("合成前文标签示例", request).Reporter(partials.Add, () => stopped = true);
        report("合成前文标签");
        report("明天我们一起");
        Assert.Empty(partials);
        Assert.False(stopped);
    }

    [Fact]
    public void PreviewHoldsAPotentialScreenCopyUntilItDiverges()
    {
        var request = SuggestionRequestFactory.Build(Fields.Text("记录："), "r", SuggestionSettings.Default) with
        {
            ScreenContext = "Quarterly budget review with Priya on Thursday",
        };
        var partials = new List<string>();
        var report = new CompletionNormalizer("", request).Reporter(partials.Add);
        report("明天见。Quarterly budget rev");
        report("明天见。Quarterly budget review with Priya on Thursday");
        Assert.All(partials, text => Assert.Equal("明天见。", text));
        Assert.NotEmpty(partials);
        report("明天见。Quarterly budget approved.");
        Assert.EndsWith("budget approved.", partials.Last());
    }

    [Theory]
    [InlineData("桌面记录", " 今 天 完 成 ， 下 一 步 安 装 Atlas v1.0 。", "今天完成，下一步安装 Atlas v1.0。")]
    [InlineData("记录如下：", " 安 装 Atlas v1.0 后 重 启 。", "安装 Atlas v1.0 后重启。")]
    [InlineData("请安装 Atlas v1.0", " ， 然 后 重 启 。", "，然后重启。")]
    [InlineData("请记录：", " （ 测 试 ） 和 Atlas v1.0 Beta 。", "（测试）和 Atlas v1.0 Beta。")]
    [InlineData("请记录：", " 𠀀\uFE00\u00A0字\u202F例 。", "𠀀\uFE00字例。")]
    [InlineData("任务记录：", "继续 检 查\n  窗 户", "继续检查\n  窗户")]
    [InlineData("任务记录：", "继续　核对记录", "继续　核对记录")]
    [InlineData("The build is", " ready for Atlas v1.0 Beta.", " ready for Atlas v1.0 Beta.")]
    public void NormalizationRemovesGeneratedChineseGapsWithoutChangingMixedText(
        string prefix, string raw, string expected)
    {
        var request = new SuggestionRequest
        {
            RequestId = "r", Prefix = prefix, Suffix = "", SingleLine = false, MaxTokens = 64,
        };
        Assert.Equal(expected, CompletionPipeline.Normalize(raw, "", request).Text);
    }

    private static readonly string Screen = string.Join('\n',
        "Quarterly budget review with Priya on Thursday at the office",
        "Do you want to save changes to the draft",
        "Ln 12 Col 4",
        "the numbers look strong again this quarter and the team agreed");

    private static IEnumerable<string> Streams(string prefix)
    {
        string[] words = prefix.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        yield return " and the team will follow up next week with the draft.";
        yield return " " + string.Join(' ', words[^6..]) + " and then some more words here";
        yield return " Do you want to save changes to the draft before closing";
        yield return " soon.\nLn 3 Col 9\nDon't save";
        yield return "Text before the caret: please send the report";
        yield return "\n\nthe numbers look strong again this quarter and the team agreed to it";
        yield return " <b>bold</b> again again again again";
        yield return " 会議は明日の午後三時から第二会議室で行います";
        yield return " " + string.Join(' ', words[^4..]).ToUpperInvariant() + " twice";
    }

    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    public void OneNormalizerPerRequestMatchesNormalizingEachPartialAfresh(bool singleLine, bool withScreen, bool forEndpoint)
    {
        string prefix = StableTextCutTests.Prose(9000, 31)
            + " the numbers look strong again this quarter and the team agreed. Then we ";
        var request = new SuggestionRequest
        {
            RequestId = "r",
            Prefix = prefix,
            Suffix = " later",
            SingleLine = singleLine,
            MaxTokens = 32,
            LanguageInstruction = "Write in English.",
            ScreenContext = withScreen ? Screen : "",
            SurfaceLines = ["Format: notes; App: Notepad."],
            WordRange = new SuggestionWordRange(3, 12),
        };
        // The endpoint engine streams through the same normalizer with its own prompt.
        string prompt = forEndpoint ? CompletionPipeline.EndpointPrompt(request) : CompletionPipeline.Prompt(request, 4000);
        var normalizer = new CompletionNormalizer(prompt, request);
        string shown = string.Join('\n', new[] { request.ScreenContext, request.LanguageInstruction }.Concat(request.SurfaceLines));

        int compared = 0;
        int echoCuts = 0;
        foreach (string stream in Streams(prefix).Append(prompt + " and so on"))
        {
            // A stream that echoes the prompt is checked from just before the echo ends.
            int first = stream.StartsWith(prompt, StringComparison.Ordinal) ? prompt.Length - 3 : 1;
            for (int length = first; length <= stream.Length; length++)
            {
                string raw = stream[..length];
                var reused = normalizer.Normalize(raw);
                Assert.Equal(CompletionPipeline.Normalize(raw, prompt, request), reused);

                // The same steps through the per-call entry points the shared context replaces.
                var separate = SuggestionTextNormalizer.NormalizeDetailed(raw, new SuggestionNormalizationRequest(
                    prompt, prefix, request.Suffix, !singleLine, request.WordRange));
                Assert.Equal(separate with { Text = ContextEchoGuard.Trim(separate.Text, shown, prefix) }, reused);
                if (reused.Text != separate.Text) echoCuts++;
                compared++;
            }
        }
        Assert.True(compared > 400);
        // The screen rules ran on some partials, not only the text cleanup.
        Assert.Equal(withScreen, echoCuts > 0);
    }
}
