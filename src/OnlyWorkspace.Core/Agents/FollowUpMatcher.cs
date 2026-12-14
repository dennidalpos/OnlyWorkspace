using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Agents;

public static class FollowUpMatcher
{
    private static readonly Regex ReferencePattern = new(@"\b(?:ORD(?:INE)?|INV(?:OICE)?|PO|RIF(?:ERIMENTO)?|FATT(?:URA)?|TICKET)(?:[\s:./#-]+|(?=\d))((?=[A-Z0-9/-]*\d)[A-Z0-9][A-Z0-9/-]{3,})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Reply and forward prefixes, Italian Outlook included (R:, I:).
    private static readonly string[] Prefixes = { "Re:", "R:", "Fw:", "Fwd:", "I:" };

    public static string NormalizeSubject(string subject)
    {
        var text = (subject ?? string.Empty).Trim();
        while (Prefixes.Any(p => text.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            text = text.Substring(text.IndexOf(':') + 1).Trim();
        return text;
    }

    public static IReadOnlyList<string> References(string text) => ReferencePattern.Matches((text ?? string.Empty).Substring(0, Math.Min((text ?? string.Empty).Length, 6000)))
        .Cast<Match>().Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().Take(3).ToList();

    /// <summary>
    /// The archive searches of a follow-up: same subject and up to two references, before the email, and only in the
    /// mailboxes the user allowed (#53). Without allowed mailboxes there is nothing to search.
    /// </summary>
    public static IReadOnlyList<ArchiveQuery> ArchiveQueries(string subject, string body, long? counterparty, DateTime received, StoreScope allowed)
    {
        if (allowed == null || allowed.IsNone) return Array.Empty<ArchiveQuery>();
        var queries = new List<ArchiveQuery>();
        var before = received.ToUniversalTime().AddSeconds(-1);
        StoreScope Scope() => new() { Kind = allowed.Kind, StoreIds = new List<string>(allowed.StoreIds ?? new List<string>()) };
        string normalized = NormalizeSubject(subject);
        if (normalized.Length >= 4) queries.Add(new ArchiveQuery { CounterpartyId = counterparty, Subject = normalized, ToUtc = before, Max = 60, Stores = Scope() });
        foreach (var reference in References(subject + "\n" + body).Take(2))
            queries.Add(new ArchiveQuery { CounterpartyId = counterparty, Text = reference, ToUtc = before, Max = 30, Stores = Scope() });
        return queries;
    }

    public static string? Relation(string selectedSubject, string candidateSubject, string candidatePreview,
        IReadOnlyCollection<string> references, bool sameParty)
    {
        var subject = NormalizeSubject(selectedSubject);
        bool sameSubject = subject.Length >= 4 && NormalizeSubject(candidateSubject).Equals(subject, StringComparison.OrdinalIgnoreCase);
        bool sameReference = references.Any(reference =>
            (candidateSubject ?? string.Empty).IndexOf(reference, StringComparison.OrdinalIgnoreCase) >= 0 ||
            (candidatePreview ?? string.Empty).IndexOf(reference, StringComparison.OrdinalIgnoreCase) >= 0);
        if (sameSubject && sameParty) return L.T("Stessa controparte e oggetto", "Same counterparty and subject");
        if (sameReference && sameParty) return L.T("Stessa controparte e riferimento", "Same counterparty and reference");
        if (sameReference) return L.T("Riferimento condiviso (da verificare)", "Shared reference (to check)");
        if (sameSubject) return L.T("Stesso oggetto (da verificare)", "Same subject (to check)");
        return null;
    }
}
