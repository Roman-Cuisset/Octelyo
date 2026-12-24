using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using Octelyo.Abstractions;

namespace Octelyo.Engine;

public sealed record BackupFileManifestEntry(
    string Name,
    long SizeBytes,
    string Sha256,
    int? ApplicationId = null,
    int? SchemaVersion = null);

public sealed record BackupManifest(
    int FormatVersion,
    string Product,
    string ProductVersion,
    DateTimeOffset CreatedUtc,
    bool IsAutomatic,
    string IntegrityNote,
    IReadOnlyList<BackupFileManifestEntry> Files);

public sealed record BackupCreateResult(
    bool Succeeded,
    string? ArchivePath,
    long ArchiveBytes,
    BackupManifest? Manifest,
    string? Error = null);

public sealed record BackupValidationResult(
    bool IsValid,
    BackupManifest? Manifest,
    long TotalUncompressedBytes,
    IReadOnlyList<string> Warnings,
    string? Error = null);

public sealed record BackupRestoreResult(
    bool Succeeded,
    string? SafetyBackupPath,
    int FilesRestored,
    bool RolledBack,
    string? Error = null);

public sealed record RestoreJournal(
    string State,
    string StartedUtc,
    string? SafetyBackupPath,
    string? SourceArchivePath,
    IReadOnlyList<string> TargetFiles,
    IReadOnlyDictionary<string, bool> ExistedBefore);

/// <summary>
/// Portable, atomic, WAL-safe backup and hardened restore service for all Octelyo data:
/// - <c>octelyo.db</c>, <c>octelyo-apps.db</c>, <c>octelyo-budgets.db</c> (via SQLite online backup API)
/// - <c>settings.json</c> (including UI, widget, and collection preferences)
/// Excludes locks, temporary files, logs, caches, and never touches OctetLedger or other users' data.
/// </summary>
public sealed class OctelyoBackupService
{
    public const int CurrentFormatVersion = 1;
    public const string ManifestFileName = "manifest.json";
    public const int MaxAutomaticBackupsToKeep = 5;
    public const long MaxArchiveEntryBytes = 512L * 1024 * 1024; // 512 MiB per file cap
    public const long MaxTotalUncompressedBytes = 1024L * 1024 * 1024; // 1 GiB total cap
    public const int MaxAllowedEntries = 16;
    public const long MaxManifestBytes = 64L * 1024; // 64 KiB cap for manifest.json
    public const long MaxSettingsBytes = 1024L * 1024; // 1 MiB cap for settings.json
    public const int OctetLedgerCoreAppId = 0x4F4C4447; // 'OLDG'
    public static readonly TimeSpan AutomaticBackupInterval = TimeSpan.FromDays(7);

    public const string IntegrityNoteText =
        "SHA-256 verifies file integrity against accidental corruption or modification inside the archive, " +
        "but does not prove cryptographic authenticity or origin.";

    private static readonly HashSet<string> AllowedPayloadFiles = new(StringComparer.Ordinal)
    {
        OctelyoPlatformPaths.DatabaseFileName,
        OctelyoPlatformPaths.AppsDatabaseFileName,
        OctelyoPlatformPaths.BudgetsDatabaseFileName,
        OctelyoPlatformPaths.SettingsFileName
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly JsonSerializerOptions SettingsJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly OctelyoPlatformPaths paths;
    private readonly ISettingsStore settingsStore;

    public OctelyoBackupService(OctelyoPlatformPaths paths, ISettingsStore settingsStore)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.settingsStore = settingsStore ?? throw new ArgumentNullException(nameof(settingsStore));
    }

    public string ResolveBackupsDirectory(string? customDirectory = null) =>
        !string.IsNullOrWhiteSpace(customDirectory)
            ? Path.GetFullPath(customDirectory)
            : paths.BackupsDirectory;

    public static bool IsAutomaticBackupDue(AppSettings settings, DateTimeOffset nowUtc)
    {
        if (!settings.AutomaticBackups) return false;
        if (!settings.AutoBackupLastUtc.HasValue) return true;
        return (nowUtc - settings.AutoBackupLastUtc.Value) >= AutomaticBackupInterval;
    }

