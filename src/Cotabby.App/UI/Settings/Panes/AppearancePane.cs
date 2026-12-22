using Cotabby.Core.Support;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Cotabby.App.Overlay;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Overlay;
using Cotabby.Core.Overlay.Font;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class AppearancePane
{
    // The ranges and steps match the macOS app.
    private const double MinOpacity = SettingsValues.MinOpacity;
    private const double MinSize = SettingsValues.MinSizeMultiplier;
    private const double MaxSize = SettingsValues.MaxSizeMultiplier;
    private const double FastestFade = SettingsValues.MinFadeSeconds;
    private const double SlowestFade = SettingsValues.MaxFadeSeconds;
    private const double PreviewFontSize = 16;

    /// <summary>Half dark and half light, which reads as following the system theme.</summary>
    private static readonly Brush AutomaticFill = new LinearGradientBrush(
        [
            new GradientStop(Color.FromRgb(0x3A, 0x3A, 0x3A), 0.5),
            new GradientStop(Color.FromRgb(0xD6, 0xD6, 0xD6), 0.5),
        ],
        new Point(0, 0), new Point(1, 0));

    public static SettingsPane Build(Rows r) => new(T("Appearance"), "\uE790", T("Ghost text style and display"),
        new SettingsCard(T("Preview"),
            Rows.Custom(Preview(r.Context)),
            r.Combo(T("Interface Language"), T("Choose the language used in Settings, the system tray, and the welcome guide."),
                [(InterfaceLanguage.System, T("Follow system")),
                 (InterfaceLanguage.SimplifiedChinese, "简体中文"),
                 (InterfaceLanguage.English, "English")],
                s => s.InterfaceLanguage, (s, v) => s.InterfaceLanguage = v)
                .Tagged("interface language locale display 界面语言 显示语言")),
        new SettingsCard(T("Display"),
            r.Segmented(T("Suggestion Style"),
                T("Inline only shows completions that can be drawn as ghost text. Popup uses a card. Auto uses a card when inline placement is unavailable."),
                [
                    (SuggestionDisplayMode.Auto, T("Auto")),
                    (SuggestionDisplayMode.Inline, T("Inline")),
                    (SuggestionDisplayMode.Popup, T("Popup")),
                ],
                s => s.DisplayMode, (s, v) => s.DisplayMode = v)
                .Tagged("mirror card ghost overlay render mode position"),
            r.Toggle(T("Show Suggestions While Generating"),
                T("Reveal ghost text token by token as the model writes it, and let you accept early. Off shows each suggestion once it's fully written."),
                s => s.StreamWhileGenerating, (s, v) => s.StreamWhileGenerating = v)
                .Tagged("stream streaming live tokens progressive incremental early partial typewriter"),
            r.Toggle(T("Fade In Suggestions"),
                T("Let a new suggestion fade in smoothly instead of appearing all at once."),
                s => s.FadeInSuggestions, (s, v) => s.FadeInSuggestions = v)
                .Tagged("animation animate transition smooth appear instant motion"),
            // The slider runs from slow to fast, so its value is the duration mirrored inside the range.
            r.Slider(T("Fade Speed"), T("Drag right to make a new suggestion fade in more quickly."),
                FastestFade, SlowestFade, 0.05, v => $"{Mirror(v) * 1000:0} ms",
                s => Mirror(s.FadeInSeconds), (s, v) => s.FadeInSeconds = Mirror(v))
                .Tagged("duration faster slower quick animation")
                .VisibleWhen(s => s.FadeInSuggestions),
            r.Toggle(T("Show Accept-Key Hint"),
                T("Show the accept-key badge next to the ghost text so you remember which key inserts it."),
                s => s.ShowAcceptanceHint, (s, v) => s.ShowAcceptanceHint = v)
                .Tagged("badge keycap tip label tab")),
        new SettingsCard(T("Ghost Text"),
            FontSelection(r),
            Rows.Custom(FontPreview(r.Context)),
            r.Stacked(T("Ghost Text Color"),
                T("The color of the inline suggestion. Automatic adapts to light and dark."), Swatches(r.Context))
                .Tagged("theme dark light tint highlight shade"),
            r.Slider(T("Ghost Text Opacity"), T("How faint the inline suggestion looks before you accept it."),
                MinOpacity, 1.0, 0.1, v => $"{v * 100:0}%",
                s => s.GhostTextOpacity, (s, v) => s.GhostTextOpacity = v)
                .Tagged("transparency fade alpha translucent dim brightness visibility"),
            r.Slider(T("Ghost Text Size"),
                T("Fine-tune how large suggestions appear. Lower it if the ghost text looks too big."),
                MinSize, MaxSize, 0.1, v => $"{v * 100:0}%",
                s => s.GhostTextSizeMultiplier, (s, v) => s.GhostTextSizeMultiplier = v)
                .Tagged("font scale bigger smaller larger zoom multiplier"),
            // Each limit pushes the other along so the floor never sits above the ceiling.
            r.Slider(T("Smallest Ghost Text"),
                T("Suggestions never render below this size, even in fields that report tiny text."),
                GhostFontSizeLimits.MinimumFloor, GhostFontSizeLimits.MaximumFloor, 1, v => $"{v:0}",
                s => s.GhostFontSizeFloor,
                (s, v) => (s.GhostFontSizeFloor, s.GhostFontSizeCeiling) = (v, Math.Max(s.GhostFontSizeCeiling, v)))
                .Tagged("smallest minimum floor limit min tiny too small point size clamp font"),
            r.Slider(T("Largest Ghost Text"),
                T("Suggestions never render above this size, even in fields with very large text."),
                GhostFontSizeLimits.MinimumCeiling, GhostFontSizeLimits.MaximumCeiling, 1, v => $"{v:0}",
                s => s.GhostFontSizeCeiling,
                (s, v) => (s.GhostFontSizeCeiling, s.GhostFontSizeFloor) = (v, Math.Min(s.GhostFontSizeFloor, v)))
                .Tagged("largest maximum ceiling cap limit max too big oversized point size clamp font")),
        AlignmentCard.Build(r));

    private static double Mirror(double fade) => Math.Round(FastestFade + SlowestFade - fade, 2);

    private static SettingsRow FontSelection(Rows rows)
    {
        var picker = new FontPicker();
        var context = rows.Context;
        picker.Chosen += value => context.Change(s => s.GhostFontFamily = value);
        context.OnRefresh(() => picker.ShowSelection(context.Settings.GhostFontFamily));
        return rows.Labeled(T("Ghost Text Font"),
            T("Choose an installed Windows font. Automatic matches the input field for inline suggestions."), picker)
            .Tagged("font family typeface windows 灰字 字体 字体种类");
    }

    private static Border Preview(SettingsContext context)
    {
        var typed = new TextBlock { Text = T("This is how your "), VerticalAlignment = VerticalAlignment.Center };
        var ghost = new TextBlock { Text = T("suggestions will look"), VerticalAlignment = VerticalAlignment.Center };
        var hintLabel = Ui.Text("", "KeycapText");
        var hint = new Border { Margin = new Thickness(6, 0, 0, 0), Child = hintLabel }.Styled("Keycap");

        context.OnRefresh(() =>
        {
            var settings = context.Settings;
            ApplySample(ghost, settings);
            typed.FontSize = ghost.FontSize;
            hintLabel.Text = settings.AcceptWord.Label;
            hint.Visibility = Ui.Shown(settings.ShowAcceptanceHint && settings.AcceptWord.IsBound);
        });

        return PreviewFrame(new StackPanel { Orientation = Orientation.Horizontal, Children = { typed, ghost, hint } });
    }

    private static Border FontPreview(SettingsContext context)
    {
        var sample = new TextBlock { Text = "灰字字体预览 · Ghost text preview", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(sample, T("Ghost Text Font Preview"));
        context.OnRefresh(() => ApplySample(sample, context.Settings));
        var frame = PreviewFrame(sample);
        frame.Margin = new Thickness(0, 8, 0, 11);
        return frame;
    }

    internal static void ApplySample(TextBlock sample, AppSettings settings)
    {
        if (WindowsFontFamilies.Find(settings.GhostFontFamily) is { } family)
            sample.FontFamily = family;
        else
            sample.ClearValue(TextBlock.FontFamilyProperty);
        sample.FontSize = GhostFontSizeLimits.Clamped(
            PreviewFontSize * settings.GhostTextSizeMultiplier, settings.GhostFontSizeFloor, settings.GhostFontSizeCeiling);
        sample.Opacity = settings.GhostTextOpacity;
        if (GhostTextPalette.Resolve(settings.GhostTextColor) is { } color)
            sample.Foreground = new SolidColorBrush(color);
        else
            sample.Themed(TextBlock.ForegroundProperty, "TextSecondary");
    }

    internal static Border PreviewFrame(UIElement child) =>
        new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 11, 0, 11),
            MinHeight = 48,
            Child = child,
        }.Themed(Border.BackgroundProperty, "InputBg").Themed(Border.BorderBrushProperty, "CardBorder");

    private static StackPanel Swatches(SettingsContext context)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        context.OnRefresh(() =>
        {
            panel.Children.Clear();
            foreach (var (id, label) in GhostTextPalette.Presets)
            {
                bool selected = string.Equals(context.Settings.GhostTextColor, id, StringComparison.OrdinalIgnoreCase);
                panel.Children.Add(Swatch(id, T(label), selected, () => context.Change(s => s.GhostTextColor = id)));
            }
        });
        return panel;
    }

    private static Grid Swatch(string id, string label, bool selected, Action choose)
    {
        var cell = new Grid
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(0, 0, 5, 0),
            Background = Brushes.Transparent,
            Cursor = Cursors.Hand,
            ToolTip = label,
        };
        if (selected)
        {
            cell.Children.Add(new Ellipse { Width = 24, Height = 24, StrokeThickness = 2 }
                .Themed(Shape.StrokeProperty, "AccentBrush"));
        }
        cell.Children.Add(new Ellipse
        {
            Width = 18,
            Height = 18,
            Fill = GhostTextPalette.Resolve(id) is { } color ? new SolidColorBrush(color) : AutomaticFill,
            // A faint outline keeps light swatches visible on white cards.
            Stroke = new SolidColorBrush(Color.FromArgb(0x30, 0x00, 0x00, 0x00)),
            StrokeThickness = 1,
        });
        cell.MouseLeftButtonUp += (_, _) => choose();
        return cell;
    }
}
