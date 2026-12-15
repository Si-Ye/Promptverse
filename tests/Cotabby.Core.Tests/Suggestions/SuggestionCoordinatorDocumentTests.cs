using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorDocumentTests : CoordinatorHarness
{
    // The native window title, process, field id and caret are deliberately unchanged.
    private const string Page = "Synthetic Test Page";
    private static readonly FocusedField Editor = Fields.Text("", "chrome") with
    {
        WindowTitle = "Editor - Browser", FieldId = "box",
        BrowserDocumentKey = ScreenContextSource.BrowserDocumentKey("42.2.1", Page),
    };

    private static FocusedField Changed(FocusedField same, string reason) => same with
    {
        BrowserDocumentKey = reason switch
        {
            "missing" => null,
            "replaced" => ScreenContextSource.BrowserDocumentKey("42.2.2", Page),
            _ => ScreenContextSource.BrowserDocumentKey("42.2.1", Page + " Beta"),
        },
    };

    [Theory]
    [InlineData("title", false, false)]
    [InlineData("title", true, true)]
    [InlineData("replaced", false, false)]
    [InlineData("missing", false, false)]
    [InlineData("title", false, true)]
    [InlineData("missing", true, true)]
    public async Task AChangedDocumentReturnsThePressBeforeSubsequentTyping(string reason, bool stream, bool late)
    {
        Coordinator.Settings = Coordinator.Settings with { StreamWhileGenerating = stream };
        if (stream) Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Engine.Completion = _ => " world again.";
        Focus.Focus(Editor);
        Type("hello");
        await Shown(" world again.");
        Engine.Completion = _ => "";
        void Switch() => Focus.Replace(Changed(Focus.Current!, reason));
        if (late) Focus.BeforeEdit = Switch;
        else Switch();
        Assert.True(Hook.Hit(stream ? Backtick : Keys.Tab()));
        Hook.Hit(Keys.Char('x'));
        await HoldEnded();
        await KeysHandled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal(stream ? "hello\u0060x" : "hello\tx", Focus.Current!.Text);
        Assert.DoesNotContain(Log.Entries, e => e.Message.Contains(Page));
        Assert.DoesNotContain(Engine.Requests, request => request.SurfaceLines.Any(s => s.Contains(Page)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("(5) Synthetic Test Page")]
    [InlineData("● Synthetic Test Page")]
    public async Task AnAbsentDocumentOrCosmeticChangeStillAccepts(string? title)
    {
        Focus.Focus(title is null ? Editor with { BrowserDocumentKey = null } : Editor);
        Type("hello");
        await Shown(" world again");
        if (title is not null)
            Focus.Replace(Focus.Current! with { BrowserDocumentKey = ScreenContextSource.BrowserDocumentKey("42.2.1", title) });
        Assert.True(Hook.Hit(Keys.Tab()));
        await HoldEnded();
        Assert.Equal("hello world", Focus.Current!.Text);
    }

    [Fact]
    public async Task SilentDocumentChangeRejectsTheOldRequestAndAllowsNewTyping()
    {
        Focus.Focus(Editor);
        Engine.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Type("hello");
        await Eventually(() => Engine.Parked > 0, "the original document is generating");
        Focus.Replace(Changed(Focus.Current!, "title"));
        Engine.Hold.SetResult();
        await StaysHidden();
        Engine.Completion = _ => " new page";
        Type("x");
        await Shown(" new page");
    }

    [Fact]
    public void ANewPageCannotReuseThePreviousScreenOrAnchors()
    {
        Assert.NotEqual(ScreenContextSource.IdentityOf(Editor), ScreenContextSource.IdentityOf(Changed(Editor, "title")));
        Assert.NotEqual(ScreenContextSource.IdentityOf(Editor), ScreenContextSource.IdentityOf(Changed(Editor, "missing")));
    }
}
