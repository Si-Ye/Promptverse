using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;

namespace Cotabby.Core.Tests.Overlay;

public sealed class GhostRowLayoutTests
{
    [Theory]
    [InlineData("\n")]
    [InlineData("\r")]
    [InlineData("\r\n")]
    [InlineData("   \r\n")]
    [InlineData("\r\n\r\n")]
    [InlineData("   ")]
    public void FinalVisibleRowDoesNotConsumeTheNextRowsSeparator(string separator)
    {
        const string shown = "春风吹过山谷带来兰花清香";
        string text = shown + separator + "明天见";
        var layout = GhostRowLayout.Make(new(text, 32, 160, RowLimit: 2), s => s.Length * 16)!;
        Assert.Equal(shown, text[..layout.VisibleLength]);
        Assert.True(layout.IsTruncated);
    }

    [Fact]
    public void VisibleLengthTracksTheOriginalUnicodePrefixAcrossSoftAndHardWraps()
    {
        const string text = "中𠀀\uFE00文继续";
        var single = GhostRowLayout.Make(new(text, 20, null), s => System.Globalization.StringInfo.ParseCombiningCharacters(s).Length * 10)!;
        Assert.Equal(4, single.VisibleLength);
        Assert.Equal("中𠀀\uFE00", text[..single.VisibleLength]);
        var wrapped = GhostRowLayout.Make(new("甲\n乙丙", 10, 10, RowLimit: 2), Width)!;
        Assert.Equal(3, wrapped.VisibleLength);
        Assert.Equal(["甲", "乙"], wrapped.Rows);
        Assert.Equal(5, Make("first\nsecond", 100, null)!.VisibleLength);
    }

    private const string Long = " alpha bravo charlie delta echo foxtrot golf hotel";
    private const string LongChinese = "显示今天早上已经检查窗户和桌面，接下来要把桌角的资料分门别类，再确认明天要带的东西是否都放进包里，最后写下三件需要先处理的事情。";

    // Every character is 10 wide.
    private static double Width(string text) => text.Length * 10;

    private static GhostRowLayout.Result? Make(
        string text, double firstRow = 300, double? band = 300, double keycap = 0, bool rightToLeft = false) =>
        GhostRowLayout.Make(new GhostRowLayout.Input(text, firstRow, band, keycap, rightToLeft), Width);

    [Fact]
    public void TextThatFits_IsOneRow()
    {
        var layout = Make(" world")!;
        Assert.Equal([" world"], layout.Rows);
        Assert.False(layout.IsTruncated);
    }

    [Fact]
    public void LongText_WrapsAtWordsOntoTheBand()
    {
        var layout = Make(Long, firstRow: 100, band: 300)!;
        Assert.True(layout.Rows.Count >= 2);
        Assert.Equal(" alpha ", layout.Rows[0]);
        Assert.False(layout.Rows[1].StartsWith(' '));
        Assert.Equal(Long, string.Concat(layout.Rows));
        Assert.All(layout.Rows.Skip(1), row => Assert.True(Width(row.TrimEnd()) <= 300));
    }

    [Fact]
    public void WithOneRow_TheHeadThatFitsIsShown()
    {
        var layout = Make(Long, firstRow: 125, band: null)!;
        Assert.Equal([" alpha bravo"], layout.Rows);
        Assert.True(layout.IsTruncated);
    }

    [Theory]
    [InlineData("完成。", 300, "完成。", false)]
    [InlineData(LongChinese, 300, "显示今天早上已经检查窗户和桌面，接下来要把桌角的资料分门别", true)]
    [InlineData("今天，去散步", 20, "今", true)]
    [InlineData("看（这个）例子", 20, "看", true)]
    [InlineData("先看README再继续", 40, "先看", true)]
    [InlineData("𠀀\uFE00汉字", 30, "𠀀\uFE00", true)]
    public void ChineseInOneRow_ShowsOnlyWhatFitsAtALineBreak(
        string suggestion, double firstRow, string expected, bool truncated)
    {
        var layout = Assert.IsType<GhostRowLayout.Result>(Make(suggestion, firstRow, band: null));
        Assert.Equal([expected], layout.Rows);
        Assert.Equal(truncated, layout.IsTruncated);
    }

    [Fact]
    public void ChineseWrapsWithoutSpacesAndKeepsClosingPunctuationWithItsText()
    {
        var layout = Assert.IsType<GhostRowLayout.Result>(Make("今天，去散步。", firstRow: 20, band: 40));
        Assert.Equal(["今", "天，去散", "步。"], layout.Rows);
        Assert.False(layout.IsTruncated);
    }

    [Fact]
    public void WithOneRow_AWideFirstWordShowsTheGraphemesThatFit()
    {
        var layout = Assert.IsType<GhostRowLayout.Result>(Make(" extraordinary", firstRow: 20, band: null));
        Assert.Equal([" e"], layout.Rows);
        Assert.True(layout.IsTruncated);
    }

    [Theory]
    [InlineData(" extraordinary", 10)]
    [InlineData("👩‍💻继续", 40)]
    public void APartialGraphemeOrWhitespaceAloneIsNotASuggestion(string text, double budget) =>
        Assert.Null(Make(text, firstRow: budget, band: null));

