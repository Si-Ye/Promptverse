using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorClearedInputTests : CoordinatorHarness
{
    private const string Old = "我计划下周早点到达公司";
    private const string Answer = "适合一起到附近的公园散步。";

    private static FocusedField Note(string text) => At(text) with
    {
        ProcessName = "Notepad", ClassName = "RichEditD2DPT", BrowserDocumentKey = null,
        IsSingleLine = false, ForegroundWindowHandle = 17, NativeWindowHandle = 18,
    };

    [Theory]
    [InlineData("separator", true)]
    [InlineData("offset", true)]
    [InlineData("still-composing", false)]
    [InlineData("wrong-spelling", false)]
    [InlineData("selection", false)]
    [InlineData("moved", false)]
    [InlineData("protected", false)]
    [InlineData("changed-editor", false)]
    public async Task LatinCommitWaitsOnlyForItsOwnSpelling(string scenario, bool mayPublish)
    {
        await BeginAtZero(Note("t"), start: Note(Old));
        await SampleSpelling("ianq", Note("tianq"));
        Hook.Press(Keys.Char('i'));
        await KeysHandled();
        var final = Note("tianqi");
        var pending = Note("tian'qi");
        var first = scenario switch
        {
            "offset" => final with { CaretOffset = 0 },
            "moved" => final with { CaretOffset = 2 },
            "wrong-spelling" => Note("ti'anqu"),
            "selection" => pending with { HasSelection = true },
            "protected" => pending with { IsSecure = true },
            "changed-editor" => pending with { NativeWindowHandle = 23 },
            _ => pending,
        };
        int reads = 0;
        Focus.Replace(final);
        Focus.ReadSnapshot = _ => first;
        Focus.ReadLayout = _ => Interlocked.Increment(ref reads) == 1 || scenario == "still-composing" ? first : final;
        Hook.Press(Keys.Special(KeyKind.Enter, 13));
        if (mayPublish)
        {
            await Settled();
            Assert.Equal("tianqi", Assert.Single(Engine.Requests).Prefix);
            Assert.True(reads >= 2);
        }
        else
        {
            await StaysHidden();
            Assert.Empty(Engine.Requests);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NotepadRetypeAfterBackspaceRechecksBeforeTheNextOrdinarySample(bool sameEditor)
    {
        await BeginAtZero(Note("t"), start: Note(Old));
        await SampleSpelling("ianqi", Note("tianqi"));
        Focus.Replace(Note("tianq"));
        Hook.Press(Keys.Special(KeyKind.Backspace, 8));
        await KeysHandled();
        Focus.Replace(sameEditor ? Note("tianqi") : Note("tianqi") with { NativeWindowHandle = 19 });
        Hook.Press(Keys.Char('i'));
        await KeysHandled();
        await Task.Delay(125);
        Assert.Empty(Engine.Requests);
        Focus.Replace(Note("天气"));
        Hook.Press(Keys.Char(' '));
        if (sameEditor)
        {
            await Settled();
            Assert.Equal("天气", Assert.Single(Engine.Requests).Prefix);
            Assert.Equal(Answer, Overlay.Text);
        }
        else
        {
            await StaysHidden();
            Assert.Empty(Engine.Requests);
        }
    }

    [Theory]
    [InlineData("candidate", true)]
    [InlineData("enter", true)]
    [InlineData("wrong-spelling", false)]
    [InlineData("stationary", false)]
    [InlineData("different-editor", false)]
    [InlineData("different-window", false)]
    [InlineData("first-editor", false)]
    [InlineData("unrelated", false)]
    [InlineData("password", false)]
    [InlineData("readonly-selection", false)]
    [InlineData("ambiguous", false)]
    public async Task AReusedNotepadControlRequiresItsOwnCompositionAndCommit(string scenario, bool allowed)
    {
        var initial = Note(Old);
        var first = Note("t");
        if (scenario == "first-editor") first = first with { NativeWindowHandle = 99 };
        await BeginAtZero(first, start: initial);
        // The UIA sample precedes the last key. A stationary caret at commit
        // remains ambiguous even when the spelling happens to be correct.
        if (scenario == "stationary") await SampleSpelling("ianqi", Note("tianqi"));
        else
        {
            await SampleSpelling("ianq", Note(scenario == "unrelated" ? "other" : "tianq"));
            Hook.Press(Keys.Char('i'));
            await KeysHandled();
        }
        var final = Note("天气");
        Focus.Replace(scenario switch
        {
            "enter" or "stationary" => Note("tianqi"),
            "wrong-spelling" => Note("tianqu"),
            "different-editor" => final with { NativeWindowHandle = 99 },
            "different-window" => final with { ForegroundWindowHandle = 20 },
            "password" => final with { IsSecure = true },
            "readonly-selection" => final with { HasSelection = true },
            "ambiguous" => final with { CaretIsEstimated = true },
            _ => final,
        });
        Hook.Press(scenario is "enter" or "wrong-spelling" or "stationary" ? Keys.Special(KeyKind.Enter, 13) : Keys.Char(' '));
        if (allowed)
        {
            await Settled();
            Assert.Equal(scenario == "enter" ? "tianqi" : "天气", Assert.Single(Engine.Requests).Prefix);
            Assert.Equal(Answer, Overlay.Text);
        }
        else
        {
            await StaysHidden();
            Assert.Empty(Engine.Requests);
        }
        Assert.Empty(UiFailures);
    }

    private static FocusedField At(string text) => Fields.Text(text, "chrome", singleLine: true) with
    {
        FieldId = "editor", AutomationId = "wide", Label = "wide", WindowTitle = "Draft A",
        BrowserDocumentKey = "doc-a", ImeLanguageId = 0x0804, CaretSource = CaretGeometrySource.UiaSelection,
        CaretRect = new ScreenRect(10 + text.Length * 14, 10, 1, 20),
    };

    private void Configure(bool endpoint)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            ScreenContext = false, ClipboardContext = false, SurfaceContext = false, UsesEndpoint = endpoint,
            PredictAheadWhileTyping = false, DebounceMs = 20, WordRange = new SuggestionWordRange(12, 20),
        };
        Engine.Completion = _ => Answer;
    }

    // The page cleared the field without a focus event. The hook sees the old
    // cached draft. The first refresh sees one unit with the caret still at zero.
    private async Task BeginAtZero(FocusedField first, bool endpoint = true, FocusedField? start = null)
    {
        Configure(endpoint);
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = true, DisplayMode = SuggestionDisplayMode.Popup,
        };
        Focus.Focus(start ?? At(new string('甲', 22)));
        await KeysHandled();
        var sampled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Focus.ReadSnapshot = _ =>
        {
            Focus.Replace(first);
            sampled.TrySetResult();
            return first;
        };
        Hook.Press(Keys.Char('t'));
        await sampled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await Settled();
        Focus.ReadSnapshot = null;
        Assert.Empty(Engine.Requests);
    }

    private async Task SampleSpelling(string keys, FocusedField current)
    {
        int reads = Focus.Refreshes - Focus.HostTextReads;
        Focus.Replace(current);
        foreach (char key in keys) Hook.Press(Keys.Char(key));
        await Eventually(() => Focus.Refreshes - Focus.HostTextReads > reads, "the current spelling was sampled");
        await Settled();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("t", false, false)]
    [InlineData("t", true, true)]
    [InlineData("T", true, false)]
    [InlineData("T", false, true)]
    [InlineData("w", true, false)]
    [InlineData("w", false, false)]
    [InlineData("w", true, true)]
    [InlineData("w", false, true)]
    public async Task ATransientFirstOffsetNeedsIndependentProofBeforeConversion(
        string unit, bool endpoint, bool twoSamples)
    {
        await BeginAtZero(At("") with { Text = unit }, endpoint);
        if (twoSamples)
        {
            await SampleSpelling("ian", At("tian"));
            await SampleSpelling("qi", At("tian'qi"));
        }
        else
        {
            await SampleSpelling("ianq", At("tian'q"));
            Hook.Press(Keys.Char('i'));
            await KeysHandled();
        }
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await Settled();
        Assert.Equal("天气", Assert.Single(Engine.Requests).Prefix);
        Assert.Equal(Answer, Overlay.Text);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal(Answer, Assert.Single(Focus.Insertions));
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("输入内容", "", true)]
    [InlineData("输入内容", "", false)]
    [InlineData("输入内容", "tian'qi", true)]
    [InlineData("输入内容", "tian'qi", false)]
    [InlineData("Éditeur", "tian'qi", true)]
    [InlineData("имя", "tian'qi", true)]
    [InlineData("\u01C5ungla", "tian'qi", true)]
    public async Task ANameLetterMayWaitForIndependentClearEvidence(string label, string proof, bool endpoint)
    {
        FocusedField Snap(string text) => At(text) with { Label = label };
        await BeginAtZero(Snap("") with { Text = label[..1] }, endpoint, Snap(Old));
        // A short local offer also prefetches the continuation before acceptance.
        string answer = endpoint ? Answer : "适合出去走走。";
        Engine.Completion = request => request.IsContinuationPrefetch ? "" : answer;
        await SampleSpelling("ianqi", Snap(proof));
        Focus.Replace(Snap("天气"));
        Hook.Press(Keys.Char(' '));
        await Settled();

        static void Primary(SuggestionRequest request)
        {
            Assert.False(request.IsContinuationPrefetch);
            Assert.Equal("天气", request.Prefix);
            Assert.Empty(request.Suffix);
        }
        if (endpoint) Primary(Assert.Single(Engine.Requests));
        else Assert.Collection(Engine.Requests, Primary, continuation =>
        {
            Assert.True(continuation.IsContinuationPrefetch);
            Assert.Equal("天气" + answer, continuation.Prefix);
            Assert.Empty(continuation.Suffix);
        });
        Assert.Equal(answer, Overlay.Text);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        Assert.Equal(answer, Assert.Single(Focus.Insertions));
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("输入内容", "输入内容", "tian'qi")]
    [InlineData("输入内容", "旧尾输", "tian'qi")]
    [InlineData("输入内容", "天", "天")]
    [InlineData("输入内容", Old, Old)]
    [InlineData("输入内容", Old, "tian'x")]
    [InlineData("输", Old, "tian'qi")]
    [InlineData("\u02BC内容", Old, "tian'qi")] // Modifier letter apostrophe, also a pinyin separator.
    [InlineData("\u02B0内容", Old, "tian'qi")]
    [InlineData("。内容", Old, "tian'qi")]
    [InlineData("2内容", Old, "tian'qi")]
    [InlineData("\u0301内容", Old, "tian'qi")]
    [InlineData("\uFFFC内容", Old, "tian'qi")]
    [InlineData("\U00020000内容", Old, "tian'qi")] // Only the high surrogate is visible.
    public async Task ANameFragmentCannotAuthorizeAnUntrustedClear(string label, string old, string witness)
    {
        FocusedField Snap(string text) => At(text) with { Label = label };
        await BeginAtZero(Snap("") with { Text = label[..1] }, start: Snap(old));
        await SampleSpelling("ianqi", Snap(witness));
        Focus.Replace(Snap("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Empty(Focus.Insertions);
        Assert.False(Hook.Press(Keys.Tab()));
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("t", false)]
    [InlineData("t", true)]
    [InlineData("w", false)]
    [InlineData("w", true)]
    public async Task AFirstUnitAtZeroNeverProvesAClearOnItsOwn(string unit, bool endpoint)
    {
        await BeginAtZero(At("") with { Text = unit }, endpoint);
        foreach (char c in "ianqi") Hook.Press(Keys.Char(c));
        await KeysHandled();
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Empty(Focus.Insertions);
    }

    [Theory]
    [InlineData("t")]
    [InlineData("w")]
    public async Task TheOldPrefixCannotAuthorizeAReplacementWithoutAnotherSample(string unit)
    {
        await BeginAtZero(At("") with { Text = unit }, start: At("天"));
        foreach (char c in "ianqi") Hook.Press(Keys.Char(c));
        await KeysHandled();
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("t", false, false)]
    [InlineData("t", false, true)]
    [InlineData("t", true, false)]
    [InlineData("t", true, true)]
    [InlineData("w", true, true)]
    [InlineData("w", true, false)]
    public async Task AConfirmedEmptyReadStillRequiresTheRealImePublication(string unit, bool endpoint, bool converts)
    {
        await BeginAtZero(At("") with { Text = unit }, endpoint);
        await SampleSpelling("ianqi", At(""));
        Focus.Replace(At("tian'qi"));
        int reads = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref reads) == 3 && converts) Focus.Replace(At("天气"));
            return Focus.Current;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        if (converts)
        {
            Assert.Equal("天气", Assert.Single(Engine.Requests).Prefix);
            Assert.Equal(Answer, Overlay.Text);
        }
        else
        {
            Assert.Empty(Engine.Requests);
            Assert.Empty(Overlay.Text);
            Assert.False(Hook.Press(Keys.Tab()));
        }
    }

    [Theory]
    [InlineData("title")]
    [InlineData("other-document")]
    [InlineData("tail")]
    [InlineData("selection")]
    [InlineData("paused")]
    [InlineData("hidden")]
    [InlineData("prediction")]
    [InlineData("password")]
    [InlineData("caret")]
    [InlineData("wrong-spelling")]
    public async Task AGoodLaterReadCannotOverrideTheFinalCommitGuards(string change)
    {
        await BeginAtZero(At("") with { Text = "w" });
        await SampleSpelling("ianqi", At("tian'qi"));
        var confirmed = At("天气");
        Focus.Replace(change switch
        {
            "title" => confirmed with { WindowTitle = "Draft B" },
            "other-document" => confirmed with { BrowserDocumentKey = "doc-b" },
            "tail" => confirmed with { Text = "天气原文" },
            "selection" => confirmed with { HasSelection = true },
            "hidden" => confirmed with { IsOffscreen = true },
            "prediction" => confirmed with { HostIsPredicting = true },
            "password" => confirmed with { IsSecure = true },
            "caret" => confirmed with { CaretIsEstimated = true },
            "wrong-spelling" => At("tian'qu"),
            _ => confirmed,
        });
        if (change == "paused") Coordinator.Settings = Coordinator.Settings with { Enabled = false };
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("unchanged-offset")]
    [InlineData("selection")]
    [InlineData("password")]
    [InlineData("document")]
    [InlineData("wrong-draft")]
    [InlineData("backspace")]
    public async Task AnInterruptionAfterTheFirstUnitCannotRearmTheClear(string kind)
    {
        await BeginAtZero(At("") with { Text = "w" });
        var intermediate = At("tian");
        if (kind == "backspace")
        {
            Hook.Press(Keys.Char('x'));
            Hook.Press(Keys.Special(KeyKind.Backspace, 8));
        }
        await SampleSpelling("ian", kind switch
        {
            "unchanged-offset" => At("") with { Text = "w" },
            "selection" => intermediate with { HasSelection = true },
            "password" => intermediate with { IsSecure = true },
            "document" => intermediate with { BrowserDocumentKey = "doc-b" },
            "wrong-draft" => At("其他草稿"),
            "backspace" => At("txian"),
            _ => intermediate,
        });
        await SampleSpelling("qi", At("tian'qi"));
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("field")]
    [InlineData("document")]
    [InlineData("title")]
    [InlineData("label")]
    [InlineData("help")]
    [InlineData("selection")]
    [InlineData("secure")]
    [InlineData("offscreen")]
    [InlineData("estimated")]
    [InlineData("prediction")]
    [InlineData("old-tail")]
    [InlineData("different-unit")]
    [InlineData("object-only")]
    [InlineData("other-tail")]
    public async Task AnUntrustedFirstReadCannotBeOverruledByLaterSpelling(string reason)
    {
        var first = At("") with { Text = "w" };
        var start = At(Old);
        if (reason == "old-tail") start = start with { CaretOffset = Old.Length - 1 };
        first = reason switch
        {
            "field" => first with { FieldId = "second" },
            "document" => first with { BrowserDocumentKey = "doc-b" },
            "title" => first with { WindowTitle = "Draft B" },
            "label" => first with { Label = "different" },
            "help" => first with { HelpText = "different" },
            "selection" => first with { HasSelection = true },
            "secure" => first with { IsSecure = true },
            "offscreen" => first with { IsOffscreen = true },
            "estimated" => first with { CaretIsEstimated = true },
            "prediction" => first with { HostIsPredicting = true },
            "different-unit" => first with { Text = "z" },
            "object-only" => first with { Text = "\uFFFC" },
            "other-tail" => first with { Text = "t文" },
            _ => first,
        };
        await BeginAtZero(first, start: start);
        await SampleSpelling("ianqi", At("tian'qi"));
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("old-last-unit")]
    [InlineData("old-equals-name")]
    [InlineData("single-letter-label")]
    [InlineData("wrong-case")]
    [InlineData("help-only")]
    [InlineData("full-name-tail")]
    [InlineData("real-tail")]
    [InlineData("lost-and-returned")]
    [InlineData("spelling-equals-name")]
    public async Task ANameCannotEstablishAnEmptyField(string reason)
    {
        string name = reason switch
        {
            "single-letter-label" => "w",
            "wrong-case" => "Wide",
            "help-only" => "",
            "spelling-equals-name" => "tian",
            _ => "wide",
        };
        string help = reason == "help-only" ? "wide" : "";
        FocusedField Snap(string text) => At(text) with { Label = name, HelpText = help };
        var start = Snap(reason switch
        {
            "old-last-unit" => Old + "w",
            "old-equals-name" => name,
            _ => Old,
        });
        var first = Snap("") with { Text = reason == "spelling-equals-name" ? "t" : "w" };
        await BeginAtZero(first, start: start);
        var middle = reason switch
        {
            "full-name-tail" => Snap("tian") with { Text = "tian" + name },
            "real-tail" => Snap("tian") with { Text = "tianw" },
            "lost-and-returned" => Snap("tian") with { FieldId = "other" },
            _ => Snap("tian"),
        };
        await SampleSpelling("ian", middle);
        await SampleSpelling("qi", Snap("tian'qi"));
        Focus.Replace(Snap("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Empty(Focus.Insertions);
    }

    // Current still contains the previous draft at the first key. Only a later
    // composition refresh observes the cleared field, without a focus event.
    private async Task ObserveDuringComposition(FocusedField witness, bool expectRetry = false)
    {
        // A queued overlay watchdog also refreshes, but always with layout.
        int ModeReads() => Focus.Refreshes - Focus.HostTextReads;
        int reads = ModeReads();
        Hook.Press(Keys.Char('t'));
        await Eventually(() => ModeReads() > reads, "the first composition read ran");
        await Settled();
        reads = ModeReads();
        Focus.Replace(witness);
        foreach (char c in "ianq") Hook.Press(Keys.Char(c));
        int needed = expectRetry ? 2 : 1;
        await Eventually(() => ModeReads() >= reads + needed, "the coalesced composition reads ran");
        await Settled();
        Hook.Press(Keys.Char('i'));
        await KeysHandled();
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "tian'q")]
    [InlineData(true, "tian'q")]
    public async Task ClearedAfterFullAcceptanceOnlyTheNewConversionIsRequested(bool endpoint, string observed)
    {
        Configure(endpoint);
        Focus.Focus(At(""));
        foreach (char c in "nihao") Hook.Press(Keys.Char(c));
        await KeysHandled();
        Focus.Replace(At("你好"));
        Hook.Press(Keys.Char(' '));
        await Shown(Answer);
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Equal("你好" + Answer, Focus.Current?.Text);
        int calls = Engine.Requests.Count;
        await ObserveDuringComposition(At(observed));
        Assert.Equal(calls, Engine.Requests.Count);
        Focus.Replace(At("tian'qi"));
        int reads = 0;
        Focus.ReadLayout = current =>
        {
            if (Interlocked.Increment(ref reads) < 3) return current;
            Focus.Replace(At("天气"));
            return Focus.Current;
        };
        Hook.Press(Keys.Char(' '));
        await Settled();
        var request = Assert.Single(Engine.Requests.Skip(calls));
        Assert.Equal("天气", request.Prefix);
        Assert.Empty(request.Suffix);
        Assert.Equal(Answer, Overlay.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("no-observation")]
    [InlineData("wrong-letters")]
    [InlineData("partial")]
    [InlineData("one-ahead")]
    [InlineData("prefix")]
    [InlineData("space-tail")]
    [InlineData("old-tail")]
    [InlineData("old-selection")]
    [InlineData("other-document")]
    [InlineData("other-title")]
    [InlineData("unknown-field")]
    [InlineData("password")]
    [InlineData("selection")]
    [InlineData("hidden")]
    [InlineData("prediction")]
    [InlineData("estimated")]
    [InlineData("credential")]
    [InlineData("new-tail")]
    [InlineData("new-document")]
    [InlineData("new-label")]
    [InlineData("new-title")]
    [InlineData("new-prediction")]
    [InlineData("new-selection")]
    [InlineData("new-anchor")]
    [InlineData("new-language")]
    [InlineData("unconverted")]
    [InlineData("too-long")]
    [InlineData("enter")]
    public async Task OnlyATrustedObservationAndSameTargetConversionPermitRecovery(string scenario)
    {
        Configure(true);
        var old = At(Old);
        Focus.Focus(scenario switch
        {
            "old-tail" => old with { CaretOffset = Old.Length - 1 },
            "old-selection" => old with { HasSelection = true },
            "unknown-field" => old with { FieldId = "" },
            _ => old,
        });
        var empty = At("");
        await ObserveDuringComposition(scenario switch
        {
            "no-observation" => old,
            "wrong-letters" => At("tian'x"),
            "partial" => At("tian"),
            "one-ahead" => At("tian'qi"),
            "prefix" => At("草稿tian'q"),
            "space-tail" => At("tian'q "),
            "other-document" => empty with { BrowserDocumentKey = "doc-b" },
            "other-title" => empty with { WindowTitle = "Draft B" },
            "unknown-field" => empty with { FieldId = "" },
            "password" => empty with { IsSecure = true },
            "selection" => empty with { HasSelection = true },
            "hidden" => empty with { IsOffscreen = true },
            "prediction" => empty with { HostIsPredicting = true },
            "estimated" => empty with { CaretIsEstimated = true },
            "credential" => empty with { Label = "Password" },
            _ => empty,
        }, expectRetry: scenario == "one-ahead");
        var converted = At("天气");
        Focus.Replace(scenario switch
        {
            "unknown-field" => converted with { FieldId = "" },
            "new-tail" => converted with { Text = "天气原文" },
            "new-document" => converted with { BrowserDocumentKey = "doc-b" },
            "new-label" => converted with { Label = "another" },
            "new-title" => converted with { WindowTitle = "Draft B" },
            "new-prediction" => converted with { HostIsPredicting = true },
            "new-selection" => converted with { HasSelection = true },
            "new-anchor" => converted with { CaretIsEstimated = true },
            "new-language" => converted with { ImeLanguageId = 0 },
            "unconverted" => At("tian'qi"),
            "too-long" => At("突然替换成另一段话"),
            "enter" => At("tianqi"),
            _ => converted,
        });
        Hook.Press(scenario == "enter" ? Keys.Special(KeyKind.Enter, 13) : Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("document")]
    [InlineData("selection")]
    [InlineData("password")]
    [InlineData("prediction")]
    [InlineData("unrelated")]
    public async Task AConflictingIntermediateReadDisqualifiesTheRestOfThisComposition(string change)
    {
        Configure(true);
        Focus.Focus(At(Old));
        var empty = At("");
        await ObserveDuringComposition(change switch
        {
            "title" => empty with { WindowTitle = "Draft B" },
            "document" => empty with { BrowserDocumentKey = "doc-b" },
            "selection" => empty with { HasSelection = true },
            "password" => empty with { IsSecure = true },
            "prediction" => empty with { HostIsPredicting = true },
            _ => At("另一份草稿"),
        });
        int reads = Focus.Refreshes;
        Focus.Replace(At("tian'qi"));
        await Eventually(() => Focus.Refreshes > reads, "the original editor was sampled again");
        await Settled();
        Focus.Replace(At("天气"));
        Hook.Press(Keys.Char(' '));
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Hook.Press(Keys.Tab()));
    }
}
