using System;
using System.Globalization;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Agents;

/// <summary>Sent email with no reply from others in its conversation.</summary>
public sealed class FollowUpCandidate
{
    public string EntryId { get; set; } = string.Empty;
    public string StoreId { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Recipients { get; set; } = string.Empty;
    public DateTime SentOn { get; set; }

    public int DaysWaiting(DateTime now) => Math.Max(0, (int)(now.Date - SentOn.Date).TotalDays);

    public string WhenLabel(DateTime now)
    {
        var it = L.Culture;
        int days = DaysWaiting(now);
        return L.T($"Inviata {SentOn.ToString("ddd d MMM", it)} a {Recipients} · {days} {(days == 1 ? "giorno" : "giorni")} senza risposta", $"Sent {SentOn.ToString("ddd d MMM", it)} to {Recipients} · {days} {(days == 1 ? "day" : "days")} without a reply");
    }
}
