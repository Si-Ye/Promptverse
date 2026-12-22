using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cotabby.App.Emoji;
using Cotabby.App.Hosting;
using Cotabby.App.Overlay;
using Cotabby.App.Settings;
using Cotabby.App.Tray;
using Cotabby.App.UI;
using Cotabby.App.UI.Controls;
using Cotabby.App.UI.Localization;
using Cotabby.App.UI.Settings;
using Cotabby.Core.Focus;
using Cotabby.Core.Overlay;

namespace Cotabby.Inference.Tests;

public sealed class InterfaceLanguageTests
{
    [Fact]
    public async Task AppearanceSettings_UpdateInterfaceLanguageAndGhostTextFont()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                ExerciseInterface();
                completed.SetResult();
            }
            catch (Exception ex)
            {
                completed.SetException(ex);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void ExerciseInterface()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
        string directory = Directory.CreateTempSubdirectory("cotabby-ui-language-").FullName;
        var sync = new DispatcherSynchronizationContext();
        var store = SettingsStore.InDirectory(directory);
        store.Save(new AppSettings
        {
            Enabled = false,
            InterfaceLanguage = InterfaceLanguage.English,
            Languages = ["English"],
        });
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var host = new TestHost(sync, directory);
            using var tray = new TrayController(host.Value, registerIcon: false);
            var settings = new SettingsWindow(host.Value);
            var welcome = new WelcomeWindow(host.Value);
            var nav = Assert.IsType<ListBox>(settings.FindName("NavList"));
            nav.SelectedIndex = 2;
            string fontName;
            try
            {
                CheckUi("Promptverse Settings", "Appearance", "Settings…", "Welcome to Cotabby", "Get Started", 2);
                CheckHome("Promptverse is off");
                fontName = CheckFontSelection(host.Overlay);
                Choose(1);
                CheckUi("Promptverse 设置", "外观", "设置…", "欢迎使用 Cotabby", "开始设置", 1);
                CheckHome("Promptverse 已关闭");
                Assert.Equal(["English"], host.Value.Coordinator.Settings.Languages);
                Assert.Contains(Texts(settings), text => text == "界面语言");
                Render(settings, "appearance-zh.png", 744, 610);
                Render(welcome, "welcome-zh.png", 560, 640);
                CheckDiagnostics(true);
                CheckAbout("项目", "上游项目", "反馈上游问题");

                Choose(2);
                CheckUi("Promptverse Settings", "Appearance", "Settings…", "Welcome to Cotabby", "Get Started", 2);
                Render(settings, "appearance-en.png", 744, 610);
                Render(welcome, "welcome-en.png", 560, 640);
                CheckDiagnostics(false);
                CheckAbout("Project", "Upstream Projects", "Report an Upstream Issue");

                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja-JP");
                Choose(0);
                CheckUi("Promptverse Settings", "Appearance", "Settings…", "Welcome to Cotabby", "Get Started", 0);

                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
                Choose(2);
                Choose(0);
                CheckUi("Promptverse 设置", "外观", "设置…", "欢迎使用 Cotabby", "开始设置", 0);
                Assert.Equal(InterfaceLanguage.System, host.Value.Settings.InterfaceLanguage);

                nav.SelectedIndex = 4;
                var writing = Layout(settings, 744, 490);
                var languageEditor = Assert.Single(Visuals(writing).OfType<LanguageEditor>());
                Assert.Contains("写作语言", Texts(settings));
                var writingRows = Assert.Single(Visuals(writing).OfType<PaneView>(), view => view.Pane.Title == "写作")
                    .Pane.Cards.SelectMany(card => card.Rows).ToList();
                Assert.Contains(writingRows, row => row.Subtitle.Contains("中文按完整汉字计，英文按词计"));
                Assert.Contains(writingRows, row => row.Subtitle.Contains("各行共用同一个长度上限"));
                Assert.Contains(writingRows, row => row.Subtitle.Contains("第一个中文词一起采纳"));
                var lengthMenu = Assert.Single(tray.Menu.Items.OfType<MenuItem>(), item => Equals(item.Header, "补全长度"));
                Assert.Equal(["2–4 字/词", "4–7 字/词", "7–12 字/词", "12–20 字/词", "自定义（5–15 字/词）"],
                    lengthMenu.Items.OfType<MenuItem>().Select(item => item.Header as string));
                var simplifiedChinese = Assert.Single(Visuals(languageEditor).OfType<TextBlock>(),
                    block => block.Text == "+ 简体中文 (Simplified Chinese)");
                var chip = Assert.IsType<Grid>(simplifiedChinese.Parent);
                chip.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = UIElement.MouseLeftButtonUpEvent });
                Assert.Equal(["English", "Simplified Chinese"], host.Value.Coordinator.Settings.Languages);
                Assert.Equal(InterfaceLanguage.System, host.Value.Settings.InterfaceLanguage);
                Assert.Equal("Promptverse 设置", settings.Title);
                nav.SelectedIndex = 2;
                Layout(settings, 744, 490);

                // Leave an explicit choice and initialize the app host again from its saved profile.
                Choose(1);
            }
            finally
            {
                welcome.Close();
                settings.Close();
                host.Dispose();
            }
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            UiText.Current.Apply(InterfaceLanguage.System);
            using (var restarted = new TestHost(sync, directory))
            using (var restartedTray = new TrayController(restarted.Value, registerIcon: false))
            {
                Assert.Equal(InterfaceLanguage.SimplifiedChinese, restarted.Value.Settings.InterfaceLanguage);
                Assert.Equal(fontName, restarted.Value.Settings.GhostFontFamily);
                Assert.Equal(["English", "Simplified Chinese"], restarted.Value.Coordinator.Settings.Languages);
                Assert.Contains("设置…", Headers(restartedTray.Menu));
            }
            app.Shutdown();

            void Choose(int index)
            {
                LanguagePicker().SelectedIndex = index;
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            }

            void CheckAbout(string project, string upstream, string support)
            {
                nav.SelectedIndex = 10;
                var body = Layout(settings, 744, 520);
                var about = Assert.Single(Visuals(body).OfType<PaneView>(),
                    view => view.Pane.Title is "About" or "关于");
                Assert.Contains("Promptverse", Visuals(about).OfType<TextBlock>().Select(block => block.Text));
                var projectCard = Assert.Single(about.Pane.Cards, card => card.Header == project);
                Assert.Contains(projectCard.Rows, row => row.Title == "Si-Ye/Promptverse"
                    && row.Subtitle == "https://github.com/Si-Ye/Promptverse");
                var upstreamCard = Assert.Single(about.Pane.Cards, card => card.Header == upstream);
                Assert.Contains(upstreamCard.Rows, row => row.Subtitle.Contains(
                    "https://github.com/Msde-7/cotabby-windows", StringComparison.Ordinal));
                Assert.Contains(upstreamCard.Rows, row => row.Subtitle.Contains(
                    "https://github.com/FuJacob/cotabby", StringComparison.Ordinal));
                Assert.Contains(about.Pane.Cards.SelectMany(card => card.Rows), row => row.Title == support);
                Render(settings, project == "项目" ? "about-zh.png" : "about-en.png", 744, 610);

                nav.SelectedIndex = 2;
                Layout(settings, 744, 520);
            }

            void CheckHome(string status)
            {
                nav.SelectedIndex = 0;
                var body = Layout(settings, 744, 520);
                var home = Assert.Single(Visuals(body).OfType<PaneView>(), view => view.Pane.Title is "Home" or "首页");
                var labels = Visuals(home).OfType<TextBlock>().Select(block => block.Text).ToArray();
                Assert.Contains("Promptverse", labels);
                Assert.Contains(status, labels);
                Assert.DoesNotContain("Cotabby", labels);
                Render(settings, status.EndsWith("已关闭", StringComparison.Ordinal) ? "home-zh.png" : "home-en.png", 744, 610);

                nav.SelectedIndex = 2;
                Layout(settings, 744, 520);
            }

            ComboBox LanguagePicker() => Assert.Single(Visuals((FrameworkElement)settings.Content).OfType<ComboBox>(),
                combo => combo.Items.Contains("English") && combo.Items.Contains("简体中文"));

            void CheckUi(string settingsTitle, string appearance, string traySettings, string welcomeTitle, string start, int index)
            {
                var body = Layout(settings, 744, 490);
                Layout(welcome, 560, 640);
                Assert.Equal(settingsTitle, settings.Title);
                Assert.Equal(2, nav.SelectedIndex);
                Assert.Contains(appearance, Texts(settings));
                Assert.Equal(appearance, Assert.IsType<TextBlock>(
                    Assert.IsType<StackPanel>(Assert.IsType<ListBoxItem>(nav.SelectedItem).Content).Children[1]).Text);
                bool chinese = appearance == "外观";
                string[] panes = chinese
                    ? ["首页", "常规", "外观", "表情与宏", "写作", "引擎与模型", "快捷键", "应用", "性能", "高级", "关于"]
                    : ["Home", "General", "Appearance", "Emoji & Macros", "Writing", "Engine & Model",
                       "Shortcuts", "Apps", "Performance", "Advanced", "About"];
                Assert.Equal(panes, nav.Items.Cast<ListBoxItem>().Select(
                    item => ((TextBlock)((StackPanel)item.Content).Children[1]).Text));
                var availablePanes = Visuals(body).OfType<PaneView>().Select(view => view.Pane);
                var appearancePane = Assert.Single(availablePanes, pane => pane.Title == appearance);
                var preview = Assert.Single(appearancePane.Cards, card => card.Header == (chinese ? "预览" : "Preview"));
                var alignment = Assert.Single(appearancePane.Cards, card => card.Header == (chinese ? "高级对齐" : "Advanced Alignment"));
                Assert.Equal(chinese ? "垂直微调" : "Vertical Offset", alignment.Rows[4].Title);
                VerifyAlignment(alignment, chinese);
                string languageTitle = chinese ? "界面语言" : "Interface Language";
                Assert.Equal(languageTitle, preview.Rows[1].Title);
                Assert.DoesNotContain(availablePanes.Where(pane => pane != appearancePane)
                    .SelectMany(pane => pane.Cards).SelectMany(card => card.Rows), row => row.Title == languageTitle);
                var picker = LanguagePicker();
                Assert.Equal(index, picker.SelectedIndex);
                Assert.Equal([chinese ? "跟随系统" : "Follow system", "简体中文", "English"], picker.Items.Cast<string>());
                var trayHeaders = Headers(tray.Menu);
                Assert.Contains(traySettings, trayHeaders);
                Assert.Contains(chinese ? "退出 Promptverse" : "Quit Promptverse", trayHeaders);
                Assert.Contains(chinese ? "Promptverse 已关闭" : "Promptverse is off", trayHeaders);
                Assert.Contains(trayHeaders, header => header.StartsWith("Promptverse ", StringComparison.Ordinal)
                    && Version.TryParse(header["Promptverse ".Length..].Split('-', '+')[0], out _));
                Assert.Equal(welcomeTitle, welcome.Title);
                var button = Assert.IsType<Button>(welcome.FindName("ContinueButton"));
                Assert.Equal(start, button.Content);
                AssertLabelFits(button);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout(welcome, 560, 640);
                Assert.Contains(chinese ? "选择初始方案" : "Choose a starting point", Texts(welcome));
                Assert.Contains(chinese ? "推荐" : "Recommended", Texts(welcome));
                AssertLabelFits(button);
                Assert.IsType<Button>(welcome.FindName("BackButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }

            void CheckDiagnostics(bool chinese)
            {
                nav.SelectedIndex = 9;
                var body = Layout(settings, 744, 640);
                var view = Assert.Single(Visuals(body).OfType<PaneView>(),
                    v => v.Pane.Title == (chinese ? "高级" : "Advanced"));
                var card = Assert.Single(view.Pane.Cards, c => c.Header == (chinese ? "输入诊断" : "Input diagnostics"));
                var buttons = Visuals(card.Rows[0].View).OfType<Button>().ToArray();
                var toggle = Assert.Single(buttons, b => Equals(b.Content, chinese ? "开始诊断" : "Start diagnosis"));
                var clear = Assert.Single(buttons, b => Equals(b.Content, chinese ? "清除" : "Clear"));
                var session = host.Value.Coordinator.Diagnostics;
                Assert.False(session.Recording);
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(session.Recording);
                session.Record(InputSignal.Editor);
                session.Record(InputSignal.TextReady);
                session.Record(InputSignal.NoCaret);
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(session.Recording);
                Assert.Contains(Texts(settings), t => t.Contains(chinese ? "无法确认插入位置" : "No reliable insertion point"));
                Render(settings, chinese ? "diagnostics-zh.png" : "diagnostics-en.png", 744, 640);
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(session.Snapshot());
                nav.SelectedIndex = 2;
                Layout(settings, 744, 610);
            }

            void VerifyAlignment(SettingsCard card, bool chinese)
            {
                var scope = Assert.Single(Visuals(card.Rows[0].View).OfType<ComboBox>());
                var add = Assert.Single(Visuals(card.Rows[1].View).OfType<TextBox>());
                var y = Assert.Single(Visuals(card.Rows[4].View).OfType<Slider>());
                void Click(int row, string label) => Assert.Single(Visuals(card.Rows[row].View).OfType<Button>(),
                    button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                y.Value = 1.5;
                add.Text = "Notepad.exe";
                Click(1, chinese ? "添加" : "Add");
                Assert.Equal(1, scope.SelectedIndex);
                Assert.Equal(1.5, y.Value);
                y.Value = -2;
                Assert.Equal(-2, host.Value.Settings.AlignmentFor("notepad").Y);
                Assert.Equal(1.5, host.Value.Settings.InlineAlignment.Y);
                Click(6, chinese ? "恢复自动适配" : "Restore Automatic");
                Assert.Equal(0, y.Value);
                Click(0, chinese ? "跟随全局" : "Use Global");
                Assert.Equal(0, scope.SelectedIndex);
                Assert.Equal(1.5, y.Value);
                Assert.Empty(host.Value.Settings.AppAlignments);
                Click(6, chinese ? "恢复自动适配" : "Restore Automatic");
                Assert.Equal(0, y.Value);
                var appearance = Assert.Single(Visuals((FrameworkElement)settings.Content).OfType<PaneView>(),
                    v => v.Pane.Title == (chinese ? "外观" : "Appearance"));
                appearance.ScrollToBottom();
                appearance.UpdateLayout();
                Render(settings, chinese ? "alignment-zh.png" : "alignment-en.png", 744, 610);
                appearance.ScrollToTop();
            }

            string CheckFontSelection(GhostOverlayWindow overlay)
            {
                var body = Layout(settings, 744, 510);
                var fontPicker = Assert.Single(Visuals(body).OfType<FontPicker>());
                var search = Assert.IsType<TextBox>(fontPicker.FindName("FontSearch"));
                var options = Assert.IsType<ListBox>(fontPicker.FindName("FontList"));
                var current = Assert.IsType<TextBlock>(fontPicker.FindName("CurrentFont"));
                Assert.Equal("Search fonts", AutomationProperties.GetName(search));
                Assert.Equal("Automatic", current.Text);
                Assert.Equal("Automatic", options.Items[0]);
                int installedCount = options.Items.Count;
                Assert.True(installedCount > 1);
                var sample = Assert.Single(Visuals(body).OfType<TextBlock>(),
                    block => block.Text == "灰字字体预览 · Ghost text preview");
                var appearanceView = Assert.Single(Visuals(body).OfType<PaneView>(), view => view.Pane.Title == "Appearance");
                CheckScrollbarThemes(settings, appearanceView, fontPicker, options);
                var ghost = Assert.IsType<TextBlock>(overlay.FindName("GhostText"));
                var originalFont = ghost.FontFamily.Source;
                overlay.Opacity = 0;
                try
                {
                    var anchor = new ScreenRect(80, 80, 2, 20);
                    overlay.Show("灰字 mixed suggestion", anchor, OverlayStyle.Inline);
                    using var source = new HwndSource(new HwndSourceParameters("Isolated key-event source")
                        { Width = 1, Height = 1, WindowStyle = 0 });

                    Press(Key.Down);
                    Assert.Equal(1, options.SelectedIndex);
                    Press(Key.Up);
                    Assert.Equal(0, options.SelectedIndex);

                    search.Text = "   NOT_A_WINDOWS_FONT   ";
                    Assert.Empty(options.Items);
                    Press(Key.Enter);
                    Assert.Equal("", host.Value.Settings.GhostFontFamily);
                    search.Text = "   cOnSoLaS   ";
                    Assert.Equal("Consolas", Assert.Single(options.Items));
                    Assert.Equal("Automatic", current.Text);
                    Press(Key.Escape);
                    Assert.Equal("", host.Value.Settings.GhostFontFamily);
                    Assert.Equal(installedCount, options.Items.Count);
                    search.Text = "Consolas";
                    Press(Key.Enter);
                    Assert.Equal("Consolas", sample.FontFamily.Source);
                    Assert.Equal("Consolas", host.Value.Settings.GhostFontFamily);
                    Assert.Equal("Consolas", ghost.FontFamily.Source);
                    overlay.Show("灰字 mixed suggestion", anchor, OverlayStyle.Popup);
                    Assert.Equal("Consolas", ghost.FontFamily.Source);

                    host.Value.Update(s => s.GhostFontFamily = "__missing_windows_font__");
                    Assert.Equal("Automatic", current.Text);
                    Assert.Equal(originalFont, ghost.FontFamily.Source);
                    Assert.NotEqual("Consolas", sample.FontFamily.Source);

                    var field = new FocusedField
                    {
                        ProcessId = 0, ProcessName = "font-preview-host", Text = "", CaretOffset = 0,
                        CaretRect = anchor, FieldRect = new ScreenRect(75, 68, 360, 44), IsSingleLine = true,
                        IsSecure = false, HostFontName = "Arial", HostFontSizePt = 11,
                    };
                    overlay.Show("Window font", anchor, OverlayStyle.Inline, field);
                    Assert.Equal("Arial", ghost.FontFamily.Source);
                    var hostSize = ghost.FontSize;
                    host.Value.Update(s => s.AppAlignments["FONT-PREVIEW-HOST"] = new GhostAlignment(3, 1, 2));
                    Assert.Equal(hostSize + 2, ghost.FontSize, 2);
                    overlay.Show("Unrelated", anchor, OverlayStyle.Inline, field with { ProcessName = "other" });
                    Assert.Equal(hostSize, ghost.FontSize);
                    overlay.Show("Popup", anchor, OverlayStyle.Popup, field);
                    Assert.Equal(14, ghost.FontSize);
                    host.Value.Update(s => s.AppAlignments.Clear());
                    Assert.Equal(14, ghost.FontSize);
                    var tall = anchor with { Height = 40 };
                    var unsized = field with { HostFontSizePt = null, CaretRect = tall };
                    overlay.Show("Zoom", tall, OverlayStyle.Inline, unsized);
                    double zoomed = ghost.FontSize;
                    overlay.Show("Zoom", anchor, OverlayStyle.Inline, unsized with { CaretRect = anchor });
                    Assert.True(ghost.FontSize < zoomed * 0.75, $"Font remained at {ghost.FontSize} after zooming out from {zoomed}.");
                    overlay.Show("Window font", anchor, OverlayStyle.Inline, field);
                    search.Text = "Consolas";
                    Press(Key.Enter);
                    Assert.Equal("Consolas", ghost.FontFamily.Source);
                    Assert.Equal(hostSize, ghost.FontSize);

                    void Press(Key key) => search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key)
                        { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                }
                finally
                {
                    overlay.Hide();
                }
                appearanceView.ScrollToVerticalOffset(470);
                appearanceView.UpdateLayout();
                Render(settings, "appearance-font-en.png", 744, 610);
                appearanceView.ScrollToTop();
                return host.Value.Settings.GhostFontFamily;
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string[] Headers(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>().Select(item => item.Header).OfType<string>().ToArray();

    private static void CheckScrollbarThemes(SettingsWindow settings, ScrollViewer pane, FontPicker picker, ListBox list)
    {
        var (pill, track) = ScrollThumb(pane);
        track.Thumb.RaiseEvent(new DragDeltaEventArgs(0, 32) { RoutedEvent = Thumb.DragDeltaEvent });
        pane.UpdateLayout();
        Assert.True(pane.VerticalOffset > 0, "Dragging the thumb should move the settings pane.");
        pane.ScrollToTop();
        pane.UpdateLayout();
        pane.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.MouseWheelEvent });
        pane.UpdateLayout();
        Assert.True(pane.VerticalOffset > 0, "The mouse wheel should move the settings pane.");
        pane.ScrollToTop();
        pane.UpdateLayout();

        var popup = Assert.IsType<Popup>(picker.FindName("FontPopup"));
        var popupBody = Assert.IsType<Border>(popup.Child);
        Layout(popupBody, 280, 281);
        var popupScroller = Assert.Single(Visuals(list).OfType<ScrollViewer>());
        var (popupPill, _) = ScrollThumb(popupScroller);

        WindowTheme.ApplyPalette(settings.Resources, dark: true);
        Assert.Same(settings.Resources["ScrollThumb"], pill.Background);
        Assert.Same(settings.Resources["ScrollThumb"], popupPill.Background);
        Assert.Same(settings.Resources["CardBg"], popupBody.Background);
        var dark = Assert.IsType<SolidColorBrush>(pill.Background).Color;
        RenderSurface(popupBody, settings.Background, "font-picker-dark.png", 280, 281);
        WindowTheme.ApplyPalette(settings.Resources, dark: false);
        Assert.Same(settings.Resources["ScrollThumb"], pill.Background);
        Assert.Same(settings.Resources["ScrollThumb"], popupPill.Background);
        Assert.Same(settings.Resources["CardBg"], popupBody.Background);
        var light = Assert.IsType<SolidColorBrush>(pill.Background).Color;
        Assert.True(dark.R > light.R);
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        RenderSurface(popupBody, settings.Background, "font-picker-light.png", 280, 281);
        WindowTheme.ApplyPalette(settings.Resources, SystemTheme.IsDark);

        static (Border Pill, Track Track) ScrollThumb(ScrollViewer scroll)
        {
            scroll.ApplyTemplate();
            var bar = Assert.IsType<ScrollBar>(scroll.Template.FindName("PART_VerticalScrollBar", scroll));
            bar.ApplyTemplate();
            var track = Assert.IsType<Track>(bar.Template.FindName("PART_Track", bar));
            track.Thumb.ApplyTemplate();
            var pill = Assert.IsType<Border>(track.Thumb.Template.FindName("ScrollThumbPill", track.Thumb));
            Assert.True(pill.CornerRadius.TopLeft > 0);
            Assert.True(bar.ActualWidth is >= 1 and <= 14,
                $"Expected a narrow scrollbar, got {bar.ActualWidth}. Width={bar.Width}, MinWidth={bar.MinWidth}.");
            return (pill, track);
        }
    }

    private static IEnumerable<string> Texts(Window window) =>
        Visuals((FrameworkElement)window.Content).OfType<TextBlock>().Select(block => block.Text);

    private static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            foreach (var child in Visuals(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
    }

    private static FrameworkElement Layout(Window window, int width, int height) =>
        Layout((FrameworkElement)window.Content, width, height);

    private static FrameworkElement Layout(FrameworkElement body, int width, int height)
    {
        body.Measure(new Size(width, height));
        body.Arrange(new Rect(0, 0, width, height));
        body.UpdateLayout();
        return body;
    }

    private static void AssertLabelFits(Button button)
    {
        var label = Assert.IsType<string>(button.Content);
        var measure = new FormattedText(label, button.Language.GetEquivalentCulture(), button.FlowDirection,
            new Typeface(button.FontFamily, button.FontStyle, button.FontWeight, button.FontStretch),
            button.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(button).PixelsPerDip);
        Assert.True(button.ActualWidth >= measure.Width + button.Padding.Left + button.Padding.Right,
            $"Button '{label}' is too narrow ({button.ActualWidth}px).");
    }

    private static void Render(Window window, string name, int width, int height)
    {
        var body = Layout(window, width, height);
        RenderSurface(body, window.Background, name, width, height);
    }

    private static void RenderSurface(FrameworkElement body, Brush background, string name, int width, int height)
    {
        var output = Environment.GetEnvironmentVariable("COTABBY_UI_TEST_RENDER_DIRECTORY");
        if (output is null) return;
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var frame = new DrawingVisual();
        using (var drawing = frame.RenderOpen())
        {
            var bounds = new Rect(0, 0, width, height);
            drawing.DrawRectangle(background, null, bounds);
            drawing.DrawRectangle(new VisualBrush(body), null, bounds);
        }
        bitmap.Render(frame);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }

    private sealed class TestHost : IDisposable
    {
        private bool _disposed;
        public GhostOverlayWindow Overlay { get; } = new();
        public AppHost Value { get; }

        public TestHost(SynchronizationContext sync, string directory)
        {
            Value = new AppHost(sync, Overlay, new GhostOverlayWindow(), new EmojiPopupWindow(), directory);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Task.Run(async () => await Value.DisposeAsync()).GetAwaiter().GetResult();
        }
    }
}
