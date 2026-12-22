using System.Runtime.InteropServices;
using Cotabby.Core.Focus;
using Cotabby.Core.Insertion;
using Cotabby.Win32.Insertion;
using Cotabby.Win32.Interop;

namespace Cotabby.Inference.Tests;

public sealed class NotepadEditTests
{
    private const string Insertion = "，路旁梧桐树叶开始摇晃了。今天晚些时候再见";
    private static readonly FocusedField Target = new()
    {
        Text = "春风尾文", CaretOffset = 2, FieldId = "42.12", ProcessId = 2026, ProcessName = "Notepad",
        ClassName = "RichEditD2DPT", WindowTitle = "Draft A", NativeWindowHandle = 12, ForegroundWindowHandle = 37,
        IsSecure = false, IsSingleLine = false, CaretRect = new ScreenRect(15, 5, 1, 20),
        FieldRect = new ScreenRect(0, 0, 400, 100), ImeLanguageId = 0x0804,
    };

    private sealed class FakeEditor : INotepadEditor
    {
        public bool Active = true;
        public string Body = Target.Text;
        public int? Offset = Target.CaretOffset;
        public int Attempts;
        public int Typed;
        public int Reads;
        public Func<string, string> Delivered = s => s;
        public bool Acknowledged = true;
        public Action? BeforeSelection;
        public Action? DuringMatch;
        public bool IsCurrent() => Active;
        public bool Matches(string expected)
        {
            Reads++;
            bool matched = expected == Body;
            DuringMatch?.Invoke();
            return matched;
        }
        public int? ReadCaret()
        {
            BeforeSelection?.Invoke();
            return Offset;
        }
        public bool Insert(string text)
        {
            Attempts++;
            string actual = Delivered(text);
            Body = Body.Insert(Offset!.Value, actual);
            Offset += actual.Length;
            return Acknowledged;
        }
        public bool Type(string text)
        {
            Typed++;
            Body = Body.Insert(Offset!.Value, text);
            return Acknowledged;
        }
    }

    [Fact]
    public void OnlySingleBatchUnicodeSuggestionsInTheNotepadDocumentUseThisPath()
    {
        Assert.True(NotepadEdit.Handles(Target, 0, Insertion));
        Assert.True(NotepadEdit.Handles(Target, 0, new string('字', SyntheticKeys.MaxTypedChars)));
        Assert.False(NotepadEdit.Handles(Target, 0, new string('字', SyntheticKeys.MaxTypedChars + 1)));
        Assert.False(NotepadEdit.Handles(Target, 0, "第一行\n第二行"));
        Assert.False(NotepadEdit.Handles(Target, 1, Insertion));
        Assert.True(NotepadEdit.Handles(Target with { ProcessName = "Other" }, 0, Insertion));
        Assert.False(NotepadEdit.Handles(Target with { NativeWindowHandle = 0 }, 0, Insertion));
        Assert.False(NotepadEdit.Handles(Target with { KeyboardFocusHandle = 95 }, 0, Insertion));
        Assert.False(NotepadEdit.Handles(Target with { ClassName = "Edit" }, 0, Insertion));
    }

