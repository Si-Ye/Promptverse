using System.Globalization;

namespace Cotabby.App.Settings;

public enum InterfaceLanguage
{
    System,
    SimplifiedChinese,
    English,
}

public static class UiCulture
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en");
    private static readonly CultureInfo SimplifiedChinese = CultureInfo.GetCultureInfo("zh-Hans");

    public static CultureInfo Resolve(InterfaceLanguage choice, CultureInfo systemCulture)
    {
        if (choice == InterfaceLanguage.English) return English;
        if (choice == InterfaceLanguage.SimplifiedChinese) return SimplifiedChinese;

        // For example, zh-CN and zh-SG have zh-Hans in their parent chain.
        for (var culture = systemCulture; culture.Name.Length > 0; culture = culture.Parent)
        {
            if (culture.Equals(SimplifiedChinese)) return SimplifiedChinese;
        }
        return English;
    }
}
