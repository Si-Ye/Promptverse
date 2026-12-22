using System.Reflection;
using Cotabby.Core.Focus;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class SuggestionCoordinatorSafetyTests : CoordinatorHarness
{
    private static FocusedField Draft => Fields.Text("", "Unlisted", singleLine: true) with
    {
        Label = "Draft", AutomationId = "entry", FieldId = "one", WindowTitle = "Sample",
        ForegroundWindowHandle = 70, NativeWindowHandle = 72, KeyboardFocusHandle = 72,
        Capabilities = new(SelectionSource.AutomationRange),
    };

    [Theory]
    [InlineData("same", true)]
    [InlineData("move", true)]
    [InlineData("cosmetic", true)]
    [InlineData("loss", false)]
    [InlineData("window", false)]
    [InlineData("element", false)]
    [InlineData("document", false)]
    [InlineData("renamed", false)]
    [InlineData("protected", false)]
    [InlineData("host", false)]
    [InlineData("unknown-process", false)]
    [InlineData("offscreen", false)]
    [InlineData("lost-returned-before-ui", false)]
    public async Task QueuedKeyRequiresUninterruptedFocus(string change, bool allowed)
    {
        Coordinator.Settings = Coordinator.Settings with { PredictAheadWhileTyping=false, StreamWhileGenerating=false };
        Focus.Focus(Draft);
        await KeysHandled();
        Coordinator.Diagnostics.Start();
        Type("hello");
        await Shown(" world again");
        var original = Focus.Current!;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chain = typeof(SuggestionCoordinator).GetField("_insertChain", BindingFlags.Instance | BindingFlags.NonPublic)!;
        chain.SetValue(Coordinator, gate.Task);
        try
        {
            Assert.True(Hook.Hit(Backtick));
            await KeysHandled();
            Assert.NotSame(gate.Task, chain.GetValue(Coordinator));
            Assert.Empty(Focus.Insertions);
            var intermediate = change switch
            {
                "loss" or "lost-returned-before-ui" => null,
                "window" => original with { ForegroundWindowHandle = 99 },
                "element" => original with { FieldId = "two" },
                "document" => original with { BrowserDocumentKey = "another" },
                "renamed" => original with { AutomationId = "entry2", Label = "Another" },
                "protected" => original with { IsSecure = true },
                "host" => original with { HostIsPredicting = true },
                "offscreen" => original with { IsOffscreen = true },
                "unknown-process" => original with { ProcessId = 0 },
                "move" => original with { FieldRect = original.FieldRect with { X = original.FieldRect.X+1 } },
                "cosmetic" => original with { WindowTitle = "*Sample" },
                _ => original,
            };
            if (change == "lost-returned-before-ui")
            {
                using (HoldUiCallbacks())
                {
                    Focus.Focus(intermediate);
                    Focus.Focus(original);
                    gate.TrySetResult();
                    await Eventually(() => !Hook.IsHolding, "the background edit completed before UI callbacks");
                }
            }
            else
            {
                Focus.Focus(intermediate);
                await KeysHandled();
                Focus.Focus(original);
                await KeysHandled();
            }
        }
        finally { gate.TrySetResult(); }
        await HoldEnded();
        await Settled();
        Assert.Equal(allowed ? 1 : 0, Focus.Insertions.Count);
        Assert.Equal(!allowed, Coordinator.Diagnostics.Snapshot().Any(x => x.Signal == InputSignal.KeyReturned));
        Assert.Equal(allowed ? "hello world again" : "hello"+(char)96, Focus.Current!.Text);
        Assert.Empty(UiFailures);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task MissingProcessNeverReachesTheModel(int pid)
    {
        var unknown = Draft with { ProcessId = pid, ProcessName = "" };
        Focus.Focus(unknown);
        await KeysHandled();
        Type("sample ");
        await StaysHidden();
        Assert.False(Coordinator.IsAvailableIn(unknown));
        Assert.Empty(Engine.Requests);
    }

    [Fact]
    public async Task ReturningInsideTheInsertionCallbackInvalidatesTheLastCheck()
    {
        Focus.Focus(Draft);
        await KeysHandled();
        Coordinator.Diagnostics.Start();
        Type("hello");
        await Shown(" world again");
        var original = Focus.Current!;
        Focus.BeforeEdit = () =>
        {
            Focus.Focus(null);
            Focus.Focus(original);
        };
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello"+(char)96, Focus.Current!.Text);
        Assert.Contains((InputSignal.KeyReturned, 1), Coordinator.Diagnostics.Snapshot());
    }

    [Fact]
    public async Task AnUnknownNameCannotBypassAUserExclusionList()
    {
        Coordinator.Settings = Coordinator.Settings with { BlockedApps = new HashSet<string> { "TestExcluded" } };
        Focus.Focus(Draft with { ProcessName = "" });
        await KeysHandled();
        Type("sample ");
        await StaysHidden();
        Assert.Empty(Engine.Requests);
    }

    [Theory]
    [InlineData("短信验证代码")]
    [InlineData("使用手机收到的六位数登录代码")]
    [InlineData("Enter the 6-digit code sent by SMS")]
    [InlineData("ＯＴＰ")]
    [InlineData("ＡＰＩ　Ｋｅｙ")]
    [InlineData("Refresh token")]
    [InlineData("Client secret")]
    [InlineData("API token")]
    public async Task SensitiveMetadataAlsoBlocksTheFinalWrite(string marker)
    {
        Focus.Focus(Draft);
        await KeysHandled();
        Type("hello");
        await Shown(" world again");
        Focus.BeforeEdit = () => Focus.Replace(Focus.Current! with { Label = marker });
        Assert.True(Hook.Hit(Backtick));
        await HoldEnded();
        await Settled();
        Assert.Empty(Focus.Insertions);
        Assert.Equal("hello"+(char)96, Focus.Current!.Text);
    }
}