    [Fact]
    public void InvalidTextOrUnconfirmedTargetCannotReachEitherTransport()
    {
        var editor = new FakeEditor();
        foreach (string text in new[] { "", "\0", "甲\0乙", "字\uD834", "\r", "甲\n乙" })
            Assert.Equal(SuggestionEdit.Stale, NotepadEdit.Apply(Target, text, () => Target, _ => true, editor));
        foreach (var invalid in new[] { Target with { HasSelection = true }, Target with { FieldId = "" },
            Target with { FieldId = "edit|ControlType.Document" },
            Target with { IsSecure = true }, Target with { NativeWindowHandle = 0 }, Target with { ForegroundWindowHandle = 0 },
            Target with { IsOffscreen = true }, Target with { CaretIsEstimated = true } })
            Assert.Equal(SuggestionEdit.Stale, NotepadEdit.Apply(invalid, Insertion, () => invalid, _ => true, editor));
        Assert.Equal(0, editor.Attempts + editor.Typed);
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("other-control")]
    [InlineData("other-root")]
    [InlineData("unknown-window")]
    [InlineData("other-process")]
    [InlineData("thread-focus")]
    [InlineData("anchor")]
    [InlineData("title")]
    [InlineData("secure")]
    [InlineData("host")]
    [InlineData("hidden")]
    [InlineData("prefix")]
    [InlineData("suffix")]
    [InlineData("mode")]
    [InlineData("native-body")]
    [InlineData("native-offset")]
    [InlineData("native-selection")]
    [InlineData("blocked")]
    [InlineData("lost-before-send")]
    [InlineData("disabled-during-read")]
    public void NoWriteIfEitherViewCannotConfirmTheIntendedEdit(string scenario)
    {
        var editor = new FakeEditor();
        var live = scenario switch
        {
            "selection" => Target with { HasSelection = true },
            "other-control" => Target with { NativeWindowHandle = 88 },
            "other-root" => Target with { ForegroundWindowHandle = 66 },
            "unknown-window" => Target with { NativeWindowHandle = 0 },
            "other-process" => Target with { ProcessId = 55 },
            "anchor" => Target with { CaretIsEstimated = true },
            "title" => Target with { WindowTitle = "Draft B" },
            "secure" => Target with { IsSecure = true },
            "host" => Target with { HostIsPredicting = true },
            "hidden" => Target with { IsOffscreen = true },
            "prefix" => Target with { Text = "秋风尾文" },
            "suffix" => Target with { Text = "春风尾字" },
            "mode" => Target with { ImeLanguageId = 0 },
            _ => Target,
        };
        if (scenario == "thread-focus") editor.Active = false;
        if (scenario == "native-selection") editor.Offset = null;
        if (scenario == "native-offset") editor.Offset--;
        if (scenario == "native-body") editor.Body += "另";
        if (scenario == "lost-before-send") editor.BeforeSelection = () => editor.Active = false;
        int checks = 0;
        var result = NotepadEdit.Apply(Target, Insertion, () => live, _ => scenario != "blocked"
            && (scenario != "disabled-during-read" || ++checks == 1), editor);
        Assert.Equal(SuggestionEdit.Stale, result);
        Assert.Equal(0, editor.Attempts);
        Assert.Equal(0, editor.Typed);
    }

    [Theory]
    [InlineData("head")]
    [InlineData("tail")]
    [InlineData("combining")]
    [InlineData("selection")]
    [InlineData("moved")]
    [InlineData("focus")]
    [InlineData("sequence")]
    [InlineData("second-read-timeout")]
    public void AChangeDuringNativeChecksPreventsBothTransports(string change)
    {
        var editor = new FakeEditor();
        bool sameKey = true;
        editor.BeforeSelection = () =>
        {
            if (editor.Attempts + editor.Typed > 0) return;
            // UIA still reports the original field, including the same offset.
            if (change == "head") editor.Body = "秋风尾文";
            if (change is "tail" or "combining") editor.Body = "春风改稿";
        };
        editor.DuringMatch = () =>
        {
            if (editor.Attempts + editor.Typed > 0) return;
            if (change == "selection") editor.Offset = null;
            if (change == "moved") editor.Offset = 1;
            if (editor.Reads != 2) return;
            if (change == "focus") editor.Active = false;
            if (change == "sequence") sameKey = false;
            if (change == "second-read-timeout") throw new TimeoutException();
        };
        var text = change == "combining" ? "今。e\u0301" : Insertion;
        var result = NotepadEdit.Apply(Target, text, () => Target, _ => sameKey, editor);
        Assert.Equal(SuggestionEdit.Stale, result);
        Assert.Equal(0, editor.Attempts + editor.Typed);
    }

    [Theory]
    [InlineData("field")]
    [InlineData("anchor")]
    [InlineData("selected")]
    [InlineData("title")]
    [InlineData("closed")]
    [InlineData("password")]
    [InlineData("head-window")]
    [InlineData("tail-window")]
    [InlineData("long-selection")]
    [InlineData("long-key")]
    [InlineData("long-focus")]
    public void TheSnapshotAfterReadingTheSelectionMustStillConfirmTheEdit(string change)
    {
        bool longHead = change == "head-window" || change.StartsWith("long-", StringComparison.Ordinal);
        string head = longHead ? new string('甲', 14000) : Target.PrecedingText;
        string tail = change == "tail-window" ? new string('乙', 512) : Target.TrailingText;
        var original = Target with { Text = head + tail, CaretOffset = head.Length };
        FocusedField? live = original;
        var editor = new FakeEditor { Body = original.Text, Offset = longHead ? 76000 : head.Length };
        bool current = true;
        int selectionReads = 0;
        editor.BeforeSelection = () =>
        {
            selectionReads++;
            live = change switch
            {
                "closed" => null,
                "field" => original with { FieldId = "42.13" },
                "anchor" => original with { CaretIsEstimated = true },
                "selected" => original with { HasSelection = true },
                "title" => original with { WindowTitle = "Draft B" },
                "password" => original with { IsSecure = true },
                "head-window" => original with { Text = "丙" + original.Text[1..] },
                "tail-window" => original with { Text = original.Text[..^1] + "丙" },
                _ => original,
            };
        };
        FocusedField? Refresh()
        {
            if (selectionReads != 0)
            {
                if (change == "long-selection") editor.Offset = null;
                if (change == "long-key") current = false;
                if (change == "long-focus") editor.Active = false;
            }
            return live;
        }
        var result = NotepadEdit.Apply(original, Insertion, Refresh, _ => current, editor);
        Assert.Equal(SuggestionEdit.Stale, result);
        Assert.Equal(0, editor.Attempts + editor.Typed);
        if (longHead || change == "tail-window") Assert.Equal(0, editor.Reads);
    }

