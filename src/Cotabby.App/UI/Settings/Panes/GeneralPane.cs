using System.Windows;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class GeneralPane
{
    public static SettingsPane Build(Rows r) => new(T("General"), "\uE713", T("Core toggles and behavior"),
        new SettingsCard(T("Status"),
            r.Toggle(T("Enable Cotabby"), T("Turn Cotabby off everywhere without quitting the app."),
                s => s.Enabled, (s, v) => s.Enabled = v)
                .Tagged("on off disable toggle global pause resume active status stop start"),
            r.Toggle(T("Open at Login"), T("Start Cotabby automatically when you sign in to Windows."),
                s => s.LaunchAtLogin, (s, v) => s.LaunchAtLogin = v)
                .Tagged("startup launch boot start autostart sign in")),
        new SettingsCard(T("Power"),
            r.Toggle(T("Pause on Battery Saver"), T("Pause suggestions while battery saver is on to reduce battery use."),
                s => s.PauseOnBatterySaver, (s, v) => s.PauseOnBatterySaver = v)
                .Tagged("low power energy automatic auto disable")),
        new SettingsCard(T("System Tray"),
            r.Toggle(T("Show Word Count in Tray"), T("Show a running count of words you've accepted in the tray menu."),
                s => s.ShowTrayWordCount, (s, v) => s.ShowTrayWordCount = v)
                .Tagged("words stats counter statistics menu")),
        new SettingsCard(T("Help"),
            r.Action(T("Onboarding"), T("Replay the first-run setup walkthrough."), T("Open Welcome Guide"),
                () => WelcomeWindow.ShowFor(r.Context.Host))
                .Tagged("welcome guide tutorial intro help getting started first run")),
        new SettingsCard(T("Reset"),
            r.Action(T("Reset All Settings"),
                T("Restore every Cotabby setting to its original default. This does not change your chosen "
                    + "model, your accepted-word count, Open at Login, or your typing and emoji history."),
                T("Reset All Settings…"), () => Reset(r.Context))
                .Tagged("defaults restore factory clear start over revert wipe erase")));

    private static void Reset(SettingsContext context)
    {
        var answer = MessageBox.Show(
            T("Every Cotabby setting returns to its original default. This can't be undone."),
            T("Reset all settings to their defaults?"),
            MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        if (answer == MessageBoxResult.OK) context.Host.ResetSettings();
    }
}
