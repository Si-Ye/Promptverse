using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Focus;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class InputDiagnosticsCard
{
    public static SettingsCard Build(Rows rows)
    {
        var context = rows.Context;
        var session = context.Host.Coordinator.Diagnostics;
        var result = Ui.Text("", "Caption");
        result.TextWrapping = TextWrapping.Wrap;
        result.LineHeight = 21;
        result.Margin = new Thickness(0, 10, 0, 0);
        AutomationProperties.SetName(result, T("Input diagnostics"));
        var toggle = new Button().Styled("Btn");
        var clear = new Button { Content = T("Clear") }.Styled("Btn");
        var panel = new StackPanel { Children = { Ui.Across(toggle, clear), result } };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        toggle.Click += (_, _) => Toggle();
        clear.Click += (_, _) => { session.Clear(); Update(); };
        timer.Tick += (_, _) => Update();
        panel.IsVisibleChanged += (_, _) => Update();
        context.Closed += () => timer.Stop();
        Update();

        void Toggle()
        {
            if (session.Recording) session.Stop();
            else session.Start();
            Update();
        }
        void Update()
        {
            var counts = session.Snapshot();
            bool active = session.Recording;
            toggle.Content = T(active ? "Stop diagnosis" : "Start diagnosis");
            clear.IsEnabled = active || counts.Count != 0;
            timer.IsEnabled = active && panel.IsVisible;
            result.Text = counts.Count == 0
                ? T(active ? "Waiting for input in another application…" : "No diagnostic results yet.")
                : string.Join(Environment.NewLine, counts.Select(row => $"{row.Count,4}   {Label(row.Signal)}"));
        }

        return new SettingsCard(T("Input diagnostics"),
            rows.Stacked(T("Check an input field"),
                T("Start, type in another app, then return here. Counts stop after 60 seconds. No text, key values, window titles or app names are saved."),
                panel).Tagged("diagnosis input compatibility caret editing access IME suggestions 输入 诊断 兼容 光标 灰字 上屏"),
            Rows.Note(T("Counts are observations, not keystrokes. Starting again clears them. Results stay in memory until cleared or the app exits.")));
    }

    internal static string Label(InputSignal signal) => T(signal switch
    {
        InputSignal.NoFocus => "No readable input has focus",
        InputSignal.UnsupportedControl => "No editable text interface",
        InputSignal.WaitingForAccessibility => "Requested the web accessibility tree",
        InputSignal.ReadOnly => "Read-only or disabled",
        InputSignal.Editor => "Editor detected",
        InputSignal.Protected => "Protected field skipped",
        InputSignal.Excluded => "App or field excluded",
        InputSignal.Selection => "Text selected",
        InputSignal.HostSuggestion => "Host suggestions active",
        InputSignal.Offscreen => "Input outside the viewport",
        InputSignal.NoText => "No usable text before the caret",
        InputSignal.NoCaret => "No reliable insertion point",
        InputSignal.Caret => "Caret located",
        InputSignal.NativeCaret => "System caret confirmed",
        InputSignal.TextReady => "Text ready for prediction",
        InputSignal.Composing => "Waiting for the input method",
        InputSignal.CommitMissing => "Input method commit not confirmed",
        InputSignal.Committed => "Input method commit confirmed",
        InputSignal.EngineWaiting => "Engine not ready",
        InputSignal.Requested => "Completion requested",
        InputSignal.Response => "Engine returned text",
        InputSignal.EmptyResponse => "Engine returned no text",
        InputSignal.RequestFailed => "Request failed",
        InputSignal.Filtered => "Suggestion skipped by a filter",
        InputSignal.TargetChanged => "Input changed before completion",
        InputSignal.NoLayout => "No safe place to draw the suggestion",
        InputSignal.Shown => "Suggestion displayed",
        InputSignal.Obscured => "Visibility could not be confirmed",
        InputSignal.AcceptPressed => "Accept action received",
        InputSignal.KeyReturned => "Key returned to the application",
        InputSignal.Written => "Edit sent to application",
        InputSignal.WriteFailed => "Edit failed or could not be sent",
        InputSignal.Confirmed => "Insertion confirmed by reading back",
        InputSignal.Unconfirmed => "Insertion not confirmed by reading back",
        _ => throw new ArgumentOutOfRangeException(nameof(signal)),
    });
}
