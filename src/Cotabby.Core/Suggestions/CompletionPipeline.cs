using Cotabby.Core.Support.Output;
using Cotabby.Core.Support;

namespace Cotabby.Core.Suggestions;

/// <summary>
/// The prompt and cleanup steps every engine shares, so a request reads the same to
/// the local model and to an endpoint.
/// </summary>
public static class CompletionPipeline
{
    /// <summary>Context window the endpoint prompt is sized for. It shares the local model's prefix window.</summary>
    public const int EndpointContextWindowTokens = 4096;

    /// <param name="tokenBudget">Prompt token budget, already reduced by the request's output allowance.</param>
    /// <param name="forEndpoint">True when the prompt leaves the PC.</param>
    public static string Prompt(SuggestionRequest request, int tokenBudget, bool forEndpoint = false) =>
        BaseCompletionPromptRenderer.Prompt(
            request.Prefix,
            userName: request.UserName,
            // Text after the caret stays on the PC.
            trailingText: forEndpoint ? "" : request.Suffix,
            extendedContext: request.ExtendedContext,
            languageInstruction: request.LanguageInstruction,
            clipboardContext: request.ClipboardContext,
            surfaceLines: request.SurfaceLines,
            historyExamples: forEndpoint ? [] : request.HistoryExamples,
            screenContext: request.ScreenContext,
            maxScreenCharacters: forEndpoint ? 500 : 4000,
            screenPriority: forEndpoint ? 30 : 45,
            tokenBudget: tokenBudget);

    /// <summary>The endpoint prompt, budgeted like the local one so the whole output fits beside it.</summary>
    public static string EndpointPrompt(SuggestionRequest request) =>
        Prompt(
            request,
            PromptTokenBudget.ForRequest(PromptTokenBudget.Configured(EndpointContextWindowTokens), request.MaxTokens),
            forEndpoint: true);

    public static SuggestionNormalizationResult Normalize(string raw, string prompt, SuggestionRequest request) =>
        new CompletionNormalizer(prompt, request).Normalize(raw);
}

/// <summary>
/// <see cref="CompletionPipeline.Normalize"/> for one request, with the prompt, the caret text and
/// the screen text split once. A streamed completion is normalized again for every token, and
/// splitting a long field and its screen text each time cost about a millisecond per token.
/// </summary>
public sealed class CompletionNormalizer
{
    private readonly SuggestionNormalizationContext _text;
    private readonly Lazy<ContextEchoGuard.Prepared> _echo;
    private readonly ContextEchoGuard.Prepared _instruction;
    private readonly SuggestionWordRange? _range;
    private readonly SuggestionRequest.FilterObservation? _observation;

    public CompletionNormalizer(string prompt, SuggestionRequest request)
    {
        _observation = request.Observation;
        _instruction = ContextEchoGuard.Prepare(request.LanguageInstruction, "");
        _range = request.WordRange;
        _text = new SuggestionNormalizationContext(
            new SuggestionNormalizationRequest(
                Prompt: prompt,
                PrecedingText: request.Prefix,
                TrailingText: request.Suffix,
                IsMultiLineEnabled: !request.SingleLine));
        // Text that only continues the screen or the prompt's own notes is no suggestion, however clean it is.
        _echo = new(() => ContextEchoGuard.Prepare(
            string.Join('\n', new[] { request.ScreenContext, request.LanguageInstruction }.Concat(request.SurfaceLines)),
            request.Prefix));
    }

    public SuggestionNormalizationResult Normalize(string raw)
    {
        var result = Normalize(raw, preview: false, out _);
        if (_observation is not null)
        {
            // Both engines normalize here. Preview suppression and retraction
            // do not determine the outcome of the completed request.
            _observation.Filtered = result.Text.Length == 0 && !string.IsNullOrWhiteSpace(raw)
                && result.Suppression != CompletionSuppressionReason.EmptyGeneration;
        }
        return result;
    }

    private SuggestionNormalizationResult Normalize(string raw, bool preview, out bool pastLimit)
    {
        pastLimit = false;
        var normalized = SuggestionTextNormalizer.NormalizeDetailed(raw, _text, preview);
        if (normalized.Text.Length == 0) return normalized;
        string text = ContextEchoGuard.Trim(normalized.Text, _echo.Value);
        text = ContextEchoGuard.TrimPending(text, _instruction, instruction: true);
        if (text.Length > 0 && text != normalized.Text && !CompletionContentPolicy.HasWordContent(text))
            return new("", CompletionSuppressionReason.Scaffolding);
        // Check the *uncut* result. A word beyond the budget may prove that an apparent
        // copy is ordinary writing, or that the entire line will have to be withheld.
        // Even a decode without a preview callback must wait for that distinction.
        int confirmed = preview ? ContextEchoGuard.TrimPending(text, _echo.Value).Length : text.Length;
        if (_range is { } range)
        {
            string trimmed = SuggestionLengthPolicy.Trimmed(text, range.LowWords, range.HighWords);
            pastLimit = trimmed.Length < text.Length && trimmed.Length <= confirmed;
            text = trimmed;
        }
        if (confirmed < text.Length) text = text[..confirmed];
        return normalized with { Text = text };
    }

    /// <summary>Report a retraction when a later token trips a filter.</summary>
    public Action<string> Reporter(Action<string>? report, Action? reachedLimit = null)
    {
        bool sent = false;
        return raw =>
        {
            string next = Normalize(raw, preview: true, out bool pastLimit).Text;
            // A prompt echo will be stripped once it is complete. Only withhold its
            // actual prefix, not arbitrary words the user also typed elsewhere.
            var beginning = raw.AsSpan().TrimStart();
            if (_text.Prompt.AsSpan().TrimStart().StartsWith(beginning, StringComparison.Ordinal)
                || _text.PrecedingText.AsSpan().TrimStart().StartsWith(beginning, StringComparison.Ordinal))
                next = "";
            else if (pastLimit) reachedLimit?.Invoke();
            if (report is null) return;
            if (!CompletionContentPolicy.HasWordContent(next)) next = "";
            if (next.Length > 0 || sent) report(next);
            sent = next.Length > 0;
        };
    }
}
