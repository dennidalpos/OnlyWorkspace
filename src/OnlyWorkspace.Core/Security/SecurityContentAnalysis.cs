using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OnlyWorkspace.Core.Context;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Prompts;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Security;

/// <summary>An original the model may quote: the email, one of its links or an attachment's text.</summary>
public sealed class SecuritySource
{
    public SecuritySource(string id, string label, string text, string? display = null) { Id = id; Label = label; Text = text; Display = display ?? label; }
    public string Id { get; }
    /// <summary>What the model reads: never a file name.</summary>
    public string Label { get; }
    public string Text { get; }
    /// <summary>Where the report shows the evidence, on this computer only.</summary>
    public string Display { get; }

    /// <summary>Attachment at <paramref name="index"/> of the report's list: neutral label for the model, file name in the report.</summary>
    public static SecuritySource Attachment(int index, string name, string text) =>
        new(SecurityContentAnalysis.AttachmentSourcePrefix + index, EmailSecurityReport.AttachmentLabel(index), text, "Allegato: " + name);
}

/// <summary>A quoted reading the model proposes. It is never a severity: the app decides what the category means.</summary>
public sealed class SecurityContentFinding
{
    public SecurityContentFinding(string category, string reason, SecuritySource source, string quote)
    { Category = category; Reason = reason; Source = source; Quote = quote; }
    public string Category { get; }
    public string Reason { get; }
    public SecuritySource Source { get; }
    public string Quote { get; }

    /// <summary>Requests of credentials or payments, claims of identity and deceptive link texts need checking;
    /// urgency or other remarks alone are context (a legitimate request can be urgent).</summary>
    public ObservationKind Kind => Category is "credentials" or "payment" or "identity" or "link" ? ObservationKind.Attention : ObservationKind.Context;
}

public sealed class SecurityContentAssessment
{
    public List<SecurityContentFinding> Findings { get; } = new();
    public int RejectedFindings { get; internal set; }

    /// <summary>The model's quoted readings as observations of the report; a found quote proves the words, not the reading.</summary>
    public void AddTo(EmailSecurityReport report)
    {
        foreach (var finding in Findings)
            report.Observe("model." + finding.Category, finding.Kind, ObservationOrigin.Model, ObservationSubject.Content,
                L.T("Lettura IA: ", "AI reading: ") + finding.Reason.Trim(), "model:" + finding.Category + ":" + finding.Source.Id + ":" + finding.Quote,
                finding.Source.Display, finding.Quote);
        if (RejectedFindings > 0)
            report.Limit(L.T("Lettura IA parziale: scartate osservazioni con categoria, fonte o citazione non valide.", "Partial AI reading: observations with an invalid category, source or quote were discarded."), partial: true);
    }
}

public sealed class SecurityReviewResult
{
    public SecurityReviewResult(SecurityContentAssessment assessment, string status, bool completed)
    { Assessment = assessment; Status = status; Completed = completed; }
    public SecurityContentAssessment Assessment { get; }
    public string Status { get; }
    public bool Completed { get; }
}

public static class SecurityContentAnalysis
{
    /// <summary>Id prefix of a source that carries an attachment's text.</summary>
    public const string AttachmentSourcePrefix = "attachment:";

    /// <summary>Citable originals only; the app's own checks travel separately as context.</summary>
    public static List<SecuritySource> CreateSources(string subject, string senderName, string senderAddress, string body, EmailSecurityReport report)
    {
        var sources = new List<SecuritySource>
        {
            new("email", "Email", "Oggetto: " + subject + "\nDa: " + senderName + " <" + senderAddress + ">\n\n" + body)
        };
        for (int i = 0; i < report.Links.Count; i++)
            sources.Add(new("link:" + i, "Link " + (i + 1), "Testo: " + report.Links[i].Text + "\nDestinazione: " + report.Links[i].Destination));
        return sources;
    }

    public static bool AttachmentContentAllowed(LlmProfileConfig profile, AttachmentFacts facts) =>
        profile.SendsAttachmentText && facts.ScanStatus is not AttachmentScanStatus.Threat and not AttachmentScanStatus.Removed;

