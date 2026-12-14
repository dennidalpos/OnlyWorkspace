using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Llm;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>
/// Small sentences and shapes the pane shows around an answer (#177): the sender line, the email header the model reads, the
/// top-bar badge, and the notes under an answer. No Outlook, no model: the coordinator reads and asks, this only words.
/// </summary>
internal static class PaneWording
{
    /// <summary>Only Minimo sends typed facts alone; Standard and Esteso send masked text, so raising the level unlocks the action.</summary>
    public static string FactsOnly =>
        L.T("Questa azione richiede il testo dell'email, che il livello «1 · Minimo» non invia: escono solo fatti estratti in locale. ", "This action needs the text of the email, which the «1 · Minimal» level does not send: only facts extracted locally leave the PC. ") +
        L.T("Alzare il livello a «2 · Standard» o usare un profilo locale.", "Raise the level to «2 · Standard» or use a local profile.");

    /// <summary>Exchange senders expose an X.500 DN ("/o=…"): show the display name only.</summary>
    public static string Sender(string name, string address) =>
        string.IsNullOrWhiteSpace(address) || address.StartsWith("/", StringComparison.Ordinal) ? name : $"{name} <{address}>";

    /// <summary>Header lines prepended to the email text so the model knows subject, sender and date.</summary>
    public static string EmailHeader(string subject, string senderName, string senderAddress, DateTime received, bool withSender)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(subject)) sb.AppendLine("Oggetto: " + subject);
        if (withSender)
        {
            sb.AppendLine("Da: " + Sender(senderName, senderAddress));
            sb.AppendLine($"Data: {received:dd/MM/yyyy HH:mm}");
        }
        return sb.Length == 0 ? string.Empty : sb.AppendLine().ToString();
    }

    /// <summary>Model and server shown under the pane's top bar: who receives the data of the next action.</summary>
    public static object Badge(LlmProfileConfig profile) => new
    {
        model = profile.Model,
        host = HostOf(profile.BaseUrl),
        region = profile.IsExternal ? ServiceRegions.Label(profile.ServiceRegion) : string.Empty,
        webHosts = WebActionLabels(profile).Count > 0 ? string.Join(", ", WebSearchService.Destinations(profile)) : string.Empty,
        webActions = WebActionLabels(profile)
    };

    /// <summary>Names of the actions that search the web with this profile (empty when Web Search is off).</summary>
    public static List<string> WebActionLabels(LlmProfileConfig profile) =>
        WebSearchAction.All.Where(a => WebSearchAction.Uses(profile, a.Key)).Select(a => a.Value).ToList();

    public static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;

    /// <summary>
    /// Lines under an answer on one email: the attachments not read and why, whatever the model says; then, with a
    /// local profile that read some, a caution (a small model can pair an amount with the wrong label on a dense form).
    /// </summary>
    public static string? AttachmentNotice(LlmProfileConfig profile, IReadOnlyList<DocumentOutcome> documents)
    {
        var notice = AnalysisReport.EmailDocuments(documents.ToList());
        if (!profile.IsExternal && documents.Any(d => d.WasRead)) notice += L.T("\n\n*Importi e date letti dagli allegati: verificali sul documento.*", "\n\n*Amounts and dates read from the attachments: check them on the document.*");
        return notice.Length == 0 ? null : notice;
    }

    /// <summary>Line under an answer built on part of a list: a fixed context takes whole items while they fit.</summary>
    public static string? LeftOutNotice(int included, int total, string what) =>
        included >= total ? null : L.T($"\n\n*Risposta basata su {included} {what} su {total}: gli altri non entrano nel contesto del profilo in uso.*", $"\n\n*Answer based on {included} {what} of {total}: the others do not fit the context of the profile in use.*");

    /// <summary>#58: Outlook gave as many items as the search asks for, so others may exist past them.</summary>
    public static string? LimitNotice(int found, int limit, string what) =>
        found < Math.Max(1, Math.Min(limit, 200)) ? null
            : L.T($"\n\n*La ricerca si è fermata a {found} {what}: potrebbero essercene altri. Restringere il periodo o il nome per vederli tutti.*", $"\n\n*The search stopped at {found} {what}: there may be more. Narrow the period or the name to see them all.*");

    /// <summary>Why an action that sends whole emails is refused at this exposure level.</summary>
    public static string WholeEmailsRefused(LlmProfileConfig profile) =>
        ExposurePolicy.Of(profile).Level == ExposureLevel.LocalOnly
            ? L.T("Il profilo cloud è al livello di esposizione «0 · Solo locale»: non invia nulla. Per questa azione usare un profilo locale.", "The cloud profile is at the exposure level «0 · Local only»: it sends nothing. For this action use a local profile.")
            : FactsOnly;
}
