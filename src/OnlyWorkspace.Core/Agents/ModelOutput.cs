using System;
using System.Text.Json;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Agents;

/// <summary>
/// Model output that cannot be used as a result: invalid JSON, missing structure or cut at the output limit.
/// Reported as a failure so that it never reads as "nothing found".
/// </summary>
public sealed class InvalidModelOutputException : Exception
{
    public InvalidModelOutputException(string message, Exception? inner = null) : base(message, inner) { }
}

public static class ModelOutput
{
    public static string TruncatedMessage => L.T("Risposta IA incompleta: limite di output del modello raggiunto.", "Incomplete AI answer: the model's output limit was reached.");

    public static void EnsureComplete(LlmCompletion? completion)
    {
        if (completion?.IsTruncated == true) throw new InvalidModelOutputException(TruncatedMessage);
        // Structured output cut by the provider's filter cannot be shown in part (#58).
        if (completion?.IsFiltered == true) throw new InvalidModelOutputException(LlmCompletion.FilteredMessage);
    }

    /// <summary>Model strings are trimmed; missing fields and other JSON kinds are not converted to text.</summary>
    internal static string ReadTrimmedString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? (value.GetString() ?? string.Empty).Trim() : string.Empty;

    /// <summary>The JSON object in the answer (a code fence or text around it is tolerated) with the array <paramref name="required"/>.</summary>
    public static JsonDocument ParseObject(string? text, string required)
    {
        var json = text ?? string.Empty;
        int start = json.IndexOf('{'), end = json.LastIndexOf('}');
        if (start < 0 || end <= start) throw Invalid(L.T("nessun oggetto JSON", "no JSON object"));
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json.Substring(start, end - start + 1)); }
        catch (JsonException ex) { throw Invalid(L.T("JSON non valido", "invalid JSON"), ex); }
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty(required, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            doc.Dispose();
            throw Invalid(L.T($"manca l'elenco «{required}»", $"the list «{required}» is missing"));
        }
        return doc;
    }

    private static InvalidModelOutputException Invalid(string detail, Exception? inner = null) =>
        new(L.T("Risposta IA non valida: ", "Invalid AI answer: ") + detail + ".", inner);
}
