using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorImeCaretTests : CoordinatorHarness
{
    private const int ChineseIme = 0x0804;
    private static FocusedField Web(string text, bool single = false) =>
        Fields.Text(text, "unlisted", singleLine: single) with { Capabilities = new(SelectionSource.AutomationRange, WebText: true) };
    private static readonly FocusedField Before = Fields.Text("今天", "Codex") with { ImeLanguageId = ChineseIme };
    private static readonly ScreenRect Moved = Before.CaretRect with { X = 52 };

    [Theory]
    [InlineData("wide", false)]
    [InlineData("narrow", false)]
    [InlineData("multi", false)]
    [InlineData("rich", false)]
    [InlineData("输入消息", true)]
    public async Task EmptyWebHintSplitByTheProviderNeedsAnExactFullDocument(string hint, bool help)
    {
        var segment = Web(hint[..1]) with
        {
            ImeLanguageId = ChineseIme, FieldId = "row", CaretOffset = 0,
            Label = help ? "message" : hint, HelpText = help ? hint : "",
        };
        int emptyReads = 0, documents = 0;
        var before = FieldReads.WithoutEmptyWebHint(segment, () => ++emptyReads > 0, length =>
        {
            Assert.True(emptyReads > 0);
            Assert.Equal(hint.Length + 1, length);
            documents++;
            return hint;
        });
        Assert.Equal(1, documents);
        Assert.Empty(before.Text);
        await CommitWindow(before, before with { Text = "今天", CaretOffset = 2, CaretRect = Moved });
        await Settled();
        var request = Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_"));
        Assert.Equal("今天", request.Prefix);
        Assert.Empty(request.Suffix);
        Assert.Equal("完成。", Overlay.Text);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal("今天完成。", Focus.Current!.Text);
    }

    [Fact]
    public void AFirstLetterOrMatchingPrefixAloneDoesNotProveAWebHint()
    {
        var segment = Web("w") with { FieldId = "row", CaretOffset = 0, Label = "wide" };
        foreach (string? document in new[] { null, "", "w", "wid", "wind", "wide!", "wide ", "wide\n", "Wide" })
        {
            Assert.Same(segment, FieldReads.WithoutEmptyWebHint(segment, () => true, limit =>
                document is null ? null : document[..Math.Min(document.Length, limit)]));
        }
        int checks = 0;
        Assert.Same(segment, FieldReads.WithoutEmptyWebHint(segment, () => ++checks == 1, _ => "wide"));
        Assert.Same(segment, FieldReads.WithoutEmptyWebHint(segment, () => false, _ => throw new InvalidOperationException()));
        foreach (var unsafeRead in new[]
        {
            segment with { IsSecure = true }, segment with { IsOffscreen = true }, segment with { HasSelection = true },
            segment with { HostIsPredicting = true }, segment with { FieldId = "" }, segment with { Text = "x" },
            segment with { CaretOffset = 1 }, segment with { ProcessName = "notepad", Capabilities = default }, segment with { Text = "wi" },
            segment with { Label = new string('w', 4096) },
        })
        {
            Assert.Same(unsafeRead, FieldReads.WithoutEmptyWebHint(unsafeRead, () => throw new InvalidOperationException(),
                _ => throw new InvalidOperationException()));
        }
    }

    [Theory]
    [InlineData("wide", true, false)]
    [InlineData("narrow", true, false)]
    [InlineData("multi", false, false)]
    [InlineData("rich", false, false)]
    [InlineData("请输入内容", true, true)]
    public async Task EmptyWebHintDoesNotBecomeTailTextForTheFirstCommit(string hint, bool single, bool help)
    {
        var raw = Web(hint, single) with
        {
            ImeLanguageId = ChineseIme, FieldId = "editor", CaretOffset = 0,
            Label = help ? "message" : hint, HelpText = help ? hint : "",
        };
        var before = FieldReads.WithoutEmptyWebHint(raw, () => true);
        await CommitWindow(before, raw with { Text = "今天", CaretOffset = 2, CaretRect = Moved });
        await Settled();
        Assert.Equal("完成。", Overlay.Text);
        var request = Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_"));
        Assert.Equal("今天", request.Prefix);
        Assert.Empty(request.Suffix);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal("今天完成。", Focus.Current!.Text);
    }

    [Theory]
    [InlineData("wide", true)]
    [InlineData("narrow", true)]
    [InlineData("multi", false)]
    [InlineData("rich", false)]
    public async Task AnUnlabelledEmptyWebObjectDoesNotBlockTheFirstCommit(string id, bool single)
    {
        var raw = Web("\uFFFC", single) with
        {
            ImeLanguageId = ChineseIme, FieldId = id, CaretOffset = 0,
        };
        var before = FieldReads.WithoutEmptyWebHint(raw, () => true);
        await CommitWindow(before, raw with { Text = "今天", CaretOffset = 2, CaretRect = Moved });
        await Settled();
        Assert.Equal("完成。", Overlay.Text);
        var request = Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_"));
        Assert.Equal("今天", request.Prefix);
        Assert.Empty(request.Suffix);
    }

    [Theory]
    [InlineData("wide")]
    [InlineData("narrow")]
    [InlineData("multi")]
    [InlineData("rich")]
    [InlineData("\uFFFC")]
    public async Task LiteralTextMatchingTheHintRemainsAfterTheCaret(string text)
    {
        var raw = Web(text) with
        {
            ImeLanguageId = ChineseIme, FieldId = "editor", CaretOffset = 0, Label = text == "\uFFFC" ? "" : text,
        };
        var before = FieldReads.WithoutEmptyWebHint(raw, () => false);
        Assert.Same(raw, before);
        await CommitWindow(before, raw with { Text = "今天" + text, CaretOffset = 2, CaretRect = Moved });
        await Settled();
        Assert.Contains(Log.Entries, line => line.Message.Contains("outcome=Ready"));
        Assert.Equal(text, Focus.Current!.TrailingText);
    }

    [Theory]
    [InlineData("A")]
    [InlineData("字")]
    [InlineData("!")]
    [InlineData("\u200B")]
    [InlineData("\uFFFD")]
    [InlineData("\uFFFC\uFFFC")]
    public void ArbitraryUnlabelledTextIsNotAnEmptyObject(string text)
    {
        var field = Web(text) with { CaretOffset = 0 };
        Assert.Same(field, FieldReads.WithoutEmptyWebHint(field, () => throw new InvalidOperationException()));
    }

    [Theory]
    [InlineData("literal")]
    [InlineData("selection")]
    [InlineData("trailing")]
    [InlineData("other-edit")]
    [InlineData("other-title")]
    [InlineData("other-help")]
    [InlineData("password")]
    public async Task AWebHintNeverExcusesReplacingRealTextOrChangingTarget(string reason)
    {
        var raw = Web(reason == "trailing" ? "other" : "wide") with
        {
            ImeLanguageId = ChineseIme, FieldId = "original", Label = "wide", CaretOffset = 0,
            HasSelection = reason == "selection", IsSecure = reason == "password",
        };
        var before = FieldReads.WithoutEmptyWebHint(raw, () => reason != "literal");
        var after = raw with { Text = "今天", CaretOffset = 2, CaretRect = Moved, HasSelection = false, IsSecure = false };
        await CommitWindow(before, reason switch
        {
            "other-edit" => after with { FieldId = "different" },
            "other-title" => after with { WindowTitle = "other" },
            "other-help" => after with { HelpText = "new" },
            _ => after,
        });
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }

    [Fact]
    public void EmptyValueIsQueriedOnlyForAPotentialBrowserHint()
    {
        var field = Web("wide") with { CaretOffset = 0, Label = "wide" };
        foreach (var unchanged in new[]
        {
            field with { IsSecure = true }, field with { HasSelection = true },
            field with { ProcessName = "notepad", Capabilities = default }, field with { ProcessName = "Codex", Capabilities = default },
            field with { IsOffscreen = true }, field with { CaretOffset = 1 },
            field with { Text = "wide " }, field with { Text = "real" }, field with { Text = "" },
        })
        {
            Assert.Same(unchanged, FieldReads.WithoutEmptyWebHint(unchanged, () => throw new InvalidOperationException()));
        }
        Assert.Same(field, FieldReads.WithoutEmptyWebHint(field, () => false));
        Assert.Equal(field with { Text = "" }, FieldReads.WithoutEmptyWebHint(field, () => true));
    }

    [Theory]
    [InlineData(13998, "需要", "甲", "")]
    [InlineData(13999, "需要", "甲", "")]
    [InlineData(14000, "需要", "甲", "\n保留后文")]
    [InlineData(14000, "需要", "甲𠀀", "")]
    [InlineData(14000, "𠀀\uFE00好", "甲乙", "\n保留后文")]
    [InlineData(70000, "需要", "甲", "")]
    public async Task ChineseCommitCanSlideThePublishedWindow(int length, string addition, string head, string tail)
    {
        string prefix = head + new string('来', length - head.Length - 2) + "今天";
        var before = Before with { Text = prefix + tail, CaretOffset = length };
        string actual = prefix + addition;
        int limit = SuggestionRequestFactory.MaxPrefixChars;
        string published = FieldReads.WithoutBrokenStart(actual[^limit..]);
        await CommitWindow(before, before with { Text = published + tail, CaretOffset = published.Length, CaretRect = Moved });
        await Settled();
        Assert.Equal("完成。", Overlay.Text);
        var request = Assert.Single(Engine.Requests, item => item.RequestId.StartsWith("req_"));
        Assert.EndsWith("今天" + addition, request.Prefix);
        Assert.Equal(tail, request.Suffix);
        Assert.False(char.IsLowSurrogate(request.Prefix[0]));
    }

    [Theory]
    [InlineData("tail")]
    [InlineData("middle")]
    [InlineData("replace")]
    [InlineData("selection")]
    [InlineData("missing-unit")]
    [InlineData("untrusted")]
    [InlineData("unmoved")]
    public async Task AFullWindowStillRequiresAnInsertionAtTheOriginalCaret(string change)
    {
        const int size = SuggestionRequestFactory.MaxPrefixChars;
        string prefix = "甲乙" + new string('来', size - 4) + "今天";
        const string tail = "\n保留后文";
        var before = Before with { Text = prefix + tail, CaretOffset = size };
        string shown = prefix[2..] + "需要";
        string changed = change switch
        {
            "middle" => shown[..5010] + "另" + shown[5011..],
            "replace" => prefix[..^2] + "需要",
            "missing-unit" => shown[1..],
            "untrusted" => prefix[^100..] + new string('乙', size - 100),
            _ => shown,
        };
        await CommitWindow(before, before with
        {
            Text = changed + (change == "tail" ? "\n新后文" : tail), CaretOffset = changed.Length,
            HasSelection = change == "selection", CaretRect = change == "unmoved" ? before.CaretRect : Moved,
        });
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }

    private async Task CommitWindow(FocusedField before, FocusedField after)
    {
        Coordinator.Settings = SuggestionSettings.Default with { StreamWhileGenerating = true };
        Engine.Completion = _ => "完成。";
        Focus.Focus(before);
        Hook.Press(Keys.Char('j'));
        await KeysHandled();
        Hook.Press(Keys.Char(' '));
        await KeysHandled();
        Focus.Replace(after);
    }

    [Theory]
    [InlineData("EmptyRead")]
    [InlineData("EmptyText")]
    [InlineData("PreviousText")]
    [InlineData("OffsetLag")]
    public async Task CommitWaitsForConsistentPublicationWithNoNewKey(string reason)
    {
        int reads = 0;
        Focus.ReadLayout = live => Interlocked.Increment(ref reads) <= 3 ? reason switch
        {
            "EmptyRead" => null,
            "EmptyText" => Before with { Text = "", CaretOffset = 0 },
            "PreviousText" => Before,
            _ => live! with { CaretOffset = Before.CaretOffset },
        } : live;
        await Commit();
        await Settled();
        Assert.Equal("完成。", Overlay.Text);
        Assert.Equal("今天要", Assert.Single(Engine.Requests, r => r.RequestId.StartsWith("req_")).Prefix);
        var diagnostic = Assert.Single(Log.Entries, line => line.Message.StartsWith("IME caret ")).Message;
        Assert.Contains($"first={reason} outcome=Recovered{reason} reads=4", diagnostic);
        Assert.DoesNotContain("今天", diagnostic);
    }

    [Theory]
    [InlineData("Password")]
    [InlineData("Selection")]
    [InlineData("FieldChanged")]
    [InlineData("TitleChanged")]
    [InlineData("HelpChanged")]
    [InlineData("TextChanged")]
    [InlineData("OffsetChanged")]
    [InlineData("HostPrediction")]
    public async Task InvalidCommitIsClassifiedAndNeverRetried(string reason)
    {
        int reads = 0;
        Focus.ReadLayout = field =>
        {
            if (Interlocked.Increment(ref reads) != 1) return field;
            var live = field!;
            return reason switch
            {
                "Password" => live with { IsSecure = true },
                "Selection" => live with { HasSelection = true },
                "FieldChanged" => live with { FieldId = "other" },
                "TitleChanged" => live with { WindowTitle = "other" },
                "HelpChanged" => live with { HelpText = "other" },
                "TextChanged" => live with { Text = "今天想" },
                "OffsetChanged" => live with { CaretOffset = 1 },
                _ => live with { HostIsPredicting = true },
            };
        };
        await Commit();
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Equal(1, reads);
        Assert.Contains(Log.Entries, line => line.Message.Contains($"outcome={reason} reads=1"));
    }

    [Fact]
    public async Task FurtherTypingWhileRetryingCancelsTheOldCommit()
    {
        Focus.ReadLayout = _ => null;
        await Commit();
        await Eventually(() => Focus.HostTextReads > 0, "the first layout read");
        Hook.Press(Keys.Char('x'));
        await KeysHandled();
        Focus.ReadLayout = null;
        await Task.Delay(250);
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task ASelectionEventDuringAnEmptyReadCancelsEvenIfItCollapsesAgain()
    {
        Focus.ReadLayout = _ => null;
        await Commit();
        await Eventually(() => Focus.HostTextReads > 0, "the first layout read");
        var field = Focus.Current!;
        Focus.Focus(field with { HasSelection = true });
        await KeysHandled();
        Focus.ReadLayout = null;
        Focus.Focus(field);
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task RepeatedEmptyReadStopsAfterThreeRetries()
    {
        Focus.ReadLayout = _ => null;
        await Commit();
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Equal(4, Focus.HostTextReads);
        Assert.Contains(Log.Entries, line => line.Message.Contains("first=EmptyRead outcome=EmptyRead reads=4"));
    }

    [Theory]
    [InlineData(true, "Missing")]
    [InlineData(false, "SuspectedLag")]
    public async Task ChineseCommitRereadsAProblemCaretAndReportsTheRecovery(bool missing, string first)
    {
        int layoutReads = 0;
        Focus.ReadLayout = field => field is not null && Interlocked.Increment(ref layoutReads) == 1
            ? field with { CaretIsEstimated = missing, CaretRect = Before.CaretRect } : field;
        await Commit();

        await Shown("完成。");
        Assert.Equal(Moved, Overlay.Anchor);
        string outcome = missing ? "RecoveredMissing" : "RecoveredLag";
        Assert.Single(Log.Entries, line => line.Message.Contains($"app=Codex")
            && line.Message.Contains($"first={first} outcome={outcome} reads=2"));
    }

    [Fact]
    public async Task ChineseCommitWithAnUnchangedCaretDoesNotOfferInvisibleTabText()
    {
        Focus.ReadLayout = field => field is null ? null : field with { CaretRect = Before.CaretRect };
        await Commit();
        await Eventually(() => Log.Entries.Any(line => line.Message.Contains("outcome=UnconfirmedLag")), "the caret retries ended");
        await StaysHidden();
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Empty(Focus.Insertions);
    }

    [Fact]
    public async Task ChineseCommitWaitsForTheLogicalOffsetWhenTextPublishesFirst()
    {
        Focus.ReadLayout = field => field is { Text: "今天要" }
            ? field with { CaretOffset = 3, CaretRect = Moved } : field;
        await Commit(publishOffset: false);
        await Shown("完成。");
        Assert.Contains(Engine.Requests, request => request.Prefix == "今天要");
    }

    private async Task Commit(bool publishOffset = true)
    {
        Coordinator.Settings = SuggestionSettings.Default with
        {
            DisplayMode = SuggestionDisplayMode.Inline, StreamWhileGenerating = true, PredictAheadWhileTyping = false,
        };
        Engine.Completion = _ => "完成。";
        Focus.Focus(Before);
        Hook.Press(Keys.Char('j'));
        await KeysHandled();
        Hook.Press(Keys.Char(' '));
        await KeysHandled();
        Focus.Replace(Before with { Text = "今天要", CaretOffset = publishOffset ? 3 : 2, CaretRect = Moved });
    }
}
