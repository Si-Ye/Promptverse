using Cotabby.Core.Support;

namespace Cotabby.Core.Tests;

public class SuggestionLengthPolicyTests
{
    [Fact]
    public void ChineseLengthPresetsBoundTextWithoutSpaces()
    {
        const string text = "今天完成检查然后继续整理明天的材料";
        Assert.Equal("今天完成", SuggestionLengthPolicy.Trimmed(text, 2, 4));
        Assert.Equal("今天完成检查然后", SuggestionLengthPolicy.Trimmed(text, 4, 8));
    }

    [Theory]
    [InlineData("中𠀀\uFE00文继续", 2, "中𠀀\uFE00")]
    [InlineData("中👨‍👩‍👧‍👦文继续", 2, "中👨‍👩‍👧‍👦")]
    [InlineData("中文 Atlas v1.0 继续整理", 4, "中文 Atlas v1.0")]
    [InlineData("今天完成，明天继续整理", 5, "今天完成，")]
    [InlineData("，我打算去公园", 4, "，我打算去")]
    [InlineData("今天（下午）继续", 2, "今天")]
    [InlineData("（𠀀\uFE00）cafe\u0301今天继续", 3, "（𠀀\uFE00）cafe\u0301今")]
    [InlineData("明天\nAtlas v1.0继续整理", 5, "明天\nAtlas v1.0继")]
    [InlineData("今天完成。\n明天见", 4, "今天完成。")]
    public void MixedLengthLimitsKeepUnicodeTextElementsAndClauseBoundaries(string text, int maximum, string expected) =>
        Assert.Equal(expected, SuggestionLengthPolicy.Trimmed(text, 2, maximum));

    [Fact]
    public void TextWithinTheWindowIsUntouched()
    {
        Assert.Equal(" for your help.", SuggestionLengthPolicy.Trimmed(" for your help.", minimum: 4, maximum: 7));
        Assert.Equal(
            " one two three four five six seven",
            SuggestionLengthPolicy.Trimmed(" one two three four five six seven", minimum: 4, maximum: 7));
    }

    [Fact]
    public void TextPastTheMaximumIsCutAtAWordBoundary()
    {
        Assert.Equal(
            " I've been thinking about this for a",
            SuggestionLengthPolicy.Trimmed(" I've been thinking about this for a while now", minimum: 4, maximum: 7));
    }

    [Fact]
    public void AClauseBoundaryInsideTheWindowIsPreferred()
    {
        Assert.Equal(
            " and I will send it later today,",
            SuggestionLengthPolicy.Trimmed(
                " and I will send it later today, once the numbers are in", minimum: 4, maximum: 7));
    }

    [Fact]
    public void AClauseBoundaryBeforeTheMinimumIsIgnored()
    {
        Assert.Equal(
            " yes, and the rest of the report",
            SuggestionLengthPolicy.Trimmed(" yes, and the rest of the report is ready now", minimum: 4, maximum: 7));
    }

    [Fact]
    public void LeadingWhitespaceSurvives()
    {
        Assert.Equal(" a b c d", SuggestionLengthPolicy.Trimmed(" a b c d e f g h", minimum: 2, maximum: 4));
    }
}