    public BackupCreateResult CreateBackup(
        string? destinationArchivePath = null,
        bool isAutomatic = false,
        string? customDirectory = null,
        DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        string targetPath;

        try
        {
            if (!string.IsNullOrWhiteSpace(destinationArchivePath))
            {
                targetPath = Path.GetFullPath(destinationArchivePath);
                var parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            }
            else
            {
                var dir = ResolveBackupsDirectory(customDirectory);
                Directory.CreateDirectory(dir);
                var prefix = isAutomatic ? "octelyo-auto-backup" : "octelyo-backup";
                var stamp = now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
                targetPath = Path.Combine(dir, $"{prefix}-{stamp}.zip");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new BackupCreateResult(false, null, 0, null, ex.Message);
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"octelyo-bkp-{Guid.NewGuid():N}");
        var tempZipPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            Directory.CreateDirectory(stagingDir);
            var entries = new List<BackupFileManifestEntry>();

            // 1. Consistent WAL-safe snapshots of all present SQLite databases.
            SnapshotSqliteIfExists(paths.DatabasePath, OctelyoPlatformPaths.DatabaseFileName, stagingDir, OctetLedgerCoreAppId, entries);
            SnapshotSqliteIfExists(paths.AppsDatabasePath, OctelyoPlatformPaths.AppsDatabaseFileName, stagingDir, AppTrafficHistoryStore.ApplicationId, entries);
            SnapshotSqliteIfExists(paths.BudgetsDatabasePath, OctelyoPlatformPaths.BudgetsDatabaseFileName, stagingDir, BudgetStore.ApplicationId, entries);

            // 2. Settings snapshot (atomic copy of the JSON file if present, excluding locks).
            if (File.Exists(paths.SettingsPath))
            {
                var dest = Path.Combine(stagingDir, OctelyoPlatformPaths.SettingsFileName);
                File.Copy(paths.SettingsPath, dest, overwrite: true);
                var bytes = new FileInfo(dest).Length;
                entries.Add(new BackupFileManifestEntry(
                    OctelyoPlatformPaths.SettingsFileName,
                    bytes,
                    ComputeSha256Hex(dest)));
            }

            var manifest = new BackupManifest(
                FormatVersion: CurrentFormatVersion,
                Product: OctelyoPlatformPaths.DefaultProductName,
                ProductVersion: OctetLedgerEngineInfo.ProductVersion,
                CreatedUtc: now,
                IsAutomatic: isAutomatic,
                IntegrityNote: IntegrityNoteText,
                Files: entries);

            var manifestPath = Path.Combine(stagingDir, ManifestFileName);
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions));

