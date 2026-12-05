using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Security;

namespace OnlyWorkspace.Tests;

/// <summary>#57: one unreadable ledger entry used to block every later request with no way to recover.</summary>
public sealed class PseudonymizationAuditStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ow-audit-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => TestArtifacts.DeleteDirectory(_directory, true);

    private static PseudonymizationAudit Record(DateTime utc)
    {
        var record = new PseudonymizationAudit { Utc = utc, Outcome = "completed" };
        record.Counts["PERSONA"] = 1;
        record.Revisions["catalog"] = "10";
        return record;
    }

    [Fact]
    public void UnreadableEntries_AreSetAside_AndTheLedgerKeepsWorking()
    {
        var store = new PseudonymizationAuditStore(_directory);
        var kept = Record(DateTime.UtcNow);
        store.Write(kept);
        string damaged = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".audit");
        File.WriteAllBytes(damaged, new byte[] { 1, 2, 3, 4 });
        string misnamed = Path.Combine(_directory, "not-a-request.audit");
        File.WriteAllText(misnamed, "synthetic");

        Assert.Equal(kept.RequestId, Assert.Single(store.Read()).RequestId);
        Assert.False(File.Exists(damaged));
        Assert.False(File.Exists(misnamed));
        var setAside = Directory.GetFiles(Path.Combine(_directory, PseudonymizationAuditStore.UnreadableFolder));
        Assert.Equal(2, setAside.Length);
        Assert.Contains(setAside, p => Path.GetFileName(p).StartsWith(Path.GetFileName(damaged) + ".", StringComparison.Ordinal));

        var next = Record(DateTime.UtcNow);
        store.Write(next);
        Assert.Equal(2, store.Read().Count);
    }

    [Fact]
    public void AnEntryUnderAnotherRequestName_IsSetAside()
    {
        var store = new PseudonymizationAuditStore(_directory);
        var record = Record(DateTime.UtcNow);
        store.Write(record);
        string original = Path.Combine(_directory, record.RequestId + ".audit");
        File.Move(original, Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".audit"));
        Assert.Empty(store.Read());
        Assert.Single(Directory.GetFiles(Path.Combine(_directory, PseudonymizationAuditStore.UnreadableFolder)));
    }

    [Fact]
    public void SetAsideCopies_ExpireAfterThirtyDays()
    {
        var now = DateTime.UtcNow;
        var store = new PseudonymizationAuditStore(_directory, () => now);
        store.Write(Record(now));
        File.WriteAllBytes(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".audit"), new byte[] { 9 });
        store.Read();
        string folder = Path.Combine(_directory, PseudonymizationAuditStore.UnreadableFolder);
        string copy = Assert.Single(Directory.GetFiles(folder));
        File.SetLastWriteTimeUtc(copy, now.AddDays(-31));
        store.Write(Record(now));
        Assert.Empty(Directory.GetFiles(folder));
    }
}
