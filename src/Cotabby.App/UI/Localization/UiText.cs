using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using Cotabby.App.Settings;

namespace Cotabby.App.UI.Localization;

/// <summary>The interface culture is separate from Windows regional formats and model languages.</summary>
internal sealed class UiText : INotifyPropertyChanged
{
    public static UiText Current { get; } = new();

    public CultureInfo Culture { get; private set; } =
        UiCulture.Resolve(InterfaceLanguage.System, CultureInfo.CurrentUICulture);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Apply(InterfaceLanguage choice)
    {
        var culture = UiCulture.Resolve(choice, CultureInfo.CurrentUICulture);
        if (Culture.Equals(culture)) return;
        Culture = culture;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Culture)));
    }

    public static string T(string english) => Translate(english, Current.Culture);

    public static string F(string english, params object?[] args) =>
        string.Format(Current.Culture, T(english), args);

    internal static Binding Bind(string english) => new(nameof(Culture))
    {
        Source = Current,
        Mode = BindingMode.OneWay,
        Converter = TextConverter.Instance,
        ConverterParameter = english,
        FallbackValue = english,
    };

    private static string Translate(string english, CultureInfo culture) =>
        culture.Name == "zh-Hans" && ChineseStrings.Values.TryGetValue(english, out var translated)
            ? translated
            : english;

    private sealed class TextConverter : IValueConverter
    {
        public static TextConverter Instance { get; } = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            Translate((string)parameter, (CultureInfo)value);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}

/// <summary>Localizes XAML text and keeps it in step with language changes.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocalizedExtension(string english) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Bind(english).ProvideValue(serviceProvider);
}
