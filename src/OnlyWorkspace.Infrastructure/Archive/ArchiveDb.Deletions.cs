using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Data.Sqlite;
using OnlyWorkspace.Core.Archive;

namespace OnlyWorkspace.Infrastructure.Archive;

public sealed partial class ArchiveDb
{
    /// <summary>
    /// No other present copy of e (in folder f): the same Message-ID, or without one the same item of the same mailbox.
    /// #55: one NOT EXISTS with an OR between the two identities could use no index and read the whole table per email
    /// (FinishRescan 7.1 s with 10 deletions at 40,000 emails); two separate ones use ix_emails_message and the
    /// (folder_id, entry_id) key.
    /// </summary>
    private static string NoOtherPresentCopy(string otherFilter = "") =>
        "not exists(select 1 from emails other where coalesce(e.message_id,'')<>'' and other.message_id=e.message_id and other.present=1" + otherFilter + ") and " +
        "not exists(select 1 from folders of join emails other on other.folder_id=of.id and other.entry_id=e.entry_id where coalesce(e.message_id,'')='' and " +
        "of.store_id=f.store_id and coalesce(other.message_id,'')='' and other.present=1" + otherFilter + ")";

    private void PruneUnusedAddresses(SqliteTransaction tx)
    {
        Exec("delete from addresses where is_me=0 and id not in (select addr_id from email_addr)", tx);
        Exec("delete from counterparties where id not in (select cp_id from addresses where cp_id is not null)", tx);
    }
    private void QueueDeletedSources(string ids, SqliteTransaction tx)
    {
        long previous = Scalar<long>("select coalesce(max(id),0) from archive_deletions", tx);
        Exec("insert into archive_deletions(profile,store_id,entry_id,message_id,deleted_ticks) " +
            "select coalesce((select value from meta where key='profile'),''),f.store_id,e.entry_id,coalesce(e.message_id,''),$time " +
            "from emails e join folders f on f.id=e.folder_id where e.id in (" + ids + ") and " +
            NoOtherPresentCopy(" and other.id not in (" + ids + ")"),
            tx, ("$time", DateTime.UtcNow.Ticks));
        Exec("delete from archive_source_checks as s where exists(select 1 from archive_deletions d where d.id>$previous and " +
            "((d.message_id<>'' and s.message_id=d.message_id) or (d.message_id='' and s.message_id='' and s.store_id=d.store_id and s.entry_id=d.entry_id)))", tx,
            ("$previous", previous));
    }

    private const string UnseenSourceChecksSql = "from archive_source_checks s where s.checked_pass<>$p " +
        "and exists(select 1 from folders f where f.store_id=s.store_id and f.listed<>2) " +
        "and not exists(select 1 from emails e join folders f on f.id=e.folder_id where f.store_id=s.store_id and e.entry_id=s.entry_id and coalesce(e.message_id,'')=s.message_id)";

    private void AddUnseenSourceChecks(List<ArchiveEmailRef> result, int max)
    {
        using var cmd = Command("select s.id,s.entry_id,s.store_id " + UnseenSourceChecksSql + " order by s.id limit $max", null,
            ("$p", _pass), ("$max", Math.Max(0, Math.Min(500, max) - result.Count)));
        using var rows = cmd.ExecuteReader();
        while (rows.Read()) result.Add(new ArchiveEmailRef { Id = -rows.GetInt64(0), EntryId = rows.GetString(1), StoreId = rows.GetString(2) });
    }

    private bool HasUnseenSourceChecks()
    {
        return Scalar<long>("select count(*) " + UnseenSourceChecksSql, null, ("$p", _pass)) > 0;
    }

    private void ConfirmSourceChecks(IReadOnlyCollection<long> kept, IReadOnlyCollection<long> gone, SqliteTransaction tx)
    {
        var missing = new List<long>();
        var checkedIds = new List<long>();
        foreach (long id in kept) if (id < 0 && id != long.MinValue) checkedIds.Add(-id);
        foreach (long id in gone) if (id < 0 && id != long.MinValue) { checkedIds.Add(-id); missing.Add(-id); }
        if (checkedIds.Count == 0) return;
        Exec("insert into archive_deletions(profile,store_id,entry_id,message_id,deleted_ticks) " +
            "select coalesce((select value from meta where key='profile'),''),s.store_id,s.entry_id,s.message_id,$time " + UnseenSourceChecksSql +
            " and s.id in (" + InlineIds(missing) + ") and not exists(select 1 from emails e join folders f on f.id=e.folder_id where e.present=1 and " +
            "((s.message_id<>'' and e.message_id=s.message_id) or (s.message_id='' and coalesce(e.message_id,'')='' and f.store_id=s.store_id and e.entry_id=s.entry_id)))", tx,
            ("$p", _pass), ("$time", DateTime.UtcNow.Ticks));
        Exec("update archive_source_checks set checked_pass=$p where id in (" + InlineIds(checkedIds) + ")", tx, ("$p", _pass));
        Exec("delete from archive_source_checks where id in (" + InlineIds(missing) + ")", tx);
    }

    private void RemoveCheckedStoreSources(string filter, (string Name, object? Value)[] args, SqliteTransaction tx)
    {
        Exec("insert into archive_deletions(profile,store_id,entry_id,message_id,deleted_ticks) select " +
            "coalesce((select value from meta where key='profile'),''),s.store_id,s.entry_id,s.message_id,$time from archive_source_checks s where (" + filter + ") " +
            "and not exists(select 1 from emails e join folders f on f.id=e.folder_id where e.present=1 and ((s.message_id<>'' and e.message_id=s.message_id) or " +
            "(s.message_id='' and coalesce(e.message_id,'')='' and f.store_id=s.store_id and e.entry_id=s.entry_id)))", tx,
            args.Append(("$time", (object?)DateTime.UtcNow.Ticks)).ToArray());
        Exec("delete from archive_source_checks where " + filter, tx, args);
    }

    /// <summary>
    /// Deletions handed to the history cleanup at once. #55: every cleanup decrypts each saved conversation, so batches of
    /// 100 made a large removal take one full pass per 100 emails, one pass every 15 s.
    /// </summary>
    internal const int MaxDeletionBatch = 5000;

    public IReadOnlyList<ArchiveDeletedSource> PendingDeletions(int max = MaxDeletionBatch)
    {
        lock (_gate)
        {
            var result = new List<ArchiveDeletedSource>();
            using var cmd = Command("select id,profile,store_id,entry_id,message_id,deleted_ticks from archive_deletions order by id limit $max", null, ("$max", Math.Max(1, Math.Min(MaxDeletionBatch, max))));
            using var rows = cmd.ExecuteReader();
            while (rows.Read()) result.Add(new ArchiveDeletedSource
            {
                Id = rows.GetInt64(0),
                OutlookProfile = rows.GetString(1),
                StoreId = rows.GetString(2),
                EntryId = rows.GetString(3),
                MessageId = rows.GetString(4),
                DeletedUtc = new DateTime(rows.GetInt64(5), DateTimeKind.Utc)
            });
            return result;
        }
    }

    /// <summary>Do not acknowledge until both history invalidation and WAL truncation have succeeded.</summary>
    internal bool CompleteDeletions(IReadOnlyCollection<long> ids)
    {
        lock (_gate)
        {
            using (var checkpoint = Command("pragma wal_checkpoint(TRUNCATE)", null))
            using (var row = checkpoint.ExecuteReader())
                if (!row.Read() || row.GetInt64(0) != 0) return false;
            Exec("delete from archive_deletions where id in (" + InlineIds(ids) + ")");
            return true;
        }
    }
}
