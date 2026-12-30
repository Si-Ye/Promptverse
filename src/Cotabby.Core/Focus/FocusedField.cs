namespace Cotabby.Core.Focus;

/// <summary>
/// A snapshot of the editable field holding focus, captured at one instant. A snapshot can be
/// stale by the time a caller acts on it, so read the field again before changing its text.
/// </summary>
public sealed record FocusedField
{
    /// <summary>Process id of the host app. Used for app-specific behavior toggles.</summary>
    public required int ProcessId { get; init; }

    /// <summary>Best-effort host process name without extension (e.g. <c>"chrome"</c>).</summary>
    public required string ProcessName { get; init; }

    /// <summary>Start of the continuous focus visit. A tracker without visit tracking supplies zero.</summary>
    public long VisitId { get; init; }

    /// <summary>Full text content of the field at snapshot time. May be empty.</summary>
    public required string Text { get; init; }

    /// <summary>Caret position as a UTF-16 offset into <see cref="Text"/>.</summary>
    public required int CaretOffset { get; init; }

    /// <summary>The text before the caret. A caret offset outside the text is clamped.</summary>
    public string PrecedingText => Text[..PrecedingLength];

    /// <summary>The text after the caret.</summary>
    public string TrailingText => Text[PrecedingLength..];

    /// <summary>The length of <see cref="PrecedingText"/>, without copying it out of <see cref="Text"/>.</summary>
    public int PrecedingLength => Math.Clamp(CaretOffset, 0, Text.Length);

    /// <summary>Caret screen rectangle in physical pixels (DPI-aware).</summary>
    public required ScreenRect CaretRect { get; init; }

    /// <summary>True when the host gave no caret rectangle and <see cref="CaretRect"/> is the field's own.</summary>
    public bool CaretIsEstimated { get; init; }

    /// <summary>The source of the insertion rectangle, for diagnosis without recording text.</summary>
    public CaretGeometrySource CaretSource { get; init; }

    /// <summary>Field bounding rectangle in physical pixels.</summary>
    public required ScreenRect FieldRect { get; init; }

    /// <summary>True if the field is single-line (input, search box, etc.).</summary>
    public required bool IsSingleLine { get; init; }

    /// <summary>
    /// True when the control type makes this a one-line input (an edit box or an editable combo
    /// box) rather than a document. A Win32 edit is judged by its style, so a tall one-line box
    /// still counts. Other edits hold several lines when their text breaks or they are several lines tall.
    /// </summary>
    public bool IsTextFieldRole { get; init; }

    /// <summary>True if the field is a password field, where suggestions must be suppressed.</summary>
    public required bool IsSecure { get; init; }

    /// <summary>True when the accessibility provider reports that the field is outside the visible viewport.</summary>
    public bool IsOffscreen { get; init; }

    /// <summary>True when a non-empty range of text is selected.</summary>
    public bool HasSelection { get; init; }

    /// <summary>Both text and value providers reported the sole line break of a blank composer.</summary>
    public bool SingleBreakValueConfirmed { get; init; }

    /// <summary>True while the host shows a prediction of its own at the caret, which is left out of <see cref="Text"/>.</summary>
    public bool HostIsPredicting { get; init; }

    /// <summary>
    /// Identity of the field within its process, stable while focus stays in it. Empty when the
    /// host gives none.
    /// </summary>
    public string FieldId { get; init; } = "";

    /// <summary>Accessible name of the field, usually its visible label or placeholder.</summary>
    public string Label { get; init; } = "";

    /// <summary>Help text or placeholder the host exposes for the field.</summary>
    public string HelpText { get; init; } = "";

    /// <summary>Automation id. In Chromium hosts this is the DOM id.</summary>
    public string AutomationId { get; init; } = "";

    /// <summary>Class name. In Chromium hosts this is the DOM class list.</summary>
    public string ClassName { get; init; } = "";

    /// <summary>The editable control reported by UI Automation, or zero when unavailable.</summary>
    public int NativeWindowHandle { get; init; }

    /// <summary>The foreground window whose title was read for this snapshot.</summary>
    public long ForegroundWindowHandle { get; init; }

    /// <summary>The native keyboard target, including for a virtual UIA editor.</summary>
    public long KeyboardFocusHandle { get; init; }

    public EditorCapabilities Capabilities { get; init; }

    public bool HasBoundDocument => EditorCapabilities.HasBoundDocument(this);
    public bool HasWebText => Capabilities.WebText || !string.IsNullOrEmpty(BrowserDocumentKey);
    public bool MatchesBoundDocument(FocusedField live) => EditorCapabilities.SameDocument(this, live);

    /// <summary>The app's name as its publisher gives it, such as "Google Chrome", or empty when unknown.</summary>
    public string AppDisplayName { get; init; } = "";

    /// <summary>
    /// Language of the input method when it is converting into its native script (a Japanese,
    /// Chinese or Korean input method in that mode), or 0 when keys reach the field as typed.
    /// </summary>
    public int ImeLanguageId { get; init; }

    /// <summary>Title of the window that holds the field.</summary>
    public string WindowTitle { get; init; } = "";

    /// <summary>Long titles distinguish documents locally, but never expand context shared with a prompt.</summary>
    public string ContextTitle => WindowTitle.Length <= 255 ? WindowTitle : string.Empty;

    /// <summary>Opaque identity of the enclosing web document, if the provider exposes one.</summary>
    public string? BrowserDocumentKey { get; init; }

    // What the host reports about the text just before the caret. Each value is null when the host
    // reports nothing or reports a mix, and the overlay then falls back to the caret height.

    /// <summary>Font family the host names. A web host may give a whole CSS font stack.</summary>
    public string? HostFontName { get; init; }

    /// <summary>Font size in typographic points, before any zoom the host applies.</summary>
    public double? HostFontSizePt { get; init; }

    /// <summary>Font weight, 100 to 900.</summary>
    public int? HostFontWeight { get; init; }

    public bool? HostIsItalic { get; init; }

    /// <summary>Light or dark when the editor exposes contrasting text and background colors.</summary>
    public bool? HostHasDarkBackground { get; init; }

    /// <summary>Bounds of the visual line holding the caret, in physical pixels.</summary>
    public ScreenRect CaretLineRect { get; init; }

    /// <summary>Text from the start of the caret's line up to the caret.</summary>
    public string? SampleText { get; init; }

    /// <summary>Width the host painted <see cref="SampleText"/> at, in physical pixels.</summary>
    public double? SampleWidthPx { get; init; }

    /// <summary>True when <paramref name="other"/> is the same field of the same process, whatever its text, title or caret.</summary>
    public bool IsSameField(FocusedField other) => ProcessId == other.ProcessId && FieldId == other.FieldId
        && ForegroundWindowHandle == other.ForegroundWindowHandle
        && NativeWindowHandle == other.NativeWindowHandle
        && Capabilities.Selection == other.Capabilities.Selection
        && Capabilities.WebText == other.Capabilities.WebText
        && KeyboardFocusHandle == other.KeyboardFocusHandle;
}

public enum CaretGeometrySource { Unknown, UiaSelection, UiaActiveCaret, UiaAdjacentText, Win32Editor, LineBand }

/// <summary>Screen rectangle in physical pixels.</summary>
public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public static ScreenRect Empty => default;
    public bool IsEmpty => Width <= 0 || Height <= 0;
}
