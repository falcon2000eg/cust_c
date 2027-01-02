using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CustomerIssuesManager.Core.Services;

public enum LegacyDataMigrationStatus
{
    SkippedPortableMode,
    SkippedSameDirectory,
    SkippedTargetAlreadyExists,
    SkippedNoLegacyDatabase,
    MigratedDatabaseAndFiles,
    MigratedSettingsOnly,
    Failed
}

public sealed class LegacyDataMigrationResult
{
    public bool Succeeded { get; init; } = true;
    public bool DidMigrate { get; init; }
    public LegacyDataMigrationStatus Status { get; init; }
    public string SourceBaseDirectory { get; init; } = string.Empty;
    public string TargetDataRoot { get; init; } = string.Empty;
    public bool DatabaseCopied { get; init; }
    public bool SettingsCopied { get; init; }
    public int AttachmentsCopiedCount { get; init; }
    public int BackupsCopiedCount { get; init; }
    public List<string> Warnings { get; init; } = new();
    public string? UserSummaryMessage { get; init; }
    public string? ErrorMessage { get; init; }
    public string? TechnicalError { get; init; }
}

/// <summary>
/// خدمة ترحيل بيانات التشغيل الأول بشكل آمن وغير إتلافي من مجلد البرنامج القديم
/// إلى مجلد بيانات المستخدم (%LocalAppData%\CustomerIssuesManager) في الوضع القياسي فقط.
/// </summary>
public static class LegacyDataMigrationService
{
    private const int MinimumSqliteFileSizeBytes = 100;
    private static readonly byte[] SqliteHeaderMagic = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly string[] SqliteSidecarSuffixes = { "-wal", "-shm", "-journal" };

