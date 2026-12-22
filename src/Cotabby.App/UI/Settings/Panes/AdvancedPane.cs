using Cotabby.App.Hosting;
using Cotabby.App.UI.Controls;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class AdvancedPane
{
    public static SettingsPane Build(Rows r)
    {
        var host = r.Context.Host;
        var settingsPath = host.SettingsStore.Path;
        return new SettingsPane(T("Advanced"), "\uE9E9", T("Timing, files, and logs"),
            new SettingsCard(T("Timing"),
                r.Slider(T("Suggestion Delay"),
                    T("How long Cotabby waits after a keystroke before asking the model. Lower feels snappier; higher saves work while you type in bursts."),
                    10, 300, 10, v => $"{v:0} ms",
                    s => s.DebounceMs, (s, v) => s.DebounceMs = (int)v)
                    .Tagged("debounce trigger wait pause typing latency")),
            InputDiagnosticsCard.Build(r),
            new SettingsCard(T("Text insertion"),
                r.Toggle(T("Paste long suggestions"),
                    T("Temporarily use the clipboard for long or multi-line text. When off, long lines are typed in batches and multi-line suggestions cannot be inserted. This does not enable clipboard context."),
                    s => s.AllowClipboardPaste, (s, v) => s.AllowClipboardPaste = v)
                    .Tagged("clipboard paste insertion transport 剪贴板 粘贴 写入")),
            new SettingsCard(T("Files"),
                r.Action(T("Settings File"), settingsPath, T("Open"), () => Ui.OpenPath(settingsPath))
                    .Tagged("path json config preferences location"),
                EnginePane.ModelsFolder(r),
                r.Action(T("Log File"), host.ActiveLogPath, T("Open"), () => Ui.OpenPath(host.ActiveLogPath))
                    .Tagged("path logs diagnostics debug troubleshooting"),
                Rows.Note(T("Set the environment variable COTABBY_DEBUG_LOG=1 before starting Cotabby to write verbose logs. Verbose logs include the text you type."))));
    }
}
