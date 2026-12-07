using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Cotabby.App.Overlay;
using Cotabby.App.UI.Localization;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Controls;

/// <summary>Filters installed fonts without changing the saved font until a result is chosen.</summary>
public partial class FontPicker : UserControl
{
    private readonly (string Value, string Label)[] _fonts;
    private (string Value, string Label)[] _matches = [];
    private string _selected = "";

    public FontPicker()
    {
        _fonts = [("", T("Automatic")), .. WindowsFontFamilies.Options(UiText.Current.Culture)];
        InitializeComponent();
        CurrentFont.Text = _fonts[0].Label;
        Filter();
    }

    internal event Action<string>? Chosen;

    internal void ShowSelection(string value)
    {
        _selected = WindowsFontFamilies.Find(value)?.Source ?? "";
        CurrentFont.Text = _fonts.First(font => font.Value == _selected).Label;
        if (!FontPopup.IsOpen && FontSearch.Text.Length == 0) SelectCurrent();
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        SelectCurrent();
        Dispatcher.BeginInvoke(() =>
        {
            if (!FontPopup.IsOpen) return;
            FontSearch.Focus();
            ScrollToSelection();
        }, DispatcherPriority.Input);
    }

    private void OnClosed(object? sender, EventArgs e) => FontSearch.Clear();

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (FontList is not null) Filter();
    }

    private void Filter()
    {
        var query = FontSearch.Text.Trim();
        _matches = query.Length == 0 ? _fonts : _fonts.Where(font => Matches(font, query)).ToArray();
        FontList.ItemsSource = _matches.Select(font => font.Label).ToArray();
        FontList.Visibility = Ui.Shown(_matches.Length > 0);
        EmptyResults.Visibility = Ui.Shown(_matches.Length == 0);
        if (query.Length == 0) SelectCurrent();
        else if (_matches.Length > 0) FontList.SelectedIndex = 0;
        ScrollToSelection();
    }

    private static bool Matches((string Value, string Label) font, string query)
    {
        return Contains(font.Label) || Contains(font.Value) ||
            WindowsFontFamilies.Find(font.Value)?.FamilyNames.Values.Any(Contains) == true;

        bool Contains(string text) => text.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void SelectCurrent() => FontList.SelectedIndex = Array.FindIndex(_matches, font => font.Value == _selected);

    private void ScrollToSelection()
    {
        if (FontList.SelectedItem is { } selected) FontList.ScrollIntoView(selected);
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Up or Key.Down)) return;
        if (_matches.Length > 0)
        {
            int step = e.Key == Key.Down ? 1 : -1;
            FontList.SelectedIndex = Math.Clamp(FontList.SelectedIndex + step, 0, _matches.Length - 1);
            ScrollToSelection();
        }
        e.Handled = true;
    }

    private void OnPopupKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Choose(FontList.SelectedIndex);
        else if (e.Key == Key.Escape) Close();
        else return;

        e.Handled = true;
    }

    private void OnFontClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FontList, source) is ListBoxItem item)
        {
            Choose(FontList.ItemContainerGenerator.IndexFromContainer(item));
        }
    }

    private void Choose(int index)
    {
        if (index < 0 || index >= _matches.Length) return;
        string value = _matches[index].Value;
        Close();
        Chosen?.Invoke(value);
    }

    private void Close()
    {
        FontPopup.IsOpen = false;
        FontSearch.Clear();
        Trigger.Focus();
    }
}
