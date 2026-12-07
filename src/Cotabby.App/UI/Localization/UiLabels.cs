using Cotabby.App.Settings;
using Cotabby.Core.Models;
using Cotabby.Core.Suggestions;
using Cotabby.Inference;
using Cotabby.Inference.OpenAICompatible;
using static Cotabby.App.UI.Localization.UiText;

namespace Cotabby.App.UI.Localization;

internal static class UiLabels
{
    public static string WordRange(WordCountPreset preset) =>
        F("{0}-{1} words", preset.Range.Low, preset.Range.High);

    public static string ModelSubtitle(CotabbyModel model) => model.IsCustom
        ? F("Your own model · {0:0.0} GB", model.ApproxSizeBytes / 1e9)
        : T(model.Subtitle);

    public static string? PauseStatus(PauseState? pause, DateTimeOffset now)
    {
        if (pause?.IsActive(now) != true) return null;
        if (pause.Until is not { } until) return T("Paused until enabled");
        if (until == PauseState.For(PauseDuration.UntilTomorrow, now).Until) return T("Paused until tomorrow");
        var local = until.ToLocalTime();
        return F(local.Date == now.ToLocalTime().Date ? "Paused until {0:t}" : "Paused until {0:MMM d}, {0:t}", local);
    }

    public static string DownloadStatus(ModelDownloadState state) => state switch
    {
        ModelDownloadState.Downloading { Progress: { } p, Speed: { } speed, Eta: { } eta } =>
            F("Downloading {0}% ({1} · ETA {2})", ModelDownloadState.Percent(p), speed, eta),
        ModelDownloadState.Downloading { Progress: { } p, Speed: { } speed } =>
            F("Downloading {0}% ({1})", ModelDownloadState.Percent(p), speed),
        ModelDownloadState.Downloading { Progress: { } p } => F("Downloading {0}%", ModelDownloadState.Percent(p)),
        ModelDownloadState.Downloading => T("Downloading"),
        ModelDownloadState.Paused { Progress: { } p } => F("Paused ({0}%)", ModelDownloadState.Percent(p)),
        ModelDownloadState.Paused => T("Paused"),
        _ => T(state.StatusText),
    };

    public static string ConnectionStatus(OpenAICompatibleConnectionState state) => state switch
    {
        OpenAICompatibleConnectionState.Ready { ModelCount: not 1 } ready =>
            F("Connected · {0} models", ready.ModelCount),
        _ => T(state.Summary),
    };

    public static string? TemplateWarning(OnboardingTemplateAvailability availability)
    {
        if (availability.Warning is null) return null;
        var size = OnboardingTemplateRecommender.SizeLabel(OnboardingTemplateRecommender.Plan(availability.Template).Model);
        return availability.Template == OnboardingTemplate.Everyday
            ? F("Uses a {0} model, which may run slowly on this PC.", size)
            : availability.IsDisabled
                ? F("Needs more memory than this PC has (uses a {0} model).", size)
                : F("Uses a {0} model; may run slowly with less than 16 GB of memory.", size);
    }
}