    private static readonly JsonSerializerOptions NormalizedSettingsJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static LegacyDataMigrationResult MigrateIfNeeded(
        string? appBaseDirectory = null,
        string? localAppDataDirectory = null,
        ILoggingService? loggingService = null)
    {
        var resolvedAppBase = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? DatabasePathResolver.AppBaseDirectory
            : NormalizeDirectory(appBaseDirectory);

        if (DatabasePathResolver.IsPortableModeEnabled(resolvedAppBase))
        {
            return new LegacyDataMigrationResult
            {
                Succeeded = true,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.SkippedPortableMode,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = resolvedAppBase
            };
        }

        var targetDataRoot = DatabasePathResolver.GetDataRootPath(resolvedAppBase, localAppDataDirectory);

        if (string.Equals(resolvedAppBase, targetDataRoot, StringComparison.OrdinalIgnoreCase))
        {
            return new LegacyDataMigrationResult
            {
                Succeeded = true,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.SkippedSameDirectory,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot
            };
        }

        var legacyDbPath = DatabasePathResolver.GetDefaultDatabasePath(resolvedAppBase);
        var targetDbPath = DatabasePathResolver.GetDefaultDatabasePath(targetDataRoot);
        var legacySettingsPath = DatabasePathResolver.GetSettingsFilePath(resolvedAppBase);
        var targetSettingsPath = DatabasePathResolver.GetSettingsFilePath(targetDataRoot);

        // Idempotency guard: once target DB exists, NEVER re-run legacy migration
        if (File.Exists(targetDbPath))
        {
            return new LegacyDataMigrationResult
            {
                Succeeded = true,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.SkippedTargetAlreadyExists,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot
            };
        }

        // Guardrail 2: if no legacy DB sits in AppBaseDirectory, check if legacy settings.json points
        // to an external custom DatabasePath outside AppBaseDirectory and migrate settings non-destructively.
        if (!File.Exists(legacyDbPath))
        {
            if (File.Exists(legacySettingsPath) &&
                !File.Exists(targetSettingsPath) &&
                HasExternalCustomDatabasePath(legacySettingsPath, resolvedAppBase))
            {
                return MigrateExternalSettingsOnly(
                    resolvedAppBase,
                    targetDataRoot,
                    legacySettingsPath,
                    targetSettingsPath,
                    loggingService);
            }

            return new LegacyDataMigrationResult
            {
                Succeeded = true,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.SkippedNoLegacyDatabase,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot
            };
        }

        // Triggered: Standard Mode + target DB missing + legacy DB exists in AppBaseDirectory
        var warnings = new List<string>();
        string? stageDir = null;
        string? tempTargetDbPath = null;

        try
        {
            Directory.CreateDirectory(targetDataRoot);

            stageDir = Path.Combine(targetDataRoot, $".legacy_migration_stage_{Guid.NewGuid():N}");
            Directory.CreateDirectory(stageDir);

            tempTargetDbPath = Path.Combine(
                targetDataRoot,
                $"{DatabasePathResolver.DefaultDatabaseFileName}.{Guid.NewGuid():N}.tmp");

            // 1. Read-only staging copy of DB + -wal + -journal into writable targetDataRoot
            //    (NEVER writes to AppBaseDirectory; omits -shm so SQLite cleanly rebuilds WAL index from -wal)
            var stagedDbPath = Path.Combine(stageDir, DatabasePathResolver.DefaultDatabaseFileName);
            CopyFileReadOnlySafe(legacyDbPath, stagedDbPath);

            var legacyWalPath = legacyDbPath + "-wal";
            if (File.Exists(legacyWalPath))
            {
                CopyFileReadOnlySafe(legacyWalPath, stagedDbPath + "-wal");
            }

            var legacyJournalPath = legacyDbPath + "-journal";
            if (File.Exists(legacyJournalPath))
            {
                CopyFileReadOnlySafe(legacyJournalPath, stagedDbPath + "-journal");
            }

            // 2. WAL-safe SQLite Backup API from writable staged DB into temp target DB
            BackupSqliteDatabaseToTemp(stagedDbPath, tempTargetDbPath);

            // 3. Mandatory header & PRAGMA integrity_check verification on temp target DB
            VerifySqliteHeader(tempTargetDbPath);
            VerifySqliteIntegrity(tempTargetDbPath);

            // 4. Delete any stray sidecars on temp target DB and atomically move into final targetDbPath
            DeleteSidecarsQuietly(tempTargetDbPath);
            DeleteSidecarsQuietly(targetDbPath);
            File.Move(tempTargetDbPath, targetDbPath, overwrite: false);
            tempTargetDbPath = null; // Successfully committed; do not delete in finally
        }
        catch (Exception ex)
        {
            SqliteConnection.ClearAllPools();
            if (!string.IsNullOrWhiteSpace(tempTargetDbPath))
            {
                TryDeleteFileQuietly(tempTargetDbPath);
                DeleteSidecarsQuietly(tempTargetDbPath);
            }

            loggingService?.LogError(
                $"First-run legacy database migration failed from '{legacyDbPath}' to '{targetDbPath}'.",
                ex);

            return new LegacyDataMigrationResult
            {
                Succeeded = false,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.Failed,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot,
                TechnicalError = ex.Message,
                ErrorMessage =
                    "تعذر نقل قاعدة البيانات القديمة بأمان إلى مجلد بيانات المستخدم، وتم إيقاف التشغيل لحماية بياناتك بدون إنشاء قاعدة بيانات فارغة.\n\n" +
                    $"• المسار الأصلي (لم يتم تعديله): {legacyDbPath}\n" +
                    $"• مجلد الوجهة: {targetDataRoot}\n" +
                    $"• السبب: {ex.Message}\n\n" +
                    "يرجى التأكد من سلامة ملف قاعدة البيانات الأصلي وتوفر مساحة وصلاحية كتابة كافية، أو استخدام الوضع المحمول (إنشاء ملف فارغ باسم portable.mode بجانب البرنامج)."
            };
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (!string.IsNullOrWhiteSpace(tempTargetDbPath))
            {
                TryDeleteFileQuietly(tempTargetDbPath);
                DeleteSidecarsQuietly(tempTargetDbPath);
            }

            if (!string.IsNullOrWhiteSpace(stageDir))
            {
                TryDeleteDirectoryQuietly(stageDir);
            }
        }

        // 5. Database is safely migrated and verified! Now non-destructively copy supporting files/folders.
        //    Failures on individual supporting files are logged & reported as warnings (never crashing startup).
        var settingsCopied = TryCopyLegacySettings(
            legacySettingsPath,
            targetSettingsPath,
            resolvedAppBase,
            warnings,
            loggingService);

        var attachmentsCopied = CopySupportingDirectoryNonDestructive(
            sourceDir: DatabasePathResolver.GetDefaultAttachmentsDirectory(resolvedAppBase),
            destinationDir: DatabasePathResolver.GetDefaultAttachmentsDirectory(targetDataRoot),
            areaLabel: "المرفقات",
            warnings,
            loggingService);

        var backupsCopied = CopySupportingDirectoryNonDestructive(
            sourceDir: DatabasePathResolver.GetDefaultBackupsDirectory(resolvedAppBase),
            destinationDir: DatabasePathResolver.GetDefaultBackupsDirectory(targetDataRoot),
            areaLabel: "النسخ الاحتياطي",
            warnings,
            loggingService);

        // Ensure target root has no stray WAL/SHM sidecar files after migration
        DeleteSidecarsQuietly(targetDbPath);

        var summary = BuildSuccessSummaryMessage(
            resolvedAppBase,
            targetDataRoot,
            databaseCopied: true,
            settingsCopied,
            attachmentsCopied,
            backupsCopied,
            warnings);

        loggingService?.LogInformation(
            $"First-run legacy migration completed: source='{resolvedAppBase}', target='{targetDataRoot}', " +
            $"dbCopied=true, settingsCopied={settingsCopied}, attachmentsCopied={attachmentsCopied}, " +
            $"backupsCopied={backupsCopied}, warnings={warnings.Count}.");

        return new LegacyDataMigrationResult
        {
            Succeeded = true,
            DidMigrate = true,
            Status = LegacyDataMigrationStatus.MigratedDatabaseAndFiles,
            SourceBaseDirectory = resolvedAppBase,
            TargetDataRoot = targetDataRoot,
            DatabaseCopied = true,
            SettingsCopied = settingsCopied,
            AttachmentsCopiedCount = attachmentsCopied,
            BackupsCopiedCount = backupsCopied,
            Warnings = warnings,
            UserSummaryMessage = summary
        };
    }

