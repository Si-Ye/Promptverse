using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Win32.Interop;
using Microsoft.Extensions.Logging;

namespace Cotabby.Win32.Focus;

/// <summary>
/// UI Automation implementation of <see cref="IFocusTracker"/>.
/// </summary>
/// <remarks>
/// Focus events arrive on a thread-pool thread, so consumers that touch UI must switch to their
/// own <see cref="SynchronizationContext"/>. A read against an element can throw at any time,
/// for example when the host process exits, so every read is guarded and falls back to null.
/// </remarks>
public sealed class UiaFocusTracker : IFocusTracker
{
    /// <summary>Class of the window that hosts a Chromium renderer's page content.</summary>
    private const string ChromiumRendererClass = "Chrome_RenderWidgetHostHWND";

    /// <summary>Delays after priming a renderer at which focus is read again.</summary>
    private static readonly int[] PrimeRequeryDelaysMs = [120, 300];

    /// <summary>Renderer windows remembered as primed before the set is cleared.</summary>
    private const int MaxPrimedWindows = 64;

    /// <summary>How long the font read for one field is reused.</summary>
    private static readonly TimeSpan StyleRefreshInterval = TimeSpan.FromSeconds(1);

    private readonly ILogger<UiaFocusTracker> _logger;
    private readonly object _gate = new();
    private readonly object _readGate = new();
    private readonly FocusFlickerGate _flicker = new();
    private readonly HashSet<IntPtr> _primedWindows = [];
    private readonly CaptureOrder<FocusedField> _current = new();
    private readonly PrecedingTextReads _precedingReads = new();

    private AutomationFocusChangedEventHandler? _handler;
    private bool _running;
    private bool _disposed;

    private string? _styleFieldId;
    private long _styleReadAt;
    private HostFont _style;

    public UiaFocusTracker(ILogger<UiaFocusTracker> logger) => _logger = logger;

    public FocusedField? Current => _current.Current;

    public event EventHandler<FocusedField?>? FocusChanged;

    public void Start()
    {
        long sequence;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running) return;
            _running = true;

