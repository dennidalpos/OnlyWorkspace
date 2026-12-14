using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Models;

public sealed class LlmTokenUsage
{
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
}

/// <summary>Provider completion status, available even when token counts are not reported.</summary>
public sealed class LlmCompletion
{
    public bool IsTruncated { get; set; }
    public string? Reason { get; set; }

    /// <summary>
    /// The provider stopped the answer with its content filter or a refusal (#58): OpenAI «content_filter», Anthropic
    /// «refusal», Gemini SAFETY, RECITATION, BLOCKLIST, PROHIBITED_CONTENT, SPII. The text received may be incomplete.
    /// </summary>
    public bool IsFiltered => Reason != null && FilterReasons.Contains(Reason);

    private static readonly System.Collections.Generic.HashSet<string> FilterReasons = new(System.StringComparer.OrdinalIgnoreCase)
    {
        "content_filter", "refusal", "SAFETY", "RECITATION", "BLOCKLIST", "PROHIBITED_CONTENT", "SPII"
    };

    public static string FilteredMessage => L.T("Risposta interrotta dal filtro del provider: può essere incompleta.", "Answer stopped by the provider's filter: it may be incomplete.");
}