    private static LegacyDataMigrationResult MigrateExternalSettingsOnly(
        string resolvedAppBase,
        string targetDataRoot,
        string legacySettingsPath,
        string targetSettingsPath,
        ILoggingService? loggingService)
    {
        var warnings = new List<string>();
        try
        {
            Directory.CreateDirectory(targetDataRoot);
        }
        catch (Exception ex)
        {
            loggingService?.LogError($"Failed to create target data root '{targetDataRoot}' for settings migration.", ex);
            return new LegacyDataMigrationResult
            {
                Succeeded = false,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.Failed,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot,
                TechnicalError = ex.Message,
                ErrorMessage =
                    $"تعذر إنشاء مجلد بيانات المستخدم لنقل ملف الإعدادات القديم:\n{targetDataRoot}\nالتفاصيل: {ex.Message}"
            };
        }

        var settingsCopied = TryCopyLegacySettings(
            legacySettingsPath,
            targetSettingsPath,
            resolvedAppBase,
            warnings,
            loggingService);

        var attachmentsCopied = CopySupportingDirectoryNonDestructive(
            sourceDir: DatabasePathResolver.GetDefaultAttachmentsDirectory(resolvedAppBase),
            destinationDir: DatabasePathResolver.GetDefaultAttachmentsDirectory(targetDataRoot),
            areaLabel: "المرفقات",
            warnings,
            loggingService);

        var backupsCopied = CopySupportingDirectoryNonDestructive(
            sourceDir: DatabasePathResolver.GetDefaultBackupsDirectory(resolvedAppBase),
            destinationDir: DatabasePathResolver.GetDefaultBackupsDirectory(targetDataRoot),
            areaLabel: "النسخ الاحتياطي",
            warnings,
            loggingService);

        if (!settingsCopied && attachmentsCopied == 0 && backupsCopied == 0)
        {
            return new LegacyDataMigrationResult
            {
                Succeeded = true,
                DidMigrate = false,
                Status = LegacyDataMigrationStatus.SkippedNoLegacyDatabase,
                SourceBaseDirectory = resolvedAppBase,
                TargetDataRoot = targetDataRoot,
                Warnings = warnings
            };
        }

        var summary = BuildSuccessSummaryMessage(
            resolvedAppBase,
            targetDataRoot,
            databaseCopied: false,
            settingsCopied,
            attachmentsCopied,
            backupsCopied,
            warnings);

        loggingService?.LogInformation(
            $"First-run legacy external-DB settings migration completed: source='{resolvedAppBase}', target='{targetDataRoot}', " +
            $"settingsCopied={settingsCopied}, attachmentsCopied={attachmentsCopied}, backupsCopied={backupsCopied}, warnings={warnings.Count}.");

        return new LegacyDataMigrationResult
        {
            Succeeded = true,
            DidMigrate = true,
            Status = LegacyDataMigrationStatus.MigratedSettingsOnly,
            SourceBaseDirectory = resolvedAppBase,
            TargetDataRoot = targetDataRoot,
            DatabaseCopied = false,
            SettingsCopied = settingsCopied,
            AttachmentsCopiedCount = attachmentsCopied,
            BackupsCopiedCount = backupsCopied,
            Warnings = warnings,
            UserSummaryMessage = summary
        };
    }

