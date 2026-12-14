using System;
using System.Globalization;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Context;

/// <summary>
/// #201: the line the pane shows next to a chat answer, saying how the question was read: which Outlook data it looks in,
/// and the period, the sender or the name it kept. The reading is made by local rules, so the person can tell a wrong
/// reading from a wrong answer and rephrase.
/// </summary>
public static class IntentInterpretation
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private const int MaxQuoted = 80;

    public static string Describe(UserIntentResult intent, string question)
    {
        switch (intent.Target)
        {
            case "write":
                return L.T("Interpretata come richiesta di un testo da scrivere: nessuna ricerca in posta, calendario o contatti.", "Read as a request for a text to write: no search in mail, calendar or contacts.");
            case "email":
                {
                    var parts = new System.Collections.Generic.List<string>();
                    if (!string.IsNullOrWhiteSpace(intent.Sender)) parts.Add(L.T("da ", "from ") + Quote(intent.Sender!));
                    if (intent.StartDate != null || intent.EndDate != null) parts.Add(Period(intent.StartDate, intent.EndDate));
                    string words = !string.IsNullOrWhiteSpace(intent.Keywords) ? intent.Keywords!
                        : parts.Count == 0 ? question : string.Empty;
                    if (words.Length > 0) parts.Add(L.T("parole: ", "words: ") + Quote(words));
                    return L.T("Interpretata come ricerca nella posta", "Read as a mail search") + (parts.Count > 0 ? " (" + string.Join("; ", parts) + ")" : string.Empty) + ".";
                }
            case "calendar":
                return L.T("Interpretata come domanda sul calendario, ", "Read as a calendar question, ") + (intent.PeriodStated
                    ? Period(intent.StartDate, intent.EndDate)
                    : L.T("periodo non indicato: ", "period not stated: ") + Period(intent.StartDate, intent.EndDate) + L.T(" (oggi e la settimana successiva)", " (today and the following week)")) + ".";
            case "contacts":
                {
                    string name = !string.IsNullOrWhiteSpace(intent.PersonName) ? intent.PersonName! : question;
                    return L.T("Interpretata come ricerca nei contatti: ", "Read as a contacts search: ") + Quote(name) + ".";
                }
            default:
                return L.T("Interpretata come domanda generale: nessuna ricerca in posta, calendario o contatti.", "Read as a general question: no search in mail, calendar or contacts.");
        }
    }

    public static string ForSelectedEmail() => L.T("Interpretata come domanda sull'email selezionata.", "Read as a question about the selected email.");

    public static string ForDraft() => L.T("Interpretata come domanda sulla bozza aperta.", "Read as a question about the open draft.");

    public static string ForRetry() => L.T("Ripresa sulle email già lette per questa richiesta.", "Resumed on the emails already read for this request.");

    /// <summary>«dal 12/11/2026 al 19/11/2026», «il 12/11/2026 dalle 09:00 alle 12:59», «dal 12/11/2026».</summary>
    internal static string Period(DateTime? start, DateTime? end)
    {
        if (start == null && end == null) return L.T("periodo non limitato", "period not limited");
        if (start == null) return L.T("fino al ", "until ") + Day(end!.Value);
        if (end == null) return L.T("dal ", "from ") + Day(start.Value);
        var a = start.Value; var b = end.Value;
        bool wholeDays = a.TimeOfDay == TimeSpan.Zero && (b.TimeOfDay == TimeSpan.Zero || b.TimeOfDay >= new TimeSpan(23, 59, 0));
        if (a.Date == b.Date && !wholeDays)
            return L.T("il ", "on ") + Day(a) + L.T(" dalle ", " from ") + a.ToString("HH:mm", Italian) + L.T(" alle ", " to ") + b.ToString("HH:mm", Italian);
        if (a.Date == b.Date) return L.T("il ", "on ") + Day(a);
        return L.T("dal ", "from ") + Day(a) + L.T(" al ", " to ") + Day(b);
    }

    private static string Day(DateTime value) => value.ToString("dd/MM/yyyy", Italian);

    private static string Quote(string text)
    {
        string flat = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return "«" + (flat.Length > MaxQuoted ? flat.Substring(0, MaxQuoted - 1) + "…" : flat) + "»";
    }
}
