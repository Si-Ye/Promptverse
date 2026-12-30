using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using Cotabby.Core.Focus;
using Cotabby.Win32.Focus;

namespace Cotabby.Inference.Tests;

public sealed class UiaEditableFieldTests
{
    [Fact]
    public void WpfRequiresAMeasuredSpaceAndTheWholeCurrentLine()
    {
        const string text = "The next stop is ";
        var last = new ScreenRect(1079, 779, 7, 28);
        var whole = new ScreenRect(910, 779, 176, 28);
        var editor = new ScreenRect(896, 768, 769, 51);
        bool Allowed(int offset, string line, ScreenRect field) =>
            UiaFocusTracker.AllowsMeasuredSpace(text, offset, line, whole, field);
        Assert.True(Allowed(text.Length, text, editor));
        Assert.False(Allowed(text.Length - 1, text, editor));
        Assert.False(Allowed(text.Length, text[1..], editor));
        Assert.False(Allowed(text.Length, text, default));
        Assert.False(Allowed(text.Length, text, editor with { X = 999 }));
        Assert.True(UiaFocusTracker.MeasuredFinalSpace(last, whole));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(last with { X = 1070 }, whole));
    }

    [Theory]
    [InlineData("Code", "native-edit-context", "ab ", 3, "ab ", true)]
    [InlineData("Code", "native-edit-context", "ab ", 2, "ab ", false)]
    [InlineData("Code", "native-edit-context", "ab ", 3, "b ", false)]
    [InlineData("Code", "native-edit-context", "   ", 3, "   ", false)]
    [InlineData("Code", "native-edit-context", "abc", 3, "abc", false)]
    [InlineData("Code", "other", "ab ", 3, "ab ", true)]
    [InlineData("Unknown", "native-edit-context", "ab ", 3, "ab ", true)]
    [InlineData("NewEditor", "", "ab ", 3, "ab ", true)]
    [InlineData("NewEditor", "", "אב ", 3, "אב ", false)]
    [InlineData("chrome", "", "ab ", 3, "ab ", true)]
    public void CheckEditorAndCompleteLineBeforeUsingAVisibleSpace(
        string process, string kind, string text, int offset, string line, bool expected)
    {
        var f = PaddedLine with { ProcessName = process, ClassName = kind, Text = text, CaretOffset = offset };
        Assert.Equal(expected, UiaFocusTracker.AllowsMeasuredSpace(f.Text, f.CaretOffset, line,
            new(236, 296, 40, 24), f.FieldRect));
    }

    [Fact]
    public void TrailingSpaceMustReachTheSameVisibleLineEnd()
    {
        var space = new ScreenRect(239, 180, 6, 22);
        var line = new ScreenRect(164, 180, 81, 22);
        Assert.True(UiaFocusTracker.MeasuredFinalSpace(space, line));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(space, default));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(default, line));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(line, line));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(space with { Y = 202 }, line));
        Assert.False(UiaFocusTracker.MeasuredFinalSpace(space with { X = 225 }, line));
    }

    // The first line of the Windows 11 document includes a 20 px top inset at
    // 125%. The two rectangles refer to the same insertion point.
    private static readonly FocusedField PaddedLine = new()
    {
        ProcessName = "Notepad", ClassName = "RichEditD2DPT", ProcessId = 1,
        NativeWindowHandle = 42, ForegroundWindowHandle = 17, KeyboardFocusHandle = 42,
        Text = "今天准备前往 ", CaretOffset = 7, IsSingleLine = false, IsSecure = false,
        CaretRect = new(369, 296, 1, 44), FieldRect = new(236, 296, 850, 420),
        CaretSource = CaretGeometrySource.UiaActiveCaret,
    };

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2)]
    public void NativeCaretExcludesOnlyTheMeasuredTopPadding(double scale)
    {
        var native = new ScreenRect(370, 296 + 16 * scale, 1, Math.Round(19.2 * scale));
        var f = PaddedLine with { CaretRect = new(369, 296, 1, native.Bottom - 296) };
        var actual = UiaFocusTracker.WithEditorCaret(f, native);
        Assert.Equal(CaretGeometrySource.Win32Editor, actual.CaretSource);
        Assert.Equal(native with { X = 369 }, actual.CaretRect);
        Assert.Same(actual, UiaFocusTracker.WithEditorCaret(actual, native));
    }

    [Fact]
    public void KeepUiaWhenTheTwoCaretsMayNotBeTheSame()
    {
        var f = PaddedLine;
        var valid = new ScreenRect(369, 316, 1, 24);
        foreach (var r in new[] { ScreenRect.Empty, valid with { X = 373 }, valid with { Y = 340 },
                     valid with { Width = 80 }, valid with { Y = 338, Height = 2 }, valid with { Height = 10 } })
            Assert.Same(f, UiaFocusTracker.WithEditorCaret(f, r));
        Assert.Equal(valid, UiaFocusTracker.WithEditorCaret(f with { ProcessName = "other" }, valid).CaretRect);
        foreach (var other in new[] { f with { NativeWindowHandle = 0 }, f with { KeyboardFocusHandle = 3 }, f with { ForegroundWindowHandle = 0 },
                     f with { IsSecure = true }, f with { HasSelection = true }, f with { IsOffscreen = true },
                     f with { CaretIsEstimated = true }, f with { CaretSource = CaretGeometrySource.UiaAdjacentText } })
            Assert.Same(other, UiaFocusTracker.WithEditorCaret(other, valid));
    }

    private sealed class TestDocument : StackPanel
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new DocumentPeer(this);
    }

    private sealed class DocumentPeer(TestDocument owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
        protected override string GetClassNameCore() => "SyntheticDocument";
    }

    // Chromium can expose an empty editor's name as document text. Narrowing a
    // clone to the caret also shortens its parent range, but not a new range.
    private sealed class HintEditor : FrameworkElement
    {
        public LineCase? Line { get; init; }
        public int ContentCalls;
        public T Observe<T>(T result)
        {
            Interlocked.Increment(ref ContentCalls);
            return result;
        }
        protected override AutomationPeer OnCreateAutomationPeer() => new HintPeer(this);
    }

    private sealed class HintPeer(HintEditor owner) : FrameworkElementAutomationPeer(owner), ITextProvider, IValueProvider
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Edit;
        protected override string GetClassNameCore() => "SyntheticHint";
        protected override bool HasKeyboardFocusCore() => true;
        protected override bool IsOffscreenCore() => false;
        public override object? GetPattern(PatternInterface pattern) =>
            pattern is PatternInterface.Text or PatternInterface.Value ? this : base.GetPattern(pattern);

        public string Value => owner.Observe(owner.Line?.Value ?? "");
        public bool IsReadOnly => owner.Line?.ReadOnly == true;
        public void SetValue(string value) => throw new NotSupportedException();
        public SupportedTextSelection SupportedTextSelection => SupportedTextSelection.Single;
        public ITextRangeProvider DocumentRange => owner.Observe(owner.Line is { } line
            ? new HintRange(line.Document ?? line.Head + line.Tail, head: line.Head) : new HintRange(GetName()));
        public ITextRangeProvider[] GetSelection() =>
            owner.Observe<ITextRangeProvider[]>([new HintRange(owner.Line?.Selection ?? "")]);
        public ITextRangeProvider[] GetVisibleRanges() => [DocumentRange];
        public ITextRangeProvider RangeFromChild(IRawElementProviderSimple child) => throw new NotSupportedException();
        public ITextRangeProvider RangeFromPoint(Point screenLocation) => throw new NotSupportedException();
    }

    private sealed class HintRange(string text, HintRange? parent = null, string head = "") : ITextRangeProvider
    {
        private string _text = text;
        public ITextRangeProvider Clone() => new HintRange(_text, this, head);
        public string GetText(int maxLength) => maxLength < 0 ? _text : _text[..Math.Min(_text.Length, maxLength)];
        public void MoveEndpointByRange(TextPatternRangeEndpoint endpoint, ITextRangeProvider target, TextPatternRangeEndpoint other)
        {
            if (endpoint != TextPatternRangeEndpoint.End || other != TextPatternRangeEndpoint.Start)
                throw new NotSupportedException();
            _text = head;
            if (parent is not null) parent._text = parent.GetText(1);
        }

        public object GetAttributeValue(int id) => false;
        public double[] GetBoundingRectangles() => [];
        public IRawElementProviderSimple[] GetChildren() => [];
        public IRawElementProviderSimple GetEnclosingElement() => throw new NotSupportedException();
        public bool Compare(ITextRangeProvider range) => ReferenceEquals(this, range);
        public int CompareEndpoints(TextPatternRangeEndpoint endpoint, ITextRangeProvider range, TextPatternRangeEndpoint other) => throw new NotSupportedException();
        public void ExpandToEnclosingUnit(TextUnit unit) => throw new NotSupportedException();
        public ITextRangeProvider FindAttribute(int id, object value, bool backward) => throw new NotSupportedException();
        public ITextRangeProvider FindText(string value, bool backward, bool ignoreCase) => throw new NotSupportedException();
        public int Move(TextUnit unit, int count) => throw new NotSupportedException();
        public int MoveEndpointByUnit(TextPatternRangeEndpoint endpoint, TextUnit unit, int count) => throw new NotSupportedException();
        public void Select() => throw new NotSupportedException();
        public void AddToSelection() => throw new NotSupportedException();
        public void RemoveFromSelection() => throw new NotSupportedException();
        public void ScrollIntoView(bool alignToTop) => throw new NotSupportedException();
    }

    private static readonly string[] HintNames = ["wide", "narrow", "multi", "rich"];

    private sealed record LineCase(string Id, string Head, string Tail, string Value, bool Extra = false,
        string? Document = null, string Selection = "", bool ReadOnly = false);

    private static readonly LineCase[] LineCases =
    [
        new("First", "第一行\n", "\n", "第一行\n", Extra: true),
        new("Blank", "\n", "\n", "\n", Extra: true),
        new("Two", "第一行\n\n", "\n", "第一行\n\n", Extra: true),
        new("Mixed", "💡 A\n示例\n", "\n", "💡 A\n示例\n", Extra: true),
        new("Real", "第一行\n", "\n", "第一行\n\n"),
        new("Different", "第一行\n", "\n", "第二行\n"),
        new("Empty", "第一行\n", "\n", ""),
        new("After", "第一行\n", "\n尾文", "第一行\n"),
        new("NotEmptyLine", "第一行", "\n", "第一行"),
        new("Selection", "第一行\n", "\n", "第一行\n", Selection: "行"),
        new("ReadOnly", "第一行\n", "\n", "第一行\n", ReadOnly: true),
        new("DocumentChanged", "第一行\n", "\n", "第一行\n", Document: "第二行\n\n"),
        new("Longer", "第一行\n", "\n", "第一行\n", Document: "第一行\n\n字"),
    ];

    private static void CheckLineBreak(AutomationElement root, string documentKey, LineCase test)
    {
        string id = "Line-" + test.Id;
        var element = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        Assert.NotNull(element);
        var ids = element.GetRuntimeId();
        var field = new FocusedField
        {
            Capabilities = new(SelectionSource.AutomationRange, WebText: true),
            ProcessName = "chrome", ProcessId = Environment.ProcessId, FieldId = id,
            AutomationId = id, Label = "multi", BrowserDocumentKey = documentKey,
            Text = test.Head + test.Tail, CaretOffset = test.Head.Length,
            CaretRect = new(10, 30, 1, 20), FieldRect = new(0, 0, 200, 80),
            IsSecure = false, IsSingleLine = false,
        };
        var actual = UiaFocusTracker.WithoutExtraWebBreak(element, field, ids);
        if (!test.Extra)
        {
            Assert.Same(field, actual);
            return;
        }

        Assert.Equal(field with { Text = test.Head }, actual);
        Assert.Equal(test.Head, actual.PrecedingText);
        Assert.Empty(actual.TrailingText);
        Assert.Same(field, UiaFocusTracker.WithoutExtraWebBreak(element, field, [-1]));
        foreach (var other in new[]
        {
            field with { Capabilities = default }, field with { ProcessId = Environment.ProcessId + 1 },
            field with { IsSecure = true }, field with { HasSelection = true }, field with { IsOffscreen = true },
            field with { IsSingleLine = true }, field with { HostIsPredicting = true }, field with { Label = "other" },
            field with { BrowserDocumentKey = null }, field with { BrowserDocumentKey = "other" },
            field with { AutomationId = "other" }, field with { FieldId = "" },
            field with { CaretOffset = field.CaretOffset - 1 }, field with { CaretOffset = field.Text.Length },
        })
            Assert.Same(other, UiaFocusTracker.WithoutExtraWebBreak(element, other, ids));
    }

    private static void CheckSharedRange(AutomationElement root, string name)
    {
        var element = root.FindFirst(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, "SharedRange-" + name));
        Assert.NotNull(element);
        var pattern = (TextPattern)element.GetCurrentPattern(TextPattern.Pattern);
        var original = pattern.DocumentRange;
        int limit = name.Length + 1;
        Assert.Equal(name, original.GetText(limit));
        var head = original.Clone();
        head.MoveEndpointByRange(TextPatternRangeEndpoint.End, Assert.Single(pattern.GetSelection()), TextPatternRangeEndpoint.Start);
        Assert.Equal("", head.GetText(1));
        Assert.Equal(name[..1], original.GetText(100));
        Assert.Equal(name, pattern.DocumentRange.GetText(limit));

        var read = typeof(UiaFocusTracker).GetMethod("ReadWebHintDocument", BindingFlags.Static | BindingFlags.NonPublic)!;
        var confirm = typeof(UiaFocusTracker).GetMethod("ConfirmsValue", BindingFlags.Static | BindingFlags.NonPublic)!;
        var field = new FocusedField
        {
            ProcessId = Environment.ProcessId, ProcessName = "chrome", FieldId = "box",
            AutomationId = "SharedRange-" + name,
            Capabilities = new(SelectionSource.AutomationRange, WebText: true),
            Text = name[..1], Label = name, CaretOffset = 0, IsSingleLine = true, IsSecure = false,
            CaretRect = new(10, 10, 1, 20), FieldRect = new(0, 0, 200, 32),
        };
        var runtimeId = element.GetRuntimeId();
        Assert.Null(read.Invoke(null, [element, field with { AutomationId = "replaced" }, runtimeId, limit]));
        var verified = FieldReads.WithoutEmptyWebHint(field,
            () => (bool)confirm.Invoke(null, [element, false, ""])!,
            requested =>
            {
                Assert.Equal(limit, requested);
                var text = (string?)read.Invoke(null, [element, field, runtimeId, requested]);
                Assert.Equal(name, text);
                return text;
            });
        Assert.Empty(verified.Text);
        Assert.Null(read.Invoke(null, [element, field, new[] { -1 }, limit]));
    }

    [Fact]
    public async Task CurrentAndCachedPatternsExcludeReadOnlyTextAndRichTextWithoutBlockingWritableControls()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string stage = "starting provider";
        var thread = new Thread(() =>
        {
            try
            {
                var panel = new StackPanel();
                foreach (bool readOnly in new[] { false, true })
                {
                    Add("Text" + readOnly, new TextBox { Text = "Synthetic QA field", IsReadOnly = readOnly });
                    Add("Rich" + readOnly, new RichTextBox(new FlowDocument(new Paragraph(new Run("Synthetic QA field")))) { IsReadOnly = readOnly });
                }
                void Add(string id, TextBoxBase control) { AutomationProperties.SetAutomationId(control, id); panel.Children.Add(control); }
                foreach (bool empty in new[] { true, false })
                {
                    var editor = new TextBox { Text = empty ? "" : "wide" };
                    AutomationProperties.SetName(editor, "wide");
                    Add("Hint" + empty, editor);
                }
                foreach (string name in HintNames)
                {
                    var hint = new HintEditor { Height = 8 };
                    AutomationProperties.SetAutomationId(hint, "SharedRange-" + name);
                    AutomationProperties.SetName(hint, name);
                    panel.Children.Add(hint);
                }
                var guarded = new HintEditor { Height = 8 };
                AutomationProperties.SetAutomationId(guarded, "GuardedFixture");
                panel.Children.Add(guarded);
                var document = new TestDocument();
                AutomationProperties.SetName(document, "Draft Alpha");
                var box = new TextBox();
                AutomationProperties.SetAutomationId(box, "DocumentEditor");
                document.Children.Add(box);
                foreach (var test in LineCases)
                {
                    var line = new HintEditor { Line = test };
                    AutomationProperties.SetAutomationId(line, "Line-" + test.Id);
                    AutomationProperties.SetName(line, "multi");
                    document.Children.Add(line);
                }
                panel.Children.Add(document);
                var password = new PasswordBox();
                AutomationProperties.SetAutomationId(password, "Password");
                panel.Children.Add(password);
                // A Window.Show can be suppressed after another test shuts down Application.Current.
                // Own a hidden HWND directly, so this provider has an independent dispatcher lifetime.
                using var source = new HwndSource(new HwndSourceParameters("Synthetic UIA test controls")
                {
                    Width = 360, Height = 260, PositionX = -10000, PositionY = -10000,
                    WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000000,
                });
                var body = new UserControl { Content = panel };
                source.RootVisual = body;
                body.Measure(new Size(360, 260));
                body.Arrange(new Rect(0, 0, 360, 260));
                body.UpdateLayout();
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(() =>
                {
                    var handle = source.Handle;
                    // A dedicated MTA client queries this provider while its STA pumps messages.
                    // Cleanup explicitly targets that dispatcher, independent of client context.
                    new Thread(() =>
                    {
                        try
                        {
                            stage = "opening synthetic UIA root";
                            // Query only this synthetic window, never the real focused field.
                            var root = AutomationElement.FromHandle(handle);
                            var decide = typeof(UiaFocusTracker).GetMethod("IsEditableField", BindingFlags.Static | BindingFlags.NonPublic)!;
                            var makeCache = typeof(UiaFocusTracker).GetMethod("BuildFocusCache", BindingFlags.Static | BindingFlags.NonPublic)!;
                            foreach (var (id, expected) in new[] { ("TextFalse", true), ("TextTrue", false), ("RichFalse", true), ("RichTrue", false) })
                            {
                                stage = "querying " + id;
                                var element = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                                Assert.NotNull(element);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [element, element.Current, false])!);
                                var cached = element.GetUpdatedCache((CacheRequest)makeCache.Invoke(null, null)!);
                                Assert.Equal(element.Current.IsOffscreen, cached.Cached.IsOffscreen);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [cached, cached.Cached, true])!);
                            }
                            stage = "checking protection before any range or value read";
                            foreach (var (name, help) in new[]
                            {
                                ("API", "Key"), ("", "请输入发到手机上的六位代码完成身份核验"),
                                ("Enter the 6-digit code to verify this device", ""), ("Sign in", "Email")
                            })
                            {
                                dispatcher.Invoke(() =>
                                {
                                    AutomationProperties.SetName(guarded, name);
                                    AutomationProperties.SetHelpText(guarded, help);
                                });
                                var editor = root.FindFirst(TreeScope.Descendants,
                                    new PropertyCondition(AutomationElement.AutomationIdProperty, "GuardedFixture"));
                                Assert.NotNull(editor);
                                int before = Volatile.Read(ref guarded.ContentCalls);
                                Assert.False((bool)decide.Invoke(null, [editor, editor.Current, false])!);
                                var update = editor.GetUpdatedCache((CacheRequest)makeCache.Invoke(null, null)!);
                                Assert.False((bool)decide.Invoke(null, [update, update.Cached, true])!);
                                Assert.Equal(before, Volatile.Read(ref guarded.ContentCalls));
                            }
                            // The counter must actually observe a provider read on a writable control.
                            dispatcher.Invoke(() =>
                            {
                                AutomationProperties.SetName(guarded, "Draft");
                                AutomationProperties.SetHelpText(guarded, "");
                            });
                            var plain = root.FindFirst(TreeScope.Descendants,
                                new PropertyCondition(AutomationElement.AutomationIdProperty, "GuardedFixture"));
                            Assert.NotNull(plain);
                            int start = Volatile.Read(ref guarded.ContentCalls);
                            Assert.True((bool)decide.Invoke(null, [plain, plain.Current, false])!);
                            Assert.True(Volatile.Read(ref guarded.ContentCalls) > start);
                            var confirm = typeof(UiaFocusTracker).GetMethod("ConfirmsValue",
                                BindingFlags.Static | BindingFlags.NonPublic)!;
                            foreach (bool empty in new[] { true, false })
                            {
                                stage = "checking synthetic hint versus literal text";
                                var element = root.FindFirst(TreeScope.Descendants,
                                    new PropertyCondition(AutomationElement.AutomationIdProperty, "Hint" + empty));
                                Assert.NotNull(element);
                                Assert.Equal("wide", element.Current.Name);
                                Assert.Equal(empty, (bool)confirm.Invoke(null, [element, false, ""])!);
                                var cached = element.GetUpdatedCache((CacheRequest)makeCache.Invoke(null, null)!);
                                Assert.Equal(empty, (bool)confirm.Invoke(null, [cached, true, ""])!);
                                Assert.Equal(!empty, (bool)confirm.Invoke(null, [cached, true, "wide"])!);
                            }
                            stage = "reading the full hint after the cloned range moved";
                            foreach (string name in HintNames) CheckSharedRange(root, name);
                            stage = "checking a changing document on the same hidden provider";
                            var readDocument = typeof(UiaFocusTracker).GetMethod("TryReadBrowserDocument",
                                BindingFlags.Static | BindingFlags.NonPublic)!;
                            string? ReadKey(string id)
                            {
                                var element = root.FindFirst(TreeScope.Descendants,
                                    new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                                Assert.NotNull(element);
                                object?[] args = [element, Environment.ProcessId, null];
                                Assert.True((bool)readDocument.Invoke(null, args)!);
                                return (string?)args[2];
                            }
                            var original = Assert.IsType<string>(ReadKey("DocumentEditor"));
                            Assert.DoesNotContain("Alpha", original);
                            foreach (var test in LineCases)
                            {
                                stage = "checking multiline input " + test.Id;
                                CheckLineBreak(root, original, test);
                            }
                            dispatcher.Invoke(() => AutomationProperties.SetName(document, "(3) Draft Alpha"));
                            Assert.Equal(original, ReadKey("DocumentEditor"));
                            dispatcher.Invoke(() => AutomationProperties.SetName(document, "Draft Beta"));
                            Assert.NotEqual(original, Assert.IsType<string>(ReadKey("DocumentEditor")));
                            Assert.Null(ReadKey("TextFalse"));
                            var secure = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Password"));
                            Assert.True(secure.Current.IsPassword);
                            done.TrySetResult();
                        }
                        catch (Exception ex) { done.TrySetException(ex); }
                        finally
                        {
                            stage = "closing synthetic provider";
                            dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                        }
                    }) { IsBackground = true, Name = "Synthetic UIA MTA client" }.Start();
                }, DispatcherPriority.Loaded);
                Dispatcher.Run();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await Task.WhenAll(done.Task, exited.Task).WaitAsync(TimeSpan.FromSeconds(45)); }
        catch (TimeoutException) { throw new TimeoutException($"Synthetic UIA timed out while {stage}; query={done.Task.Status}, providerExited={exited.Task.Status}."); }
    }
}