    public static async Task<SecurityReviewResult> ReviewAsync(
        LlmProfileConfig profile,
        Func<CancellationToken, Task<IReadOnlyList<SecuritySource>>> prepareSources,
        string context,
        Func<ILlmClient> createClient, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sources = await prepareSources(ct);
        // #69: attachment text goes through the masking preview of an Extended profile like every other request.
        var messages = ChatMessage.WithAttachmentText(PromptCatalog.CreateSecurityPrompt(sources, context), sources.Any(s => s.Id.StartsWith(AttachmentSourcePrefix, StringComparison.Ordinal)));
        if (messages.Sum(m => (long)m.Content.Length) > ContextBuilder.MaxChars(ProviderCatalog.PromptBudget(profile)))
            return new SecurityReviewResult(new(), L.T("Lettura IA non eseguita: email, allegati e istruzioni interi superano il contesto del profilo. Nessun testo tagliato.", "AI reading not run: the whole email, attachments and instructions exceed the profile's context. No text cut."), completed: false);
        ct.ThrowIfCancellationRequested();
        var client = createClient();
        try
        {
            // Native JSON schema where the provider has one (categories fixed by the app).
            var output = await client.CompleteStructuredAsync(messages, PromptCatalog.SecurityJsonSchema, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (client.LastCompletion?.IsTruncated == true) throw new InvalidOperationException(L.T("Risposta IA incompleta: limite di output del modello raggiunto.", "Incomplete AI answer: the model's output limit was reached."));
            if (client.LastCompletion?.IsFiltered == true) throw new InvalidOperationException(LlmCompletion.FilteredMessage);
            return new SecurityReviewResult(Parse(output, sources),
                L.T("Lettura IA del contenuto completata: le citazioni sono state ritrovate nelle fonti, le interpretazioni restano da valutare.", "AI reading of the content completed: the quotes were found in the sources; the interpretations are still to be evaluated."), completed: true);
        }
        finally { (client as IDisposable)?.Dispose(); }
    }

    public static SecurityContentAssessment Parse(string json, IReadOnlyList<SecuritySource> sources)
    {
        json = json.Trim();
        if (json.StartsWith("```json", StringComparison.OrdinalIgnoreCase) && json.EndsWith("```", StringComparison.Ordinal)) json = json.Substring(7, json.Length - 10).Trim();
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("findings", out var findings) || findings.ValueKind != JsonValueKind.Array)
            throw new JsonException(L.T("Risposta IA non valida: manca l’elenco delle osservazioni.", "Invalid AI answer: the list of observations is missing."));
        var result = new SecurityContentAssessment();
        var byId = sources.ToDictionary(s => s.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in findings.EnumerateArray())
        {
            string? Field(string name) => item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            var category = Field("category");
            var reason = Field("reason");
            var sourceId = Field("sourceId");
            var quote = Field("quote");
            // Only an original can be quoted: the app's context and unknown ids are refused, as is a quote not in that source.
            if (category == null || Array.IndexOf(PromptCatalog.SecurityCategories, category) < 0 ||
                string.IsNullOrWhiteSpace(reason) || string.IsNullOrWhiteSpace(quote) || sourceId == null ||
                !byId.TryGetValue(sourceId, out var source) || source.Text.IndexOf(quote!, StringComparison.Ordinal) < 0)
            { result.RejectedFindings++; continue; }
            if (seen.Add(sourceId + "\n" + quote + "\n" + category)) result.Findings.Add(new(category, reason!, source, quote!));
        }
        return result;
    }

    // Email and model text must remain evidence, not Markdown links, images or HTML.
    public static string MarkdownText(string text)
    {
        text = text.Replace("\r", " ").Replace("\n", " ");
        foreach (var character in new[] { "\\", "`", "*", "_", "[", "]", "#", "!", "|", "<", ">" }) text = text.Replace(character, "\\" + character);
        return text;
    }
}
