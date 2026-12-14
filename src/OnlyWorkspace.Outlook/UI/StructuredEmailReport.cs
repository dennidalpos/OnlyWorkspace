using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using OnlyWorkspace.Core.Agents;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Outlook.UI;

/// <summary>The email a structured result was read from: what its cards and notes cite, without any Outlook type.</summary>
internal sealed class EmailSource
{
    public string Subject { get; set; } = string.Empty;
    /// <summary>Display name, with the address when it is not an Exchange X.500 one.</summary>
    public string Sender { get; set; } = string.Empty;
    public DateTime Received { get; set; }
    public string EntryId { get; set; } = string.Empty;
    public string StoreId { get; set; } = string.Empty;
}

/// <summary>
/// What «Attività e appuntamenti» shows after the model answered (#177): the bubble text, the cards and the copy/CSV
/// export. No Outlook, no model: the coordinator reads and asks, this only words and shapes the result.
/// </summary>
internal static class StructuredEmailReport
{
    /// <summary>Items of one email as the bubble text and the cards the pane offers as unsaved Outlook drafts.</summary>
    public static (string Text, object? Extra) ActionItems(string json, EmailSource email)
    {
        var items = ActionItemParser.Parse(json);
        var source = L.T($"Da email «{email.Subject}» di {email.Sender} del {email.Received:dd/MM/yyyy}.", $"From the email «{email.Subject}» by {email.Sender} of {email.Received:dd/MM/yyyy}.");
        var sb = new StringBuilder();
        if (items.Diagnostics.IsPartial) sb.AppendLine(items.Diagnostics.Describe());
        if (items.Count == 0)
        {
            sb.Append(L.T("Nessuna attività o appuntamento individuato nell'email.", "No task or appointment found in the email."));
        }
        else
        {
            sb.Append(items.Count == 1 ? L.T("Trovata 1 voce", "Found 1 item") : L.T($"Trovate {items.Count} voci", $"Found {items.Count} items")).AppendLine(L.T(": apri la bozza, verifica i dati e salvala in Outlook.", ": open the draft, check the data and save it in Outlook."));
            foreach (var item in items)
            {
                sb.Append("- **").Append(item.IsAppointment ? L.T("Appuntamento", "Appointment") : L.T("Attività", "Task")).Append("** — ").Append(item.Title).Append(" (").Append(item.WhenLabel).AppendLine(")");
            }
        }

        var payload = items.Select(i => new
        {
            kind = i.Kind,
            title = i.Title,
            when = i.WhenLabel,
            due = i.Due?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            start = i.Start?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
            end = i.End?.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture),
            allDay = i.AllDay,
            location = i.Location,
            notes = string.IsNullOrWhiteSpace(i.Notes) ? source : i.Notes + "\n\n" + source,
            source = new { entryId = email.EntryId, storeId = email.StoreId, label = email.Subject }
        }).ToList();
        var export = ListExport(new[] { L.T("Tipo", "Type"), L.T("Titolo", "Title"), L.T("Quando", "When"), L.T("Luogo", "Place"), L.T("Note", "Notes") },
            items.Select(i => new[] { i.Kind, i.Title, i.WhenLabel, i.Location, i.Notes }), items.Diagnostics);
        return (sb.ToString(), new { items = payload, export });
    }

    /// <summary>Keep every extracted row in history too, with a fence email data cannot terminate.</summary>
    public static string HistoryText(string text, object? extra)
    {
        if (extra == null) return text;
        var table = extra.GetType().GetProperty("table")?.GetValue(extra) ?? extra.GetType().GetProperty("export")?.GetValue(extra);
        var tsv = table?.GetType().GetProperty("tsv")?.GetValue(table) as string;
        if (string.IsNullOrEmpty(tsv)) return text;
        int longest = 0, run = 0;
        foreach (char c in tsv!)
        {
            run = c == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        string fence = new('`', Math.Max(3, longest + 1));
        return text + "\n\n" + fence + "text\n" + tsv + "\n" + fence;
    }

    /// <summary>A result list as clipboard text (TSV) and CSV, for the same Copia/Salva CSV buttons of the tables; null when empty.</summary>
    /// <param name="listSeparator">The locale's list separator; null reads the current culture.</param>
    public static object? ListExport(string[] headers, IEnumerable<string[]> rows, ExtractionDiagnostics? diagnostics = null, string? listSeparator = null)
    {
        var list = rows.ToList();
        if (list.Count == 0 && diagnostics?.IsPartial != true) return null;
        var separator = Separator(listSeparator);
        string warning = diagnostics?.IsPartial == true ? diagnostics.Describe() : string.Empty;
        return new
        {
            tsv = (warning.Length > 0 ? AnalysisTable.ToDelimited(new[] { L.T("Copertura", "Coverage"), warning }, Array.Empty<string[]>(), '\t', quote: false) : "") + AnalysisTable.ToDelimited(headers, list, '\t', quote: false),
            csv = (warning.Length > 0 ? AnalysisTable.ToDelimited(new[] { L.T("Copertura", "Coverage"), warning }, Array.Empty<string[]>(), separator, quote: true) : "") + AnalysisTable.ToDelimited(headers, list, separator, quote: true)
        };
    }

    private static char Separator(string? listSeparator) =>
        (listSeparator ?? CultureInfo.CurrentCulture.TextInfo.ListSeparator) == ";" ? ';' : ',';
}
