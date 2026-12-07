using System.Windows;
using System.Windows.Controls;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Input;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class ShortcutsPane
{
    public static SettingsPane Build(Rows r) => new(T("Shortcuts"), "\uE765", T("Keys that accept suggestions"),
        new SettingsCard(T("Keys"),
            r.Shortcut(GlobalShortcut.AcceptWord, T("Insert the next word of the suggestion."))
                .Tagged("tab key keybind binding hotkey next word"),
            r.Shortcut(GlobalShortcut.AcceptAll, T("Insert the whole remaining suggestion in one keystroke."))
                .Tagged("accept all full complete whole everything keybind binding hotkey"),
            r.Toggle(T("Double Tap to Accept Entire Suggestion"),
                T("Press the Accept Word key twice quickly to insert the whole suggestion. A single press still inserts the next word."),
                // It is a double press of Accept Word, so it needs that key.
                s => s.DoubleTapAcceptsAll && s.AcceptWord.IsBound,
                (s, v) => s.DoubleTapAcceptsAll = v && s.AcceptWord.IsBound)
                .Tagged("double-tap twice tab tab press twice accept all"),
            r.Shortcut(GlobalShortcut.Toggle,
                T("Turn Cotabby on or off from anywhere without opening the system tray."))
                .Tagged("global on off hotkey pause enable disable keybind binding")),
        new SettingsCard(T("Per-App Shortcuts"),
            Rows.Note(T("Give a specific app its own accept key, disable an accept action there, or keep inheriting the global shortcut.")),
            Rows.Custom(r.List(s => s.ShortcutOverrides, entry => Override(r.Context, entry),
                T("No per-app shortcuts. Cotabby uses the global accept keys everywhere."))),
            r.Stacked(T("Add an App"), T("Enter the process name of the app, such as notepad."),
                Ui.AddBox(AppsPane.ProcessNameHint, name => AddOverride(r.Context, name)))
                .Tagged("per app override process accept key")));

    private static void AddOverride(SettingsContext context, string name)
    {
        var processName = AppsPane.ProcessName(name);
        if (Find(context.Settings, processName) >= 0) return;
        context.Change(s => s.ShortcutOverrides.Add(new PerAppShortcutOverride { ProcessName = processName }));
    }

    private static int Find(AppSettings settings, string processName) => settings.ShortcutOverrides.FindIndex(
        o => string.Equals(o.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

    private static StackPanel Override(SettingsContext context, PerAppShortcutOverride entry)
    {
        void Replace(PerAppShortcutOverride? updated) => context.Change(s =>
        {
            int index = Find(s, entry.ProcessName);
            if (index < 0) return;
            if (updated is null) s.ShortcutOverrides.RemoveAt(index);
            else s.ShortcutOverrides[index] = updated;
        });

        var name = new TextBlock { Text = entry.ProcessName, FontSize = 13, FontWeight = FontWeights.SemiBold };
        var remove = Ui.Button(T("Remove"), () => Replace(null));
        DockPanel.SetDock(remove, Dock.Right);
        name.VerticalAlignment = VerticalAlignment.Center;

        return new StackPanel
        {
            Margin = new Thickness(0, 10, 0, 10),
            Children =
            {
                new DockPanel { Children = { remove, name } },
                OverrideKey(context, entry, GlobalShortcut.AcceptWord, entry.AcceptWord, key => Replace(entry with { AcceptWord = key })),
                OverrideKey(context, entry, GlobalShortcut.AcceptAll, entry.AcceptAll, key => Replace(entry with { AcceptAll = key })),
            },
        };
    }

    /// <summary>
    /// One action of an override. A null key inherits the global shortcut and an unbound
    /// key turns the action off in that app.
    /// </summary>
    private static DockPanel OverrideKey(
        SettingsContext context, PerAppShortcutOverride entry, GlobalShortcut global, KeyBinding? key,
        Action<KeyBinding?> set)
    {
        var recorder = new KeyRecorder
        {
            Conflict = candidate => global.Conflict(context.Settings, entry.ProcessName, candidate),
        };
        recorder.Recorded += binding => set(binding);
        recorder.Show(key switch
        {
            null => F("Uses global ({0})", global.LabelFor(context.Settings, entry.ProcessName)),
            { IsBound: false } => T("Disabled"),
            { } bound => bound.Label,
        });

        var inherit = Ui.Button(T("Inherit"), () => set(null));
        inherit.IsEnabled = key is not null;
        var disable = Ui.Button(T("Disable"), () => set(KeyBinding.Unbound));
        disable.IsEnabled = key is not { IsBound: false };

        var buttons = Ui.Across(recorder, inherit, disable);
        DockPanel.SetDock(buttons, Dock.Right);
        var label = Ui.Text(global.Name, "Caption");
        label.VerticalAlignment = VerticalAlignment.Center;
        return new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { buttons, label } };
    }
}
