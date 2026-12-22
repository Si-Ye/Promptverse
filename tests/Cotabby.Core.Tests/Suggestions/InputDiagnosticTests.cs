using Cotabby.Core.Focus;
using Cotabby.Core.Suggestions;
using Cotabby.Core.Support;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class InputDiagnosticTests : CoordinatorHarness
{
    [Theory]
    [InlineData("TOTP code", false, false)]
    [InlineData("TOTP code", true, true)]
    [InlineData("HOTP code", false, true)]
    [InlineData("HOTP code", true, false)]
    [InlineData("MFA code", false, false)]
    [InlineData("MFA code", true, true)]
    [InlineData("OTPSMS", false, true)]
    [InlineData("Enter the code from your authenticator app", true, false)]
    public async Task UnmarkedFieldsAreRecheckedUsingBothNameAndHelp(string name, bool help, bool endpoint)
    {
        Coordinator.Settings = Coordinator.Settings with { UsesEndpoint = endpoint };
        var field = Fields.Text("", "chrome", singleLine: true) with
        {
            Label = help ? "" : name, HelpText = help ? name : "", AutomationId = "draft",
            IsSecure = false, FieldId = "code", IsTextFieldRole = false,
        };
        Focus.Focus(field);
        await KeysHandled();
        Coordinator.Diagnostics.Start();
        Type("000000");
        await StaysHidden();
        Assert.False(Coordinator.IsAvailableIn(field));
        Assert.Empty(Engine.Requests);
        Assert.DoesNotContain(Coordinator.Diagnostics.Snapshot(), p => p.Signal is InputSignal.Requested or InputSignal.Shown);
    }

    [Theory]
    [InlineData("api_secret", false)]
    [InlineData("private_key", false)]
    [InlineData("recovery_code", false)]
    [InlineData("authentication_code", false)]
    [InlineData("api_secret", true)]
    [InlineData("private_key", true)]
    [InlineData("recovery_code", true)]
    [InlineData("authentication_code", true)]
    [InlineData("smsOtpCode", true)]
    [InlineData("smsOTPCode", false)]
    [InlineData("accountTotpInput", true)]
    [InlineData("resetPwdInput", false)]
    [InlineData("paymentPinInput", true)]
    public async Task AnUnmarkedSnapshotStillCannotRequestForASecretId(string id, bool endpoint)
    {
        Coordinator.Settings = Coordinator.Settings with { UsesEndpoint = endpoint };
        var field = Fields.Text("", "chrome", singleLine: true) with
        {
            AutomationId = id, Label = "", HelpText = "", IsSecure = false, FieldId = "edit",
        };
        Focus.Focus(field);
        await KeysHandled();
        Type("sample ");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
        Assert.False(Coordinator.IsAvailableIn(field));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SuppressedContentAndEmptyAnswersHaveSeparateCounts(bool endpoint, bool copy)
    {
        Coordinator.Settings = Coordinator.Settings with { UsesEndpoint = endpoint };
        CompletionSuppressionReason? reason = null;
        Engine.Completion = request =>
        {
            var normalized = CompletionPipeline.Normalize(
                copy ? " rewrite the first two sections and compare results" : "", "", request);
            reason = normalized.Suppression;
            return normalized.Text;
        };
        Coordinator.Diagnostics.Start();
        Type("I went through the first two sections and ");
        await Settled();
        Assert.Equal(copy ? CompletionSuppressionReason.CopiesPrecedingText : CompletionSuppressionReason.EmptyGeneration, reason);
        var signals = Coordinator.Diagnostics.Snapshot();
        Assert.Contains((copy ? InputSignal.Filtered : InputSignal.EmptyResponse, 1), signals);
        Assert.DoesNotContain(signals, pair => pair.Signal == (copy ? InputSignal.EmptyResponse : InputSignal.Filtered));
        Assert.DoesNotContain(signals, pair => pair.Signal is InputSignal.Shown or InputSignal.Response);
    }

    [Fact]
    public void DisabledAndExpiredSessionsCollectNothingAndResetDiscardsOldCounts()
    {
        var time = new ManualClock();
        var session = new InputDiagnostics(time);
        session.Record(InputSignal.Editor);
        Assert.Empty(session.Snapshot());
        session.Start();
        Parallel.For(0, 1000, _ => session.Record(InputSignal.Caret));
        time.Advance(TimeSpan.FromSeconds(60));
        session.Record(InputSignal.Requested);
        Assert.False(session.Recording);
        Assert.Equal((InputSignal.Caret, 1000), Assert.Single(session.Snapshot()));
        session.Start();
        session.Record(InputSignal.ReadOnly);
        session.Stop();
        session.Record(InputSignal.Caret);
        Assert.Equal((InputSignal.ReadOnly, 1), Assert.Single(session.Snapshot()));
        session.Clear();
        Assert.Empty(session.Snapshot());
    }

    [Fact]
    public async Task SuggestionAndWriteAreTrackedWithoutRecordingTheText()
    {
        var diagnosis = Coordinator.Diagnostics;
        diagnosis.Start();
        Type("hello");
        await Shown(" world again");
        Assert.True(Hook.Hit(Keys.Tab()));
        await HoldEnded();
        var signals = diagnosis.Snapshot().Select(s => s.Signal).ToList();
        foreach (var expected in new[]{ InputSignal.TextReady, InputSignal.Requested, InputSignal.Response,
                     InputSignal.Shown, InputSignal.AcceptPressed, InputSignal.Written })
            Assert.Contains(expected, signals);
        Assert.DoesNotContain(InputSignal.Unconfirmed, signals);
    }

    [Fact]
    public async Task RefusedLayoutHasItsOwnFailureAndNeverLooksLikeASuccess()
    {
        Coordinator.Diagnostics.Start();
        Overlay.RefusePresentation = true;
        Type("hello");
        await StaysHidden();
        var signals = Coordinator.Diagnostics.Snapshot();
        Assert.Contains(signals, s => s.Signal == InputSignal.NoLayout);
        Assert.DoesNotContain(signals, s => s.Signal is InputSignal.Shown or InputSignal.Written);
    }
}
