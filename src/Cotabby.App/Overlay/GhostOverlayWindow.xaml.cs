using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Cotabby.App.Settings;
using Cotabby.App.UI;
using Cotabby.Core.Context;
using Cotabby.Core.Focus;
using Cotabby.Core.Input;
using Cotabby.Core.Overlay;
using Cotabby.Core.Overlay.Font;
using Cotabby.Win32.Focus;
using Microsoft.Win32;

namespace Cotabby.App.Overlay;

/// <summary>
/// Transparent, topmost, click-through window that renders ghost text at the caret.
/// </summary>
public partial class GhostOverlayWindow : Window, IOverlayPresenter
{
    public int? VisiblePrefixLength { get; private set; } = 0;
    private bool _placementBlocked;
    public bool IsObscured => _field is not null && OverlayOcclusion.IsObscured(_field, _source?.Handle ?? 0);
    public Func<bool> CapturePressVisibility() => _field is { } field
        ? OverlayOcclusion.CapturePressVisibility((nint)field.ForegroundWindowHandle, _source?.Handle ?? 0, field.CaretRect)
        : static () => false;

    private const double FontSizePerCaretHeight = 0.78;
    private const double CardFontSize = 14;
    private const double CardGapPx = 4;
    private const double PointsToDips = 96.0 / 72.0;

    /// <summary>A band narrower than this many DIPs is not worth wrapping into.</summary>
    private const double MinimumWrapWidthDip = 120;

    private static readonly Thickness CardPadding = new(10, 6, 10, 6);
    private static readonly Color CorrectionColor = Color.FromRgb(0x22, 0xC5, 0x5E);
    private static readonly Color CardTextColor = Color.FromRgb(0xE8, 0xE8, 0xE8);
    private static readonly Brush CardFill = Frozen(Color.FromArgb(0xF2, 0x1E, 0x1E, 0x1E));
    private static readonly Brush CardStroke = Frozen(Color.FromRgb(0x4D, 0x4D, 0x4D));

    private readonly WpfGlyphMeasurer _measurer = new();
    private readonly FontFamily _defaultFamily;
    private FontFamily? _preferredFamily;

    private HwndSource? _source;
    private Color? _userColor;
    private double _opacity = 1.0;
    private double _sizeMultiplier = 1.0;
    private double _sizeFloor = GhostFontSizeLimits.DefaultFloor;
    private double _sizeCeiling = GhostFontSizeLimits.DefaultCeiling;
    private bool _fadeInEnabled;
    private Duration _fadeIn = Duration.Automatic;
    private OverlayStyle _requestedStyle;
    private OverlayStyle _style;

    // UIA flips between the real line height and a coarser fallback while a suggestion
    // is visible. Holding the larger reading keeps the ghost from shrinking mid-suggestion.
    private double _stableCaretHeightPx;

    // The field the current show was anchored in, when the caller passed one.
    private FocusedField? _field;
    // The host's face and size in DIPs before the user's size setting, or null for the default look.
    private (GhostFace Face, double Size)? _hostFont;
    // Keep a stable size while samples come and go within one field at one zoom.
    private string? _fontKey;
    private double _heldFontSize;
    private HostAdvanceFit _advanceFit = new();
    private AppSettings? _settings;
    private GhostAlignment _alignment;
    private ScreenRect _anchor;
    private string _suggestionText = "";
    // Physical pixels per DIP on the monitor under the anchor. The window is moved there before it
    // renders, so text is sized and placed with this scale and never with the one of the monitor
    // the window last sat on.
    private double _anchorScale = 1.0;
    private bool _rightToLeft;
    private bool _excludedFromCapture;

    public GhostOverlayWindow()
    {
        InitializeComponent();
        _defaultFamily = GhostText.FontFamily;
        Visibility = Visibility.Hidden;
        SourceInitialized += OnSourceInitialized;
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(ApplyPalette);
        ApplyPalette();
    }

