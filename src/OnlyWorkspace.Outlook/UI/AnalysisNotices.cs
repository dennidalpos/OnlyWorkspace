using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>
/// The sentences and the table message an analysis of the mailbox closes with (#177): what was cut, what the exposure level kept
/// out, what the archive could not find again. No Outlook, no model: the coordinator counts, this only words it.
/// </summary>
internal static class AnalysisNotices
{
    /// <summary>The Outlook conversation was cut to its most recent messages: say how many were left out.</summary>
    public static string Conversation(int read, int total) => total > read
        ? L.T($"La conversazione ha {total} messaggi: letti i {read} più recenti, {total - read} più vecchi esclusi. ", $"The conversation has {total} messages: the {read} most recent were read, {total - read} older ones excluded. ")
        : string.Empty;

    /// <summary>What the profile's exposure level kept out of the request, for the coverage line; empty when nothing.</summary>
    public static string Exposure(EvidenceReading reading) =>
        (reading.NoFacts.Count > 0 ? L.T($"{reading.NoFacts.Count} email senza fatti locali non inviate (il livello di esposizione non invia originali). ", $"{reading.NoFacts.Count} emails without local facts not sent (the exposure level does not send originals). ") : string.Empty) +
        (reading.OverBudget.Count > 0 ? L.T($"{reading.OverBudget.Count} email oltre il limite di dati del livello di esposizione non inviate. ", $"{reading.OverBudget.Count} emails over the data limit of the exposure level not sent. ") : string.Empty);

    /// <summary>Emails the archive found by subject and sender only, because their text is still being indexed.</summary>
    public static string ArchivePending(int bodiesPending) =>
        L.T($"\nArchivio ancora in costruzione: {bodiesPending} email sono trovate solo per oggetto e mittente, non per testo e destinatari.", $"\nArchive still being built: {bodiesPending} emails are found only by subject and sender, not by text and recipients.");

    /// <summary>Outlook returned only the newest messages of a visible conversation.</summary>
    public static string FlowLimited =>
        L.T("\nOutlook ha restituito solo i 20 messaggi più recenti della conversazione visibile. L'archivio può mostrarne altri; la copertura del flusso resta incerta.", "\nOutlook returned only the 20 most recent messages of the visible conversation. The archive may show more; the flow's coverage stays uncertain.");

    /// <summary>Emails the archive had found but that are no longer where it found them (moved or deleted).</summary>
    public static string MissingFromArchive(int missing) => missing == 1
        ? L.T("\n1 email non è più dove l'archivio l'aveva trovata (spostata o eliminata) e non è stata letta: l'archivio la cerca di nuovo nei prossimi momenti liberi.", "\n1 email is no longer where the archive found it (moved or deleted) and was not read: the archive looks for it again in the next idle moments.")
        : L.T($"\n{missing} email non sono più dove l'archivio le aveva trovate (spostate o eliminate) e non sono state lette: l'archivio le cerca di nuovo nei prossimi momenti liberi.", $"\n{missing} emails are no longer where the archive found them (moved or deleted) and were not read: the archive looks for them again in the next idle moments.");

    /// <summary>The scope held no email that looks like what was asked for.</summary>
    public static string NoCandidates(string scopeLabel, string coverage) => L.T($"Nessuna candidata trovata ({scopeLabel}). {coverage}", $"No candidate found ({scopeLabel}). {coverage}");

    /// <summary>Why a scan or analysis cannot start: the email chosen for it is gone, or none is selected.</summary>
    public static string StartingEmailUnavailable(bool chosenExplicitly) => chosenExplicitly
        ? L.T("L'email scelta per questa analisi non è più disponibile (spostata o eliminata).", "The email chosen for this analysis is no longer available (moved or deleted).")
        : L.T("Seleziona o apri un'email, poi riprova.", "Select or open an email, then try again.");

    /// <summary>Added to the goal of a conversation reconstruction so the model orders the answer and names the gaps.</summary>
    public const string FlowGoalSuffix =
        " Ricostruisci in ordine cronologico tappe, decisioni, punti aperti e sintesi finale. Segnala espressamente le email non disponibili e le lacune di copertura.";

    /// <summary>No email of the list could be read.</summary>
    public static string NoneRead => L.T("\n\nNessuna email è stata letta.", "\n\nNo email was read.");

    /// <summary>First line of a table answer: how many rows, with the reminder to check the values.</summary>
    public static string TableAnswer(int rows) => rows == 0
        ? L.T("Nessun dato pertinente trovato nelle email lette.", "No relevant data found in the emails read.")
        : L.T($"{(rows == 1 ? "1 riga" : rows + " righe")} per l'obiettivo richiesto. Verifica i valori con i documenti originali prima di usarli.", $"{(rows == 1 ? "1 row" : rows + " rows")} for the requested goal. Check the values against the original documents before using them.");

    /// <summary>Table of the analysis for the pane, copyable as TSV and saved as CSV with the list separator of the user's locale.</summary>
    /// <param name="listSeparator">The locale's list separator; null reads the current culture.</param>
    public static object TableMessage(IReadOnlyList<string> columns, List<string[]> rows, string? listSeparator = null)
    {
        var headers = columns.Concat(new[] { "Email" }).ToArray();
        var separator = (listSeparator ?? CultureInfo.CurrentCulture.TextInfo.ListSeparator) == ";" ? ';' : ',';
        return new
        {
            documentType = "analisi",
            fields = Array.Empty<string[]>(),
            lineHeaders = headers,
            lines = rows,
            tsv = AnalysisTable.ToDelimited(headers, rows, '\t', quote: false),
            csv = AnalysisTable.ToDelimited(headers, rows, separator, quote: true)
        };
    }
}
