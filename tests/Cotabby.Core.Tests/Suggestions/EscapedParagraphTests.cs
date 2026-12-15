using System.Collections.Concurrent;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class EscapedParagraphTests : CoordinatorHarness
{
    private const string Prefix = "周末我们一起";
    private const string Sentence = "去散步！";
    private const string Paragraph = @"\n\nLet's take a walk together.";

    [Theory]
    [InlineData("去散步！", "", true)]
    [InlineData("去散步！", "", false)]
    [InlineData("去散步！", " ", false)]
    [InlineData("去散步！ ", "", true)]
    [InlineData("去散步", "！", false)]
    [InlineData("去散", "步！", true)]
    [InlineData("看风景。", "", false)]
    [InlineData("看风景？", "", true)]
    public void AContinuationDoesNotLeakTheDelimiterOrTranslationAcrossTheCaret(
        string written, string remaining, bool prefetch)
    {
        var request = new SuggestionRequest
        {
            RequestId = "after", Prefix = Prefix + written, Suffix = "", SingleLine = true,
            LocalOnly = true, IsContinuationPrefetch = prefetch, MaxTokens = 64, WordRange = new(12, 20),
        };
        var normalizer = new CompletionNormalizer("", request);
        string expected = remaining == "步！" ? remaining : "";
        var frames = new List<string>();
        var report = normalizer.Reporter(frames.Add);
        string raw = remaining + Paragraph;
        for (int i = 1; i <= raw.Length; i++) report(raw[..i]);
        Assert.All(frames, frame => Assert.StartsWith(frame, expected, StringComparison.Ordinal));
        Assert.Equal(expected, normalizer.Normalize(raw).Text);
        Assert.Equal(expected, CompletionPipeline.Normalize(raw, "", request).Text);
        Assert.Equal(raw, For(request.Prefix, singleLine: false).Normalize(raw).Text);
    }

    [Theory]
    [InlineData(@"\")]
    [InlineData(@"\n")]
    [InlineData(@"\n\")]
    [InlineData(@"\n\n")]
    [InlineData(@"\n\n ")]
    [InlineData(@"\n\nF")]
    public void ThePossibleDelimiterIsBufferedUntilItCanBeClassified(string fragment)
    {
        var normalizer = For(Prefix + Sentence);
        var frames = new List<string>();
        var report = normalizer.Reporter(frames.Add);
        for (int i = 1; i <= fragment.Length; i++) report(fragment[..i]);
        Assert.Empty(frames);
        // An isolated literal escape remains a legal final answer.
        Assert.Equal(fragment == @"\n" ? fragment : "", normalizer.Normalize(fragment).Text);
    }

    [Theory]
    [InlineData("去散步！", @"\n")]
    [InlineData("去散步！", @"\nThen we rest.")]
    [InlineData("去散步！", @"\notes\new.txt")]
    [InlineData("去散步！", @"\n\nNew Folder\notes.txt")]
    [InlineData("去散步！", @"\n\nNext(?=word)")]
    [InlineData("去散步！", @"\n\nCallExample()")]
    [InlineData("去散步！", @"\n\n正常说明")]
    [InlineData("去散步！", "Let's take a walk together.")]
    [InlineData("去散步！", "晚点和 Alex 见面。")]
    [InlineData("去散步", Paragraph)]
    [InlineData("去 Atlas 书店。", Paragraph)]
    [InlineData("说明正则表达式和转义符。", Paragraph)]
    [InlineData("中文字符串示例。", Paragraph)]
    [InlineData(@"{""key"":""第一句。", Paragraph)]
    [InlineData("Regular English.", Paragraph)]
    public void ANewRequestPreservesOrdinaryTextAndLiterals(string before, string raw)
    {
        var normalizer = For(before);
        var frames = new List<string>();
        var report = normalizer.Reporter(frames.Add);
        for (int i = 1; i <= raw.Length; i++) report(raw[..i]);
        Assert.Equal(raw, normalizer.Normalize(raw).Text);
        if (raw != @"\n") Assert.Equal(raw, frames.Last());
    }

    private async Task<ConcurrentQueue<string>> BeginContinuation(bool stream, string next)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = stream, WordRange = new(12, 20), AllowMultiLine = false,
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false, PredictAheadWhileTyping = true,
        };
        var frames = new ConcurrentQueue<string>();
        Overlay.MeasurePrefix = frame =>
        {
            if (frame.Length > 0) frames.Enqueue(frame);
            return frame.Length;
        };
        Engine.Completion = request => CompletionPipeline.Normalize(request.Prefix switch
        {
            Prefix => Sentence + Paragraph,
            Prefix + Sentence => next,
            Prefix + Sentence + "再" => "约个时间见。",
            _ => "",
        }, "", request).Text;
        Focus.Focus(Fields.Text(Prefix[..^1], "Notepad") with
        {
            ClassName = "RichEditD2DPT", FieldId = "42.12", WindowTitle = "Example",
            NativeWindowHandle = 12, ForegroundWindowHandle = 37,
        });
        Type("起");
        await Shown(Sentence);
        await Eventually(() => Engine.Reached.Contains(Prefix + Sentence), "the continuation was prefetched");
        Assert.Contains(Engine.Requests, r => r.IsContinuationPrefetch && r.Prefix == Prefix + Sentence);
        return frames;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AfterWholeOrSuccessiveTabsOnlyFreshTypingCanBringBackThisSuggestion(bool stream, bool tabs)
    {
        var frames = await BeginContinuation(stream, Paragraph);
        int taken = 0;
        while (taken < Sentence.Length)
        {
            string visible = Sentence[taken..];
            Assert.Equal(visible, Overlay.Text);
            Assert.True(Hook.Hit(tabs ? Keys.Tab() : Backtick));
            await HoldEnded();
            await Settled();
            taken += tabs ? AcceptanceChunker.NextChunk(visible).Length : visible.Length;
            Assert.Equal(Prefix + Sentence[..taken], Focus.Current!.Text);
        }
        Assert.Equal(Sentence, string.Concat(Focus.Insertions));
        Assert.Empty(Overlay.Text);
        Assert.All(frames, frame => Assert.EndsWith(frame, Sentence, StringComparison.Ordinal));
        Type("再");
        await Shown("约个时间见。");
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal(Prefix + Sentence + "再约个时间见。", Focus.Current!.Text);
        Assert.DoesNotContain(frames, text => text.Contains('\\'));
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnusedRapidTabIsReleasedBeforeTheNextLetter(bool stream)
    {
        var frames = await BeginContinuation(stream, Paragraph);
        Assert.True(Hook.Hit(Backtick));
        Hook.Hit(Keys.Tab());
        Hook.Hit(Keys.Char('z'));
        await HoldEnded();
        await Settled();
        Assert.Equal(Prefix + Sentence + "\tz", Focus.Current!.Text);
        Assert.Equal(Sentence, Assert.Single(Focus.Insertions));
        Assert.DoesNotContain(frames, text => text.Contains('\\'));
    }

    [Theory]
    [InlineData("明天见。")]
    [InlineData("See you soon.")]
    public async Task NormalPrefetchedContinuationsStayAcceptable(string next)
    {
        await BeginContinuation(true, next);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Shown(next);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal(Prefix + Sentence + next, Focus.Current!.Text);
    }

    private static CompletionNormalizer For(string prefix, bool singleLine = true, SuggestionWordRange? range = null) =>
        new("", new SuggestionRequest
        {
            RequestId = "r", Prefix = prefix, Suffix = "", SingleLine = singleLine, MaxTokens = 64, WordRange = range,
        });

    [Theory]
    [InlineData(4, 7, false)]
    [InlineData(7, 12, false)]
    [InlineData(12, 20, false)]
    [InlineData(12, 20, true)]
    public void NoPartialEscapesOrSecondParagraphBeforeAStop(int low, int high, bool stream)
    {
        const string sentence = "出发吧！";
        const string raw = sentence + @"\n\nLet's leave for the park in the morning.";
        var normalizer = For("周末我们一起", range: new(low, high));
        var frames = new List<string>();
        bool stop = false;
        var report = normalizer.Reporter(stream ? frames.Add : null, () => stop = true);
        for (int i = sentence.Length; i <= raw.Length; i++)
        {
            report(raw[..i]);
            if (stream) Assert.Equal(sentence, frames.Last());
            if (!stop) continue;
            Assert.Equal(sentence, normalizer.Normalize(raw[..i]).Text);
            break;
        }
        if (stream) Assert.Equal(sentence, frames[0]);
        Assert.Equal(sentence, normalizer.Normalize(raw).Text);
    }

    [Theory]
    [InlineData("清晨我们去", "看日出。", @"\n\nWe will watch the sunrise.")]
    [InlineData("今天原定", "去爬山。", @"\n\nToday we had one plan: go hiking.")]
    [InlineData("下午要不要", "去图书馆？", @"\n\n Would you like to go?")]
    [InlineData("今天我想", "看 𠀀\uFE00 字 ！", @"\n\nThe next paragraph starts here.")]
    public void TheSharedSingleLineNormalizerKeepsTheWholeChineseSentence(string prefix, string sentence, string extra)
    {
        var request = new SuggestionNormalizationRequest("", prefix);
        string expected = SuggestionTextNormalizer.NormalizeDetailed(sentence, request).Text;
        Assert.NotEmpty(expected);
        Assert.Equal(expected, SuggestionTextNormalizer.NormalizeDetailed(sentence + extra, request).Text);
        Assert.Equal(expected, For(prefix).Normalize(sentence + extra).Text);
        Assert.Contains(extra, For(prefix, singleLine: false).Normalize(sentence + extra).Text);
    }

    [Theory]
    [InlineData("接下来我们", @"去散步。\n")]
    [InlineData("接下来我们", @"去散步。\nThen we rest.")]
    [InlineData("接下来我们", @"去散步。\notes\new.txt")]
    [InlineData("接下来我们", @"去散步。C:\notes\new.txt")]
    [InlineData("接下来我们", @"去散步。\n\nNew Folder\notes.txt")]
    [InlineData("接下来我们", @"去散步。\n\nNext(?=word)")]
    [InlineData("接下来我们", @"去散步。\n\nCallExample()")]
    [InlineData("接下来我们", @"去散步。Tomorrow is another day.")]
    [InlineData("接下来我们", @"去散步。\n\n这是段落说明")]
    [InlineData("接下来我们", @"试试 Atlas v2。Then check the result.")]
    [InlineData("接下来我们", @"把转义符写在这里。\n\nExample text")]
    [InlineData("这里演示反斜杠和换行符", @"请照抄。\n\nAn example")]
    [InlineData("这里介绍字面量", @"第一段。\n\nThe second paragraph")]
    [InlineData("这里是正则表达式", @"开头。\n\nWord boundary")]
    [InlineData("const string text = \"中文", @"开头。\n\nSecond paragraph"";")]
    [InlineData(@"{""value"":""中文", @"开头。\n\nSecond paragraph""}")]
    [InlineData(@"在 \n 的后面", @"开头。\n\nSecond paragraph")]
    [InlineData("Here we write", @"中文说明。\n\nTwo words")]
    [InlineData("这是第一段", @"的内容\n\nNext sentence")]
    [InlineData("这是第一段", @"的内容。\\n\\nNext sentence")]
    public void TechnicalAndOrdinaryLiteralsStillReachTheFinalAnswer(string prefix, string raw)
    {
        var normalizer = For(prefix);
        var frames = new List<string>();
        var report = normalizer.Reporter(frames.Add);
        for (int i = 1; i <= raw.Length; i++) report(raw[..i]);
        Assert.Equal(raw, normalizer.Normalize(raw).Text);
        if (!raw.EndsWith(@"\n", StringComparison.Ordinal)) Assert.Equal(raw, frames.Last());
    }

    [Fact]
    public void PhysicalNewlinesStillHaveTheirConfiguredMeaning()
    {
        const string raw = "去散步。\r\nThen we rest.";
        Assert.Equal("去散步。", For("下班一起").Normalize(raw).Text);
        Assert.Equal("去散步。\nThen we rest.", For("下班一起", singleLine: false).Normalize(raw).Text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFullAcceptCanOnlyWriteTheVisibleFirstSentence(bool early)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = early, WordRange = new(12, 20), AllowMultiLine = false,
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false, PredictAheadWhileTyping = false,
        };
        const string answer = "出发吧！";
        const string raw = answer + @"\n\nWe leave in the morning.";
        if (early) Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = request => CompletionPipeline.Normalize(early ? answer : raw, "", request).Text;
        Focus.Focus(Fields.Text("周末我们一"));
        Type("起");
        await Shown(answer);
        Assert.Equal(answer, Overlay.Text);
        if (early)
        {
            var report = new CompletionNormalizer("", Engine.Requests.First()).Reporter(Engine.Partial!);
            for (int i = answer.Length + 1; i <= raw.Length; i++) report(raw[..i]);
            await Settled();
            Assert.Equal(answer, Overlay.Text);
        }
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Engine.Hold?.TrySetResult();
        Assert.Equal(answer, Assert.Single(Focus.Insertions));
        Assert.Empty(UiFailures);
    }
}
