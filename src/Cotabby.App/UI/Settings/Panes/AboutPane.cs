using System.Windows;
using System.Windows.Controls;
using Cotabby.App.UI.Controls;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class AboutPane
{
    private const string ProjectRepository = "https://github.com/Si-Ye/Promptverse";
    private const string WindowsRepository = "https://github.com/Msde-7/cotabby-windows";
    private const string MacRepository = "https://github.com/FuJacob/cotabby";

    private static readonly (string Name, string Role)[] Acknowledgements =
    [
        ("llama.cpp", "Runs the local models."),
        ("LLamaSharp", "Connects Promptverse to llama.cpp."),
        ("gemoji", "The emoji names and keywords behind the emoji picker."),
        ("SymSpell", "Fast spelling correction."),
        ("H.NotifyIcon", "The system tray icon."),
    ];

    public static SettingsPane Build(Rows r) => new(T("About"), "\uE946", T("Version, source, and licenses"),
        new SettingsCard(null, Rows.Custom(Branding.Identity(T("Local Windows AI Autocomplete")))),
        new SettingsCard(T("Project"),
            r.Action("Si-Ye/Promptverse", ProjectRepository, T("Open"), () => Ui.OpenUrl(ProjectRepository))
                .Tagged("github repo repository source code git issues contribute open source"),
            r.Labeled(T("License"), "", Ui.Text("GNU AGPL v3.0", "Caption"))
                .Tagged("licence agpl gnu open source legal")),
        new SettingsCard(T("Upstream Projects"),
            r.Action(T("Cotabby for Windows"), T("Promptverse is based on the Windows port by Msde-7.") + "\n" + WindowsRepository,
                T("Open"), () => Ui.OpenUrl(WindowsRepository))
                .Tagged("github repo repository source code upstream windows fork original"),
            r.Action(T("Cotabby for macOS"), T("The original macOS app by FuJacob and contributors.") + "\n" + MacRepository,
                T("Open"), () => Ui.OpenUrl(MacRepository))
                .Tagged("github repo repository source code upstream mac original")),
        new SettingsCard(T("Support"),
            r.Action(T("Report an Upstream Issue"),
                T("Open a GitHub issue draft in the upstream Windows repository with version, engine and model details."),
                T("Report…"), () => BugReport.Open(r.Context.Host))
                .Tagged("bug issue feedback help support crash problem github contact")),
        new SettingsCard(T("Uninstall"),
            r.Stacked(T("Uninstall"),
                T("Turn off Open at Login, quit Promptverse, then delete its program folder. To remove saved data, also delete these folders:"),
                DataFolders())
                .Tagged("remove delete clean up data files folders appdata models settings")),
        new SettingsCard(null,
            r.Stacked(T("Acknowledgements"), T("Third-party packages included in Promptverse."), Credits())
                .Tagged("licenses credits thanks attribution third party notices open source")));

    /// <summary>The two folders Cotabby writes to, each with what it holds.</summary>
    private static StackPanel DataFolders()
    {
        var panel = new StackPanel();
        foreach (var (folder, holds) in new[]
                 {
                     (@"%APPDATA%\Cotabby", T("Settings, the endpoint API key, emoji and request history.")),
                     (@"%LOCALAPPDATA%\Cotabby", T("Downloaded models, typing history, logs and caches.")),
                 })
        {
            var path = Ui.Text(folder, "Mono");
            path.Width = 190;
            var line = Ui.Across(path, Ui.Text(holds, "Caption"));
            line.Margin = new Thickness(0, 0, 0, 6);
            panel.Children.Add(line);
        }
        return panel;
    }

    private static StackPanel Credits()
    {
        var panel = new StackPanel();
        foreach (var (name, role) in Acknowledgements)
        {
            var title = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Width = 110 };
            var line = Ui.Across(title, Ui.Text(T(role), "Caption"));
            line.Margin = new Thickness(0, 0, 0, 6);
            panel.Children.Add(line);
        }
        return panel;
    }
}
