using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using OnlyWorkspace.Core;
using OnlyWorkspace.Core.Privacy;
using OnlyWorkspace.Infrastructure.Logging;

namespace OnlyWorkspace.Infrastructure.Security;

/// <summary>
/// Per-user metadata, encrypted with DPAPI. Only this ledger expires, after 30 days. An entry that cannot be read
/// (damaged, another user's DPAPI key, invalid metadata) is moved to <c>unreadable</c> and logged instead of blocking
/// every later request (#57); those copies expire after 30 days too.
/// </summary>
public sealed class PseudonymizationAuditStore : IPseudonymizationAuditStore
{
    private readonly string _directory, _mutex;
    private readonly Func<DateTime> _utc;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OnlyWorkspace-PrivacyAudit-v1");
    public PseudonymizationAuditStore(string? directory = null, Func<DateTime>? utc = null)
    {
        _directory = Path.GetFullPath(directory ?? AppPaths.PseudonymizationAuditDirectory);
        _utc = utc ?? (() => DateTime.UtcNow);
        using var sha = SHA256.Create();
        _mutex = "Local\\OnlyWorkspace-PrivacyAudit-" + BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(_directory.ToUpperInvariant()))).Replace("-", "");
    }
    private T Locked<T>(Func<T> action)
    {
        using var gate = new Mutex(false, _mutex); bool held = false;
        try
        {
            try { held = gate.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { held = true; }
            if (!held) throw new IOException("Privacy audit busy.");
            return action();
        }
        finally { if (held) gate.ReleaseMutex(); }
    }
    public void Write(PseudonymizationAudit record) => Locked(() =>
    {
        Validate(record); Directory.CreateDirectory(_directory); CheckDirectory();
        var records = ReadFiles();
        string path = Path.Combine(_directory, record.RequestId + ".audit");
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] cipher = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(record), Entropy, DataProtectionScope.CurrentUser);
        using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { file.Write(cipher, 0, cipher.Length); file.Flush(true); }
        if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        foreach (var item in records.Where(r => r.Record.Utc <= _utc().AddDays(-30))) File.Delete(item.Path);
        PurgeUnreadable();
        return true;
    });
    public const string UnreadableFolder = "unreadable";
    private string UnreadableDirectory => Path.Combine(_directory, UnreadableFolder);
    private void SetAside(string path, string reason)
    {
        string target = Path.Combine(UnreadableDirectory, Path.GetFileName(path) + "." + _utc().ToString("yyyyMMddHHmmssfff") + "." + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(UnreadableDirectory);
        if ((File.GetAttributes(UnreadableDirectory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Invalid audit directory.");
        File.Move(path, target);
        // Only the file name and the reason: the entry may hold anything.
        OnlyWorkspaceLog.Logger.Warning("Privacy audit entry {Entry} could not be read ({Reason}) and was moved to {Folder}", Path.GetFileName(path), reason, UnreadableFolder);
    }
    private void PurgeUnreadable()
    {
        if (!Directory.Exists(UnreadableDirectory) || (File.GetAttributes(UnreadableDirectory) & FileAttributes.ReparsePoint) != 0) return;
        foreach (var path in Directory.EnumerateFiles(UnreadableDirectory))
            if (File.GetLastWriteTimeUtc(path) <= _utc().AddDays(-30)) File.Delete(path);
    }
    public IReadOnlyList<PseudonymizationAudit> Read() => Locked<IReadOnlyList<PseudonymizationAudit>>(() =>
    {
        if (!Directory.Exists(_directory)) return Array.Empty<PseudonymizationAudit>();
        CheckDirectory(); var records = ReadFiles();
        foreach (var item in records.Where(r => r.Record.Utc <= _utc().AddDays(-30))) File.Delete(item.Path);
        return records.Where(r => r.Record.Utc > _utc().AddDays(-30)).Select(r => r.Record).OrderByDescending(r => r.Utc).ToArray();
    });
    private void CheckDirectory()
    {
        if ((File.GetAttributes(_directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Invalid audit directory.");
    }
    private List<(string Path, PseudonymizationAudit Record)> ReadFiles()
    {
        var result = new List<(string, PseudonymizationAudit)>();
        foreach (var path in Directory.EnumerateFiles(_directory, "*.audit"))
        {
            var info = new FileInfo(path);
            PseudonymizationAudit record;
            try
            {
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 65536 || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
                    throw new InvalidDataException("Invalid audit entry.");
                record = JsonSerializer.Deserialize<PseudonymizationAudit>(ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser))
                    ?? throw new InvalidDataException("Invalid audit entry.");
                if (!IsValid(record) || record.RequestId != Path.GetFileNameWithoutExtension(path)) throw new InvalidDataException("Invalid audit identity.");
            }
            catch (Exception ex) when (ex is InvalidDataException or CryptographicException or JsonException or NotSupportedException)
            {
                // A locked or vanished file (IOException) is not set aside: it still stops this request, as before.
                SetAside(path, ex.GetType().Name);
                continue;
            }
            result.Add((path, record));
        }
        return result;
    }
    private static void Validate(PseudonymizationAudit record)
    {
        if (!IsValid(record)) throw new IOException("Invalid privacy audit metadata.");
    }
    private static bool IsValid(PseudonymizationAudit record)
    {
        return !(!Guid.TryParseExact(record.RequestId, "N", out _) || record.Utc.Kind != DateTimeKind.Utc ||
            record.Outcome is not ("prepared" or "dispatching" or "completed" or "failed" or "blocked" or "cancelled") ||
            record.Counts == null || record.Revisions == null || record.Counts.Count > 64 || record.Revisions.Count > 64 ||
            record.Counts.Any(p => p.Value < 0 || !Regex.IsMatch(p.Key, @"\A[A-Z][A-Z0-9]{1,15}\z")) ||
            record.Revisions.Any(p => !Regex.IsMatch(p.Key, @"\A[a-z][a-z0-9-]{0,63}\z") || !Regex.IsMatch(p.Value, @"\A[0-9A-Za-z.-]{1,64}\z")));
    }
}
