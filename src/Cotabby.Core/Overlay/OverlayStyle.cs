using Cotabby.Core.Focus;

namespace Cotabby.Core.Overlay;

/// <summary>How a suggestion is drawn.</summary>
public enum OverlayStyle
{
    /// <summary>Ghost text that continues the line at the caret.</summary>
    Inline,

    /// <summary>A card under the caret.</summary>
    Popup,

    /// <summary>A card under the caret that offers a spelling fix.</summary>
    Correction,

    /// <summary>Inline where it fits, with a card available in Auto mode.</summary>
    InlineWithFallback,
}

/// <summary>Where the user wants suggestions drawn.</summary>
public enum SuggestionDisplayMode
{
    Auto,
    Inline,
    Popup,
}

/// <summary>Picks the overlay style for a suggestion. Mirrors the macOS render mode policy.</summary>
public static class OverlayStylePolicy
{
    public static OverlayStyle? StyleFor(SuggestionDisplayMode mode, FocusedField field, bool isCorrection)
    {
        // A card still needs a real insertion point. A field-sized estimate can place it in
        // unrelated content, and an off-field anchor is stale after scrolling or moving windows.
        if (field.IsSecure || field.IsOffscreen || field.CaretIsEstimated || field.Capabilities.Composing
            || !FieldReads.IsUsableCaret(FieldReads.NormalizeCaret(field.CaretRect), field.FieldRect)) return null;
        if (isCorrection) return OverlayStyle.Correction;
        if (mode == SuggestionDisplayMode.Popup) return OverlayStyle.Popup;
        // A guessed caret or existing text on the same row cannot carry inline ghost text.
        if (field.CaretSource == CaretGeometrySource.LineBand || !IsCaretAtEndOfLine(field))
        {
            return mode == SuggestionDisplayMode.Inline ? null : OverlayStyle.Popup;
        }
        return mode == SuggestionDisplayMode.Inline ? OverlayStyle.Inline : OverlayStyle.InlineWithFallback;
    }

    private static bool IsCaretAtEndOfLine(FocusedField field)
    {
        foreach (char c in field.TrailingText)
        {
            if (c is '\n' or '\r') return true;
            if (!char.IsWhiteSpace(c)) return false;
        }
        return true;
    }
}