    [Fact]
    public void TruncatedHead_DropsTheKeycapWhenItIsWhatCutsTheTextShort()
    {
        var layout = Make(Long, firstRow: 125, band: null, keycap: 30)!;
        Assert.Equal([" alpha bravo"], layout.Rows);
        Assert.False(layout.ShowsKeycap);
    }

    [Fact]
    public void NarrowField_DropsTheKeycapInsteadOfDeclining()
    {
        var layout = Make(" jumps", firstRow: 66, band: null, keycap: 30)!;
        Assert.Equal([" jumps"], layout.Rows);
        Assert.False(layout.IsTruncated);
        Assert.False(layout.ShowsKeycap);
    }

    [Fact]
    public void KeycapThatFits_IsKept() =>
        Assert.True(Make(" world", keycap: 30)!.ShowsKeycap);

    [Fact]
    public void FirstWordTooWideForTheCaretRow_WrapsLikeTheHost()
    {
        var layout = Make(" extraordinary", firstRow: 20, band: 300)!;
        Assert.Equal([" ", "extraordinary"], layout.Rows);
    }

    [Fact]
    public void ACaretRowNothingFitsOn_StaysEmpty()
    {
        var layout = Make("alpha bravo", firstRow: 5, band: 300)!;
        Assert.Equal(["", "alpha bravo"], layout.Rows);
    }

    [Fact]
    public void AWordWiderThanTheBand_UsesWholeGraphemesOnFollowingRows()
    {
        var layout = Assert.IsType<GhostRowLayout.Result>(Make(" extraordinary", firstRow: 20, band: 50));
        Assert.Equal([" ", "extra", "ordin", "ary"], layout.Rows);
        Assert.False(layout.IsTruncated);
    }

    [Fact]
    public void MoreThanSixRows_ShowsTheVisiblePrefix()
    {
        var layout = Assert.IsType<GhostRowLayout.Result>(Make(Long, firstRow: 70, band: 70));
        Assert.Equal(GhostRowLayout.MaximumRows, layout.Rows.Count);
        Assert.True(layout.IsTruncated);
        Assert.False(Make(" a b c d e f", firstRow: 20, band: 20)!.IsTruncated);
        Assert.True(Make(" a b c d e f g", firstRow: 20, band: 20)!.IsTruncated);
    }

    [Fact]
    public void WhenOnlyTwoRowsAreVisible_KeepsTheChinesePrefixAndDropsTheHint()
    {
        var input = new GhostRowLayout.Input("今天完成窗边检查。", 20, 30, KeycapWidth: 20, RowLimit: 2);
        var layout = Assert.IsType<GhostRowLayout.Result>(GhostRowLayout.Make(input, Width));
        Assert.Equal(["今天", "完成窗"], layout.Rows);
        Assert.True(layout.IsTruncated);
        Assert.False(layout.ShowsKeycap);
    }

    [Fact]
    public void HardNewlines_StartNewRowsWhenWrapping() =>
        Assert.Equal([" one", "two", "three"], Make(" one\ntwo\r\nthree")!.Rows);

    [Fact]
    public void HardNewline_WithOneRowShowsTheFirstLine()
    {
        var layout = Make(" one\ntwo", band: null)!;
        Assert.Equal([" one"], layout.Rows);
        Assert.True(layout.IsTruncated);
    }

    [Fact]
    public void HardNewlineAtTheCaret_WithOneRowDeclines() =>
        Assert.Null(Make("\ntwo", band: null));

    [Fact]
    public void RightToLeft_IsOneRowAndDeclinesALineBreak()
    {
        Assert.Equal(["שלום עולם"], Make("שלום עולם", firstRow: 10, rightToLeft: true)!.Rows);
        Assert.Null(Make("שלום\nעולם", rightToLeft: true));
    }

    [Fact]
    public void EmptyText_HasNoLayout() => Assert.Null(Make(""));
}

public sealed class GhostCardPlacementTests
{
    private static readonly ScreenRect Caret = new(200, 100, 2, 20);
    private static readonly ScreenRect Field = new(100, 50, 400, 300);

    [Fact]
    public void CardTextStartsAtTheCaret() =>
        Assert.Equal(189, GhostCardPlacement.Left(Caret, Field, 150, 11, rightToLeft: false));

    [Fact]
    public void RightToLeftCardTextEndsAtTheCaret() =>
        Assert.Equal(61, GhostCardPlacement.Left(Caret, Field, 150, 11, rightToLeft: true));

    [Fact]
    public void ACaretWithNoHeight_CentersTheCardUnderTheField()
    {
        var flat = Caret with { Height = 0 };
        Assert.Equal(225, GhostCardPlacement.Left(flat, Field, 150, 11, rightToLeft: false));
        Assert.Equal(354, GhostCardPlacement.Top(flat, Field, 4));
    }

    [Fact]
    public void CardSitsUnderTheCaretsLine() =>
        Assert.Equal(124, GhostCardPlacement.Top(Caret, Field, 4));

    [Theory]
    [InlineData(" world", " world")]
    [InlineData(" one\ntwo  three ", " one\ntwo  three")]
    [InlineData("a\r\n  b\r\n  ", "a\r\n  b")]
    [InlineData("   ", "")]
    public void CardText_IsAnExactPrefixWithVisibleBreaksAndSpacing(string suggestion, string expected) =>
        Assert.Equal(expected, GhostCardPlacement.CardText(suggestion));
}