    private static bool HasExternalCustomDatabasePath(string legacySettingsPath, string resolvedAppBase)
    {
        try
        {
            var json = File.ReadAllText(legacySettingsPath, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            if (JsonNode.Parse(json) is not JsonObject root)
            {
                return false;
            }

            var dbNode = root["DatabasePath"];
            var configuredDb = dbNode?.GetValue<string>()?.Trim();
            if (string.IsNullOrWhiteSpace(configuredDb))
            {
                return false;
            }

            var resolvedConfiguredDb = DatabasePathResolver.ResolveDatabasePath(configuredDb, resolvedAppBase);
            return !IsPathInsideDirectory(resolvedConfiguredDb, resolvedAppBase);
        }
        catch
        {
            return false;
        }
    }

    private const int BackupConnectionDefaultTimeoutSeconds = 15;
    private const int BackupBusyTimeoutMilliseconds = 3000;
    private const int MaxBackupLockRetries = 6;
    private const int InitialBackupLockRetryDelayMs = 100;

    private static void BackupSqliteDatabaseToTemp(
        string stagedSourceDbPath,
        string tempTargetDbPath,
        CancellationToken cancellationToken = default)
    {
        var sourceCs = new SqliteConnectionStringBuilder
        {
            DataSource = stagedSourceDbPath,
            Mode = SqliteOpenMode.ReadWrite,
            DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
            Pooling = false
        }.ToString();

        var destCs = new SqliteConnectionStringBuilder
        {
            DataSource = tempTargetDbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
            Pooling = false
        }.ToString();

        for (var attempt = 1; attempt <= MaxBackupLockRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                using var sourceConn = new SqliteConnection(sourceCs);
                using var destConn = new SqliteConnection(destCs);
                sourceConn.Open();
                destConn.Open();
                ConfigureBusyTimeout(sourceConn);
                ConfigureBusyTimeout(destConn);
                sourceConn.BackupDatabase(destConn);
                return;
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 5 or 6 && attempt < MaxBackupLockRetries)
            {
                TryDeleteFileQuietly(tempTargetDbPath);
                var delayMs = InitialBackupLockRetryDelayMs * (1 << (attempt - 1));
                if (cancellationToken.WaitHandle.WaitOne(delayMs))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }
        }
    }

    private static void ConfigureBusyTimeout(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA busy_timeout = {BackupBusyTimeoutMilliseconds};";
        cmd.ExecuteNonQuery();
    }

    private static void VerifySqliteHeader(string dbPath)
    {
        if (!File.Exists(dbPath))
        {
            throw new IOException("ملف قاعدة البيانات المنسوخ غير موجود بعد عملية النسخ.");
        }

        var fileInfo = new FileInfo(dbPath);
        if (fileInfo.Length < MinimumSqliteFileSizeBytes)
        {
            throw new IOException("ملف قاعدة البيانات المنسوخ فارغ أو غير مكتمل.");
        }

        var header = new byte[SqliteHeaderMagic.Length];
        using (var fs = new FileStream(dbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var bytesRead = fs.Read(header, 0, header.Length);
            if (bytesRead < SqliteHeaderMagic.Length || !header.SequenceEqual(SqliteHeaderMagic))
            {
                throw new IOException("الملف المنسوخ ليس قاعدة بيانات SQLite صالحة.");
            }
        }
    }

    private static void VerifySqliteIntegrity(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        ConfigureBusyTimeout(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";

        var rows = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!reader.IsDBNull(0))
            {
                rows.Add(reader.GetString(0));
            }
        }

        if (rows.Count != 1 || !string.Equals(rows[0], "ok", StringComparison.OrdinalIgnoreCase))
        {
            var detail = rows.Count > 0 ? string.Join(" | ", rows.Take(3)) : "نتيجة غير صالحة";
            throw new IOException($"فشل فحص سلامة قاعدة البيانات (PRAGMA integrity_check): {detail}");
        }
    }

