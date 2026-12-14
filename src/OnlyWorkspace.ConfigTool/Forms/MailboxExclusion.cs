using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OnlyWorkspace.Core.Archive;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.ConfigTool.Forms;

/// <summary>
/// Excluding a mailbox from the archive removes its emails and data from this PC (#207): which mailboxes a change
/// excludes, and the question asked before it is saved. Pure, so tests drive it without a window.
/// </summary>
internal static class MailboxExclusion
{
    /// <summary>Mailboxes archived before the change and not after it.</summary>
    public static IReadOnlyList<string> Excluded(StoreScope persisted, IReadOnlyCollection<string> storeIds,
        bool allChecked, IReadOnlyCollection<string> archivedNow)
    {
        if (allChecked) return Array.Empty<string>();
        var before = storeIds.Where(persisted.Allows).ToList();
        return before.Where(id => !archivedNow.Contains(id, StringComparer.Ordinal)).ToList();
    }

    /// <param name="emails">Emails in the archive per excluded mailbox; null when the count could not be read.</param>
    public static string Question(IReadOnlyList<(string Name, int? Emails)> emails)
    {
        var it = L.Culture;
        string list = string.Join("\n", emails.Select(e => "• «" + e.Name + "»: " +
            (e.Emails is { } n ? n.ToString("N0", it) + L.T(" email", " emails") : L.T("numero di email non leggibile", "number of emails not readable"))));
        return L.T("Escludere queste cassette dall'archivio?\n\n", "Exclude these mailboxes from the archive?\n\n") + list +
            L.T("\n\nLe email, i fatti, gli allegati letti e le scelte di queste cassette saranno eliminati dall'archivio di questo PC. ", "\n\nThe emails, facts, attachments read and choices of these mailboxes will be deleted from this PC's archive. ") +
            L.T("Non si possono recuperare; le email restano in Outlook e, se riattivi la cassetta, vengono archiviate di nuovo.", "They cannot be recovered; the emails stay in Outlook and, if you turn the mailbox on again, they are archived again.");
    }
}
