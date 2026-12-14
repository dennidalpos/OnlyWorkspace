using System;
using System.Collections.Generic;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Core.Archive;

/// <summary>One line of the archive status: counts and a percentage, never a sentence.</summary>
public sealed class ArchiveMetric
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    /// <summary>"count", "bytes" or "tokens".</summary>
    public string Unit { get; set; } = "count";
    public long Done { get; set; }
    /// <summary>Null for a plain figure (space, tokens).</summary>
    public long? Total { get; set; }
    public long Remaining { get; set; }
    /// <summary>Excluded or failed: not counted in the percentage.</summary>
    public long Excluded { get; set; }
    public int? Percent { get; set; }
}

/// <summary>One mailbox of the archive status.</summary>
public sealed class ArchiveStoreMetric
{
    public string Name { get; set; } = string.Empty;
    /// <summary>Fixed label: "chiusa", "esclusa", "errore", "in attesa", "inventario"...</summary>
    public string State { get; set; } = string.Empty;
    public StatusLight Light { get; set; }
    public long Emails { get; set; }
    public long BodiesRemaining { get; set; }
    public int? BodiesPercent { get; set; }
    public long AttachmentsDone { get; set; }
    public long AttachmentsTotal { get; set; }
    public long FoldersDone { get; set; }
    public long Folders { get; set; }
    public DateTime? LastInventoryUtc { get; set; }
    public string Error { get; set; } = string.Empty;
}

/// <summary>Same figures in the Outlook pane and in the tray window.</summary>
public static class ArchiveMetrics
{
    /// <summary>Rounded down: 100% only when nothing is left.</summary>
    public static int? Percent(long done, long total) => total > 0 ? (int)Math.Min(100, Math.Floor(100.0 * Math.Max(0, done) / total)) : null;

    public static string PhaseLabel(string? phase) => phase switch
    {
        "off" => L.T("spento", "off"),
        "starting" => L.T("avvio", "starting"),
        "cleaning" => L.T("rimozione cassette", "removing mailboxes"),
        "headers" => L.T("intestazioni", "headers"),
        "bodies" => L.T("testi", "texts"),
        "waiting" => L.T("attesa inattività", "waiting for idle"),
        "paused" => L.T("in pausa", "paused"),
        "limit" => L.T("limite di spazio", "space limit"),
        "error" => L.T("errore", "error"),
        "sync" => L.T("sincronizzazione", "syncing"),
        "backfill" => L.T("storico", "history"),
        "idle" => L.T("aggiornato", "up to date"),
        _ => L.T("attesa", "waiting")
    };

    public static List<ArchiveMetric> Build(ArchiveStats s)
    {
        long bodiesLeft = s.BodiesPending + s.BodiesRetryable;
        long attachmentsLeft = s.AttachmentTextsPending + s.AttachmentTextsRetryable;
        long attachmentsDone = Math.Max(0, s.AttachmentTexts - attachmentsLeft - s.AttachmentTextsExcluded);
        var list = new List<ArchiveMetric>
        {
            Progress("bodies", L.T("Testi email", "Email texts"), s.BodiesIndexed, s.Emails, bodiesLeft, s.BodiesUnavailable),
            Progress("attachments", L.T("Allegati", "Attachments"), attachmentsDone, s.AttachmentTexts, attachmentsLeft, s.AttachmentTextsExcluded),
            Progress("folders", L.T("Cartelle", "Folders"), s.FoldersDone, s.Folders, Math.Max(0, s.Folders - s.FoldersDone - s.FoldersFailed), s.FoldersFailed)
        };
        if (s.PendingDeletions > 0) list.Add(new ArchiveMetric { Key = "deletions", Name = L.T("Pulizie in attesa", "Pending cleanups"), Done = s.PendingDeletions });
        list.Add(new ArchiveMetric { Key = "db", Name = "Database", Unit = "bytes", Done = s.DbBytes });
        list.Add(new ArchiveMetric { Key = "free", Name = L.T("Disco libero", "Free disk"), Unit = "bytes", Done = s.AvailableFreeBytes });
        return list;
    }

    private static ArchiveMetric Progress(string key, string name, long done, long total, long remaining, long excluded) => new()
    {
        Key = key,
        Name = name,
        Done = done,
        Total = total,
        Remaining = remaining,
        Excluded = excluded,
        Percent = Percent(done, total - excluded)
    };

    /// <summary>coverage null = never inventoried.</summary>
    public static ArchiveStoreMetric Store(string name, bool open, bool selected, ArchiveStoreCoverage? c)
    {
        var m = new ArchiveStoreMetric { Name = string.IsNullOrWhiteSpace(name) ? c?.DisplayName ?? string.Empty : name };
        if (c != null)
        {
            m.Emails = c.Emails;
            m.BodiesRemaining = c.BodiesPending;
            m.BodiesPercent = Percent(c.BodiesIndexed, c.BodiesIndexed + c.BodiesPending);
            m.AttachmentsDone = c.AttachmentsIndexed;
            m.AttachmentsTotal = c.AttachmentsTotal;
            m.FoldersDone = c.FoldersDone;
            m.Folders = c.Folders;
            m.LastInventoryUtc = c.LastInventoryUtc;
            m.Error = c.Error;
        }
        m.State = !open ? L.T("chiusa", "closed") : !selected ? L.T("esclusa", "excluded") : c == null ? L.T("in attesa", "waiting") : c.Error.Length > 0 ? L.T("errore", "error")
            : c.FoldersDone < c.Folders ? L.T("inventario", "inventory") : c.AbsenceVerified ? L.T("verificata", "verified") : c.CacheChecked ? L.T("cache verificata", "cache verified") : L.T("cache da controllare", "cache to check");
        // A coverage snapshot cannot prove that this mailbox is being processed right now.
        m.Light = !open || !selected ? StatusLight.Off : c == null ? StatusLight.Waiting : c.Error.Length > 0 ? StatusLight.Error
            : c.FoldersDone < c.Folders || c.BodiesPending > 0 ? StatusLight.Waiting
            : c.AbsenceVerified || c.CacheChecked ? StatusLight.Ok : StatusLight.Waiting;
        return m;
    }
}
