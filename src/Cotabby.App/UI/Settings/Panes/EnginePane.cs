using System.IO;
using Cotabby.App.Settings;
using Cotabby.App.UI.Controls;
using Cotabby.Core.Models;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Settings.Panes;

internal static class EnginePane
{
    /// <summary>An empty id means the power source does not change the model.</summary>
    private static (string Value, string Label)[] PowerModels =>
    [
        ("", T("Keep current model")),
        .. ModelCatalog.Available().Select(model => (model.Id, model.DisplayName)),
    ];

    public static SettingsPane Build(Rows r)
    {
        var context = r.Context;
        var runtimeStatus = new StatusLine();
        context.OnRefresh(() =>
        {
            var runtime = context.Host.Runtime;
            runtimeStatus.Set(runtime.IsReady, runtime.IsReady ? F("Ready · {0}", runtime.ActiveModel?.DisplayName) : T("Not loaded"));
        });

        return new SettingsPane(T("Engine & Model"), "\uE950", T("Choose the engine and models"),
        [
            new SettingsCard(T("Engine"),
                r.Combo(T("Engine"),
                    T("Local model runs a downloaded model file on this PC. Endpoint connects to an OpenAI-compatible server you manage."),
                    [(EngineKind.Local, T("Local model")), (EngineKind.Endpoint, T("OpenAI-compatible endpoint"))],
                    s => s.Engine, (s, v) => s.Engine = v)
                    .Tagged("backend provider runtime local ollama openai compatible lm studio vllm on-device")),
            new SettingsCard(T("Power"),
                r.Toggle(T("Switch Based on Power Source"),
                    T("Use a different local model on battery and while plugged in. For example, a small model on battery to save power and a larger one while charging."),
                    s => s.PowerModelSwitching, (s, v) => s.PowerModelSwitching = v)
                    .Tagged("battery plugged energy ac charger adaptive auto switch"),
                r.Combo(T("On Battery"), T("Local model to use while on battery."), PowerModels,
                    s => s.BatteryModelId, (s, v) => s.BatteryModelId = v)
                    .Tagged("unplugged low power energy saver model")
                    .VisibleWhen(s => s.PowerModelSwitching),
                r.Combo(T("Plugged In"), T("Local model to use while plugged in."), PowerModels,
                    s => s.PluggedInModelId, (s, v) => s.PluggedInModelId = v)
                    .Tagged("ac charger wall power wired model")
                    .VisibleWhen(s => s.PowerModelSwitching)),
            .. Local(
                new SettingsCard(T("Status"),
                    r.Labeled(T("Model Status"), T("Whether the local model is loaded and ready."), runtimeStatus)
                        .Tagged("loaded ready runtime running health loading")),
                new SettingsCard(T("Models"),
                    r.Stacked(T("Download Models"),
                        T("Curated models you can download and run. Click a downloaded model to switch to it. "
                            + "With power switching on, the pick is used on the current power source."),
                        new ModelList(context))
                        .Tagged("selected active choose current default catalog fetch install get library "
                            + "delete remove add your own import gguf custom refresh rescan")),
                new SettingsCard(T("Folder"), ModelsFolder(r))),
            .. new EndpointSection(r).Cards().Select(card => card.VisibleWhen(s => s.Engine == EngineKind.Endpoint)),
        ]);
    }

    /// <summary>The row that shows the models folder. The Advanced pane lists it too.</summary>
    public static SettingsRow ModelsFolder(Rows r) =>
        r.Action(T("Models Folder"), ModelCatalog.DefaultLocalDirectory(), T("Open Folder"), OpenModelsFolder)
        .Tagged("path directory open reveal location storage downloaded files");

    public static void OpenModelsFolder()
    {
        var folder = ModelCatalog.DefaultLocalDirectory();
        Directory.CreateDirectory(folder);
        Ui.OpenPath(folder);
    }

    private static IEnumerable<SettingsCard> Local(params SettingsCard[] cards) =>
        cards.Select(card => card.VisibleWhen(s => s.Engine == EngineKind.Local));
}
