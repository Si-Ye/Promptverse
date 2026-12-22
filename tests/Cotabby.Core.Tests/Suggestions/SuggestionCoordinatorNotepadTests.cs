using Cotabby.Core.Focus;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorNotepadTests : CoordinatorHarness
{
    [Theory]
    [InlineData(" ")]
    [InlineData("\u00A0")]
    [InlineData("")]
    public async Task LongerDraftAloneDoesNotPublishTheNewSpace(string publication)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            UsesEndpoint = true, StreamWhileGenerating = false, PredictAheadWhileTyping = false, DebounceMs = 10,
        };
        Engine.Completion = _ => "";
        var note = Fields.Text("你好", "Notepad") with
        {
            FieldId = "editor", ClassName = "RichEditD2DPT", WindowTitle = "Draft",
            NativeWindowHandle = 12, ForegroundWindowHandle = 37,
        };
        Focus.Focus(note);
        await KeysHandled();
        Type(" ");
        await Settled();
        Assert.NotEmpty(Engine.Requests);
        Engine.Requests.Clear();
        const string draft = "We plan to visit";
        Focus.Replace(note with { Text = draft, CaretOffset = draft.Length });
        Hook.Press(Keys.Char(' '));
        await Task.Delay(115);
        Assert.Empty(Engine.Requests);
        if (publication.Length != 0) Focus.Append(publication);
        await Settled();
        if (publication.Length == 0) Assert.Empty(Engine.Requests);
        else Assert.Equal(draft + " ", Assert.Single(Engine.Requests).Prefix.Replace('\u00A0', ' '));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyAnAutomaticLocalContinuationPreservesTheCheckpointAfterPublication(bool endpoint)
    {
        await Offer(endpoint: endpoint);
        Assert.True(Hook.Hit(Backtick));
        await Eventually(() => Focus.Insertions.Count == 1, "the edit was sent");
        Assert.Empty(Engine.Requests);
        Focus.Append(Whole);
        await HoldEnded();
        await Settled();
        var follow = Assert.Single(Engine.Requests);
        Assert.Equal(Prefix + Whole, follow.Prefix);
        Assert.StartsWith("req_", follow.RequestId, StringComparison.Ordinal);
        Assert.Equal(!endpoint, follow.IsContinuationPrefetch);
        Assert.Equal(!endpoint, follow.LocalOnly);
        Type("再");
        await Settled();
        Assert.Contains(Engine.Requests, request => request.Prefix == Prefix + Whole + "再"
            && !request.IsContinuationPrefetch && request.LocalOnly == !endpoint);
    }

    private const string Prefix = "小镇清晨迎来第一场雨";
    private const string Whole = "，路旁梧桐树叶开始摇晃了。今天晚些时候再见";

    private async Task Offer(string answer = Whole, string prefix = Prefix, bool endpoint = false)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            ScreenContext = false, SurfaceContext = false, ClipboardContext = false, PredictAheadWhileTyping = false,
            StreamWhileGenerating = true, WordRange = new(12, 20), UsesEndpoint = endpoint,
        };
        Engine.Completion = r => r.Prefix == prefix ? answer : "";
        Focus.Focus(Fields.Text(prefix[..^1], "Notepad") with
        {
            FieldId = "42.12", ClassName = "RichEditD2DPT", WindowTitle = "Draft A",
            NativeWindowHandle = 12, ForegroundWindowHandle = 37,
        });
        Type(prefix[^1..]);
        await Shown(answer);
        Engine.Requests.Clear();
        Focus.IgnoresEdits = true;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public async Task ReceiptWaitsForTheOriginalEditorToPublishEveryCharacter(int partial)
    {
        await Offer();
        Assert.True(Hook.Hit(Backtick));
        await Eventually(() => Focus.Insertions.Count != 0, "the editor received the edit");
        Focus.Append(Whole[..partial]);
        await Task.Delay(95);
        Assert.Equal(0, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Empty(Engine.Requests);
        Assert.True(Hook.IsHolding);
        Focus.Append(Whole[partial..]);
        await HoldEnded();
        await Settled();
        Assert.Equal(1, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Equal(Whole, Assert.Single(Focus.Insertions));
        Assert.Contains(Engine.Requests, request => request.Prefix == Prefix + Whole);
    }

    [Theory]
    [InlineData("swap")]
    [InlineData("partial")]
    [InlineData("missing")]
    [InlineData("field")]
    [InlineData("editor")]
    [InlineData("frame")]
    [InlineData("anchor")]
    [InlineData("label")]
    [InlineData("title")]
    [InlineData("selection")]
    [InlineData("suffix")]
    [InlineData("extra")]
    [InlineData("secure")]
    [InlineData("host")]
    public async Task UnverifiedWriteNeverRecordsSuccessReplaysOrContinues(string kind)
    {
        await Offer();
        Assert.True(Hook.Hit(Backtick));
        await Eventually(() => Focus.Insertions.Count != 0, "the edit was attempted");
        string swapped = Whole[..12] + Whole[13] + Whole[12] + Whole[14..];
        string received = kind switch { "swap" => swapped, "partial" => Whole[..6], "missing" => "", _ => Whole };
        var field = Focus.Current! with { Text = Prefix + received, CaretOffset = Prefix.Length + received.Length };
        Focus.Replace(kind switch
        {
            "field" => field with { FieldId = "42.13" },
            "editor" => field with { NativeWindowHandle = 13 },
            "frame" => field with { ForegroundWindowHandle = 38 },
            "anchor" => field with { CaretIsEstimated = true },
            "label" => field with { Label = "Other editor" },
            "title" => field with { WindowTitle = "Draft B" },
            "selection" => field with { HasSelection = true },
            "suffix" => field with { Text = field.Text + "尾" },
            "extra" => field with { Text = field.Text + "甲", CaretOffset = field.CaretOffset + 1 },
            "secure" => field with { IsSecure = true },
            "host" => field with { HostIsPredicting = true },
            _ => field,
        });
        await HoldEnded();
        await Settled();
        Assert.Equal(0, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Equal(0, Coordinator.Metrics.WordsAccepted);
        Assert.DoesNotContain(Log.Entries, entry => entry.Message.StartsWith("Accepted req="));
        Assert.Empty(Engine.Requests);
        Assert.Equal(Whole, Assert.Single(Focus.Insertions));
        Assert.DoesNotContain(Hook.HostKeys, key => key.VirtualKey == Backtick.VirtualKey);
        Assert.Empty(Overlay.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASlidingTextWindowNeedsEveryRemainingCharacterInOrder(bool correct)
    {
        string prefix = new string('甲', 13998) + "天气";
        await Offer(prefix: prefix);
        Assert.True(Hook.Hit(Backtick));
        await Eventually(() => Focus.Insertions.Count != 0, "one edit was attempted");
        string window = (prefix + Whole)[^14000..];
        if (!correct) window = "乙" + window[1..];
        Focus.Replace(Focus.Current! with { Text = window, CaretOffset = window.Length, WindowTitle = "*Draft A" });
        await HoldEnded();
        await Settled();
        Assert.Equal(correct ? 1 : 0, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Single(Focus.Insertions);
    }

    [Fact]
    public async Task ASlowReadCannotTurnAnExpiredReceiptIntoASuccess()
    {
        await Offer();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        Focus.ReadLayout = current =>
        {
            if (Focus.Insertions.Count == 0) return current;
            started.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(2));
            return Focus.Current;
        };
        Assert.True(Hook.Hit(Backtick));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Focus.Append(Whole);
        await Task.Delay(465);
        release.Set();
        await HoldEnded();
        await Settled();
        Assert.Equal(0, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Empty(Engine.Requests);
        Assert.Single(Focus.Insertions);
        Assert.Equal(Prefix + Whole, Focus.Current!.Text);
    }

    [Fact]
    public async Task RapidTabsWaitForTheFirstPublicationAndKeepTheKeyOrder()
    {
        await Offer(" world again later");
        Assert.True(Hook.Hit(Keys.Tab()));
        await Eventually(() => Focus.Insertions.Count != 0, "the first Tab was sent");
        Hook.Hit(Keys.Tab());
        Hook.Hit(Keys.Char('z'));
        await Task.Delay(65);
        Assert.Single(Focus.Insertions);
        Focus.IgnoresEdits = false;
        Focus.Append(" world");
        await HoldEnded();
        await Settled();
        Assert.Equal([" world", " again"], Focus.Insertions);
        Assert.Equal(Prefix + " world againz", Focus.Current!.Text);
        Assert.Equal(1, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task APartialFirstTabKeepsItsKeyAndReturnsOnlyTheUnusedSecondTabBeforeTyping()
    {
        await Offer(" world again later");
        Assert.True(Hook.Hit(Keys.Tab()));
        await Eventually(() => Focus.Insertions.Count != 0, "the first Tab was sent");
        Focus.Append(" wor");
        Hook.Hit(Keys.Tab());
        Hook.Hit(Keys.Char('z'));
        await HoldEnded();
        await Settled();
        Assert.Single(Focus.Insertions);
        Assert.Equal(Prefix + " wor\tz", Focus.Current!.Text);
        Assert.Equal(0, Coordinator.Metrics.SuggestionsAccepted);
        Assert.Empty(UiFailures);
    }
}