            _handler = OnFocusChanged;
            Automation.AddAutomationFocusChangedEventHandler(_handler);
            _logger.LogInformation("UIA focus tracker started.");
            sequence = _current.Begin();
        }

        // Read outside the gate, so a Stop never waits on a host slow to answer. A Stop meanwhile
        // drops what the read finds.
        try
        {
            // Seeded so Current is not null until the first focus change.
            _current.TryPublish(sequence, Capture());
            // Listeners learn where focus already is, as a focus change would tell them, so a field
            // focused before tracking started is not missed until focus moves. A focus change read
            // since and passed on first is not followed by this older read.
            _current.Deliver(sequence, RaiseFocusChanged);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Focus change handling failed.");
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!_running) return;
            _running = false;
            if (_handler is not null)
            {
                try { Automation.RemoveAutomationFocusChangedEventHandler(_handler); }
                catch (Exception ex) { _logger.LogWarning(ex, "RemoveAutomationFocusChangedEventHandler threw."); }
                _handler = null;
            }
            _current.Reset();
            lock (_readGate) _flicker.Reset();
            _logger.LogInformation("UIA focus tracker stopped.");
        }
    }

    public FocusedField? Refresh(bool readHostText = false)
    {
        long sequence = _current.Begin();
        var snap = Capture(readHostText);
        _current.TryPublish(sequence, snap);
        return snap;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private void RaiseFocusChanged(FocusedField? field) => FocusChanged?.Invoke(this, field);

    private void OnFocusChanged(object? sender, AutomationFocusChangedEventArgs e)
    {
        if (!_running) return;

        try
        {
            long sequence = _current.Begin();
            _current.TryPublish(sequence, Capture());

            // Focus on a field that is not editable ends the session, so no ghost text is left behind.
            // Every other focus event is passed on. Listeners compare FieldId to tell a new field.
            // When a capture that started later finished first, this one describes focus as it was
            // before, so the later one is passed on instead, and nothing once it was.
            _current.Deliver(sequence, RaiseFocusChanged);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Focus change handling failed.");
        }
    }

    /// <summary>
    /// Reads the focused field. A single failed read of the field that was just readable returns
    /// the last snapshot instead, since hosts drop their text or caret for a moment while redrawing.
    /// </summary>
    private FocusedField? Capture(bool readHostText = false)
    {
        TryCaptureFocused(readHostText, out var snap, out var elementId);
        lock (_readGate)
        {
            var held = _current.Current;
            if (_flicker.Evaluate(snap?.FieldId ?? elementId, snap is not null) == FocusFlickerGate.Decision.Suppress
                && held is not null && held.FieldId == elementId)
            {
                // Text identity may survive one provider flicker; drawing or accepting must not
                // reuse old geometry when a detailed read cannot establish a visible anchor.
                _logger.LogDebug("Focus read failed once on the same field; retaining identity only, not drawing geometry.");
                return readHostText ? null : held;
            }
        }
        return snap;
    }

    private bool TryCaptureFocused(bool readHostText, out FocusedField? snapshot, out string? elementId)
    {
        snapshot = null;
        elementId = null;
        if (FocusedElement() is not { } focused) return false;
        var (element, cached) = focused;

        try
        {
            var info = cached ? element.Cached : element.Current;
            elementId = ReadFieldId(element, info, out var runtimeId);
            if (!IsEditableField(element, info, cached))
            {
                PrimeIfDormantRenderer(info);
                return false;
            }
            snapshot = BuildSnapshot(element, info, cached, elementId, runtimeId, readHostText);
            return snapshot is not null;
        }
        catch (ElementNotAvailableException) { return false; }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Snapshot build failed.");
            return false;
        }
    }

    /// <summary>
    /// The focused element with every property and pattern a capture reads fetched in the same
    /// cross-process call. Reading them one by one costs a round trip each. When the batched
    /// fetch fails, the element is fetched plain and read live, as before.
    /// </summary>
    private (AutomationElement Element, bool Cached)? FocusedElement()
    {
        try
        {
            using (FocusCache.Activate())
            {
                return AutomationElement.FocusedElement is { } element ? (element, true) : null;
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Fetching the focused element with its properties threw.");
        }

        try
        {
            return AutomationElement.FocusedElement is { } element ? (element, false) : null;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "AutomationElement.FocusedElement threw.");
            return null;
        }
    }

    // CacheRequest.Activate pushes onto a per-thread stack, so each thread keeps its own request.
    [ThreadStatic] private static CacheRequest? _focusCache;

    private static CacheRequest FocusCache => _focusCache ??= BuildFocusCache();

    // Cache only the requested property list. Never reuse a document node or
    // name across snapshots, including the reads immediately before sending keys.
    [ThreadStatic] private static CacheRequest? _ancestorProperties;

    private static CacheRequest AncestorProperties()
    {
        if (_ancestorProperties is not null) return _ancestorProperties;
        var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        request.Add(AutomationElement.ProcessIdProperty);
        request.Add(AutomationElement.ControlTypeProperty);
        return _ancestorProperties = request;
    }

    // The page name can change before the native window title. Read metadata
    // only, stopping at the nearest document, window or process boundary.
    private static bool TryReadBrowserDocument(AutomationElement editor, int pid, out string? key)
    {
        key = null;
        try
        {
            const int maxDepth = 14;
            var node = editor;
            var properties = AncestorProperties();
            for (int depth = 0; depth < maxDepth; depth++)
            {
                node = TreeWalker.RawViewWalker.GetParent(node, properties);
                if (node is null) return true;
                var info = node.Cached;
                if (info.ProcessId != pid || info.ControlType == ControlType.Window) return true;
                if (info.ControlType != ControlType.Document) continue;
                if (node.GetRuntimeId() is not { Length: > 0 } runtimeId) return false;
                key = ScreenContextSource.BrowserDocumentKey(string.Join('.', runtimeId), node.Current.Name ?? "");
                return true;
            }
            return true;
        }
        catch (Exception)
        {
            // A failed query cannot confirm an edit, even if the HWND title still matches.
            return false;
        }
    }

    private static CacheRequest BuildFocusCache()
    {
        var request = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.Full };
        AutomationProperty[] properties =
        [
            AutomationElement.IsEnabledProperty, AutomationElement.ControlTypeProperty,
            AutomationElement.ProcessIdProperty, AutomationElement.NameProperty, AutomationElement.HelpTextProperty,
            AutomationElement.IsPasswordProperty, AutomationElement.IsOffscreenProperty, AutomationElement.LocalizedControlTypeProperty,
            AutomationElement.BoundingRectangleProperty, AutomationElement.NativeWindowHandleProperty,
            AutomationElement.ClassNameProperty, AutomationElement.AutomationIdProperty, ValuePattern.IsReadOnlyProperty,
        ];
        foreach (var property in properties) request.Add(property);
        request.Add(ValuePattern.Pattern);
        request.Add(TextPattern.Pattern);
        return request;
    }

    private static bool TryGetPattern(AutomationElement element, AutomationPattern pattern, bool cached, out object? value) =>
        cached ? element.TryGetCachedPattern(pattern, out value) : element.TryGetCurrentPattern(pattern, out value);

    private static bool IsEditableField(
        AutomationElement element, AutomationElement.AutomationElementInformation info, bool cached)
    {
        try
        {
            if (!info.IsEnabled) return false;
            // IsKeyboardFocusable is not checked. The Windows 11 Notepad document control reports
            // false and still accepts keystrokes.

            var ct = info.ControlType;
            bool isComboBox = ct == ControlType.ComboBox;
            if (ct != ControlType.Edit && ct != ControlType.Document && ct != ControlType.Pane && !isComboBox)
            {
                return false;
            }

            // Read-only fields get no suggestions. Not every editor exposes ValuePattern.
            bool hasValue = TryGetPattern(element, ValuePattern.Pattern, cached, out var raw);
            if (hasValue && raw is ValuePattern vp && (cached ? vp.Cached : vp.Current).IsReadOnly) return false;

            // Without TextPattern or ValuePattern there is no text to read. A combo box needs a
            // writable value or text, which a plain drop-down list does not have.
            bool hasText = TryGetPattern(element, TextPattern.Pattern, cached, out raw);
            if (hasText && raw is TextPattern text && IsReadOnlyDocument(text)) return false;
            return hasText || hasValue;
        }
        catch (Exception) { return false; }
    }

    private static bool IsReadOnlyDocument(TextPattern pattern)
    {
        try
        {
            // RichTextBox and other Document controls may have no ValuePattern. Only an
            // explicit true for the whole range excludes them; mixed/unsupported is unknown.
            return Attribute(pattern.DocumentRange, TextPattern.IsReadOnlyAttribute) is true;
        }
        catch (Exception) { return false; }
    }

    /// <summary>
    /// Chromium and Electron hosts build their page accessibility tree only once a client asks for
    /// it. Until then focus lands on the bare renderer pane. Asking that window for its UIA root
    /// wakes the tree, and focus is read again once the page has had time to build it.
    /// </summary>
    private void PrimeIfDormantRenderer(AutomationElement.AutomationElementInformation info)
    {
        if (info.ControlType != ControlType.Pane || info.ClassName != ChromiumRendererClass) return;
        var hwnd = new IntPtr(info.NativeWindowHandle);
        if (hwnd == IntPtr.Zero) return;
        if (!BrowserAppDetector.NeedsWebAccessibilityPriming(ProcessNames.For(info.ProcessId).Process)) return;

        lock (_primedWindows)
        {
            if (_primedWindows.Count >= MaxPrimedWindows) _primedWindows.Clear();
            if (!_primedWindows.Add(hwnd)) return;
        }

        try
        {
            NativeMethods.SendMessageTimeout(hwnd, NativeMethods.WM_GETOBJECT, IntPtr.Zero,
                new IntPtr(NativeMethods.UiaRootObjectId), NativeMethods.SMTO_ABORTIFHUNG, 200, out _);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Priming the renderer window failed.");
            return;
        }
        _logger.LogInformation("Primed a dormant web accessibility tree in {Process}.", info.ProcessId);
        _ = RequeryAfterPrimeAsync();
    }

    private async Task RequeryAfterPrimeAsync()
    {
        int waited = 0;
        foreach (int delay in PrimeRequeryDelaysMs)
        {
            await Task.Delay(delay - waited).ConfigureAwait(false);
            waited = delay;
            if (!_running) return;
            try
            {
                long sequence = _current.Begin();
                var snap = Capture();
                if (snap is null) continue;
                if (_current.Current?.FieldId != snap.FieldId && _current.TryPublish(sequence, snap))
                {
                    _current.Deliver(sequence, RaiseFocusChanged);
                }
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Focus read after priming failed.");
                return;
            }
        }
    }

    private FocusedField? BuildSnapshot(
        AutomationElement element, AutomationElement.AutomationElementInformation info, bool cached, string fieldId,
        int[]? runtimeId, bool readHostText)
    {
        int pid = info.ProcessId;
        var names = ProcessNames.For(pid);
        string label = info.Name ?? string.Empty;
        string helpText = info.HelpText ?? string.Empty;
        bool isSecure = info.IsPassword
            || SecureFieldDetector.IsSecure(label, helpText, info.LocalizedControlType);

        var textPattern = TryGetPattern(element, TextPattern.Pattern, cached, out var rawText)
            ? rawText as TextPattern
            : null;
        var caret = ReadCaretRange(textPattern);
        // A secure field's text is never read, whatever marked it secure. Its caret still places the overlay.
        var (text, caretOffset, hasSelection) = isSecure
            ? (string.Empty, 0, false)
            : ReadTextAndCaret(element, cached, textPattern, caret, fieldId);
        var fieldRect = ToScreenRect(info.BoundingRectangle);
        // Only the snapshot used to draw a suggestion reads the more expensive geometry paths.
        var styleCaret = readHostText && !hasSelection && !isSecure ? caret : null;
        var caretRect = styleCaret is not null && runtimeId is { Length: > 0 }
            ? UiaActiveCaret.Read(runtimeId) : ScreenRect.Empty;
        var source = CaretGeometrySource.UiaActiveCaret;
        if (!FieldReads.IsUsableCaret(caretRect, fieldRect))
        {
            caretRect = ReadCaretRect(caret);
            source = CaretGeometrySource.UiaSelection;
        }
        if (!FieldReads.IsUsableCaret(caretRect, fieldRect))
        {
            caretRect = ScreenRect.Empty;
            source = CaretGeometrySource.Unknown;
        }
        var sample = styleCaret is null ? default : ReadLineSample(styleCaret, caretRect, fieldRect);
        if (caretRect.IsEmpty && styleCaret is not null && !sample.LineRect.IsEmpty
            && !TextDirectionDetector.IsRightToLeft(text[Math.Max(0, caretOffset - 64)..caretOffset]))
        {
            caretRect = FieldReads.CaretFromAdjacentText(
                ReadAdjacentRect(styleCaret, before: true), ReadAdjacentRect(styleCaret, before: false), sample.LineRect, fieldRect);
            if (!caretRect.IsEmpty) source = CaretGeometrySource.UiaAdjacentText;
        }
        var ct = info.ControlType;
        bool editLike = ct == ControlType.Edit || ct == ControlType.ComboBox;
        bool singleLine = FieldShape.IsSingleLine(editLike, fieldRect, caretRect);
        var font = styleCaret is null ? default : ReadHostFont(fieldId, styleCaret, sample.Range);
        string? documentKey = null;
        if (!isSecure && !info.IsOffscreen && BrowserAppDetector.IsChromiumBrowser(names.Process)
            && !TryReadBrowserDocument(element, pid, out documentKey)) return null;

        var foreground = NativeMethods.GetForegroundWindow();
        var field = new FocusedField
        {
            ProcessId = pid,
            ProcessName = names.Process,
            Text = text,
            CaretOffset = caretOffset,
            CaretRect = caretRect.IsEmpty ? fieldRect : caretRect,
            CaretIsEstimated = caretRect.IsEmpty,
            CaretSource = source,
            FieldRect = fieldRect,
            IsSingleLine = singleLine,
            IsTextFieldRole = editLike && !IsMultiLineEdit(info, singleLine, text),
            IsSecure = isSecure,
            IsOffscreen = info.IsOffscreen,
            HasSelection = hasSelection,
            FieldId = fieldId,
            Label = label,
            HelpText = helpText,
            AutomationId = info.AutomationId ?? string.Empty,
            ClassName = info.ClassName ?? string.Empty,
            WindowTitle = NativeMethods.WindowTitle(foreground),
            NativeWindowHandle = info.NativeWindowHandle,
            ForegroundWindowHandle = foreground.ToInt64(),
            BrowserDocumentKey = documentKey,
            AppDisplayName = names.Display,
            ImeLanguageId = ImeState.ConvertingLanguage(),
            HostFontName = font.Name,
            HostFontSizePt = font.SizePt,
            HostFontWeight = font.Weight,
            HostIsItalic = font.Italic,
            CaretLineRect = sample.LineRect,
            SampleText = sample.Text,
            SampleWidthPx = sample.WidthPx,
        };
        if (caret is not null && caretOffset == 0 && text.Length > 0)
        {
            field = FieldReads.WithoutEmptyWebHint(field, () => ConfirmsValue(element, cached, ""),
                limit => ReadWebHintDocument(element, field, runtimeId, limit));
            if (runtimeId is { Length: > 0 } && FieldReads.MayHaveComposerBreak(field) && ConfirmsValue(element, cached, text))
                field = field with { SingleBreakValueConfirmed = true };
        }
        else if (caret is not null && caretOffset > 0 && caretOffset == text.Length - 1)
            field = WithoutExtraWebBreak(element, field, runtimeId);
        return SmartComposePolicy.Apply(field);
    }

    // Chromium can expose one extra LF after the caret on the last empty line.
    // Never discard a real line break. The editor value must equal the entire
    // prefix, including the line break the user typed.
    internal static FocusedField WithoutExtraWebBreak(AutomationElement element, FocusedField field, int[]? runtimeId)
    {
        if (field.CaretOffset != field.Text.Length - 1 || !field.Text.EndsWith("\n\n", StringComparison.Ordinal)
            || field.CaretOffset >= PrecedingTextReads.Kept - 1 || field.IsSingleLine || field.HasSelection
            || field.IsSecure || field.IsOffscreen || field.HostIsPredicting || field.FieldId.Length == 0
            || string.IsNullOrEmpty(field.BrowserDocumentKey) || !BrowserAppDetector.IsChromiumBrowser(field.ProcessName))
            return field;

        return ReadWebHintDocument(element, field, runtimeId, field.Text.Length + 1) == field.Text
            ? field with { Text = field.PrecedingText } : field;
    }

    // Recheck the same provider and collapsed caret before inspecting a possible
    // empty-editor hint or an extra end-of-document break. Read one past the
    // expected length so a longer document cannot match by prefix.
    private static string? ReadWebHintDocument(
        AutomationElement element, FocusedField field, int[]? runtimeId, int limit)
    {
        if (runtimeId is not { Length: > 0 }) return null;
        try
        {
            var fresh = element.GetUpdatedCache(FocusCache);
            var info = fresh.Cached;
            if (info.ProcessId != field.ProcessId || !runtimeId.AsSpan().SequenceEqual(fresh.GetRuntimeId())
                || info.IsPassword || info.IsOffscreen || !info.IsEnabled || !fresh.Current.HasKeyboardFocus
                || (info.Name ?? "") != field.Label || (info.HelpText ?? "") != field.HelpText
                || !IsEditableField(fresh, info, cached: true)
                || fresh.GetCachedPattern(TextPattern.Pattern) is not TextPattern pattern
                || pattern.GetSelection() is not [var caret] || caret.GetText(1).Length != 0) return null;
            var head = pattern.DocumentRange.Clone();
            head.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
            string prefix = field.PrecedingText;
            if (head.GetText(prefix.Length + 1) != prefix) return null;
            if (prefix.Length != 0 && (info.ControlType != ControlType.Edit
                || (info.AutomationId ?? "") != field.AutomationId
                || !TryReadBrowserDocument(fresh, field.ProcessId, out var documentKey)
                || documentKey != field.BrowserDocumentKey || !ConfirmsValue(fresh, true, prefix)))
                return null;
            // In Chromium moving the clone can also shorten its source to one
            // character. Obtain an independent document range after checking the head.
            return pattern.DocumentRange.GetText(limit);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool ConfirmsValue(AutomationElement element, bool cached, string expected)
    {
        try
        {
            // Never request the value in the general cache: it also visits password fields.
            // Suppress defaults so an unsupported property cannot masquerade as an empty value.
            return TryGetPattern(element, ValuePattern.Pattern, cached, out var value) && value is ValuePattern
                && element.GetCurrentPropertyValue(ValuePattern.ValueProperty, ignoreDefaultValue: true) is string actual
                && actual == expected;
        }
        catch (Exception)
        {
            // A failed cross-process read proves nothing about the text.
            return false;
        }
    }

    /// <summary>
    /// True when an edit control holds several lines. A Win32 edit says so in its style. Managed UIA
    /// exposes no multi-line flag for web, WPF or WinUI text boxes, so those go by their text and height.
    /// </summary>
    private static bool IsMultiLineEdit(AutomationElement.AutomationElementInformation info, bool singleLine, string text)
    {
        var hwnd = new IntPtr(info.NativeWindowHandle);
        if (hwnd != IntPtr.Zero && (info.ClassName ?? "").Contains("Edit", StringComparison.OrdinalIgnoreCase))
        {
            return (NativeMethods.GetWindowLong(hwnd, NativeMethods.GWL_STYLE) & NativeMethods.ES_MULTILINE) != 0;
        }
        return FieldShape.HoldsSeveralLines(singleLine, text);
    }

    internal const int MaxCharsAfterCaret = 512;

    /// <summary>
    /// Paragraphs a bounded read of a long document reaches back from the caret. Even short lines
    /// of code add up to more than the text kept.
    /// </summary>
    private const int BoundedReadParagraphs = 1000;

    /// <summary>Cap of the document read when the host reports no caret.</summary>
    private const int MaxDocumentChars = 16 * 1024;

    /// <summary>A line sample longer than this is not read. Its width says no more than a shorter one.</summary>
    private const int MaxSampleChars = 400;

    /// <summary>The first selection, which is the caret when nothing is selected.</summary>
    private static TextPatternRange? ReadCaretRange(TextPattern? textPattern)
    {
        try
        {
            return textPattern?.GetSelection() is { Length: > 0 } selections ? selections[0] : null;
        }
        catch (Exception) { return null; }
    }

    private (string text, int caretOffset, bool hasSelection) ReadTextAndCaret(
        AutomationElement element, bool cached, TextPattern? textPattern, TextPatternRange? selection, string fieldId)
    {
        // TextPattern is preferred because it gives the caret as a selection.
        if (textPattern is not null)
        {
            try
            {
                if (selection is null)
                {
                    return (textPattern.DocumentRange.GetText(MaxDocumentChars), 0, false);
                }

                bool hasSelection = selection.GetText(1).Length > 0;
                var (before, after) = ReadAroundSelection(textPattern.DocumentRange, selection, fieldId);
                return (before + after, before.Length, hasSelection);
            }
            catch (Exception) { /* fall through */ }
        }

        if (TryGetPattern(element, ValuePattern.Pattern, cached, out var rawValue)
            && rawValue is ValuePattern vp)
        {
            string v = vp.Current.Value ?? string.Empty;
            return (v, v.Length, false); // ValuePattern has no caret, so assume the end.
        }

        return (string.Empty, 0, false);
    }

    /// <summary>
    /// The text before the start of the selection and the text after its end, each cut to a
    /// window next to the caret.
    /// </summary>
    /// <remarks>
    /// The ranges are built with MoveEndpointByRange only. MoveEndpointByUnit by character takes
    /// seconds in a WPF text box, and reading up to the caret takes milliseconds. A long document
    /// may instead be read from a range moved back by paragraph, as <see cref="PrecedingTextReads"/>
    /// decides.
    /// </remarks>
    private (string before, string after) ReadAroundSelection(
        TextPatternRange document, TextPatternRange selection, string fieldId)
    {
        string? before = _precedingReads.UseBounded(fieldId) ? ReadBoundedBeforeCaret(document, selection, fieldId) : null;
        if (before is null)
        {
            long started = Stopwatch.GetTimestamp();
            var toCaret = document.Clone();
            toCaret.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
            string all = toCaret.GetText(-1);
            _precedingReads.FullRead(fieldId, all.Length, Stopwatch.GetElapsedTime(started));
            before = PrecedingTextReads.KeepEnd(all);
        }

        var fromCaret = document.Clone();
        fromCaret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, selection, TextPatternRangeEndpoint.End);
        string after = FieldReads.WithoutBrokenEnd(fromCaret.GetText(MaxCharsAfterCaret));

        return (before, after);
    }

    /// <summary>
    /// The text before the caret read from a range that starts a bounded number of paragraphs
    /// back, or null when that range did not reach far enough and a full read is needed.
    /// </summary>
    private string? ReadBoundedBeforeCaret(TextPatternRange document, TextPatternRange selection, string fieldId)
    {
        long started = Stopwatch.GetTimestamp();
        string? before = null;
        try
        {
            var toCaret = selection.Clone();
            toCaret.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection, TextPatternRangeEndpoint.Start);
            toCaret.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Paragraph, -BoundedReadParagraphs);
            string text = toCaret.GetText(-1);
            before = PrecedingTextReads.FromBounded(
                text,
                text.Length <= PrecedingTextReads.Kept
                    && toCaret.CompareEndpoints(TextPatternRangeEndpoint.Start, document, TextPatternRangeEndpoint.Start) == 0);
        }
        catch (Exception)
        {
            // A provider that cannot move by paragraph is read in full.
        }
        _precedingReads.BoundedRead(fieldId, before is not null, Stopwatch.GetElapsedTime(started));
        return before;
    }

    private readonly record struct LineSample(TextPatternRange? Range, ScreenRect LineRect, string? Text, double? WidthPx);

    /// <summary>
    /// The caret's visual line and the text on it before the caret, with the width the host
    /// painted that text at. The width is left out when the text spans more than one line box, and
    /// a line box outside the field is some other line's.
    /// </summary>
    private static LineSample ReadLineSample(TextPatternRange caret, ScreenRect caretRect, ScreenRect fieldRect)
    {
        try
        {
            var line = caret.Clone();
            line.ExpandToEnclosingUnit(TextUnit.Line);
            var lineRect = Union(line.GetBoundingRectangles());
            if (!fieldRect.IsEmpty && !FieldReads.Overlaps(lineRect, fieldRect)) lineRect = ScreenRect.Empty;

            var toCaret = line.Clone();
            toCaret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
            string text = toCaret.GetText(MaxSampleChars + 1);
            if (text.Length == 0) return new LineSample(null, lineRect, "", null);
            if (text.Length > MaxSampleChars || text.Contains('\n') || text.Contains('\r'))
            {
                return new LineSample(toCaret, lineRect, null, null);
            }

            var rects = toCaret.GetBoundingRectangles();
            var union = Union(rects);
            bool oneLine = FieldReads.IsOnCaretLine(union, caretRect);
            return new LineSample(toCaret, lineRect, text, oneLine ? union.Width : null);
        }
        catch (Exception) { return default; }
    }

    private readonly record struct HostFont(string? Name, double? SizePt, int? Weight, bool? Italic);

    /// <summary>
    /// Font attributes at the caret, whose empty range carries the formatting new text will get.
    /// Hosts that report nothing for an empty range are asked about the line sample instead. No
    /// range is moved by character, which takes seconds in a WPF text box. A field's reading is
    /// reused for <see cref="StyleRefreshInterval"/>.
    /// </summary>
    private HostFont ReadHostFont(string fieldId, TextPatternRange caret, TextPatternRange? sample)
    {
        long now = Stopwatch.GetTimestamp();
        lock (_readGate)
        {
            if (_styleFieldId == fieldId && Stopwatch.GetElapsedTime(_styleReadAt, now) < StyleRefreshInterval)
            {
                return _style;
            }
        }

        var font = ReadFont(caret);
        if ((font.Name is null || font.SizePt is null) && sample is not null)
        {
            var fromSample = ReadFont(sample);
            font = new HostFont(
                font.Name ?? fromSample.Name, font.SizePt ?? fromSample.SizePt,
                font.Weight ?? fromSample.Weight, font.Italic ?? fromSample.Italic);
        }

        lock (_readGate)
        {
            _styleFieldId = fieldId;
            _styleReadAt = now;
            _style = font;
        }
        return font;
    }

    private static HostFont ReadFont(TextPatternRange range)
    {
        string? name = Attribute(range, TextPattern.FontNameAttribute) as string;
        double? size = Attribute(range, TextPattern.FontSizeAttribute) is double d && d > 0 ? d : null;
        int? weight = Attribute(range, TextPattern.FontWeightAttribute) is int w && w > 0 ? w : null;
        bool? italic = Attribute(range, TextPattern.IsItalicAttribute) is bool b ? b : null;
        return new HostFont(string.IsNullOrWhiteSpace(name) ? null : name, size, weight, italic);
    }

    /// <summary>An attribute value, or null when the host reports it as mixed or unsupported.</summary>
    private static object? Attribute(TextPatternRange range, AutomationTextAttribute attribute)
    {
        try
        {
            var value = range.GetAttributeValue(attribute);
            return value == TextPattern.MixedAttributeValue || value == AutomationElement.NotSupported ? null : value;
        }
        catch (Exception) { return null; }
    }

    /// <summary>The union of the rects a host reported. Only Rect.Empty, which has no position, is left out.</summary>
    private static ScreenRect Union(System.Windows.Rect[] rects)
    {
        if (rects is not { Length: > 0 }) return ScreenRect.Empty;
        Span<ScreenRect> converted = rects.Length <= 64 ? stackalloc ScreenRect[rects.Length] : new ScreenRect[rects.Length];
        int count = 0;
        foreach (var r in rects)
        {
            if (!r.IsEmpty) converted[count++] = ToScreenRect(r);
        }
        return FieldReads.Union(converted[..count]);
    }

    private static string ReadFieldId(AutomationElement element, AutomationElement.AutomationElementInformation info, out int[]? runtimeId)
    {
        runtimeId = null;
        try { runtimeId = element.GetRuntimeId(); }
        catch (Exception) { /* fall through */ }

        return runtimeId is { Length: > 0 }
            ? string.Join('.', runtimeId)
            : $"{info.AutomationId}|{info.ControlType.ProgrammaticName}";
    }

    private static ScreenRect ReadCaretRect(TextPatternRange? caret)
    {
        try
        {
            if (caret?.GetBoundingRectangles() is { Length: > 0 } rects)
            {
                return FieldReads.NormalizeCaret(ToScreenRect(rects[^1]));
            }
        }
        catch (Exception) { /* fall through */ }
        return ScreenRect.Empty;
    }

    private static ScreenRect ReadAdjacentRect(TextPatternRange caret, bool before)
    {
        try
        {
            var neighbor = caret.Clone();
            var endpoint = before ? TextPatternRangeEndpoint.Start : TextPatternRangeEndpoint.End;
            int distance = before ? -1 : 1;
            if (neighbor.MoveEndpointByUnit(endpoint, TextUnit.Character, distance) != distance) return ScreenRect.Empty;
            string text = neighbor.GetText(8);
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\r') || text.Contains('\n')
                || TextDirectionDetector.IsRightToLeft(text)) return ScreenRect.Empty;
            return neighbor.GetBoundingRectangles() is { Length: 1 } rects ? ToScreenRect(rects[0]) : ScreenRect.Empty;
        }
        catch (Exception) { return ScreenRect.Empty; }
    }

    private static ScreenRect ToScreenRect(System.Windows.Rect r) =>
        new(r.X, r.Y, r.Width, r.Height);

}
