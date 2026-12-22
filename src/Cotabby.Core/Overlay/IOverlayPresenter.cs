using Cotabby.Core.Focus;

namespace Cotabby.Core.Overlay;

/// <summary>
/// Surface that displays ghost text near the caret. Core only writes to it, so the coordinator
/// can be tested without a real window.
/// </summary>
public interface IOverlayPresenter
{
    /// <summary>
    /// UTF-16 length of the drawn source prefix, ending at a text-element boundary. Null means
    /// the full offered text is drawn. Acceptance must never take text after this boundary.
    /// </summary>
    int? VisiblePrefixLength => null;

    /// <summary>True if another window now covers the caret or displayed inline suggestion.</summary>
    bool IsObscured => false;

    /// <summary>
    /// Bind a visibility check to the layout being published. The returned
    /// function runs on the keyboard thread and must not call UI objects.
    /// </summary>
    Func<bool> CapturePressVisibility() => () => !IsObscured;

    /// <summary>
    /// Show ghost text at the given screen rect. Replaces any visible text. The field the anchor was
    /// read from, when given, lets the ghost take the host's font. Returns false if the requested
    /// presentation has no visible layout. Suggestion callers use the presenter's UI context.
    /// </summary>
    bool Show(string text, ScreenRect anchor, OverlayStyle style = OverlayStyle.Inline, FocusedField? field = null);

    /// <summary>Update the text at the last anchor. Returns false if nothing can be drawn.</summary>
    bool Update(string text);

    /// <summary>Hide the overlay if visible.</summary>
    void Hide();
}