    [Theory]
    [InlineData("prefix")]
    [InlineData("tail")]
    [InlineData("selection")]
    [InlineData("lost-focus")]
    [InlineData("new-key")]
    [InlineData("window-replaced")]
    [InlineData("window-selection")]
    [InlineData("window-unavailable")]
    public void TheLastSelectionReadCannotAuthorizeAChangedDocument(string change)
    {
        bool clipped = change.StartsWith("window-", StringComparison.Ordinal);
        var original = clipped ? Target with { Text = new string('甲', 14000) + "尾文", CaretOffset = 14000 } : Target;
        FocusedField? live = original;
        var editor = new FakeEditor { Body = original.Text, Offset = original.CaretOffset };
        bool current = true;
        int reads = 0;
        editor.BeforeSelection = () =>
        {
            if (++reads != 2 || editor.Attempts != 0) return;
            switch (change)
            {
                case "prefix": editor.Body = "秋风尾文"; break;
                case "tail": editor.Body = "春风新文"; break;
                case "selection": editor.Offset = null; break;
                case "lost-focus": editor.Active = false; break;
                case "new-key": current = false; break;
                case "window-replaced": live = original with { Text = "乙" + original.Text[1..] }; break;
                case "window-selection": live = original with { HasSelection = true }; break;
                case "window-unavailable": live = null; break;
            }
        };
        Assert.Equal(SuggestionEdit.Stale, NotepadEdit.Apply(original, Insertion, () => live, _ => current, editor));
        Assert.Equal(2, reads);
        Assert.Equal(0, editor.Attempts + editor.Typed);
        if (clipped) Assert.Equal(0, editor.Reads);
    }

    [Theory]
    [InlineData("selection")]
    [InlineData("changed-text")]
    [InlineData("other-editor")]
    public void TheLastBodyReadMustNotOutliveTheEditorsSelectionAndIdentity(string change)
    {
        var editor = new FakeEditor();
        var live = Target;
        editor.DuringMatch = () =>
        {
            if (editor.Reads != 2 || editor.Attempts != 0) return;
            live = change switch
            {
                "selection" => Target with { HasSelection = true },
                "changed-text" => Target with { Text = "夏天尾文" },
                _ => Target with { NativeWindowHandle = 44 },
            };
        };
        var result = NotepadEdit.Apply(Target, Insertion, () => live, _ => true, editor);
        Assert.Equal(SuggestionEdit.Stale, result);
        Assert.Equal(0, editor.Attempts + editor.Typed);
    }

    [Theory]
    [InlineData("swap")]
    [InlineData("partial")]
    [InlineData("unchanged")]
    [InlineData("timeout")]
    [InlineData("lost")]
    [InlineData("threw")]
    public void AfterAnAttemptNeitherReplayNorKeyboardFallbackIsAllowed(string scenario)
    {
        var editor = new FakeEditor { Acknowledged = scenario != "timeout" };
        editor.Delivered = text =>
        {
            if (scenario == "lost") editor.Active = false;
            if (scenario == "threw") throw new InvalidOperationException();
            return scenario switch
            {
                "swap" => text[..12] + text[13] + text[12] + text[14..],
                "partial" => text[..6],
                "unchanged" => "",
                _ => text,
            };
        };
        var result = NotepadEdit.Apply(Target, Insertion, () => Target, _ => true, editor);
        Assert.Equal(SuggestionEdit.Failed, result);
        Assert.Equal(1, editor.Attempts);
        Assert.Equal(0, editor.Typed);
    }

