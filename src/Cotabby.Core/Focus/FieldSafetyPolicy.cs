using System.Globalization;
using Cotabby.Core.Context;
using System.Text;

namespace Cotabby.Core.Focus;

/// <summary>Metadata of one control only. This type deliberately cannot carry an editor value.</summary>
public readonly record struct FieldMetadata(string? Id, string? Name, string? Help, string? Role = null)
{
    public override string ToString() => nameof(FieldMetadata);
}

public enum FieldSafetyDecision { Uncertain, Protected, Allowed }

/// <summary>
/// An allow decision is local to this observation. It neither grants access to another
/// data source nor overrides a blocked app, a selection, composition or a stale target.
/// </summary>
public static class FieldSafetyPolicy
{
    public static FieldSafetyDecision BeforeRead(FieldMetadata metadata, bool entry, bool? password = false)
    {
        if (password is true) return FieldSafetyDecision.Protected;
        if (entry && password is null) return FieldSafetyDecision.Uncertain;
        if (!FieldMetadataNormalizer.TryFold(metadata, out var folded)) return FieldSafetyDecision.Uncertain;
        if (SecureFieldDetector.ContainsSecret(folded)
            || entry && CredentialFieldDetector.NamesAccount(folded))
            return FieldSafetyDecision.Protected;
        return FieldSafetyDecision.Allowed;
    }

    public static FieldSafetyDecision Evaluate(FocusedField field)
    {
        if (field.ProcessId <= 0) return FieldSafetyDecision.Uncertain;
        var result = BeforeRead(new(field.AutomationId, field.Label, field.HelpText), field.IsTextFieldRole, field.IsSecure);
        // Only an already authorized snapshot can be checked for an address being typed.
        if (result == FieldSafetyDecision.Allowed && field.IsTextFieldRole
            && CredentialFieldDetector.LooksLikeAddressEntry(field.Text))
            return FieldSafetyDecision.Protected;
        return result;
    }

    public static bool Allows(FocusedField field) => Evaluate(field) == FieldSafetyDecision.Allowed;

    /// <summary>Identity alone is insufficient when a host reuses an editor for another purpose.</summary>
    public static bool SameTarget(FocusedField previous, FocusedField current) =>
        SameContext(previous, current) && Allows(previous) && Allows(current);

    /// <summary>Compare the destination without inspecting either text value.</summary>
    public static bool SameContext(FocusedField previous, FocusedField current) =>
        previous.VisitId == current.VisitId && previous.IsSameField(current) && previous.ProcessName == current.ProcessName
        && previous.AutomationId == current.AutomationId && previous.Label == current.Label
        && previous.HelpText == current.HelpText && previous.ClassName == current.ClassName
        && previous.BrowserDocumentKey == current.BrowserDocumentKey
        && (previous.WindowTitle == current.WindowTitle
            || ScreenContextSource.TitleKey(previous.WindowTitle) == ScreenContextSource.TitleKey(current.WindowTitle));
}

internal static class FieldMetadataNormalizer
{
    // Limit work on malformed or unexpectedly large provider strings. Never decide on a truncated prefix.
    private const int Limit = 4096;

    internal static bool TryFold(FieldMetadata source, out FieldMetadata result)
    {
        result = default;
        try
        {
            if (!TryFold(source.Id, out string? id) || !TryFold(source.Name, out string? name)
                || !TryFold(source.Help, out string? help) || !TryFold(source.Role, out string? role)) return false;
            result = new(id, name, help, role);
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    private static bool TryFold(string? value, out string? folded)
    {
        folded = value;
        if (string.IsNullOrEmpty(value)) return true;
        if (value.Length > Limit) return false;
        if (value.All(char.IsAscii)) return true;
        var s = value.Normalize(NormalizationForm.FormKC);
        if (s.Length > Limit) return false;
        // Format controls may be embedded in either half of a word.
        folded = s.Any(IsFormat) ? new string(s.Where(c => !IsFormat(c)).ToArray()) : s;
        return true;
    }

    private static bool IsFormat(char c) => char.GetUnicodeCategory(c) == UnicodeCategory.Format;

    internal static IEnumerable<string> Words(string text)
    {
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!char.IsLetterOrDigit(c))
            {
                if (i > start) yield return text[start..i].ToLowerInvariant();
                start = i + 1;
            }
            else if (i > start && (char.IsAscii(c) != char.IsAscii(text[i - 1])
                || char.IsAsciiLetterUpper(c) && (char.IsAsciiLetterLower(text[i - 1])
                    || i + 1 < text.Length && char.IsAsciiLetterLower(text[i + 1]))))
            {
                yield return text[start..i].ToLowerInvariant();
                start = i;
            }
        }
        if (start < text.Length) yield return text[start..].ToLowerInvariant();
    }
}
