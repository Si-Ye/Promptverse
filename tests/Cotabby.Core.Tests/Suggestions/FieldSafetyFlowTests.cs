using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Suggestions;

namespace Cotabby.Core.Tests.Suggestions;

public sealed class FieldSafetyFlowTests : CoordinatorHarness
{
    private sealed class ChangingClipboard : IClipboardReader
    {
        public Action? OnRead { get; set; }
        public uint SequenceNumber => 3;
        public int Reads { get; private set; }

        public string? ReadText()
        {
            Reads++;
            OnRead?.Invoke();
            return null;
        }
    }

    private readonly ChangingClipboard _reader;
    public FieldSafetyFlowTests() : this(new ChangingClipboard()) { }
    private FieldSafetyFlowTests(ChangingClipboard reader) : base(clipboard: reader) => _reader = reader;

    private static FocusedField Entry => Fields.Text("", "Synthetic", singleLine: true) with { FieldId = "input" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChangedWhileBuildingContextNeverReachesTheEngine(bool endpoint)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            UsesEndpoint = endpoint, ClipboardContext = true, StreamWhileGenerating = false, PredictAheadWhileTyping = false
        };
        Focus.Focus(Entry);
        await KeysHandled();
        _reader.OnRead = () => Focus.Replace(Focus.Current! with { Label = "API", HelpText = "Key" });
        Type("hello");
        await StaysHidden();
        Assert.True(_reader.Reads > 0);
        Assert.Empty(Engine.Requests);
        Assert.Empty(Focus.Insertions);
    }

    [Theory]
    [InlineData("Enter the 6-digit code to verify this device", "")]
    [InlineData("", "请输入发到手机上的六位代码完成身份核验")]
    [InlineData("API", "Key")]
    [InlineData("登录", "请输入账号")]
    public async Task UnmarkedUnsafeFieldsDoNotReachContextOrOutput(string label, string help)
    {
        Coordinator.Settings = Coordinator.Settings with { ClipboardContext = true, UsesEndpoint = true };
        Focus.Focus(Entry with { Label = label, HelpText = help });
        await KeysHandled();
        Type("hello");
        await StaysHidden();
        Assert.False(Coordinator.IsAvailableIn(Focus.Current!));
        Assert.Empty(Engine.Requests);
        Assert.Equal(0, _reader.Reads);
        Assert.Empty(Focus.Insertions);
        Assert.False(Hook.Hit(Keys.Tab()));
    }

    [Fact]
    public async Task RequestLosesItsEndpointPermissionWhenTheSameFieldChanges()
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            UsesEndpoint = true, PredictAheadWhileTyping = false, StreamWhileGenerating = false
        };
        Focus.Focus(Entry);
        await KeysHandled();
        Type("hello");
        await Shown(" world again");
        var request = Assert.Single(Engine.Requests);
        Assert.True(request.CanSendToEndpoint());
        Focus.Replace(Focus.Current! with { HelpText = "身份核验代码" });
        Assert.False(request.CanSendToEndpoint());
    }

    [Theory]
    [InlineData("title")]
    [InlineData("help")]
    [InlineData("document")]
    public async Task SilentNavigationIsAdoptedBeforeReadingContextForTheNewVisit(string change)
    {
        Coordinator.Settings = Coordinator.Settings with
        {
            ClipboardContext = true, UsesEndpoint = true, PredictAheadWhileTyping = false,
            StreamWhileGenerating = false, ScreenContext = false
        };
        var original = Entry with { WindowTitle = "Draft A", HelpText = "Notes", BrowserDocumentKey = "page1" };
        Focus.Focus(original);
        await KeysHandled();
        Focus.Replace(change switch
        {
            "title" => original with { WindowTitle = "Draft B" },
            "help" => original with { HelpText = "Description" },
            _ => original with { BrowserDocumentKey = "page2" }
        });

        // Hold the dispatcher between the host read and adoption of its new identity.
        // If a request reaches the clipboard too early, release the queued update
        // inside the reader to exercise the race without relying on scheduler speed.
        var paused = new TaskCompletionSource<(IDisposable Gate, long Posted)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        int first = 0;
        Focus.ReadSnapshot = field =>
        {
            if (Interlocked.Exchange(ref first, 1) == 0)
            {
                var gate = HoldUiCallbacks();
                paused.SetResult((gate, PostedCallbacks));
            }
            return field;
        };
        _reader.OnRead = () =>
        {
            paused.Task.GetAwaiter().GetResult().Gate.Dispose();
            if (!KeysHandled().Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
        };
        Type("h");
        var (gate, posted) = await paused.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (gate)
        {
            await Eventually(() => PostedCallbacks > posted, "the identity update was queued");
        }
        await Settled();
        Assert.Single(Engine.Requests);
        Assert.Equal(1, _reader.Reads);
        Assert.Empty(UiFailures);
    }

    [Fact]
    public void ClipboardReaderRejectsAnUnsafeSnapshotEvenWithoutTheCoordinator()
    {
        var source = new ClipboardContextSource(_reader, TimeProvider.System);
        Assert.Null(source.For(Entry with { Label = "API", HelpText = "Key" }));
        Assert.Null(source.For(Entry with { IsSecure = true }));
        Assert.Null(source.For(Entry with { ProcessId = 0 }));
        Assert.Equal(0, _reader.Reads);
    }
}