    public void ApplyAppearance(AppSettings settings)
    {
        _settings = settings;
        var family = WindowsFontFamilies.Find(settings.GhostFontFamily);
        var alignment = settings.AlignmentFor(_field?.ProcessName);
        bool fontChanged = !ReferenceEquals(_preferredFamily, family) || _alignment != alignment
            || _sizeMultiplier != settings.GhostTextSizeMultiplier || _sizeFloor != settings.GhostFontSizeFloor
            || _sizeCeiling != settings.GhostFontSizeCeiling;
        _preferredFamily = family;
        _userColor = GhostTextPalette.Resolve(settings.GhostTextColor);
        _opacity = Math.Clamp(settings.GhostTextOpacity, 0.1, 1.0);
        _sizeMultiplier = Math.Clamp(settings.GhostTextSizeMultiplier, 0.5, 2.0);
        (_sizeFloor, _sizeCeiling) = GhostFontSizeLimits.Normalized(settings.GhostFontSizeFloor, settings.GhostFontSizeCeiling);
        _fadeInEnabled = settings.FadeInSuggestions && settings.FadeInSeconds > 0;
        _fadeIn = _fadeInEnabled
            ? new Duration(TimeSpan.FromSeconds(settings.FadeInSeconds))
            : Duration.Automatic;
        _fontKey = null;
        ApplyPalette();
        _excludedFromCapture = settings.ScreenContext;
        if (_source is not null) OverlayWindowInterop.SetExcludedFromCapture(_source.Handle, _excludedFromCapture);
        if (fontChanged && _suggestionText.Length > 0)
        {
            ApplyFont(_anchor);
            Render(_suggestionText);
        }
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _source = (HwndSource)PresentationSource.FromVisual(this)!;
        OverlayWindowInterop.MakeClickThrough(_source.Handle);
        OverlayWindowInterop.SetExcludedFromCapture(_source.Handle, _excludedFromCapture);
    }

