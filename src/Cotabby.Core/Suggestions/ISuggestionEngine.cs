namespace Cotabby.Core.Suggestions;

/// <summary>
/// A suggestion-generation backend. The contract is small so the coordinator can run against
/// the local model, an endpoint or a test double.
/// </summary>
public interface ISuggestionEngine
{
    /// <summary>True when the engine can generate.</summary>
    bool IsReady { get; }

    /// <summary>Whether the model itself can answer, independent of a local history shortcut.</summary>
    bool IsModelReady => IsReady;

    /// <summary>
    /// True when a completion is the exact text that follows the request's prefix, so its
    /// leading space or lack of one says whether it starts a new word.
    /// </summary>
    bool SpacingIsExact { get; }

    /// <summary>
    /// The cleaned-up continuation for a request, or an empty string when there is nothing to
    /// suggest or the request was cancelled. An engine that decodes token by token may report the
    /// cleaned-up text so far through <paramref name="onPartial"/>, on any thread.
    /// An empty callback retracts a previously reported preview.
    /// </summary>
    Task<string> GenerateAsync(SuggestionRequest request, CancellationToken ct, Action<string>? onPartial = null);
}
