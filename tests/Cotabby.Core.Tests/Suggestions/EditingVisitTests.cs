using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class EditingVisitTests : CoordinatorHarness
{
    [Theory]
    [InlineData("refreshtoken", "Entry")]
    [InlineData("refreshToken", "Entry")]
    [InlineData("REFRESH_TOKEN", "Entry")]
    [InlineData("oauthToken", "Entry")]
    [InlineData("sessiontoken", "Entry")]
    [InlineData("clientsecret", "Entry")]
    [InlineData("codebox", "验证码（必填，见右侧说明）")]
    [InlineData("entry", "驗證碼（必填，請見說明）")]
    [InlineData("entry", "Verification code (required, see instructions)")]
    public void ExplicitRequestsAreProtectedBeforeContents(string id, string label) =>
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(new(id, label, ""), true));

    [Theory]
    [InlineData("draft", "验证码说明文案", "", true)]
    [InlineData("editor", "Search refresh token documentation", "", true)]
    [InlineData("tokenization", "Tokenization examples", "", true)]
    [InlineData("email", "Email body", "", true)]
    [InlineData("mail", "Compose message body", "", true)]
    [InlineData("email", "邮件正文", "", true)]
    [InlineData("email", "Email", "", false)]
    [InlineData("email", "Email body", "Login", false)]
    [InlineData("email", "Email body", "Enter email address", false)]
    [InlineData("emailaddress", "Email body", "", false)]
    [InlineData("loginemail", "Email body", "", false)]
    [InlineData("secret", "Email body", "API key", false)]
    public void WritingIntentOnlyResolvesAmbiguousMailIds(string id, string label, string help, bool allowed)
    {
        var info = new FieldMetadata(id, label, help);
        Assert.Equal(allowed, FieldSafetyPolicy.BeforeRead(info, true) == FieldSafetyDecision.Allowed);
        Assert.Equal(FieldSafetyDecision.Protected, FieldSafetyPolicy.BeforeRead(info, true, true));
        Assert.Equal(FieldSafetyDecision.Uncertain, FieldSafetyPolicy.BeforeRead(info, true, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnswerQueuedAfterFocusRoundTripCannotBecomeANewOffer(bool stream)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            StreamWhileGenerating = stream, PredictAheadWhileTyping = false, DebounceMs = 20
        };
        var gate = Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Type("hello");
        await Eventually(() => Engine.Parked == 1, "engine parked");
        await KeysHandled();
        var old = Focus.Current;
        using (HoldUiCallbacks())
        {
            Focus.Focus(null);
            Focus.Focus(old);
            gate.SetResult();
            await Eventually(() => PredictionFinished, "generation finished before dispatcher resumed");
        }
        await StaysHidden();
        Assert.False(Hook.Hit(Keys.Tab()));
        await HoldEnded();
        Assert.Empty(Focus.Insertions);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public async Task AQuietNewEditorGetsOnlyItsOwnFreshCompletion()
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = false, PredictAheadWhileTyping = false };
        Focus.Focus(Fields.Text("hello") with { FieldId = "previous" });
        await KeysHandled();
        Focus.Replace(Fields.Text("second") with { FieldId = "other" });
        Type(" ");
        await Settled();
        Assert.Contains(Engine.Requests, r => r.Prefix == "second ");
        Assert.DoesNotContain(Engine.Requests, r => r.Prefix.StartsWith("hello", StringComparison.Ordinal));
        Assert.NotEmpty(Overlay.Text);
    }

    [Theory]
    [InlineData("label")]
    [InlineData("id")]
    [InlineData("class")]
    public async Task OrdinaryPurposeChangeCannotRestoreOldAnswer(string part)
    {
        Engine.Completion = r => r.Prefix == "hello" ? " world again" : "";
        Type("hello");
        await Shown(" world again");
        Hook.Press(Keys.Special(KeyKind.Arrow, 0x25));
        await Shown("");
        var old = Focus.Current!;
        Focus.Replace(part switch
        {
            "label" => old with { Label = "Memo" },
            "id" => old with { AutomationId = "draft" },
            _ => old with { ClassName = "Paper" }
        });
        Type(" ");
        await StaysHidden();
        Assert.Contains(Engine.Requests, r => r.Prefix == "hello ");
    }

    [Fact]
    public void CacheKeysIncludePurposeButIgnoreUnsavedMarker()
    {
        var a = Fields.Text("hello") with { WindowTitle = "Orchard", HelpText = "draft" };
        Assert.Equal(ScreenContextSource.IdentityOf(a), ScreenContextSource.IdentityOf(a with { WindowTitle = "*Orchard" }));
        Assert.NotEqual(ScreenContextSource.IdentityOf(a), ScreenContextSource.IdentityOf(a with { HelpText = "Reply" }));
        Assert.NotEqual(ScreenContextSource.IdentityOf(a), ScreenContextSource.IdentityOf(a with { Label = "Memo" }));
        Assert.False(FieldSafetyPolicy.SameTarget(a, a with { WindowTitle = "Garden" }));
        Assert.True(FieldSafetyPolicy.SameTarget(a, a with { WindowTitle = "*Orchard" }));
        Assert.False(FieldSafetyPolicy.SameTarget(a, a with { VisitId = a.VisitId + 1 }));
        Assert.NotEqual(ScreenContextSource.IdentityOf(a), ScreenContextSource.IdentityOf(a with { VisitId = a.VisitId + 1 }));
        Assert.NotEqual(ScreenContextSource.IdentityOf(a with { Label = "a:b", HelpText = "c" }),
            ScreenContextSource.IdentityOf(a with { Label = "a", HelpText = "b:c" }));
    }

    private sealed class Clock : TimeProvider
    {
        internal int Seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    [Theory]
    [InlineData("expiry")]
    [InlineData("title")]
    [InlineData("unrelated")]
    public void MemoizedClipboardStillRequiresFreshRelevantCopy(string change)
    {
        var reader = new FakeClipboard("initial");
        var clock = new Clock();
        var source = new ClipboardContextSource(reader, clock);
        var a = Fields.Text("summer nectarine meeting") with { WindowTitle = "A" };
        Assert.Null(source.For(a));
        reader.Copy("nectarine harvest");
        Assert.NotNull(source.For(a));
        int reads = reader.Reads;
        clock.Seconds = 299;
        Assert.NotNull(source.For(a));
        Assert.Equal(reads, reader.Reads);
        if (change == "expiry") clock.Seconds++;
        var b = change == "expiry" ? a : Fields.Text("winter sports") with { WindowTitle = change == "title" ? "B" : "A" };
        Assert.Null(source.For(b));
    }
}