    private static bool TryCopyLegacySettings(
        string legacySettingsPath,
        string targetSettingsPath,
        string resolvedAppBase,
        List<string> warnings,
        ILoggingService? loggingService)
    {
        if (!File.Exists(legacySettingsPath) || File.Exists(targetSettingsPath))
        {
            return false;
        }

        try
        {
            var rawJson = ReadAllTextReadOnlySafe(legacySettingsPath);
            if (!string.IsNullOrWhiteSpace(rawJson))
            {
                try
                {
                    if (JsonNode.Parse(rawJson) is JsonObject jsonObj)
                    {
                        NormalizeMigratedSettingsObject(jsonObj, resolvedAppBase);
                        var normalizedJson = jsonObj.ToJsonString(NormalizedSettingsJsonOptions);
                        SettingsService.WriteFileAtomically(targetSettingsPath, normalizedJson);
                        return true;
                    }
                }
                catch (JsonException)
                {
                    // Preserve malformed settings.json verbatim so SettingsService handles corrupt recovery
                }
            }

            CopyFileReadOnlySafe(legacySettingsPath, targetSettingsPath);
            return true;
        }
        catch (Exception ex)
        {
            var warning = $"تعذر نسخ ملف الإعدادات (settings.json): {ex.Message}";
            warnings.Add(warning);
            loggingService?.LogWarning($"Legacy migration supporting-file warning: {warning}");
            return false;
        }
    }

