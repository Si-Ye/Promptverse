using Cotabby.Core.Input;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorVisiblePrefixTests : CoordinatorHarness
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task PartialAndAllAcceptanceCannotInsertPastTheDrawnUnicodePrefix(bool all, bool phrase)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            AddSpaceAfterAccept = false,
            Granularity = phrase ? AcceptanceGranularity.Phrase : AcceptanceGranularity.Word,
        };
        // Two text elements fit; the supplementary Han plus variation selector remains intact.
        Overlay.SingleRowWidth = 20;
        Engine.Completion = _ => "中𠀀\uFE00文继续整理";
        Type("记录：");
        await Shown("中𠀀\uFE00文继续整理");
        Assert.Equal(4, Overlay.VisiblePrefixLength);
        Assert.True(Hook.Press(all ? Backtick : Keys.Tab()));
        await Eventually(() => Focus.Insertions.Count > 0, "the visible prefix is inserted");
        Assert.Equal("中𠀀\uFE00", Assert.Single(Focus.Insertions));
    }
}
