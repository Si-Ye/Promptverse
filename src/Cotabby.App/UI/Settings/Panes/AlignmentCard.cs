using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Overlay.Font;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

/// <summary>One set of controls edits the selected scope. Selecting a scope never saves a change.</summary>
internal static class AlignmentCard
{
    public static SettingsCard Build(Rows rows)
    {
        var context = rows.Context;
        string? process = null;
        string[] names = [];
        bool updating = false;
        var scope = new ComboBox { Width = 180 }.Styled("Combo");
        AutomationProperties.SetName(scope, T("Adjust for"));
        var follow = Ui.Button(T("Use Global"), () =>
        {
            if (process is not { } key) return;
            process = null;
            context.Change(s => s.AppAlignments.Remove(key));
        });
        var invalid = Ui.Text(T("Enter a process name without a folder path."), "Caption");
        invalid.Visibility = Visibility.Collapsed;
        var add = Ui.AddBox(AppsPane.ProcessNameHint, input =>
        {
            var key = GhostAlignment.ProcessKey(input);
            invalid.Visibility = Ui.Shown(key is null);
            if (key is null) return;
            process = key;
            if (context.Settings.AppAlignments.ContainsKey(key)) context.Refresh();
            else context.Change(s => s.AppAlignments.Add(key, s.InlineAlignment));
        });
        scope.SelectionChanged += (_, _) =>
        {
            if (updating || scope.SelectedIndex < 0) return;
            process = scope.SelectedIndex == 0 ? null : names[scope.SelectedIndex - 1];
            context.Refresh();
        };
        var typed = new TextBlock { Text = "Aa 123 中文  ", FontSize = 16, VerticalAlignment = VerticalAlignment.Center };
        var ghost = new TextBlock { Text = "Aa 123 中文", VerticalAlignment = VerticalAlignment.Center };
        var preview = AppearancePane.PreviewFrame(Ui.Across(typed, ghost));
        preview.Padding = new Thickness(18, 14, 18, 14);
        preview.ClipToBounds = true;
        context.OnRefresh(() =>
        {
            var s = context.Settings;
            updating = true;
            try
            {
                var keys = s.AppAlignments.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray();
                if (scope.ItemsSource is null || !names.SequenceEqual(keys))
                {
                    names = keys;
                    scope.ItemsSource = names.Select(n => n + ".exe").Prepend(T("Global")).ToList();
                }
                scope.SelectedIndex = 1 + Array.FindIndex(names, n => n.Equals(process, StringComparison.OrdinalIgnoreCase));
                if (scope.SelectedIndex == 0) process = null;
                follow.Visibility = Ui.Shown(process is not null);
            }
            finally { updating = false; }
            var value = s.AlignmentFor(process);
            AppearancePane.ApplySample(ghost, s);
            typed.FontFamily = ghost.FontFamily;
            ghost.FontSize = GhostFontSizeLimits.Clamped(typed.FontSize * s.GhostTextSizeMultiplier + value.Size,
                s.GhostFontSizeFloor, s.GhostFontSizeCeiling);
            ghost.RenderTransform = new TranslateTransform(value.X, value.Y);
        });

        void Set(AppSettings s, GhostAlignment value)
        {
            if (process is null) s.InlineAlignment = value;
            else s.AppAlignments[process] = value;
        }

        SettingsRow Adjustment(string title, string caption, double limit, Func<GhostAlignment, double> get,
            Func<GhostAlignment, double, GhostAlignment> update) =>
            rows.Slider(title, caption, -limit, limit, 0.5, v => $"{v:+0.#;-0.#;0}",
                s => get(s.AlignmentFor(process)), (s, v) => Set(s, update(s.AlignmentFor(process), v)))
                .Tagged("ghost baseline x y offset alignment 灰字 基线 偏移 微调");

        return new SettingsCard(T("Advanced Alignment"),
            rows.Labeled(T("Adjust for"), T("App adjustments replace the global values for inline suggestions only."),
                Ui.Across(scope, follow)),
            rows.Stacked(T("Add an App"), T("Enter the process name of the app, such as notepad."),
                new StackPanel { Children = { add, invalid } }).Tagged("per app process override 单应用"),
            Rows.Custom(preview),
            Adjustment(T("Horizontal Offset"), T("Move left or right. The caret stays clear."),
                GhostAlignment.OffsetLimit, a => a.X, (a, x) => a with { X = x }),
            Adjustment(T("Vertical Offset"), T("Move up or down. Positive values move down."),
                GhostAlignment.OffsetLimit, a => a.Y, (a, y) => a with { Y = y }),
            Adjustment(T("Font Size Adjustment"), T("Add to the matched size, within your size limits."),
                GhostAlignment.SizeLimit, a => a.Size, (a, size) => a with { Size = size }),
            rows.Labeled(T("Automatic Alignment"), T("Reset these three adjustments for the selected scope. Values scale with Windows."),
                Ui.Button(T("Restore Automatic"), () => context.Change(s => Set(s, default)))));
    }
}