            // 3. Create zip archive in temporary location first.
            using (var zip = ZipFile.Open(tempZipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(manifestPath, ManifestFileName, CompressionLevel.Optimal);
                foreach (var entry in entries)
                {
                    var src = Path.Combine(stagingDir, entry.Name);
                    zip.CreateEntryFromFile(src, entry.Name, CompressionLevel.Optimal);
                }
            }

            // 4. Verify generated archive BEFORE finalizing or rotating old backups.
            var verify = ValidateArchive(tempZipPath, runSqliteIntegrityChecks: true);
            if (!verify.IsValid)
            {
                return new BackupCreateResult(false, null, 0, null, $"Backup verification failed: {verify.Error}");
            }

            // 5. Finalize atomically without silently overwriting an existing file.
            if (File.Exists(targetPath))
            {
                if (!string.IsNullOrWhiteSpace(destinationArchivePath))
                {
                    return new BackupCreateResult(false, null, 0, null, $"Destination backup file already exists and will not be overwritten: '{targetPath}'.");
                }
                // Rare same-millisecond collision for auto-generated names: disambiguate cleanly.
                var dir = Path.GetDirectoryName(targetPath)!;
                var stem = Path.GetFileNameWithoutExtension(targetPath);
                targetPath = Path.Combine(dir, $"{stem}-{Guid.NewGuid().ToString("N")[..8]}.zip");
            }
            File.Move(tempZipPath, targetPath, overwrite: false);
            var archiveBytes = new FileInfo(targetPath).Length;

            if (isAutomatic)
            {
                try
                {
                    settingsStore.Update(s => s with { AutoBackupLastUtc = now });
                }
                catch { /* Keep valid backup even if settings timestamp update fails. */ }

                RotateAutomaticBackups(Path.GetDirectoryName(targetPath)!, MaxAutomaticBackupsToKeep);
            }

            return new BackupCreateResult(true, targetPath, archiveBytes, manifest);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            return new BackupCreateResult(false, null, 0, null, ex.Message);
        }
        finally
        {
            TryDeleteFile(tempZipPath);
            TryDeleteDirectory(stagingDir);
        }
    }

    public static void RotateAutomaticBackups(string directory, int maxKeep = MaxAutomaticBackupsToKeep)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return;
        try
        {
            // Verify backup manifest before deleting: never rely on filename prefix alone.
            // Manual backups are NEVER deleted by rotation, even if renamed to match the auto prefix.
            var candidates = Directory.EnumerateFiles(directory, "*.zip", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .Where(IsVerifiedAutomaticBackupArchive)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            for (var i = Math.Max(1, maxKeep); i < candidates.Length; i++)
            {
                TryDeleteFile(candidates[i].FullName);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Rotation must never destroy existing valid backups.
        }
    }

    private static bool IsVerifiedAutomaticBackupArchive(FileInfo file)
    {
        if (!file.Exists || IsReparsePoint(file.FullName)) return false;
        try
        {
            using var archive = ZipFile.OpenRead(file.FullName);
            var manifestEntry = archive.GetEntry(ManifestFileName);
            if (manifestEntry is null) return false;
            var manifestBytes = ReadEntryBytesBounded(manifestEntry, MaxManifestBytes);
            var manifest = JsonSerializer.Deserialize<BackupManifest>(manifestBytes, JsonOptions);
            return manifest is not null
                   && string.Equals(manifest.Product, OctelyoPlatformPaths.DefaultProductName, StringComparison.Ordinal)
                   && manifest.FormatVersion is > 0 and <= CurrentFormatVersion
                   && manifest.IsAutomatic;
        }
        catch
        {
            // Unknown, manual, or unreadable archive: never delete during automatic rotation.
            return false;
        }
    }

    public IReadOnlyList<FileInfo> ListBackups(string? customDirectory = null)
    {
        var dir = ResolveBackupsDirectory(customDirectory);
        if (!Directory.Exists(dir)) return [];
        try
        {
            return Directory.EnumerateFiles(dir, "*.zip", SearchOption.TopDirectoryOnly)
                .Select(p => new FileInfo(p))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    public static BackupValidationResult ValidateArchive(string archivePath, bool runSqliteIntegrityChecks = true)
    {
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return new BackupValidationResult(false, null, 0, warnings, "Backup archive file does not exist.");
        }

        // Refuse symlink/reparse point archive targets.
        if (IsReparsePoint(archivePath))
        {
            return new BackupValidationResult(false, null, 0, warnings, "Backup archive path is a symbolic link or reparse point and was refused.");
        }

        var tempExtract = Path.Combine(Path.GetTempPath(), $"octelyo-val-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempExtract);

            using var archive = ZipFile.OpenRead(archivePath);
            if (archive.Entries.Count == 0 || archive.Entries.Count > MaxAllowedEntries)
            {
                return new BackupValidationResult(false, null, 0, warnings, $"Unexpected archive entry count ({archive.Entries.Count}).");
            }

            long totalUncompressed = 0;
            ZipArchiveEntry? manifestEntry = null;
            var seenNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName;
                if (IsUnsafeEntryName(name))
                {
                    return new BackupValidationResult(false, null, 0, warnings, $"Unsafe archive entry path rejected: '{name}'.");
                }

                // Reject Unix symlinks stored inside zip external attributes.
                if (IsZipSymlink(entry))
                {
                    return new BackupValidationResult(false, null, 0, warnings, $"Symbolic link entry rejected: '{name}'.");
                }

                if (!seenNames.Add(name))
                {
                    return new BackupValidationResult(false, null, 0, warnings, $"Duplicate archive entry rejected: '{name}'.");
                }

                if (entry.Length < 0 || entry.Length > MaxArchiveEntryBytes)
                {
                    return new BackupValidationResult(false, null, 0, warnings, $"Archive entry '{name}' exceeds maximum allowed size.");
                }

                totalUncompressed += entry.Length;
                if (totalUncompressed > MaxTotalUncompressedBytes)
                {
                    return new BackupValidationResult(false, null, 0, warnings, "Backup archive exceeds maximum uncompressed size limit.");
                }

                if (string.Equals(name, ManifestFileName, StringComparison.Ordinal))
                {
                    manifestEntry = entry;
                }
                else if (!AllowedPayloadFiles.Contains(name))
                {
                    return new BackupValidationResult(false, null, 0, warnings, $"Unexpected file in backup archive: '{name}'.");
                }
            }

            if (manifestEntry is null)
            {
                return new BackupValidationResult(false, null, 0, warnings, "Backup archive is missing manifest.json.");
            }

            BackupManifest? manifest;
            long totalActualUncompressed = 0;
            {
                var manifestBytes = ReadEntryBytesBounded(manifestEntry, MaxManifestBytes);
                totalActualUncompressed += manifestBytes.Length;
                manifest = JsonSerializer.Deserialize<BackupManifest>(manifestBytes, JsonOptions);
            }

            if (manifest is null)
            {
                return new BackupValidationResult(false, null, 0, warnings, "Backup manifest is empty or invalid.");
            }

            if (!string.Equals(manifest.Product, OctelyoPlatformPaths.DefaultProductName, StringComparison.Ordinal))
            {
                return new BackupValidationResult(false, null, 0, warnings, $"Backup belongs to another product ('{manifest.Product}').");
            }

            if (manifest.FormatVersion <= 0 || manifest.FormatVersion > CurrentFormatVersion)
            {
                return new BackupValidationResult(false, null, 0, warnings, $"Backup format version v{manifest.FormatVersion} is not compatible with v{CurrentFormatVersion}.");
            }

            if (manifest.Files is null || manifest.Files.Count == 0)
            {
                return new BackupValidationResult(false, manifest, 0, warnings, "Backup manifest lists no files.");
            }

            var manifestNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in manifest.Files)
            {
                if (!AllowedPayloadFiles.Contains(f.Name) || !manifestNames.Add(f.Name))
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"Invalid or duplicate manifest entry '{f.Name}'.");
                }

                if (f.SizeBytes < 0)
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"Invalid negative size for '{f.Name}'.");
                }

                var zipEntry = archive.GetEntry(f.Name);
                if (zipEntry is null)
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"File listed in manifest is missing from archive: '{f.Name}'.");
                }

                var perFileCap = string.Equals(f.Name, OctelyoPlatformPaths.SettingsFileName, StringComparison.Ordinal)
                    ? MaxSettingsBytes
                    : MaxArchiveEntryBytes;
                var remainingBudget = MaxTotalUncompressedBytes - totalActualUncompressed;
                if (remainingBudget < 0)
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, "Backup archive exceeds maximum actual uncompressed size limit.");
                }

                var destPath = Path.Combine(tempExtract, f.Name);
                var actualLen = ExtractEntryBounded(zipEntry, destPath, Math.Min(perFileCap, remainingBudget));
                totalActualUncompressed += actualLen;
                if (actualLen != f.SizeBytes)
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"Size mismatch for '{f.Name}' (expected {f.SizeBytes}, actual {actualLen}).");
                }

                var actualHash = ComputeSha256Hex(destPath);
                if (!string.Equals(actualHash, f.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"SHA-256 mismatch for '{f.Name}'.");
                }

                if (string.Equals(f.Name, OctelyoPlatformPaths.SettingsFileName, StringComparison.Ordinal))
                {
                    var settingsError = ValidateSettingsJson(destPath);
                    if (settingsError is not null)
                    {
                        return new BackupValidationResult(false, manifest, 0, warnings, settingsError);
                    }
                }
                else if (runSqliteIntegrityChecks && f.Name.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    var dbError = ValidateDatabaseIdentityAndIntegrity(destPath, f.Name, f.ApplicationId, f.SchemaVersion);
                    if (dbError is not null)
                    {
                        return new BackupValidationResult(false, manifest, 0, warnings, dbError);
                    }
                }
            }

            // Ensure no payload file in the zip was omitted from the manifest.
            foreach (var name in seenNames)
            {
                if (name != ManifestFileName && !manifestNames.Contains(name))
                {
                    return new BackupValidationResult(false, manifest, 0, warnings, $"Archive contains unlisted file '{name}'.");
                }
            }

            return new BackupValidationResult(true, manifest, totalActualUncompressed, warnings);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or SqliteException or UnauthorizedAccessException)
        {
            return new BackupValidationResult(false, null, 0, warnings, ex.Message);
        }
        finally
        {
            TryDeleteDirectory(tempExtract);
        }
    }

    public BackupRestoreResult RestoreBackup(
        string archivePath,
        bool preserveCurrentConsent = true,
        DateTimeOffset? nowUtc = null)
    {
        var now = (nowUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
        {
            return new BackupRestoreResult(false, null, 0, RolledBack: false, "Backup archive file does not exist.");
        }
        if (IsReparsePoint(archivePath))
        {
            return new BackupRestoreResult(false, null, 0, RolledBack: false, "Backup archive path is a symbolic link or reparse point and was refused.");
        }

        // Eliminate TOCTOU between validation and extraction: copy the archive once into a private
        // temporary file and perform BOTH validation and extraction exclusively from that private copy.
        var privateCopyDir = Path.Combine(Path.GetTempPath(), $"octelyo-rst-copy-{Guid.NewGuid():N}");
        var privateArchivePath = Path.Combine(privateCopyDir, "archive.zip");
        try
        {
            Directory.CreateDirectory(privateCopyDir);
            File.Copy(archivePath, privateArchivePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDeleteDirectory(privateCopyDir);
            return new BackupRestoreResult(false, null, 0, RolledBack: false, $"Could not stage private copy of backup archive: {ex.Message}");
        }

        try
        {
            return RestoreFromPrivateCopy(privateArchivePath, Path.GetFullPath(archivePath), preserveCurrentConsent, now);
        }
        finally
        {
            TryDeleteDirectory(privateCopyDir);
        }
    }

    private BackupRestoreResult RestoreFromPrivateCopy(
        string privateArchivePath,
        string originalSourcePath,
        bool preserveCurrentConsent,
        DateTimeOffset now)
    {
        var validation = ValidateArchive(privateArchivePath, runSqliteIntegrityChecks: true);
        if (!validation.IsValid || validation.Manifest is null)
        {
            return new BackupRestoreResult(false, null, 0, RolledBack: false, validation.Error ?? "Invalid backup archive.");
        }

        // Check available disk space before making any changes.
        try
        {
            Directory.CreateDirectory(paths.DataDirectory);
            var root = Path.GetPathRoot(paths.DataDirectory);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                var required = Math.Max(validation.TotalUncompressedBytes * 3, 10L * 1024 * 1024);
                if (drive.IsReady && drive.AvailableFreeSpace < required)
                {
                    return new BackupRestoreResult(false, null, 0, RolledBack: false,
                        $"Insufficient free disk space (required ~{required / (1024 * 1024)} MiB).");
                }
            }
        }
        catch (IOException) { }

        // Save current consent and sensitive feature toggles so restore cannot silently re-enable them.
        AppSettings? priorSettings = null;
        try { priorSettings = settingsStore.Load(); }
        catch { }

        // Step 1: Mandatory safety backup of current live state.
        string? safetyBackupPath = null;
        var hasExistingData = AllowedPayloadFiles.Any(f => File.Exists(Path.Combine(paths.DataDirectory, f)));
        if (hasExistingData)
        {
            var safety = CreateBackup(
                destinationArchivePath: Path.Combine(paths.BackupsDirectory, $"octelyo-pre-restore-{now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..8]}.zip"),
                isAutomatic: false,
                nowUtc: now);
            if (!safety.Succeeded)
            {
                return new BackupRestoreResult(false, null, 0, RolledBack: false,
                    $"Could not create pre-restore safety backup: {safety.Error}");
            }
            safetyBackupPath = safety.ArchivePath;
        }

        // Step 2: Stage validated files into a temp folder inside the target directory filesystem.
        var stagingDir = Path.Combine(paths.DataDirectory, $".restore-staging-{Guid.NewGuid():N}");
        var rollbackDir = Path.Combine(paths.DataDirectory, $".restore-rollback-{Guid.NewGuid():N}");
        var existedBefore = new Dictionary<string, bool>(StringComparer.Ordinal);
        var targetFiles = validation.Manifest.Files.Select(f => f.Name).ToArray();
        var replaced = new List<string>();

        try
        {
            Directory.CreateDirectory(stagingDir);
            Directory.CreateDirectory(rollbackDir);

            using (var zip = ZipFile.OpenRead(privateArchivePath))
            {
                foreach (var entry in validation.Manifest.Files)
                {
                    var z = zip.GetEntry(entry.Name) ?? throw new InvalidDataException($"Missing entry '{entry.Name}'.");
                    var stagedPath = Path.Combine(stagingDir, entry.Name);
                    var perFileCap = string.Equals(entry.Name, OctelyoPlatformPaths.SettingsFileName, StringComparison.Ordinal)
                        ? MaxSettingsBytes
                        : MaxArchiveEntryBytes;
                    var extractedLen = ExtractEntryBounded(z, stagedPath, perFileCap);
                    var actualHash = ComputeSha256Hex(stagedPath);
                    if (extractedLen != entry.SizeBytes || !string.Equals(actualHash, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Integrity check failed during extraction for '{entry.Name}'.");
                    }

                    var livePath = Path.Combine(paths.DataDirectory, entry.Name);
                    existedBefore[entry.Name] = File.Exists(livePath);
                }
            }

            // Step 3: Write restore journal BEFORE modifying live files.
            WriteRestoreJournal(new RestoreJournal(
                "in_progress",
                now.ToString("O", CultureInfo.InvariantCulture),
                safetyBackupPath,
                originalSourcePath,
                targetFiles,
                existedBefore));

            // Step 4: Move existing live files (+ WAL/SHM sidecars) aside into rollbackDir, then swap staged files in.
            foreach (var name in targetFiles)
            {
                var livePath = Path.Combine(paths.DataDirectory, name);
                var backupCopy = Path.Combine(rollbackDir, name);

                if (File.Exists(livePath))
                {
                    File.Move(livePath, backupCopy, overwrite: true);
                }
                MoveWalSidecars(livePath, rollbackDir);

                var stagedPath = Path.Combine(stagingDir, name);
                File.Move(stagedPath, livePath, overwrite: true);
                replaced.Add(name);
            }

            WriteRestoreJournal(new RestoreJournal(
                "post_restore",
                now.ToString("O", CultureInfo.InvariantCulture),
                safetyBackupPath,
                originalSourcePath,
                targetFiles,
                existedBefore));

            // Step 5: Post-restore hygiene (prevent double-counting, stale notifications, and silent re-enabling).
            ResetGlobalAdapterBaselinesAfterRestore(paths.DatabasePath);
            SuppressStaleBudgetNotificationsAfterRestore(paths.BudgetsDatabasePath, now);
            if (priorSettings is not null && File.Exists(paths.SettingsPath))
            {
                try
                {
                    settingsStore.Update(s => s with
                    {
                        CollectionConsentGranted = preserveCurrentConsent ? priorSettings.CollectionConsentGranted : s.CollectionConsentGranted,
                        PerAppMonitoringEnabled = s.PerAppMonitoringEnabled && priorSettings.PerAppMonitoringEnabled,
                        DesktopWidgetEnabled = s.DesktopWidgetEnabled && priorSettings.DesktopWidgetEnabled,
                        AutoStartEnabled = s.AutoStartEnabled && priorSettings.AutoStartEnabled,
                        AutomaticBackups = s.AutomaticBackups && priorSettings.AutomaticBackups,
                        UpdateCheckEnabled = s.UpdateCheckEnabled && priorSettings.UpdateCheckEnabled,
                        AutomaticUpdateInstall = false
                    });
                }
                catch { }
            }

            // Step 6: Clear journal & rollback directory.
            TryDeleteFile(paths.RestoreJournalPath);
            TryDeleteDirectory(rollbackDir);
            TryDeleteDirectory(stagingDir);

            return new BackupRestoreResult(true, safetyBackupPath, replaced.Count, RolledBack: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidDataException)
        {
            // Roll back cleanly to the original files in rollbackDir.
            var rolledBack = true;
            foreach (var name in replaced)
            {
                try
                {
                    var livePath = Path.Combine(paths.DataDirectory, name);
                    DeleteWalSidecars(livePath);
                    if (existedBefore.TryGetValue(name, out var existed) && existed)
                    {
                        var backupCopy = Path.Combine(rollbackDir, name);
                        if (File.Exists(backupCopy))
                        {
                            File.Move(backupCopy, livePath, overwrite: true);
                            RestoreWalSidecars(rollbackDir, livePath, name);
                        }
                    }
                    else
                    {
                        TryDeleteFile(livePath);
                    }
                }
                catch
                {
                    rolledBack = false;
                }
            }

            TryDeleteFile(paths.RestoreJournalPath);
            TryDeleteDirectory(stagingDir);
            TryDeleteDirectory(rollbackDir);

            return new BackupRestoreResult(false, safetyBackupPath, 0, rolledBack, ex.Message);
        }
    }

    public bool HasPendingInterruptedRestore() => File.Exists(paths.RestoreJournalPath);

    /// <summary>Attempts to recover cleanly if a prior restore was interrupted mid-swap.</summary>
    public bool RecoverInterruptedRestoreIfPresent()
    {
        if (!File.Exists(paths.RestoreJournalPath)) return false;
        try
        {
            var json = File.ReadAllText(paths.RestoreJournalPath);
            var journal = JsonSerializer.Deserialize<RestoreJournal>(json, JsonOptions);
            if (journal?.SafetyBackupPath is not null && File.Exists(journal.SafetyBackupPath))
            {
                var res = RestoreBackup(journal.SafetyBackupPath, preserveCurrentConsent: true);
                return res.Succeeded;
            }
            TryDeleteFile(paths.RestoreJournalPath);
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static void SnapshotSqliteIfExists(
        string sourceDbPath,
        string entryName,
        string stagingDir,
        int expectedAppId,
        List<BackupFileManifestEntry> entries)
    {
        if (!File.Exists(sourceDbPath)) return;

        var destPath = Path.Combine(stagingDir, entryName);
        int appId;
        int userVersion;

        using (var src = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = sourceDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString()))
        {
            src.Open();
            using var dst = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = destPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = false
            }.ToString());
            dst.Open();
            src.BackupDatabase(dst);

            using var cmd = dst.CreateCommand();
            cmd.CommandText = "PRAGMA application_id;";
            appId = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            cmd.CommandText = "PRAGMA user_version;";
            userVersion = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (appId != 0 && appId != expectedAppId)
        {
            throw new InvalidDataException($"Database '{entryName}' has unexpected application_id 0x{appId:X8}.");
        }

        entries.Add(new BackupFileManifestEntry(
            entryName,
            new FileInfo(destPath).Length,
            ComputeSha256Hex(destPath),
            appId,
            userVersion));
    }

    private static string? ValidateDatabaseIdentityAndIntegrity(string dbPath, string logicalName, int? manifestAppId = null, int? manifestSchemaVersion = null)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        conn.Open();

        int appId;
        int userVersion;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "PRAGMA application_id;";
            appId = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            cmd.CommandText = "PRAGMA user_version;";
            userVersion = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        var (expectedAppId, maxSchema) = logicalName switch
        {
            OctelyoPlatformPaths.DatabaseFileName => (OctetLedgerCoreAppId, OctetLedgerEngineInfo.SchemaVersion),
            OctelyoPlatformPaths.AppsDatabaseFileName => (AppTrafficHistoryStore.ApplicationId, AppTrafficHistoryStore.CurrentSchemaVersion),
            OctelyoPlatformPaths.BudgetsDatabaseFileName => (BudgetStore.ApplicationId, BudgetStore.CurrentSchemaVersion),
            _ => (0, 0)
        };

        if (expectedAppId != 0 && appId != expectedAppId)
        {
            return $"Database '{logicalName}' failed identity verification (application_id=0x{appId:X8}, expected 0x{expectedAppId:X8}).";
        }
        if (manifestAppId.HasValue && manifestAppId.Value != appId)
        {
            return $"Database '{logicalName}' manifest application_id mismatch (0x{manifestAppId.Value:X8} vs actual 0x{appId:X8}).";
        }
        if (maxSchema > 0 && userVersion > maxSchema)
        {
            return $"Database '{logicalName}' schema v{userVersion} is newer than supported v{maxSchema}.";
        }
        if (manifestSchemaVersion.HasValue && manifestSchemaVersion.Value != userVersion)
        {
            return $"Database '{logicalName}' manifest schemaVersion mismatch ({manifestSchemaVersion.Value} vs actual {userVersion}).";
        }

        using (var ic = conn.CreateCommand())
        {
            ic.CommandText = "PRAGMA integrity_check;";
            var res = Convert.ToString(ic.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(res, "ok", StringComparison.OrdinalIgnoreCase))
            {
                return $"Database '{logicalName}' failed SQLite integrity check: {res}";
            }
        }
        using (var fk = conn.CreateCommand())
        {
            fk.CommandText = "PRAGMA foreign_key_check;";
            using var r = fk.ExecuteReader();
            if (r.Read())
            {
                return $"Database '{logicalName}' failed foreign key check on table '{r.GetString(0)}'.";
            }
        }

        return null;
    }

    private static void ResetGlobalAdapterBaselinesAfterRestore(string dbPath)
    {
        if (!File.Exists(dbPath)) return;
        try
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = 5
            }.ToString());
            conn.Open();
            using var cmd = conn.CreateCommand();
            // Set counter baselines to long.MaxValue sentinel so foreign keys to adapter_state remain valid
            // while the next CollectCurrent sample cleanly re-baselines without any delta spike or double-counting.
            cmd.CommandText = "UPDATE adapter_state SET last_received = 9223372036854775807, last_sent = 9223372036854775807;";
            cmd.ExecuteNonQuery();
        }
        catch { /* Non-fatal if schema differs. */ }
    }

    private static void SuppressStaleBudgetNotificationsAfterRestore(string budgetsDbPath, DateTimeOffset nowUtc)
    {
        if (!File.Exists(budgetsDbPath)) return;
        try
        {
            using var store = new BudgetStore(budgetsDbPath);
            store.SuppressPendingNotificationsAfterRestore(nowUtc);
        }
        catch { /* Non-fatal. */ }
    }

    private void WriteRestoreJournal(RestoreJournal journal)
    {
        var temp = $"{paths.RestoreJournalPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(journal, JsonOptions));
        File.Move(temp, paths.RestoreJournalPath, overwrite: true);
    }

    private static bool IsUnsafeEntryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        if (name.Contains('\\', StringComparison.Ordinal) || name.Contains('/', StringComparison.Ordinal)) return true;
        if (name.Contains("..", StringComparison.Ordinal)) return true;
        if (Path.IsPathRooted(name)) return true;
        return name.IndexOfAny([':', '\0']) >= 0;
    }

    private static bool IsZipSymlink(ZipArchiveEntry entry)
    {
        // High 16 bits of ExternalAttributes hold Unix mode when created on Unix.
        var mode = (entry.ExternalAttributes >> 16) & 0xF000;
        return mode == 0xA000; // S_IFLNK
    }

    private static bool IsReparsePoint(string path)
    {
        try
        {
            var attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static string? ValidateSettingsJson(string settingsPath)
    {
        try
        {
            var json = File.ReadAllText(settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, SettingsJsonOptions);
            if (settings is null)
            {
                return "Backup settings.json is null or empty.";
            }
            if (settings.CollectorIntervalSeconds is < 5 or > 3600)
            {
                return $"Backup settings.json has out-of-range collector interval ({settings.CollectorIntervalSeconds}s).";
            }
            if (settings.RetentionRawDays is < 2 or > 3660)
            {
                return $"Backup settings.json has out-of-range global retention ({settings.RetentionRawDays}d).";
            }
            if (settings.AppRetentionRawDays is < 1 or > 365 ||
                settings.AppRetentionDailyDays is < 30 or > 3650 ||
                settings.AppRetentionIntervalDays is < 7 or > 730)
            {
                return "Backup settings.json has out-of-range per-app retention settings.";
            }
            return null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return $"Backup settings.json is invalid: {ex.Message}";
        }
    }

    private static byte[] ReadEntryBytesBounded(ZipArchiveEntry entry, long maxBytes)
    {
        using var src = entry.Open();
        using var ms = new MemoryStream();
        var buf = new byte[8192];
        long total = 0;
        int read;
        while ((read = src.Read(buf, 0, buf.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Entry '{entry.FullName}' expanded beyond maximum allowed size ({maxBytes} bytes).");
            }
            ms.Write(buf, 0, read);
        }
        return ms.ToArray();
    }

    private static long ExtractEntryBounded(ZipArchiveEntry entry, string destPath, long maxBytes)
    {
        using var src = entry.Open();
        using var dst = File.Create(destPath);
        var buf = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = src.Read(buf, 0, buf.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Entry '{entry.FullName}' expanded beyond maximum allowed size.");
            }
            dst.Write(buf, 0, read);
        }
        return total;
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using var fs = File.OpenRead(filePath);
        var hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static void MoveWalSidecars(string dbPath, string rollbackDir)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var sidecar = dbPath + suffix;
            if (File.Exists(sidecar))
            {
                File.Move(sidecar, Path.Combine(rollbackDir, Path.GetFileName(sidecar)), overwrite: true);
            }
        }
    }

    private static void RestoreWalSidecars(string rollbackDir, string liveDbPath, string dbFileName)
    {
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            var saved = Path.Combine(rollbackDir, dbFileName + suffix);
            if (File.Exists(saved))
            {
                File.Move(saved, liveDbPath + suffix, overwrite: true);
            }
        }
    }

    private static void DeleteWalSidecars(string dbPath)
    {
        TryDeleteFile(dbPath + "-wal");
        TryDeleteFile(dbPath + "-shm");
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    private static void TryDeleteDirectory(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