    private static void NormalizeMigratedSettingsObject(JsonObject jsonObj, string resolvedAppBase)
    {
        var legacyDefaultDb = DatabasePathResolver.GetDefaultDatabasePath(resolvedAppBase);
        var legacyDefaultAttachments = DatabasePathResolver.GetDefaultAttachmentsDirectory(resolvedAppBase);

        if (jsonObj["DatabasePath"] is JsonValue dbValue && dbValue.TryGetValue<string>(out var configuredDb))
        {
            var trimmedDb = configuredDb?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedDb))
            {
                try
                {
                    var resolvedDb = DatabasePathResolver.ResolveDatabasePath(trimmedDb, resolvedAppBase);
                    if (string.Equals(resolvedDb, legacyDefaultDb, StringComparison.OrdinalIgnoreCase))
                    {
                        jsonObj["DatabasePath"] = DatabasePathResolver.DefaultDatabaseFileName;
                    }
                }
                catch
                {
                    // Leave untouched if path format is invalid
                }
            }
        }

        if (jsonObj["CustomAttachmentsFolder"] is JsonValue attValue &&
            attValue.TryGetValue<string>(out var configuredAttachments))
        {
            var trimmedAtt = configuredAttachments?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedAtt))
            {
                try
                {
                    var resolvedAtt = DatabasePathResolver.ResolveAttachmentsDirectory(trimmedAtt, resolvedAppBase);
                    if (string.Equals(
                            NormalizeDirectory(resolvedAtt),
                            NormalizeDirectory(legacyDefaultAttachments),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        jsonObj["CustomAttachmentsFolder"] = string.Empty;
                    }
                }
                catch
                {
                    // Leave untouched if path format is invalid
                }
            }
        }
    }

    private static int CopySupportingDirectoryNonDestructive(
        string sourceDir,
        string destinationDir,
        string areaLabel,
        List<string> warnings,
        ILoggingService? loggingService)
    {
        if (!Directory.Exists(sourceDir))
        {
            return 0;
        }

        var copiedCount = 0;
        var normalizedSource = NormalizeDirectory(sourceDir);

        IEnumerable<string> sourceFiles;
        try
        {
            sourceFiles = Directory.EnumerateFiles(normalizedSource, "*", SearchOption.AllDirectories).ToList();
        }
        catch (Exception ex)
        {
            var warning = $"تعذر قراءة مجلد {areaLabel} القديم: {ex.Message}";
            warnings.Add(warning);
            loggingService?.LogWarning($"Legacy migration supporting-folder warning: {warning}");
            return 0;
        }

        foreach (var sourceFile in sourceFiles)
        {
            if (IsSqliteWalOrShmFile(sourceFile))
            {
                continue;
            }

            try
            {
                var relativePath = Path.GetRelativePath(normalizedSource, sourceFile);
                if (string.IsNullOrWhiteSpace(relativePath) || relativePath.StartsWith("..", StringComparison.Ordinal))
                {
                    continue;
                }

                var destFile = Path.GetFullPath(Path.Combine(destinationDir, relativePath));
                if (!IsPathInsideDirectory(destFile, destinationDir))
                {
                    continue;
                }

                // Non-destructive: NEVER overwrite existing/newer destination files
                if (File.Exists(destFile))
                {
                    continue;
                }

                var destParent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrWhiteSpace(destParent))
                {
                    Directory.CreateDirectory(destParent);
                }

                CopyFileReadOnlySafe(sourceFile, destFile);
                copiedCount++;
            }
            catch (Exception ex)
            {
                var relativeName = Path.GetRelativePath(normalizedSource, sourceFile);
                var warning = $"تعذر نسخ ملف من {areaLabel} ({relativeName}): {ex.Message}";
                warnings.Add(warning);
                loggingService?.LogWarning($"Legacy migration supporting-file warning: {warning}");
            }
        }

        return copiedCount;
    }

    private static bool IsSqliteWalOrShmFile(string filePath)
    {
        return filePath.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
               filePath.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase);
    }

    private static void CopyFileReadOnlySafe(string sourcePath, string destinationPath)
    {
        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        // Stream-copy with FileAccess.Read + FileShare.ReadWrite works on read-only folders/files
        // and creates a normal writable destination file without inheriting ReadOnly attributes.
        using var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var destStream = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        sourceStream.CopyTo(destStream);
        destStream.Flush(flushToDisk: true);
    }

    private static string ReadAllTextReadOnlySafe(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string BuildSuccessSummaryMessage(
        string sourceBaseDir,
        string targetDataRoot,
        bool databaseCopied,
        bool settingsCopied,
        int attachmentsCopied,
        int backupsCopied,
        List<string> warnings)
    {
        var sb = new StringBuilder();
        sb.AppendLine("تم نسخ بياناتك القديمة بنجاح إلى مجلد بيانات المستخدم (الوضع القياسي):");
        sb.AppendLine(targetDataRoot);
        sb.AppendLine();

        if (databaseCopied)
        {
            sb.AppendLine("• تم نسخ قاعدة البيانات والتحقق من سلامتها بالكامل.");
        }

        if (settingsCopied)
        {
            sb.AppendLine("• تم نسخ ملف الإعدادات (settings.json) مع الحفاظ على مساراتك المخصصة.");
        }

        if (attachmentsCopied > 0)
        {
            sb.AppendLine($"• تم نسخ {attachmentsCopied} ملف من مجلد المرفقات.");
        }

        if (backupsCopied > 0)
        {
            sb.AppendLine($"• تم نسخ {backupsCopied} ملف من مجلد النسخ الاحتياطي.");
        }

        sb.AppendLine();
        sb.AppendLine($"ملاحظة: تم الإبقاء على الملفات الأصلية كما هي بدون حذف أو تعديل داخل:\n{sourceBaseDir}");

        if (warnings.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"⚠ تنبيه: تعذر نسخ {warnings.Count} ملف مساعد أثناء النقل (البيانات الأساسية سليمة):");
            foreach (var w in warnings.Take(5))
            {
                sb.AppendLine($"• {w}");
            }

            if (warnings.Count > 5)
            {
                sb.AppendLine($"• ... وعدد {warnings.Count - 5} تنبيهات أخرى (راجع سجل التشغيل للتفاصيل).");
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static bool IsPathInsideDirectory(string filePath, string directoryPath)
    {
        var normalizedDir = NormalizeDirectory(directoryPath) + Path.DirectorySeparatorChar;
        var normalizedFile = Path.GetFullPath(filePath);
        return normalizedFile.StartsWith(normalizedDir, StringComparison.OrdinalIgnoreCase) &&
               normalizedFile.Length > normalizedDir.Length;
    }

    private static string NormalizeDirectory(string path)
    {
        return Path.GetFullPath(path.Trim())
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    private static void DeleteSidecarsQuietly(string dbPath)
    {
        foreach (var suffix in SqliteSidecarSuffixes)
        {
            TryDeleteFileQuietly(dbPath + suffix);
        }
    }

    private static void TryDeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    private static void TryDeleteDirectoryQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }
}
