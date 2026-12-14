using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OnlyWorkspace.Core;
using OnlyWorkspace.Core.Interfaces;
using OnlyWorkspace.Core.Models;
using OnlyWorkspace.Core.Validation;
using OnlyWorkspace.Infrastructure.Security;
using OnlyWorkspace.Core.Localization;

namespace OnlyWorkspace.Infrastructure.Configuration;

public static class ConfigurationBackupService
{
    private const int MaxConfigBytes = 4 * 1024 * 1024;
    private const int MaxSecretsBytes = 16 * 1024 * 1024;

    /// <summary>
    /// Prepare both files before replacing the active pair; recover the old vault on a handled config write failure.
    /// For the standard %ProgramData% folder the per-user vault goes to %LOCALAPPDATA%.
    /// </summary>
    public static void SaveConfiguration(string targetConfigDir, WorkspaceConfig config, DpapiSecretVault vault)
    {
        byte[] secrets = vault.ExportEncrypted();
        byte[] json = SerializeConfiguration(config, secrets);
        ReplacePair(targetConfigDir, json, secrets, File.Replace, AppPaths.SecretsDirectoryFor(targetConfigDir));
    }

    private static byte[] SerializeConfiguration(WorkspaceConfig config, byte[] secrets, string? vaultRevision = null)
    {
        ProviderCompatibility.Normalize(config);
        string? previousRevision = config.UserVaultRevision;
        try
        {
            config.UserVaultRevision = vaultRevision;
            byte[] json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config, ConfigJson.Write));
            ValidateContents(json, secrets, L.T("da salvare", "to save"));
            return json;
        }
        finally { config.UserVaultRevision = previousRevision; }
    }

    /// <summary>Stages only config.json for elevation and prepares an encrypted vault beside its eventual destination.</summary>
    internal static string StageStandardSave(string stagingDir, WorkspaceConfig config, DpapiSecretVault vault, string vaultPath)
    {
        byte[] secrets = vault.ExportEncrypted();
        string revision = AtomicFile.ShortId();
        ReplacePair(stagingDir, SerializeConfiguration(config, secrets, revision), null, File.Replace);
        Directory.CreateDirectory(Path.GetDirectoryName(vaultPath)!);
        string pending = PendingVaultPath(vaultPath, revision);
        AtomicFile.WriteAllBytes(pending, secrets);
        return pending;
    }

    internal static void PublishStandardVault(string pending, string vaultPath) => AtomicFile.Publish(pending, vaultPath);

    internal static void DiscardStandardVault(string pending) => TryDelete(pending);

    private static string PendingVaultPath(string vaultPath, string revision) => vaultPath + "." + revision + ".pending";

    internal static bool IsSelectedVault(string pending, string vaultPath, string? revision) =>
        revision != null && pending.Equals(PendingVaultPath(vaultPath, revision), StringComparison.OrdinalIgnoreCase);

    // The configuration switch activates the prepared keys. If promotion cannot finish, subsequent reads can
    // still open the exact encrypted vault selected by the installed config. Older configs use secrets.bin.
    internal static void LoadVault(ISecretVault vault, string vaultPath, string? revision)
    {
        if (revision?.Length == 12 && revision.All(Uri.IsHexDigit))
        {
            string pending = PendingVaultPath(vaultPath, revision);
            if (File.Exists(pending))
            {
                try
                {
                    vault.Load(pending);
                    if (File.Exists(pending)) return;
                }
                catch (FileNotFoundException) { } // Promotion may have just moved the file.
            }
        }
        vault.Load(vaultPath);
    }

    public static void CreateBackup(string configDir, string destinationZipPath)
    {
        if (string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir))
            throw new DirectoryNotFoundException(L.T($"Directory di configurazione non trovata: {configDir}", $"Configuration directory not found: {configDir}"));

        destinationZipPath = Path.GetFullPath(destinationZipPath);
        // These basenames are reserved even through alternate spellings of a configuration directory.
        string name = Path.GetFileName(destinationZipPath).Split(':')[0].TrimEnd('.', ' ');
        if (name.Equals("config.json", StringComparison.OrdinalIgnoreCase) || name.Equals("secrets.bin", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(L.T("Usare un nome diverso da config.json e secrets.bin per il backup.", "Use a name other than config.json and secrets.bin for the backup."));

        string configPath = Path.Combine(configDir, "config.json");
        string secretsPath = Path.Combine(configDir, "secrets.bin");
        if (!File.Exists(configPath)) throw new FileNotFoundException(L.T("La configurazione da salvare non è presente.", "The configuration to save is not present."), configPath);
        byte[] config = ReadFile(configPath, MaxConfigBytes);
        // The standard installation keeps the keys per user outside the backup: they are entered again after a restore.
        byte[]? secrets = !AppPaths.IsStandardConfigDirectory(configDir) && File.Exists(secretsPath) ? ReadFile(secretsPath, MaxSecretsBytes) : null;

        string? destDir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        string temporary = AtomicFile.TempName(destinationZipPath);
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(zip, "config.json", config);
                    if (secrets != null) WriteEntry(zip, "secrets.bin", secrets);
                }
                file.Flush(flushToDisk: true);
            }
            AtomicFile.Publish(temporary, destinationZipPath);
        }
        finally { TryDelete(temporary); }
    }

    /// <param name="targetConfigDir">The folder the backup is meant for: for the standard one the vault of the file, if any, is not read.</param>
    public static void ValidateBackup(string backupZipPath, string? targetConfigDir = null) =>
        ReadValidated(backupZipPath, targetConfigDir != null && AppPaths.IsStandardConfigDirectory(targetConfigDir));

    public static void RestoreBackup(string backupZipPath, string targetConfigDir)
    {
        bool standard = AppPaths.IsStandardConfigDirectory(targetConfigDir);
        var (config, secrets) = ReadValidated(backupZipPath, standard);
        ReplacePair(targetConfigDir, config, standard ? null : secrets, File.Replace);
    }

    /// <summary>SHA-256 (hex) of a staged file, or "-" when it is absent: the digest the elevated command receives on its command line.</summary>
    public static string StagedDigest(string path) =>
        File.Exists(path) ? Sha256Hex(File.ReadAllBytes(path)) : "-";

    /// <summary>
    /// Elevated half of a GUI save: the staged config.json (and secrets.bin, when staged) replace the pair in
    /// <paramref name="targetConfigDir"/> under the same validation and rollback as a restore. The staging folder is
    /// writable by the unelevated user, so the bytes read once must match the digests the GUI passed on the elevated
    /// command line: a file replaced after the consent is refused. Nothing is written when the staging is missing,
    /// unreadable, replaced or invalid.
    /// </summary>
    public static void ApplyStaged(string stagingDir, string targetConfigDir, string expectedConfigDigest, string expectedSecretsDigest)
    {
        string stagedConfig = Path.Combine(stagingDir, "config.json");
        string stagedSecrets = Path.Combine(stagingDir, "secrets.bin");
        if (!File.Exists(stagedConfig)) throw new FileNotFoundException(L.T("La configurazione da applicare non è presente.", "The configuration to apply is not present."), stagedConfig);
        byte[] config = ReadFile(stagedConfig, MaxConfigBytes);
        byte[]? secrets = File.Exists(stagedSecrets) ? ReadFile(stagedSecrets, MaxSecretsBytes) : null;
        // The elevated account may not be the user's: it never writes the per-user vault.
        if (secrets != null && AppPaths.IsStandardConfigDirectory(targetConfigDir))
            throw new InvalidDataException(L.T("Le chiavi sono per utente e non si applicano con i diritti di amministratore.", "The keys are per user and are not applied with administrator rights."));
        if (!DigestMatches(config, expectedConfigDigest) || (secrets == null ? expectedSecretsDigest != "-" : !DigestMatches(secrets, expectedSecretsDigest)))
            throw new InvalidDataException(L.T("I file da applicare sono stati modificati dopo l'autorizzazione. Riprovare il salvataggio.", "The files to apply were changed after the authorization. Try saving again."));
        config = ValidateContents(config, secrets, L.T("della configurazione da applicare", "of the configuration to apply"));
        ReplacePair(targetConfigDir, config, secrets, File.Replace);
    }

    private static bool DigestMatches(byte[] content, string expected) =>
        string.Equals(Sha256Hex(content), expected, StringComparison.OrdinalIgnoreCase);

    private static string Sha256Hex(byte[] content)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(content)).Replace("-", "");
    }

    /// <summary>
    /// secrets.bin is swapped first and kept as a backup until config.json is in place; on a handled second-write
    /// failure it is put back, and if that fails too the previous vault stays next to it and the error names it.
    /// </summary>
    internal static void ReplacePair(string targetConfigDir, byte[] config, byte[]? secrets, Action<string, string, string?> replace,
        string? secretsDirectory = null)
    {
        Directory.CreateDirectory(targetConfigDir);
        if (secrets != null && secretsDirectory != null) Directory.CreateDirectory(secretsDirectory);
        string configPath = Path.Combine(targetConfigDir, "config.json");
        string secretsPath = Path.Combine(secretsDirectory ?? targetConfigDir, "secrets.bin");
        string suffix = ".restore-" + AtomicFile.ShortId();
        string configStage = configPath + suffix;
        string secretsStage = secretsPath + suffix;
        string secretsBackup = secretsPath + suffix + ".bak";
        bool hadSecrets = File.Exists(secretsPath);
        bool secretsChanged = false;
        bool keepBackup = false;

        try
        {
            AtomicFile.WriteAllBytes(configStage, config);
            if (secrets != null) AtomicFile.WriteAllBytes(secretsStage, secrets);

            if (secrets != null)
            {
                if (hadSecrets) replace(secretsStage, secretsPath, secretsBackup);
                else File.Move(secretsStage, secretsPath);
                secretsChanged = true;
            }

            if (File.Exists(configPath)) replace(configStage, configPath, null);
            else File.Move(configStage, configPath);
        }
        catch (Exception writeError)
        {
            if (secretsChanged)
            {
                try
                {
                    if (hadSecrets) replace(secretsBackup, secretsPath, null);
                    else File.Delete(secretsPath);
                }
                catch (Exception rollbackError)
                {
                    keepBackup = true;
                    throw new IOException(L.T("La scrittura della configurazione è fallita e non è stato possibile riportare secrets.bin alla versione precedente. La copia precedente è in: ", "Writing the configuration failed and secrets.bin could not be restored to the previous version. The previous copy is in: ") + secretsBackup,
                        new AggregateException(writeError, rollbackError));
                }
            }
            throw;
        }
        finally
        {
            TryDelete(configStage);
            TryDelete(secretsStage);
            if (!keepBackup) TryDelete(secretsBackup);
        }
    }

    private static void TryDelete(string path)
    {
        // Cleanup must not turn a committed restore into a reported failure or mask a rollback error.
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static (byte[] Config, byte[]? Secrets) ReadValidated(string backupZipPath, bool ignoreSecrets)
    {
        if (!File.Exists(backupZipPath))
            throw new FileNotFoundException(L.T($"File di backup non trovato: {backupZipPath}", $"Backup file not found: {backupZipPath}"));

        byte[]? configBytes = null;
        byte[]? secretsBytes = null;
        try
        {
            using var zip = ZipFile.OpenRead(backupZipPath);
            foreach (var entry in zip.Entries)
            {
                if (entry.FullName == "config.json" && configBytes == null)
                    configBytes = ReadEntry(entry, MaxConfigBytes);
                else if (entry.FullName == "secrets.bin" && secretsBytes == null)
                    secretsBytes = ReadEntry(entry, MaxSecretsBytes);
                else
                    throw new InvalidOperationException(L.T("Il backup contiene file inattesi o duplicati.", "The backup contains unexpected or duplicate files."));
            }
        }
        catch (InvalidDataException)
        {
            throw new InvalidOperationException(L.T("Il file scelto non è un archivio di backup di OnlyWorkspace.", "The chosen file is not an OnlyWorkspace backup archive."));
        }

        if (configBytes == null)
            throw new InvalidOperationException(L.T("L'archivio di backup non contiene un file 'config.json' valido.", "The backup archive does not contain a valid 'config.json' file."));

        if (ignoreSecrets) secretsBytes = null;
        configBytes = ValidateContents(configBytes, secretsBytes, L.T("del backup", "of the backup"));
        return (configBytes, secretsBytes);
    }

    /// <param name="source">Italian genitive naming the origin in messages, e.g. "del backup".</param>
    private static byte[] ValidateContents(byte[] configBytes, byte[]? secretsBytes, string source)
    {
        WorkspaceConfig? config;
        try
        {
            config = JsonSerializer.Deserialize<WorkspaceConfig>(Encoding.UTF8.GetString(configBytes),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            config = null;
        }
        if (config == null)
            throw new InvalidOperationException(L.T($"Impossibile deserializzare il file 'config.json' {source}.", $"Cannot deserialize the 'config.json' file {source}."));

        bool upgraded = ProviderCompatibility.Normalize(config);
        var validation = ConfigurationValidator.Validate(config);
        if (!validation.IsValid)
            throw new InvalidOperationException(L.T($"Validazione {source} fallita: ", $"Validation {source} failed: ") + string.Join(", ", validation.Errors));

        if (secretsBytes != null)
        {
            try { new DpapiSecretVault().Load(secretsBytes); }
            catch (Exception ex) when (ex is CryptographicException || ex is JsonException)
            {
                throw new InvalidOperationException(L.T($"Le credenziali {source} non sono leggibili su questo PC: sono state create su un altro computer oppure sono danneggiate. Nessuna modifica eseguita.", $"The credentials {source} cannot be read on this PC: they were created on another computer or are damaged. No change made."));
            }
        }
        return upgraded ? Encoding.UTF8.GetBytes(JsonSerializer.Serialize(config, ConfigJson.Write)) : configBytes;
    }

    private static byte[] ReadFile(string path, int limit)
    {
        using var stream = File.OpenRead(path);
        return ReadBounded(stream, stream.Length, limit);
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int limit)
    {
        using var stream = entry.Open();
        return ReadBounded(stream, entry.Length, limit);
    }

    private static byte[] ReadBounded(Stream stream, long expectedLength, int limit)
    {
        if (expectedLength > limit) throw new InvalidOperationException(L.T("Un file del backup supera il limite consentito.", "A backup file exceeds the allowed limit."));
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > limit) throw new InvalidOperationException(L.T("Un file del backup supera il limite consentito.", "A backup file exceeds the allowed limit."));
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] contents)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(contents, 0, contents.Length);
    }
}
