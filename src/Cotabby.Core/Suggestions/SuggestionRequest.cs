using Cotabby.Core.Support;

namespace Cotabby.Core.Suggestions;

/// <summary>
/// One suggestion request from the coordinator to an <see cref="ISuggestionEngine"/>, built by
/// <see cref="SuggestionRequestFactory"/> from a focus snapshot.
/// </summary>
public sealed record SuggestionRequest
{
    // Enabled only during an explicit diagnostic session. The coordinator and
    // final normalizer share one flag per request, never a copy of the response.
    internal sealed class FilterObservation
    {
        public bool Filtered { get; set; }
    }

    internal FilterObservation? Observation { get; init; }

    /// <summary>Correlation id that joins the coordinator, engine and inserter log lines.</summary>
    public required string RequestId { get; init; }

    /// <summary>The windowed text before the caret, which the engine renders into the prompt.</summary>
    public required string Prefix { get; init; }

    /// <summary>The windowed text after the caret, quoted in the local prompt and checked against duplication.</summary>
    public required string Suffix { get; init; }

    /// <summary>True when the suggestion must stay on one line.</summary>
    public required bool SingleLine { get; init; }

    /// <summary>Maximum number of tokens the engine should emit.</summary>
    public required int MaxTokens { get; init; }

    /// <summary>A request tied to a local input must never follow an engine switch to a server.</summary>
    public bool LocalOnly { get; init; }

    // In-process only. This callback must never be rendered or serialized into a prompt.
    internal Func<bool>? BeforeSend { get; init; }

    public bool CanSendToEndpoint() =>
        !LocalOnly && HistoryExamples.Count == 0 && (BeforeSend?.Invoke() ?? true);

    /// <summary>Local continuation ahead of the next input, including one deferred until the edit is confirmed.
    /// A checkpoint reuse hint only. The request still follows the normal input and delivery checks.</summary>
    public bool IsContinuationPrefetch { get; init; }

    /// <summary>The user's name for the persona conditioning line, or empty.</summary>
    public string UserName { get; init; } = "";

    /// <summary>Language conditioning sentence for the prompt preface, or empty.</summary>
    public string LanguageInstruction { get; init; } = "";

    /// <summary>Notes about the writer that the model keeps in mind, or empty.</summary>
    public string ExtendedContext { get; init; } = "";

    /// <summary>Recently copied text that relates to what is being written, or empty.</summary>
    public string ClipboardContext { get; init; } = "";

    /// <summary>Text recognized on screen near the field, already cleaned and bounded, or empty.</summary>
    public string ScreenContext { get; init; } = "";

    /// <summary>Lines describing the app and field being written in.</summary>
    public IReadOnlyList<string> SurfaceLines { get; init; } = [];

    /// <summary>How many words the suggestion should run to.</summary>
    public SuggestionWordRange? WordRange { get; init; }

    /// <summary>
    /// Passages of the user's own past writing that resemble this field. Always empty for the
    /// endpoint: history never leaves this PC, and the router refuses a request that carries any.
    /// </summary>
    public IReadOnlyList<string> HistoryExamples { get; init; } = [];
}
