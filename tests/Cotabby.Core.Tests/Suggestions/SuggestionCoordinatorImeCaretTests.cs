using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorImeCaretTests : CoordinatorHarness
{
    private const int ChineseIme = 0x0804;
    private static readonly FocusedField Before = Fields.Text("今天", "Codex") with { ImeLanguageId = ChineseIme };
    private static readonly ScreenRect Moved = Before.CaretRect with { X = 52 };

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
