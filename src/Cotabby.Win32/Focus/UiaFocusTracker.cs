using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;
using Cotabby.Win32.Interop;
using Cotabby.Win32.Insertion;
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

    public InputDiagnostics? Diagnostics { get; init; }
    public Func<string, bool>? IsExcludedProcess { get; init; }

    public FocusedField? Current => _current.ChangePending ? null : _current.Current;

    public bool IsChanging => _current.ChangePending;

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
            CaptureChange(sequence);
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
        long sequence = _current.BeginRefresh();
        var snap = Capture(readHostText);
        // A concurrent newer observation (including a denial) takes precedence.
        return Publish(sequence, snap, out var published) ? published : null;
    }

    // Delivery can be coalesced. Preserve the interruption in the snapshot itself,
    // even when the UI observes only the last of A -> no editor -> A.
    private bool Publish(long sequence, FocusedField? observation, out FocusedField? published)
    {
        lock (_readGate)
        {
            var previous = _current.Current;
            published = observation;
            if (observation is not null)
            {
                var candidate = observation with { VisitId = previous?.VisitId ?? sequence };
                if (previous is not null && (!_current.CanContinue(sequence)
                    || !FieldSafetyPolicy.SameContext(previous, candidate)
                    || previous.IsSecure || previous.IsOffscreen || previous.HasSelection
                    || candidate.IsSecure || candidate.IsOffscreen || candidate.HasSelection))
                    candidate = candidate with { VisitId = sequence };
                published = candidate;
            }
            return _current.TryPublish(sequence, published);
        }
    }

    private bool SameVisit(FocusedField expected) =>
        _running && Current is { } current && FieldSafetyPolicy.SameTarget(expected, current)
        && !current.HasSelection && !current.IsOffscreen && !current.HostIsPredicting
        && ForegroundTarget.Holds(expected);

    // A fresh provider object is important even when RuntimeId has not changed.
    // Never inspect Value, GetText, neighboring labels or the keyboard during a confirmation.
    public bool ConfirmsSafety(FocusedField expected)
    {
        try
        {
            if (!SameVisit(expected)
                || FocusedElement() is not { } focus) return false;
            var (element, cached) = focus;
            var info = cached ? element.Cached : element.Current;
            if (info.ProcessId != expected.ProcessId || info.NativeWindowHandle != expected.NativeWindowHandle
                || info.IsOffscreen || (info.Name ?? "") != expected.Label
                || (info.HelpText ?? "") != expected.HelpText || (info.AutomationId ?? "") != expected.AutomationId
                || (info.ClassName ?? "") != expected.ClassName
                || IsExcludedProcess?.Invoke(expected.ProcessName) == true
                || Eligibility(element, info, cached) != InputSignal.Editor) return false;
            var id = ReadFieldId(element, info, out var runtimeId);
            if (runtimeId is not { Length: > 0 } && info.NativeWindowHandle == 0) return false;
            var key = $"{info.ProcessId}:{expected.ForegroundWindowHandle}:{expected.KeyboardFocusHandle}:{info.NativeWindowHandle}:{id}";
            if (key != expected.FieldId) return false;
            if ((expected.HasWebText || expected.NativeWindowHandle == 0) &&
                (!TryReadBrowserDocument(element, expected.ProcessId, out var document) || document != expected.BrowserDocumentKey))
                return false;
            // Read the live title last. A host can replace a document without raising
            // a focus event. Ignore only the same title decoration as the coordinator.
            var root = NativeMethods.GetForegroundWindow();
            return root != 0 && root.ToInt64() == expected.ForegroundWindowHandle
                && NativeMethods.TryWindowTitle(root, out var title)
                && ScreenContextSource.TitleKey(title) == ScreenContextSource.TitleKey(expected.WindowTitle)
                && SameVisit(expected);
        }
        catch (Exception) { return false; }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Stop();
    }

    private void CaptureChange(long sequence)
    {
        try { Publish(sequence, Capture(), out _); }
        catch
        {
            // No permission survives a failed focus read.
            if (Publish(sequence, null, out _)) _current.Deliver(sequence, RaiseFocusChanged);
            throw;
        }
    }

    private void RaiseFocusChanged(FocusedField? field) => FocusChanged?.Invoke(this, field);

    private void OnFocusChanged(object? sender, AutomationFocusChangedEventArgs e)
    {
        if (!_running) return;

        try
        {
            long sequence = _current.Begin();
            CaptureChange(sequence);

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
        var root = NativeMethods.GetForegroundWindow();
        uint rootPid = 0;
        var thread = root == 0 ? 0 : NativeMethods.GetWindowThreadProcessId(root, out rootPid);
        var keyboard = thread == 0 || rootPid == 0 ? 0 : ImeState.FocusedWindow(thread);
        if (keyboard == 0 || FocusedElement() is not { } focused)
        {
            Diagnostics?.Record(InputSignal.NoFocus);
            return false;
        }
        var (element, cached) = focused;

        try
        {
            var info = cached ? element.Cached : element.Current;
            if (info.ProcessId <= 0)
            {
                Diagnostics?.Record(InputSignal.NoFocus);
                return false;
            }
            if (IsExcludedProcess is { } excluded && excluded(ProcessNames.For(info.ProcessId).Process))
            {
                Diagnostics?.Record(InputSignal.Excluded);
                return false;
            }
            var id = ReadFieldId(element, info, out var runtimeId);
            var diagnostic = info.ProcessId == Environment.ProcessId ? null : Diagnostics;
            if (runtimeId is not { Length: > 0 } && info.NativeWindowHandle == 0)
            {
                // A name and role alone cannot identify a virtual editor.
                diagnostic?.Record(InputSignal.UnsupportedControl);
                PrimeIfDormantRenderer(info);
                return false;
            }
            elementId = $"{info.ProcessId}:{root}:{keyboard}:{info.NativeWindowHandle}:{id}";
            var eligibility = Eligibility(element, info, cached);
            if (eligibility != InputSignal.Editor)
            {
                diagnostic?.Record(eligibility);
                // Even an inconclusive permission check must never resurrect a writable snapshot.
                elementId = null;
                if (eligibility == InputSignal.UnsupportedControl) PrimeIfDormantRenderer(info);
                return false;
            }
            // A metadata batch can go stale while eligibility checks the provider.
            // Do not carry the old allow decision across a reuse of the same control.
            if (cached)
            {
                var updated = element.GetUpdatedCache(FocusCache);
                var live = updated.Cached;
                if (live.ProcessId != info.ProcessId || live.NativeWindowHandle != info.NativeWindowHandle
                    || live.AutomationId != info.AutomationId || live.Name != info.Name || live.HelpText != info.HelpText
                    || live.ClassName != info.ClassName || live.ControlType != info.ControlType
                    || Eligibility(updated, live, true) != InputSignal.Editor)
                {
                    elementId = null;
                    diagnostic?.Record(InputSignal.TargetChanged);
                    return false;
                }
                element = updated;
                info = live;
            }
            var previous = _current.Current;
            snapshot = BuildSnapshot(element, info, cached, elementId, runtimeId, keyboard, readHostText, out bool readOnly);
            if (snapshot is null && previous is not null &&
                (previous.AutomationId != (info.AutomationId ?? "") || previous.Label != (info.Name ?? "")
                 || previous.HelpText != (info.HelpText ?? "") || previous.ClassName != (info.ClassName ?? "")))
                elementId = null;
            // UIA is cross-process. Never combine the old document with the new
            // foreground window if focus changed while the provider was replying.
            if (NativeMethods.GetForegroundWindow() != root
                || ImeState.FocusedWindow(NativeMethods.GetWindowThreadProcessId(root, out _)) != keyboard
                || snapshot is not null && snapshot.ForegroundWindowHandle != root.ToInt64())
            {
                snapshot = null;
                elementId = null;
                diagnostic?.Record(InputSignal.TargetChanged);
                return false;
            }

            if (readOnly) elementId = null;
            if (diagnostic is { Recording: true })
            {
                if (readOnly) diagnostic.Record(InputSignal.ReadOnly);
                else if (snapshot is null) diagnostic.Record(InputSignal.NoText);
                else if (snapshot.IsSecure) diagnostic.Record(InputSignal.Protected);
                else
                {
                    diagnostic.Record(InputSignal.Editor);
                    if (readHostText) diagnostic.Record(snapshot.CaretIsEstimated ? InputSignal.NoCaret
                        : snapshot.CaretSource == CaretGeometrySource.Win32Editor ? InputSignal.NativeCaret : InputSignal.Caret);
                }
            }
            return snapshot is not null;
        }
        catch (ElementNotAvailableException) { elementId = null; return false; }
        catch (Exception ex)
        {
            elementId = null;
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
            AutomationElement.IsEnabledProperty, AutomationElement.ControlTypeProperty, AutomationElement.HasKeyboardFocusProperty,
            AutomationElement.ProcessIdProperty, AutomationElement.NameProperty, AutomationElement.HelpTextProperty,
            AutomationElement.IsPasswordProperty, AutomationElement.IsOffscreenProperty, AutomationElement.LocalizedControlTypeProperty,
            AutomationElement.BoundingRectangleProperty, AutomationElement.NativeWindowHandleProperty,
            AutomationElement.ClassNameProperty, AutomationElement.FrameworkIdProperty, AutomationElement.AutomationIdProperty,
            ValuePattern.IsReadOnlyProperty,
        ];
        foreach (var property in properties) request.Add(property);
        request.Add(ValuePattern.Pattern);
        request.Add(TextPattern.Pattern);
        return request;
    }

    private static bool TryGetPattern(AutomationElement element, AutomationPattern pattern, bool cached, out object? value) =>
        cached ? element.TryGetCachedPattern(pattern, out value) : element.TryGetCurrentPattern(pattern, out value);

    private static bool IsEditableField(
        AutomationElement element, AutomationElement.AutomationElementInformation info, bool cached) =>
        Eligibility(element, info, cached) == InputSignal.Editor;

    private static InputSignal Eligibility(
        AutomationElement element, AutomationElement.AutomationElementInformation info, bool cached)
    {
        try
        {
            if (!info.IsEnabled) return InputSignal.ReadOnly;
            object password = cached
                ? element.GetCachedPropertyValue(AutomationElement.IsPasswordProperty, ignoreDefaultValue: true)
                : element.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty, ignoreDefaultValue: true);
            if (password is true) return InputSignal.Protected;
            // IsKeyboardFocusable is not checked. The Windows 11 Notepad document control reports
            // false and still accepts keystrokes.

            var ct = info.ControlType;
            bool custom = ct == ControlType.Custom;
            if (ct != ControlType.Edit && ct != ControlType.Document && ct != ControlType.Pane
                && ct != ControlType.ComboBox && !custom)
            {
                return InputSignal.UnsupportedControl;
            }
            bool native = ct == ControlType.Edit && info.NativeWindowHandle != 0
                && new NativeEdit(info.NativeWindowHandle, info.ProcessId).IsStandardEdit();
            int style = native ? NativeMethods.GetWindowLong(info.NativeWindowHandle, NativeMethods.GWL_STYLE) : 0;
            if (native && !NativeEdit.WritableStyle(style)) return InputSignal.ReadOnly;

            // The text has not been read yet. Native multiline controls and documents can
            // be distinguished without reading a value. Other edit boxes may be single-line.
            bool entry = ct == ControlType.ComboBox || ct == ControlType.Custom
                || ct == ControlType.Edit && (!native || (style & NativeMethods.ES_MULTILINE) == 0);
            // A verified native EDIT style is independent evidence if the provider has no flag.
            bool? passwordState = native ? false : password as bool?;
            if (FieldSafetyPolicy.BeforeRead(new(info.AutomationId, info.Name, info.HelpText,
                info.LocalizedControlType), entry, passwordState) != FieldSafetyDecision.Allowed)
                return InputSignal.Protected;

            // Read-only fields get no suggestions. Not every editor exposes ValuePattern.
            bool hasValue = TryGetPattern(element, ValuePattern.Pattern, cached, out var raw);
            bool writable = hasValue && raw is ValuePattern vp && !(cached ? vp.Cached : vp.Current).IsReadOnly;
            if (hasValue && !writable) return InputSignal.ReadOnly;

            // Without TextPattern or ValuePattern there is no text to read. A combo box needs a
            // writable value or text, which a plain drop-down list does not have.
            bool hasText = TryGetPattern(element, TextPattern.Pattern, cached, out raw);
            var readOnly = hasText && raw is TextPattern text ? DocumentReadOnly(text) : null;
            if (readOnly is true) return InputSignal.ReadOnly;
            if (custom && (!info.HasKeyboardFocus || !hasText || !writable && readOnly is not false))
                return InputSignal.UnsupportedControl;
            return hasText || hasValue || native ? InputSignal.Editor : InputSignal.UnsupportedControl;
        }
        catch (Exception) { return InputSignal.UnsupportedControl; }
    }

    private static bool? DocumentReadOnly(TextPattern pattern)
    {
        try
        {
            // RichTextBox and other Document controls may have no ValuePattern. Only an
            // explicit true for the whole range excludes them; mixed/unsupported is unknown.
            return Attribute(pattern.DocumentRange, TextPattern.IsReadOnlyAttribute) as bool?;
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Chromium and Electron hosts build their page accessibility tree only once a client asks for
    /// it. Until then focus lands on the bare renderer pane. Asking that window for its UIA root
    /// wakes the tree, and focus is read again once the page has had time to build it.
    /// </summary>
    private static unsafe bool IsRendererWindow(nint hwnd, int pid)
    {
        if (hwnd == 0 || NativeMethods.GetWindowThreadProcessId(hwnd, out uint owner) == 0 || owner != pid) return false;
        char* name = stackalloc char[64];
        int count = NativeMethods.GetClassName(hwnd, name, 64);
        return new ReadOnlySpan<char>(name, count).SequenceEqual(ChromiumRendererClass);
    }

    private void PrimeIfDormantRenderer(AutomationElement.AutomationElementInformation info)
    {
        if (info.ControlType != ControlType.Pane || info.ClassName != ChromiumRendererClass) return;
        var hwnd = new IntPtr(info.NativeWindowHandle);
        if (!IsRendererWindow(hwnd, info.ProcessId)
            || NativeMethods.GetAncestor(hwnd, NativeMethods.GA_ROOT) != NativeMethods.GetForegroundWindow()) return;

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
        Diagnostics?.Record(InputSignal.WaitingForAccessibility);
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
                long sequence = _current.BeginRefresh();
                var snap = Capture();
                if (snap is null) continue;
                if (_current.Current?.IsSameField(snap) != true && Publish(sequence, snap, out _))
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
        int[]? runtimeId, nint keyboard, bool readHostText, out bool readOnly)
    {
        readOnly = false;
        int pid = info.ProcessId;
        var names = ProcessNames.For(pid);
        string label = info.Name ?? string.Empty;
        string helpText = info.HelpText ?? string.Empty;
        // Eligibility already checked the batched metadata. A non-cached provider
        // may have changed the individual attributes in between those reads.
        bool isSecure = !cached && (info.IsPassword || FieldSafetyPolicy.BeforeRead(
            new(info.AutomationId, label, helpText, info.LocalizedControlType),
            info.ControlType != ControlType.Document) != FieldSafetyDecision.Allowed);
        bool webText = !isSecure && (string.Equals(info.FrameworkId, "Chrome", StringComparison.OrdinalIgnoreCase)
            || IsRendererWindow(keyboard, pid));

        var textPattern = TryGetPattern(element, TextPattern.Pattern, cached, out var rawText)
            ? rawText as TextPattern
            : null;
        var caret = isSecure ? null : ReadCaretRange(textPattern);
        if (caret is not null && Attribute(caret, TextPattern.IsReadOnlyAttribute) is true)
        {
            readOnly = true;
            return null;
        }
        var native = new NativeEdit(info.NativeWindowHandle, pid);
        bool standardEdit = !isSecure && !info.IsOffscreen && info.ControlType == ControlType.Edit
            && info.NativeWindowHandle != 0 && native.IsStandardEdit();
        // A ValuePattern has no selection. Never use its length as evidence
        // for an edit: use the bounded native range, or leave the field alone.
        var range = isSecure ? null : ReadTextAndCaret(textPattern, caret, fieldId);
        var contents = isSecure ? (string.Empty, 0, false)
            : range ?? (standardEdit ? native.ReadSelection() : null);
        if (contents is not { } read) return null;
        var selection = isSecure ? SelectionSource.Unknown : range is not null
            ? SelectionSource.AutomationRange : SelectionSource.NativeEdit;
        bool composing = !isSecure && !info.IsOffscreen && runtimeId is { Length: > 0 }
            && UiaActiveCaret.IsComposing(runtimeId);
        var (text, caretOffset, hasSelection) = read;
        var fieldRect = ToScreenRect(info.BoundingRectangle);
        // Only the snapshot used to draw a suggestion reads the more expensive geometry paths.
        var styleCaret = readHostText && !hasSelection && range is not null ? caret : null;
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
            bool finalSpace = !info.IsOffscreen && !composing && info.HasKeyboardFocus
                && AllowsMeasuredSpace(text, caretOffset, sample.Text, sample.LineRect, fieldRect);
            caretRect = FieldReads.CaretFromAdjacentText(
                ReadAdjacentRect(styleCaret, before: true, finalSpace ? sample.LineRect : default),
                ReadAdjacentRect(styleCaret, before: false), sample.LineRect, fieldRect);
            if (!caretRect.IsEmpty) source = CaretGeometrySource.UiaAdjacentText;
        }
        var ct = info.ControlType;
        bool editLike = ct == ControlType.Edit || ct == ControlType.ComboBox || ct == ControlType.Custom;
        bool singleLine = FieldShape.IsSingleLine(editLike, fieldRect, caretRect);
        var font = styleCaret is null ? default : ReadHostFont(fieldId, styleCaret, sample.Range);
        string? documentKey = null;
        if (!isSecure && !info.IsOffscreen && (webText || info.NativeWindowHandle == 0)
            && !TryReadBrowserDocument(element, pid, out documentKey)) return null;

        var foreground = NativeMethods.GetForegroundWindow();
        string title = string.Empty;
        if (foreground != 0 && !NativeMethods.TryWindowTitle(foreground, out title))
        {
            readOnly = true; // Do not retain the preceding snapshot via flicker suppression.
            return null;
        }
        var field = new FocusedField
        {
            ProcessId = pid,
            ProcessName = names.Process,
            Capabilities = new EditorCapabilities(selection, webText, composing, standardEdit),
            KeyboardFocusHandle = keyboard.ToInt64(),
            Text = text,
            CaretOffset = caretOffset,
            CaretRect = caretRect.IsEmpty ? fieldRect : caretRect,
            CaretIsEstimated = caretRect.IsEmpty,
            CaretSource = source,
            FieldRect = fieldRect,
            IsSingleLine = singleLine,
            IsTextFieldRole = editLike && !IsMultiLineEdit(info, singleLine, text),
            IsSecure = isSecure,
            HostIsPredicting = !isSecure && (ct == ControlType.ComboBox && HasExpandedChoices(element)
                || standardEdit && native.HasExpandedChoices()),
            IsOffscreen = info.IsOffscreen,
            HasSelection = hasSelection,
            FieldId = fieldId,
            Label = label,
            HelpText = helpText,
            AutomationId = info.AutomationId ?? string.Empty,
            ClassName = info.ClassName ?? string.Empty,
            WindowTitle = title,
            NativeWindowHandle = info.NativeWindowHandle,
            ForegroundWindowHandle = foreground.ToInt64(),
            BrowserDocumentKey = documentKey,
            AppDisplayName = names.Display,
            ImeLanguageId = ImeState.ConvertingLanguage(),
            HostFontName = font.Name,
            HostFontSizePt = font.SizePt,
            HostFontWeight = font.Weight,
            HostIsItalic = font.Italic,
            HostHasDarkBackground = font.DarkBackground,
            CaretLineRect = sample.LineRect,
            SampleText = sample.Text,
            SampleWidthPx = sample.WidthPx,
        };
        if (standardEdit && !hasSelection && caretRect.IsEmpty)
        {
            var box = ImeState.EditorCaret(field);
            if (FieldReads.IsUsableCaret(box, fieldRect))
                field = field with { CaretRect = box, CaretIsEstimated = false, CaretSource = CaretGeometrySource.Win32Editor };
        }
        if (caret is not null && caretOffset == 0 && text.Length > 0)
        {
            field = FieldReads.WithoutEmptyWebHint(field, () => ConfirmsValue(element, cached, ""),
                limit => ReadWebHintDocument(element, field, runtimeId, limit));
            if (runtimeId is { Length: > 0 } && FieldReads.MayHaveComposerBreak(field) && ConfirmsValue(element, cached, text))
                field = field with { SingleBreakValueConfirmed = true };
        }
        else if (caret is not null && caretOffset > 0 && caretOffset == text.Length - 1)
            field = WithoutExtraWebBreak(element, field, runtimeId);
        if (styleCaret is not null && field.NativeWindowHandle != 0 && !field.IsOffscreen && !field.CaretIsEstimated)
        {
            var system = ImeState.EditorCaret(field);
            field = WithEditorCaret(field, system);
            if (!system.IsEmpty && field.CaretSource is CaretGeometrySource.UiaActiveCaret or CaretGeometrySource.UiaSelection
                && Math.Abs(field.CaretRect.Height - system.Height) > 2)
                field = FieldReads.WithLineBand(field, system, ReadAdjacentRect(styleCaret, before: true, sample.LineRect));
        }
        return SmartComposePolicy.Apply(field);
    }

    // The first RichEdit line can include the document's top padding in both
    // UIA ranges. Use the focused system caret's vertical extent only when its
    // insertion column and lower edge corroborate the same UIA position.
    internal static FocusedField WithEditorCaret(FocusedField field, ScreenRect native)
    {
        var uia = field.CaretRect;
        if (!EditorCapabilities.CanMeasureSystemCaret(field) || field.IsSecure || field.HasSelection || field.IsOffscreen
            || field.CaretIsEstimated || field.CaretSource == CaretGeometrySource.UiaAdjacentText
            || native.Height < 6 || native.Width > native.Height
            || !FieldReads.IsUsableCaret(native, field.FieldRect)
            || Math.Abs(native.X - uia.X) > 2 || Math.Abs(native.Bottom - uia.Bottom) > 2
            || native.Y <= uia.Y + 1 || native.Height >= uia.Height) return field;
        return field with
        {
            CaretRect = uia with { Y = native.Y, Height = native.Height },
            CaretSource = CaretGeometrySource.Win32Editor,
        };
    }

    // Chromium can expose one extra LF after the caret on the last empty line.
    // Never discard a real line break. The editor value must equal the entire
    // prefix, including the line break the user typed.
    internal static FocusedField WithoutExtraWebBreak(AutomationElement element, FocusedField field, int[]? runtimeId)
    {
        if (field.CaretOffset != field.Text.Length - 1 || !field.Text.EndsWith("\n\n", StringComparison.Ordinal)
            || field.CaretOffset >= PrecedingTextReads.Kept - 1 || field.IsSingleLine || field.HasSelection
            || field.IsSecure || field.IsOffscreen || field.HostIsPredicting || field.FieldId.Length == 0
            || string.IsNullOrEmpty(field.BrowserDocumentKey) || !field.Capabilities.WebText)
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
            AutomationElement fresh;
            if (field.KeyboardFocusHandle == 0) fresh = element.GetUpdatedCache(FocusCache);
            else
            {
                using (FocusCache.Activate())
                {
                    if (AutomationElement.FocusedElement is not { } active) return null;
                    fresh = active;
                }
            }
            var info = fresh.Cached;
            if (info.ProcessId <= 0 || info.ProcessId != field.ProcessId || !runtimeId.AsSpan().SequenceEqual(fresh.GetRuntimeId())
                || info.IsPassword || info.IsOffscreen || !info.IsEnabled || !fresh.Current.HasKeyboardFocus
                || (info.AutomationId ?? "") != field.AutomationId
                || SecureFieldDetector.IsProtected(info.AutomationId, info.Name, info.HelpText, info.LocalizedControlType)
                || (info.Name ?? "") != field.Label || (info.HelpText ?? "") != field.HelpText
                || !IsEditableField(fresh, info, cached: true)
                || fresh.GetCachedPattern(TextPattern.Pattern) is not TextPattern pattern
                || pattern.GetSelection() is not [var caret] || caret.GetText(1).Length != 0) return null;
            var head = pattern.DocumentRange.Clone();
            head.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
            string prefix = field.PrecedingText;
            if (head.GetText(prefix.Length + 1) != prefix) return null;
            if (prefix.Length != 0 && (info.ControlType != ControlType.Edit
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

    /// <summary>A line sample longer than this is not read. Its width says no more than a shorter one.</summary>
    private const int MaxSampleChars = 400;

    /// <summary>Multiple carets cannot be represented by one insertion point.</summary>
    private static TextPatternRange? ReadCaretRange(TextPattern? textPattern)
    {
        try
        {
            return textPattern?.GetSelection() is { Length: 1 } selections ? selections[0] : null;
        }
        catch (Exception) { return null; }
    }

    private static bool HasExpandedChoices(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var raw)
                && raw is ExpandCollapsePattern picker
                && picker.Current.ExpandCollapseState is ExpandCollapseState.Expanded or ExpandCollapseState.PartiallyExpanded;
        }
        catch (ElementNotAvailableException) { return true; }
    }

    private (string Text, int Offset, bool Selected)? ReadTextAndCaret(
        TextPattern? textPattern, TextPatternRange? selection, string fieldId)
    {
        // TextPattern is preferred because it gives the caret as a selection.
        if (textPattern is not null && selection is not null)
        {
            try
            {
                bool hasSelection = selection.GetText(1).Length > 0;
                var (before, after) = ReadAroundSelection(textPattern.DocumentRange, selection, fieldId);
                return (before + after, before.Length, hasSelection);
            }
            catch (Exception) { /* fall through */ }
        }

        return null;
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

    private readonly record struct HostFont(string? Name, double? SizePt, int? Weight, bool? Italic, bool? DarkBackground);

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
                font.Weight ?? fromSample.Weight, font.Italic ?? fromSample.Italic, font.DarkBackground ?? fromSample.DarkBackground);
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
        var dark = DarkBackground(Attribute(range, TextPattern.ForegroundColorAttribute),
            Attribute(range, TextPattern.BackgroundColorAttribute));
        return new HostFont(string.IsNullOrWhiteSpace(name) ? null : name, size, weight, italic, dark);
    }

    // UIA supplies COLORREF values. Reject mixed, automatic or low-contrast
    // pairs rather than treating a provider's default pair of zeros as black.
    internal static bool? DarkBackground(object? foreground, object? background)
    {
        if (foreground is not int fg || background is not int bg || (uint)fg > 0xffffff || (uint)bg > 0xffffff) return null;
        static int Luma(int c) => (299 * (c & 255) + 587 * (c >> 8 & 255) + 114 * (c >> 16 & 255)) / 1000;
        int delta = Luma(fg) - Luma(bg);
        return Math.Abs(delta) < 64 ? null : delta > 0;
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

    private static ScreenRect ReadAdjacentRect(TextPatternRange caret, bool before, ScreenRect finalSpaceLine = default)
    {
        try
        {
            var neighbor = caret.Clone();
            var endpoint = before ? TextPatternRangeEndpoint.Start : TextPatternRangeEndpoint.End;
            int distance = before ? -1 : 1;
            if (neighbor.MoveEndpointByUnit(endpoint, TextUnit.Character, distance) != distance) return ScreenRect.Empty;
            string text = neighbor.GetText(8);
            if (text.Contains('\r') || text.Contains('\n') || TextDirectionDetector.IsRightToLeft(text)
                || neighbor.GetBoundingRectangles() is not { Length: 1 } rects) return ScreenRect.Empty;
            var bounds = ToScreenRect(rects[0]);
            if (!string.IsNullOrWhiteSpace(text)) return bounds;
            return text == " " && MeasuredFinalSpace(bounds, finalSpaceLine) ? bounds : ScreenRect.Empty;
        }
        catch (Exception) { return ScreenRect.Empty; }
    }

    // A collapsed range can have no box. The line and the actual trailing space
    // must independently agree. Never infer an edge from the provider's name.
    internal static bool AllowsMeasuredSpace(string text, int offset, string? line, ScreenRect bounds, ScreenRect field) =>
        offset == text.Length && text.EndsWith(' ') && line == text && !string.IsNullOrWhiteSpace(text)
        && !TextDirectionDetector.IsRightToLeft(text) && FieldReads.ContainsLine(field, bounds);

    // A scrolled Chromium input can omit the collapsed range, yet give the
    // final space its own measured box. Never infer this from a line alone.
    internal static bool MeasuredFinalSpace(ScreenRect space, ScreenRect line) =>
        !space.IsEmpty && !line.IsEmpty && space.Width < line.Width && space.Width <= space.Height
        && Math.Abs(space.Right - line.Right) <= 1 && Math.Abs(space.Y - line.Y) <= 1
        && Math.Abs(space.Bottom - line.Bottom) <= 1;

    private static ScreenRect ToScreenRect(System.Windows.Rect r) =>
        new(r.X, r.Y, r.Width, r.Height);

}
