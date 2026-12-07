using System.Globalization;
using System.Windows.Markup;
using System.Windows.Media;

namespace Cotabby.App.Overlay;

internal static class WindowsFontFamilies
{
    private static readonly XmlLanguage[] ChineseNames =
    [
        XmlLanguage.GetLanguage("zh-Hans"), XmlLanguage.GetLanguage("zh-CN"),
        XmlLanguage.GetLanguage("zh-SG"), XmlLanguage.GetLanguage("zh"),
    ];
    private static readonly XmlLanguage EnglishName = XmlLanguage.GetLanguage("en-US");

    private static readonly Lazy<Dictionary<string, FontFamily>> Installed = new(() =>
        Fonts.SystemFontFamilies.DistinctBy(family => family.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(family => family.Source, StringComparer.OrdinalIgnoreCase));

    /// <summary>Matches a saved family against the fonts Windows exposes to WPF.</summary>
    public static FontFamily? Find(string? source) =>
        string.IsNullOrWhiteSpace(source) ? null : Installed.Value.GetValueOrDefault(source);

    /// <summary>Uses a stable family source as the value and the Windows display name as the label.</summary>
    public static IEnumerable<(string Value, string Label)> Options(CultureInfo culture) =>
        Installed.Value.Values
            .Select(family => (Value: family.Source, Label: DisplayName(family, culture)))
            .OrderBy(option => option.Label, StringComparer.Create(culture, ignoreCase: true));

    private static string DisplayName(FontFamily family, CultureInfo culture)
    {
        if (culture.Name == "zh-Hans")
        {
            foreach (var language in ChineseNames)
            {
                if (family.FamilyNames.TryGetValue(language, out var name)) return name;
            }
        }
        return family.FamilyNames.TryGetValue(EnglishName, out var english) ? english : family.Source;
    }
}