    [Fact]
    public void AnObservedWindowOnlyUsesTheSelectionAndNeverReadsAnUnboundedDocument()
    {
        var prefix = new string('甲', 14000);
        var field = Target with { Text = prefix, CaretOffset = prefix.Length };
        var editor = new FakeEditor { Body = new string('乙', 62000) + prefix, Offset = 76000 };
        Assert.Equal(SuggestionEdit.Submitted, NotepadEdit.Apply(field, Insertion, () => field, _ => true, editor));
        Assert.Equal(0, editor.Reads);
        Assert.Equal(1, editor.Attempts);
        Assert.Equal(76000 + Insertion.Length, editor.Offset);
    }

    [Theory]
    [InlineData("今天天气不错。")]
    [InlineData("𠀀\uFE00👩🏽‍💻é")]
    public void OneEditKeepsTheOriginalSuffix(string text)
    {
        var editor = new FakeEditor();
        var result = NotepadEdit.Apply(Target, text, () => Target with { WindowTitle = "*Draft A" }, _ => true, editor);
        Assert.Equal(SuggestionEdit.Submitted, result);
        Assert.Equal(1, editor.Attempts);
        Assert.Equal("春风" + text + "尾文", editor.Body);
        Assert.Equal(3, editor.Reads); // Initial, after the last selection read, and after insertion.
    }

    [Theory]
    [InlineData("今。𠀀\uFE00👩🏽‍💻e\u0301", true)]
    [InlineData("今。e\u0301", false)]
    public void CombiningRunsKeepTheirOriginalCodeUnitsAndNeverUseBothTransports(string text, bool accepted)
    {
        var editor = new FakeEditor { Acknowledged = accepted };
        var result = NotepadEdit.Apply(Target, text, () => Target, _ => true, editor);
        Assert.Equal(accepted ? SuggestionEdit.Submitted : SuggestionEdit.Failed, result);
        Assert.Equal(1, editor.Typed);
        Assert.Equal(0, editor.Attempts);
        Assert.Equal("春风" + text + "尾文", editor.Body);
    }

    // A private, never-shown message-only RichEdit. No foreground window, hook,
    // real document, clipboard or system input is involved in this test.
    [Theory]
    [InlineData(Insertion)]
    [InlineData("今。𠀀\uFE00")]
    [InlineData("今。👩🏽‍💻")]
    [InlineData("今。ok")]
    [InlineData("今。test next")]
    [InlineData(" test now")]
    [InlineData("，一起使用 API 软件")]
    [InlineData("，今天我们一起去公园。It is nice.")]
    [InlineData("今。é")]
    public void NativeMessageInsertsOnceAndOneUndoRestoresTheOriginalText(string text)
    {
        nint module = NativeLibrary.Load("msftedit.dll", typeof(NotepadEditTests).Assembly, DllImportSearchPath.System32);
        var window = NativeMethods.CreateWindowEx(0, "RICHEDIT50W", "", 0x80000004,
            0, 0, 320, 120, NativeMethods.HWND_MESSAGE, 0, 0, 0);
        Assert.NotEqual(0, window);
        try
        {
            nint Message(uint id, nint first = 0, nint second = 0)
            {
                Assert.NotEqual(0, NativeMethods.SendMessageTimeout(window, id, first, second, 2, 200, out var result));
                return result;
            }

            Assert.Equal(0, Message(0x0459, 1)); // EM_SETTEXTMODE, TM_PLAINTEXT, test control only
            var editor = new NotepadEditor(Target with { NativeWindowHandle = window.ToInt32() });
            Assert.True(editor.Insert(Target.Text));
            Assert.True(editor.Matches(Target.Text));
            Assert.False(editor.Matches(Target.Text[..^1]));
            Message(0x00B1, 1, 3); // EM_SETSEL
            Assert.Null(editor.ReadCaret());
            Message(0x00B1, 2, 2);
            Message(0x00CD); // EM_EMPTYUNDOBUFFER
            Assert.Equal(2, editor.ReadCaret());
            Assert.True(editor.Insert(text));
            Assert.Equal(2 + text.Length, editor.ReadCaret());
            Assert.True(editor.Matches("春风" + text + "尾文"));
            Assert.NotEqual(0, Message(0x00C7)); // EM_UNDO
            Assert.True(editor.Matches(Target.Text));
            Assert.Equal(0, Message(0x00C6)); // EM_CANUNDO
        }
        finally
        {
            NativeMethods.DestroyWindow(window);
            NativeLibrary.Free(module);
        }
    }
}