    public bool Show(
        string text, ScreenRect anchor, OverlayStyle style = OverlayStyle.Inline, FocusedField? field = null)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Show(text, anchor, style, field));
            return true;
        }

        bool wasVisible = Visibility == Visibility.Visible;
        double scale = OverlayWindowInterop.DipScaleAt(anchor.X, anchor.Y);
        bool changedMonitorScale = scale != _anchorScale;
        // One physical pixel can come from rounding adjacent rows. A real change in
        // line height invalidates both the held maximum and earlier advance samples.
        if (changedMonitorScale || _field?.ProcessId != field?.ProcessId || _field?.FieldId != field?.FieldId
            || Math.Abs(anchor.Height - _anchor.Height) > 1)
        {
            _fontKey = null;
            _stableCaretHeightPx = 0;
        }
        bool backgroundChanged = field?.HostHasDarkBackground != _field?.HostHasDarkBackground;
        _field = field;
        if (backgroundChanged) ApplyPalette();
        _anchor = anchor;
        _anchorScale = scale;
        // A hidden window goes to the caret's monitor before it is laid out, so WPF measures the
        // text at that monitor's scale and no scale change arrives once it shows.
        if ((!wasVisible || changedMonitorScale) && _source is not null)
            OverlayWindowInterop.MoveTo(_source.Handle, anchor.X, anchor.Y);
        _rightToLeft = TextDirectionDetector.IsRightToLeft(field?.PrecedingText);
        TabKeycapLabel.Text = HintLabel(field?.ProcessName);
        _requestedStyle = style;
        UseStyle(FirstStyle);
        ApplyFont(anchor);
        if (!Render(text)) return false;
        // Shown once it is sized and placed, so it never appears where the last suggestion was.
        Visibility = Visibility.Visible;
        if (SuggestionFadeInPolicy.ShouldFadeIn(_fadeInEnabled, wasVisible, !SystemParameters.ClientAreaAnimation))
        {
            GhostRow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, _fadeIn));
        }
        return true;
    }

    /// <summary>Lays out the remaining text again at the last anchor until the next show moves it.</summary>
    public bool Update(string text)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Update(text));
            return true;
        }
        return Render(text);
    }

    public new void Hide()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(Hide);
            return;
        }
        VisiblePrefixLength = 0;
        _suggestionText = "";
        SetRows([""]);
        _stableCaretHeightPx = 0;
        Visibility = Visibility.Hidden;
    }

    private string HintLabel(string? processName) =>
        _settings is { ShowAcceptanceHint: true } s
            ? ShortcutResolver.HintLabel(
                processName, s.ShortcutOverrides, s.AcceptWord, s.DoubleTapAcceptsAll ? KeyBinding.Unbound : s.AcceptAll) ?? ""
            : "";

    private void UseStyle(OverlayStyle style)
    {
        if (_style == style) return;
        _style = style;
        ApplyPalette();
    }

    private OverlayStyle FirstStyle =>
        _requestedStyle == OverlayStyle.InlineWithFallback ? OverlayStyle.Inline : _requestedStyle;

    private void ApplyFont(ScreenRect anchor)
    {
        _alignment = _settings?.AlignmentFor(_field?.ProcessName) ?? default;
        // A card is not lined up with the host's text, so it keeps one readable size.
        if (_style != OverlayStyle.Inline)
        {
            UseDefaultFace();
            GhostText.FontSize = GhostFontSizeLimits.Clamped(CardFontSize * _sizeMultiplier, _sizeFloor, _sizeCeiling);
            return;
        }
        if (anchor.Height <= 1)
        {
            UseDefaultFace();
            GhostText.FontSize = InlineSize(CardFontSize);
            return;
        }

        if (_field is { } field && ReportsHostText(field) && ResolveHostFont(field, anchor) is { } font)
        {
            _hostFont = font;
            GhostText.FontFamily = _preferredFamily ?? _measurer.Family(font.Face.Family);
            GhostText.FontWeight = FontWeight.FromOpenTypeWeight(Math.Clamp(font.Face.Weight, 1, 999));
            GhostText.FontStyle = font.Face.Italic ? FontStyles.Italic : FontStyles.Normal;
            GhostText.FontSize = InlineSize(font.Size);
            // Ideal layout keeps the advances the match was measured with.
            TextOptions.SetTextFormattingMode(GhostText, TextFormattingMode.Ideal);
            return;
        }

        UseDefaultFace();
        _stableCaretHeightPx = Math.Max(_stableCaretHeightPx, anchor.Height);
        double caretHeightDip = _stableCaretHeightPx / Math.Max(_anchorScale, 0.1);
        GhostText.FontSize = InlineSize(caretHeightDip * FontSizePerCaretHeight, 1);
    }

    private double InlineSize(double size, int decimals = 2) =>
        Math.Round(GhostFontSizeLimits.Clamped(size * _sizeMultiplier + _alignment.Size, _sizeFloor, _sizeCeiling), decimals);

    private void UseDefaultFace()
    {
        _hostFont = null;
        GhostText.FontFamily = _preferredFamily ?? _defaultFamily;
        GhostText.FontWeight = FontWeights.Normal;
        GhostText.FontStyle = FontStyles.Normal;
        TextOptions.SetTextFormattingMode(GhostText, TextFormattingMode.Display);
    }

    private static bool ReportsHostText(FocusedField field) =>
        field.HostFontName is not null || field.HostFontSizePt is not null || field.SampleWidthPx is > 0;

    /// <summary>The host's face and size in DIPs, from what the host reported about its text.</summary>
    private (GhostFace Face, double Size)? ResolveHostFont(FocusedField field, ScreenRect anchor)
    {
        try
        {
            double scale = _anchorScale;
            _measurer.RequestedFamily = field.HostFontName;
            var resolution = GhostFontResolver.Resolve(new GhostFontInput
            {
                FontName = field.HostFontName,
                ReportedSize = field.HostFontSizePt * PointsToDips,
                Weight = field.HostFontWeight,
                Italic = field.HostIsItalic,
                CaretBoxHeight = field.CaretIsEstimated ? 0 : anchor.Height / scale,
                SampleText = field.SampleText,
                SampleWidth = field.SampleWidthPx / scale,
                Renderer = field.Capabilities.WebText
                    ? HostRenderer.Web
                    : HostRenderer.Native,
                ZoomLadder = field.Capabilities.WebText ? HostZoomLadder.Kind.Measured : null,
            }, _measurer);

            string key = $"{field.FieldId}|{field.HostFontName}|{field.HostFontSizePt}|{resolution.Face}";
            if (key != _fontKey)
            {
                _fontKey = key;
                _heldFontSize = 0;
                _advanceFit = new HostAdvanceFit();
            }

            // A face the host never sized is refined by where its caret lands along the line, and a
            // fit is a measurement, so it replaces the held size even when smaller.
            if (resolution.Provenance is GhostFontProvenance.CaretDerived or GhostFontProvenance.CaretDerivedCalibrated
                && !field.CaretIsEstimated && field.SampleText is { Length: > 0 } sample && !field.CaretLineRect.IsEmpty)
            {
                _advanceFit.Record(
                    sample, anchor.X / scale, $"{field.CaretLineRect.X:0}|{field.CaretLineRect.Y:0}",
                    resolution.Face, resolution.Size, _measurer,
                    field.IsSingleLine ? HostAdvanceFit.SingleLineMinimumSpan : HostAdvanceFit.MinimumSpan);
            }
            _heldFontSize = _advanceFit.Adopted is { } fit ? fit.Size : Math.Max(_heldFontSize, resolution.Size);
            return (resolution.Face, _heldFontSize);
        }
        catch (Exception) { return null; }
    }

    private void ApplyPalette()
    {
        bool dark = _style == OverlayStyle.Inline ? _field?.HostHasDarkBackground ?? SystemTheme.IsDark : SystemTheme.IsDark;
        bool card = _style != OverlayStyle.Inline;
        Card.Background = card ? CardFill : Brushes.Transparent;
        Card.BorderBrush = card ? CardStroke : Brushes.Transparent;
        Card.BorderThickness = card ? new Thickness(1) : default;
        Card.Padding = card ? CardPadding : default;

        var text = _style switch
        {
            OverlayStyle.Correction => CorrectionColor,
            OverlayStyle.Popup => CardTextColor,
            _ => _userColor ?? (dark ? Color.FromRgb(0xA6, 0xA6, 0xA6) : Color.FromRgb(0x73, 0x73, 0x73)),
        };
        byte alpha = card ? (byte)0xFF : (byte)Math.Round(_opacity * 0xCC);
        GhostText.Foreground = new SolidColorBrush(Color.FromArgb(alpha, text.R, text.G, text.B));

        TabKeycap.Background = Brush(dark ? 0x2E : 0xF2);
        TabKeycap.BorderBrush = Brush(dark ? 0x4D : 0xCC);
        TabKeycapLabel.Foreground = Brush(dark ? 0xA6 : 0x73);

        static SolidColorBrush Brush(int gray) => new(Color.FromRgb((byte)gray, (byte)gray, (byte)gray));
    }

    private bool Render(string text)
    {
        VisiblePrefixLength = 0;
        _placementBlocked = false;
        _suggestionText = text;
        if (string.IsNullOrWhiteSpace(text))
        {
            Hide();
            return false;
        }
        if (_source?.CompositionTarget is null)
        {
            SetRows([text]);
            TabKeycap.Visibility = Visibility.Collapsed;
            return false;
        }
        var area = OverlayWindowInterop.WorkAreaAt(_anchor.X, _anchor.Y);
        if (FirstStyle == OverlayStyle.Inline)
        {
            if (_style != OverlayStyle.Inline)
            {
                UseStyle(OverlayStyle.Inline);
                ApplyFont(_anchor);
            }
            if (TryRenderInline(text, area)) return true;
            if (_requestedStyle == OverlayStyle.Inline || _placementBlocked)
            {
                Hide();
                return false;
            }
            UseStyle(OverlayStyle.Popup);
            ApplyFont(_anchor);
        }
        if (RenderCard(text, area)) return true;
        Hide();
        return false;
    }

    private bool TryRenderInline(string text, ScreenRect area)
    {
        var anchor = _anchor;
        double scale = _anchorScale;
        if (_field is { HasBoundDocument: true } note && _hostFont is { } font)
            anchor = PaddedFirstLine(note, anchor, _measurer.Metrics(font.Face).LineHeightPerEm * font.Size * scale);
        // Budget the adjusted origin before choosing a visible prefix. A negative gap
        // may use the extra clearance, but must not cross the caret or typed text.
        double offsetX = _alignment.X * scale;
        double start = _rightToLeft
            ? anchor.X - Math.Max(0, 1 - offsetX)
            : LaggedCaretX(anchor) + Math.Max(0, 1 + offsetX);
        double offsetY = _alignment.Y * scale;
        var (left, right) = BandFor(anchor, area, scale);
        double firstRowDip = (right - start) / scale;
        double bandDip = (right - left) / scale;
        double indentDip = (start - left) / scale;
        double rowHeightDip = Math.Max(anchor.Height / scale, GhostText.FontSize);
        double bottom = area.Bottom;
        // A second row would cover the host's following lines, and a single-line field scrolls instead.
        bool canWrap = !_rightToLeft && _field is { IsSingleLine: false, FieldRect.IsEmpty: false } field
            && string.IsNullOrWhiteSpace(field.TrailingText)
            && bandDip >= MinimumWrapWidthDip && indentDip >= 0 && indentDip < bandDip;
        int rowLimit = 1;
        if (canWrap)
        {
            bottom = Math.Min(bottom, _field!.FieldRect.Bottom);
            rowLimit = (int)Math.Clamp(Math.Floor((bottom - anchor.Y - offsetY) / (rowHeightDip * scale)),
                1, GhostRowLayout.MaximumRows);
        }

        var layout = GhostRowLayout.Make(
            new GhostRowLayout.Input(text, firstRowDip, canWrap ? bandDip : null, KeycapWidthDip(), _rightToLeft, rowLimit),
            MeasureDip);
        if (layout is null) return false;

        bool wrapped = layout.Rows.Count > 1;
        SetRows(layout.Rows, wrapped ? indentDip : 0, rowHeightDip);
        TabKeycap.Visibility = layout.ShowsKeycap && !wrapped ? Visibility.Visible : Visibility.Collapsed;
        UpdateLayout();

        double width = ActualWidth * scale;
        double height = ActualHeight * scale;
        // Inline text continues the line at the caret, on its left for right-to-left text. Wrapped
        // rows start at the band's left edge with the first indented to the caret.
        double x = wrapped ? left : _rightToLeft ? start - width : start;
        // The key hint can make the outer window taller than the caret. Match the
        // text line itself, including the offset WPF actually arranged inside the row.
        double firstHeight = wrapped ? rowHeightDip : GhostText.ActualHeight;
        double textTop = GhostText.TranslatePoint(default, GhostRow).Y;
        double y = InlineTop(anchor, scale, firstHeight, textTop, offsetY);
        if (_rightToLeft && x < left - 1) return false;
        if (offsetY != 0 && _field is { FieldRect.IsEmpty: false } target
            && (y < target.FieldRect.Y - 1 || y + height > target.FieldRect.Bottom + 1)) return false;
        // Clamping an inline window would detach the text from the caret or cover host text.
        if (width < 1 || height < 1 || x < area.X || x + width > area.Right || (!_rightToLeft && x + width > right + 1)
            || y < area.Y || y + height > (wrapped ? bottom : area.Bottom) + 1) return false;
        return PlaceVisible(new ScreenRect(x, y, width, height), layout.VisibleLength);
    }

    // After a Pinyin commit Notepad can hide the system caret. Its first UIA
    // line includes a top inset equal to the measured left inset. Only remove
    // that inset if the remaining height agrees with the matched host font.
    internal static ScreenRect PaddedFirstLine(FocusedField field, ScreenRect caret, double lineHeightPx)
    {
        var line = field.CaretLineRect;
        var editor = field.FieldRect;
        if (!field.HasBoundDocument || field.CaretSource == CaretGeometrySource.Win32Editor
            || field.CaretIsEstimated || field.HostFontSizePt is not > 0 || line.IsEmpty || editor.IsEmpty
            || !(lineHeightPx > 0) || !double.IsFinite(lineHeightPx)
            || Math.Abs(caret.Y - editor.Y) > 1 || Math.Abs(line.Y - caret.Y) > 1
            || Math.Abs(line.Bottom - caret.Bottom) > 2) return caret;
        double inset = line.X - editor.X;
        double height = caret.Height - inset;
        if (inset <= 2 || height < 6 || Math.Abs(height - lineHeightPx) > 2) return caret;
        return caret with { Y = caret.Y + inset, Height = height };
    }

    internal static double InlineTop(ScreenRect caret, double scale, double firstHeightDip, double textTopDip, double offsetPx) =>
        Math.Floor(caret.Y + Math.Max(0, (caret.Height - firstHeightDip * scale) / 2) - textTopDip * scale + offsetPx);

    private bool RenderCard(string text, ScreenRect area)
    {
        double scale = _anchorScale;
        string cardText = GhostCardPlacement.CardText(text);
        SetRows([cardText]);
        TabKeycap.Visibility = TabKeycapLabel.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateLayout();

        double width = ActualWidth * scale;
        double height = ActualHeight * scale;
        var fieldRect = _field?.FieldRect ?? ScreenRect.Empty;
        double inset = (CardPadding.Left + Card.BorderThickness.Left) * scale;
        var proposed = new ScreenRect(
            GhostCardPlacement.Left(_anchor, fieldRect, width, inset, _rightToLeft),
            GhostCardPlacement.Top(_anchor, fieldRect, CardGapPx),
            width, height);
        return GhostCardPlacement.Confined(proposed, area, _anchor.Y) is { } card && PlaceVisible(card, cardText.Length);
    }

    // Inline and card paths use the same final physical bounds. Once placed,
    // watch and acceptance recheck the actual window, including wrapped rows.
    private bool PlaceVisible(ScreenRect frame, int visibleLength)
    {
        var rect = new ScreenRect((int)frame.X, (int)frame.Y, (int)frame.Width, (int)frame.Height);
        var window = _source!.Handle;
        if (_field is not null && OverlayOcclusion.IsObscured(_field, window, rect))
        {
            _placementBlocked = true;
            return false;
        }
        if (!OverlayWindowInterop.PlaceTopmost(window, rect.X, rect.Y, rect.Width, rect.Height)) return false;
        VisiblePrefixLength = visibleLength;
        return true;
    }

    /// <summary>
    /// Shows the rows as the host would lay them out: the first indented to the caret and each next
    /// one a host line further down. A break's hanging spaces are left off.
    /// </summary>
    private void SetRows(IReadOnlyList<string> rows, double indentDip = 0, double rowHeightDip = double.NaN)
    {
        if (rows.Count == 1)
        {
            GhostText.Text = rows[0];
            GhostText.LineHeight = double.NaN;
            GhostText.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            return;
        }
        GhostText.Inlines.Clear();
        GhostText.Inlines.Add(new InlineUIContainer(new Border { Width = indentDip, Height = 1 })
        {
            BaselineAlignment = BaselineAlignment.Baseline,
        });
        for (int i = 0; i < rows.Count; i++)
        {
            if (i > 0) GhostText.Inlines.Add(new LineBreak());
            GhostText.Inlines.Add(new Run(i < rows.Count - 1 ? rows[i].TrimEnd() : rows[i]));
        }
        GhostText.LineHeight = rowHeightDip;
        GhostText.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
    }

    private double KeycapWidthDip()
    {
        if (TabKeycapLabel.Text.Length == 0) return 0;
        TabKeycap.Visibility = Visibility.Visible;
        TabKeycap.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return TabKeycap.DesiredSize.Width;
    }

    private double MeasureDip(string text) =>
        new FormattedText(
            text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(GhostText.FontFamily, GhostText.FontStyle, GhostText.FontWeight, FontStretches.Normal),
            GhostText.FontSize, Brushes.Black, null, TextOptions.GetTextFormattingMode(GhostText),
            _anchorScale).WidthIncludingTrailingWhitespace;

    /// <summary>
    /// The caret's x, moved past the text before it when the host has published a keystroke's text
    /// but not yet moved its caret.
    /// </summary>
    private double LaggedCaretX(ScreenRect anchor)
    {
        if (_hostFont is not { } font || _field is not { SampleText: { Length: > 0 } sample } field
            || field.CaretLineRect.IsEmpty)
        {
            return anchor.Right;
        }
        double scale = _anchorScale;
        var line = field.CaretLineRect;
        double lineWidth = Math.Max(line.Width, field.FieldRect.Right - line.X);
        bool lags = CaretLagPolicy.CaretLagsTypedText(
            anchor.X / scale, line.X / scale, lineWidth / scale, sample, font.Face, font.Size, _measurer,
            _rightToLeft);
        return lags ? line.X + _measurer.Width(sample, font.Face, font.Size) * scale : anchor.Right;
    }

    private (double Left, double Right) BandFor(ScreenRect anchor, ScreenRect area, double scale)
    {
        var field = _field;
        double? lineLeft = field is { CaretLineRect.IsEmpty: false } ? field.CaretLineRect.X : null;
        return GhostWrapBandPolicy.Band(new GhostWrapBandPolicy.Input(
            anchor, field?.FieldRect ?? ScreenRect.Empty, lineLeft, area.X, area.Right, scale));
    }

    private static Brush Frozen(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
