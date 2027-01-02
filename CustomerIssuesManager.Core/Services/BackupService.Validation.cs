using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public partial class BackupService
{
    public Task<BackupValidationResult> ValidateBackupFileAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ValidateBackupFileInternal(backupFilePath, cancellationToken), cancellationToken);
    }

    public Task<BackupRestorePreview> InspectRestoreImpactAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectRestoreImpactInternal(backupFilePath, cancellationToken), cancellationToken);
    }


    private BackupValidationResult ValidateBackupFileInternal(string backupFilePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath))
        {
            return BackupValidationResult.Invalid("يرجى اختيار ملف نسخة احتياطية صالح.");
        }

        string fullBackupPath;
        try
        {
            fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return BackupValidationResult.Invalid("مسار ملف النسخة الاحتياطية غير صالح.");
        }

        if (!File.Exists(fullBackupPath))
        {
            return BackupValidationResult.Invalid("ملف النسخة الاحتياطية المختار غير موجود.");
        }

        if (IsZipBackupFile(fullBackupPath))
        {
            return ValidateFullZipBackupInternal(fullBackupPath, cancellationToken);
        }

        return ValidateSqliteFileInternal(fullBackupPath, checkSelfPath: true, cancellationToken);
    }

    private static bool IsZipBackupFile(string fullPath)
    {
        if (string.Equals(Path.GetExtension(fullPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var magic = new byte[4];
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return fs.Read(magic, 0, 4) == 4 && magic.SequenceEqual(ZipHeaderMagic);
        }
        catch
        {
            return false;
        }
    }

    private BackupValidationResult ValidateFullZipBackupInternal(string fullZipPath, CancellationToken cancellationToken)
    {
        var tempVerifyRoot = Path.Combine(Path.GetTempPath(), $"cim_zip_verify_{Guid.NewGuid():N}");
        var tempAttachmentsDir = Path.Combine(tempVerifyRoot, "attachments");

        try
        {
            var fileInfo = new FileInfo(fullZipPath);
            if (fileInfo.Length < 22)
            {
                return BackupValidationResult.Invalid("ملف النسخة الاحتياطية المضغوط (ZIP) فارغ أو تالف.");
            }

            Directory.CreateDirectory(tempVerifyRoot);
            Directory.CreateDirectory(tempAttachmentsDir);

            var extracted = ExtractAndVerifyFullZipToStaging(fullZipPath, tempVerifyRoot, tempAttachmentsDir, cancellationToken);
            return BackupValidationResult.Valid(
                isFullZipBackup: true,
                attachmentCount: extracted.RestoredAttachmentsCount,
                summaryDetails: $"نسخة احتياطية كاملة (ZIP) سليمة — قاعدة البيانات سليمة + {extracted.RestoredAttachmentsCount} مرفق موثّق ببصمة SHA-256.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            return BackupValidationResult.Invalid("ملف النسخة المضغوطة (ZIP) تالف أو غير مكتمل ولا يمكن قراءته.");
        }
        catch (InvalidOperationException ex)
        {
            return BackupValidationResult.Invalid(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return BackupValidationResult.Invalid($"تعذر فحص ملف النسخة الاحتياطية المضغوطة (ZIP): {ex.Message}");
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempVerifyRoot);
        }
    }

    private BackupValidationResult ValidateSqliteFileInternal(
        string fullBackupPath,
        bool checkSelfPath,
        CancellationToken cancellationToken)
    {
        if (checkSelfPath)
        {
            var targetDbPath = ResolveDatabasePath();
            if (string.Equals(fullBackupPath, targetDbPath, StringComparison.OrdinalIgnoreCase))
            {
                return BackupValidationResult.Invalid(
                    "لا يمكن استعادة ملف قاعدة البيانات النشط حالياً على نفسه. يرجى اختيار ملف نسخة احتياطية آخر.");
            }
        }

        try
        {
            var fileInfo = new FileInfo(fullBackupPath);
            if (fileInfo.Length < MinimumSqliteFileSizeBytes)
            {
                return BackupValidationResult.Invalid(
                    "الملف المختار فارغ أو صغير جداً وليس قاعدة بيانات SQLite صالحة.");
            }

            var headerBuffer = new byte[SqliteHeaderMagic.Length];
            using (var stream = new FileStream(fullBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var totalRead = 0;
                while (totalRead < headerBuffer.Length)
                {
                    var bytesRead = stream.Read(headerBuffer, totalRead, headerBuffer.Length - totalRead);
                    if (bytesRead == 0)
                    {
                        break;
                    }
                    totalRead += bytesRead;
                }

                if (totalRead < SqliteHeaderMagic.Length || !headerBuffer.SequenceEqual(SqliteHeaderMagic))
                {
                    return BackupValidationResult.Invalid(
                        "الملف المختار ليس قاعدة بيانات SQLite صالحة (ترويسة الملف غير صحيحة). يرجى اختيار ملف .db أو .zip سليم.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupValidationResult.Invalid(
                $"تعذر قراءة ملف النسخة الاحتياطية المختار. تأكد أن الملف غير مفتوح في برنامج آخر.\nالتفاصيل: {ex.Message}");
        }

        try
        {
            return ExecuteWithReadOnlySqliteInspection(fullBackupPath, cancellationToken, connection =>
            {
                // 1. Verify full SQLite B-tree and page integrity
                var integrityResults = new List<string>();
                using (var integrityCmd = connection.CreateCommand())
                {
                    integrityCmd.CommandText = "PRAGMA integrity_check;";
                    using var reader = integrityCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!reader.IsDBNull(0))
                        {
                            integrityResults.Add(reader.GetString(0));
                        }
                    }
                }

                if (integrityResults.Count != 1 ||
                    !string.Equals(integrityResults[0], "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return BackupValidationResult.Invalid(
                        "ملف النسخة الاحتياطية تالف ولم يجتز فحص سلامة قاعدة البيانات (PRAGMA integrity_check).");
                }

                // 2. Verify required core application tables exist
                var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var tablesCmd = connection.CreateCommand())
                {
                    tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                    using var reader = tablesCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!reader.IsDBNull(0))
                        {
                            tables.Add(reader.GetString(0));
                        }
                    }
                }

                var missingTables = RequiredCoreTables
                    .Where(required => !tables.Contains(required))
                    .ToList();

                if (missingTables.Count > 0)
                {
                    return BackupValidationResult.Invalid(
                        $"ملف قاعدة البيانات المختار لا يخص هذا النظام أو غير مكتمل (الجداول الأساسية المفقودة: {string.Join("، ", missingTables)}).");
                }

                // 3. Confirm each core table can actually be read
                foreach (var tableName in RequiredCoreTables)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var probeCmd = connection.CreateCommand();
                    probeCmd.CommandText = $"SELECT 1 FROM \"{tableName}\" LIMIT 1;";
                    probeCmd.ExecuteScalar();
                }

                // 4. R1 — Forward-schema downgrade guard: reject backups from newer versions containing unknown migrations
                var (hasHistoryTable, appliedMigrationIds) = ReadAppliedMigrationIds(connection, cancellationToken);
                if (hasHistoryTable && appliedMigrationIds.Count > 0)
                {
                    var knownIds = KnownMigrationIds.Value;
                    var unknownMigrations = appliedMigrationIds
                        .Except(knownIds, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (unknownMigrations.Count > 0)
                    {
                        return BackupValidationResult.Invalid(
                            $"لا يمكن استعادة هذه النسخة الاحتياطية لأنها مُنشأة بإصدار أحدث من البرنامج وتحتوي على ترقيات مخطط غير مدعومة في هذا الإصدار ({unknownMigrations.Count}). " +
                            "يرجى ترقية البرنامج إلى أحدث إصدار أولاً ثم إعادة محاولة الاستعادة.");
                    }
                }

                return BackupValidationResult.Valid(
                    isFullZipBackup: false,
                    attachmentCount: 0,
                    summaryDetails: "ملف قاعدة بيانات SQLite سليم واجتاز فحص PRAGMA integrity_check.");
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SqliteException)
        {
            return BackupValidationResult.Invalid(
                "ملف النسخة الاحتياطية تالف أو غير قابل للقراءة كقاعدة بيانات SQLite سليمة.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupValidationResult.Invalid(
                $"تعذر فتح ملف النسخة الاحتياطية للفحص: {ex.Message}");
        }
    }


    private sealed record DatabaseSequenceSnapshot(
        int CasesCount,
        string? LatestCaseNumber,
        int CorrespondencesCount,
        string? LatestCorrespondenceNumber,
        HashSet<int> CaseIds,
        int AppliedMigrationsCount,
        int PendingMigrationsCount);

    private BackupRestorePreview InspectRestoreImpactInternal(
        string backupFilePath,
        CancellationToken cancellationToken)
    {
        var validation = ValidateBackupFileInternal(backupFilePath, cancellationToken);
        if (!validation.IsValid)
        {
            return new BackupRestorePreview
            {
                Validation = validation,
                IsFullZipBackup = validation.IsFullZipBackup,
                FormattedArabicWarning = validation.ErrorMessage ?? "ملف النسخة الاحتياطية غير صالح."
            };
        }

        var fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        var liveDbPath = ResolveDatabasePath();
        var liveSnapshot = File.Exists(liveDbPath) && new FileInfo(liveDbPath).Length >= MinimumSqliteFileSizeBytes
            ? ReadDatabaseSequenceSnapshot(liveDbPath, cancellationToken)
            : new DatabaseSequenceSnapshot(0, null, 0, null, new HashSet<int>(), 0, 0);

        DatabaseSequenceSnapshot backupSnapshot;
        var tempExtractRoot = string.Empty;
        try
        {
            if (validation.IsFullZipBackup)
            {
                tempExtractRoot = Path.Combine(Path.GetTempPath(), $"cim_restore_preview_{Guid.NewGuid():N}");
                var tempAttachmentsDir = Path.Combine(tempExtractRoot, "attachments");
                Directory.CreateDirectory(tempExtractRoot);
                Directory.CreateDirectory(tempAttachmentsDir);

                var extracted = ExtractAndVerifyFullZipToStaging(fullBackupPath, tempExtractRoot, tempAttachmentsDir, cancellationToken);
                backupSnapshot = ReadDatabaseSequenceSnapshot(extracted.ExtractedDbPath, cancellationToken);
            }
            else
            {
                backupSnapshot = ReadDatabaseSequenceSnapshot(fullBackupPath, cancellationToken);
            }
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempExtractRoot);
            SqliteConnection.ClearAllPools();
        }

        var attachmentsRoot = ResolveManagedAttachmentsDirectory();
        var unmatchedFolderNames = FindUnmatchedCaseFolderNames(attachmentsRoot, backupSnapshot.CaseIds);

        var appearsOlder =
            liveSnapshot.CasesCount > backupSnapshot.CasesCount ||
            liveSnapshot.CorrespondencesCount > backupSnapshot.CorrespondencesCount ||
            CompareSequenceDisplay(liveSnapshot.LatestCaseNumber, backupSnapshot.LatestCaseNumber) > 0 ||
            CompareSequenceDisplay(liveSnapshot.LatestCorrespondenceNumber, backupSnapshot.LatestCorrespondenceNumber) > 0;

        var requiresSchemaUpgrade = backupSnapshot.PendingMigrationsCount > 0;

        var fileName = Path.GetFileName(fullBackupPath);
        var warningBuilder = new StringBuilder();
        warningBuilder.AppendLine("تحذير هام قبل استعادة النسخة الاحتياطية!");
        warningBuilder.AppendLine();
        warningBuilder.AppendLine($"الملف المختار: {fileName}");
        warningBuilder.AppendLine(validation.IsFullZipBackup
            ? $"نوع النسخة: نسخة احتياطية كاملة (ZIP — قاعدة البيانات + {validation.AttachmentCount} مرفق)."
            : "نوع النسخة: قاعدة بيانات فقط (.db بدون مرفقات).");
        warningBuilder.AppendLine();
        warningBuilder.AppendLine("مقارنة البيانات الحالية مع النسخة المختارة:");
        warningBuilder.AppendLine($"• آخر رقم شكوى حالي: {liveSnapshot.LatestCaseNumber ?? "لا يوجد"} (إجمالي الشكاوى: {liveSnapshot.CasesCount})");
        warningBuilder.AppendLine($"• آخر رقم شكوى في النسخة: {backupSnapshot.LatestCaseNumber ?? "لا يوجد"} (إجمالي الشكاوى: {backupSnapshot.CasesCount})");
        warningBuilder.AppendLine($"• آخر رقم مراسلة سنوي حالي: {liveSnapshot.LatestCorrespondenceNumber ?? "لا يوجد"} (إجمالي المراسلات: {liveSnapshot.CorrespondencesCount})");
        warningBuilder.AppendLine($"• آخر رقم مراسلة سنوي في النسخة: {backupSnapshot.LatestCorrespondenceNumber ?? "لا يوجد"} (إجمالي المراسلات: {backupSnapshot.CorrespondencesCount})");

        if (requiresSchemaUpgrade)
        {
            warningBuilder.AppendLine();
            warningBuilder.AppendLine(
                $"تنبيه ترقية المخطط: هذه النسخة الاحتياطية من مخطط قاعدة بيانات أقدم ({backupSnapshot.AppliedMigrationsCount} من أصل {KnownMigrationIds.Value.Count}، ويتطلب تطبيق {backupSnapshot.PendingMigrationsCount} ترقية مخطط). " +
                "سيقوم البرنامج بترقية قاعدة البيانات تلقائياً بعد إنشاء نسخة أمان إلزامية قبل الترقية.");
        }

        if (appearsOlder)
        {
            warningBuilder.AppendLine();
            warningBuilder.AppendLine("تنبيه: البيانات الحالية أحدث من النسخة الاحتياطية المختارة. أي شكاوى أو مراسلات أو تعديلات أُضيفت بعد تاريخ النسخة ستفقد من قاعدة البيانات النشطة.");
        }

        if (unmatchedFolderNames.Count > 0)
        {
            var previewFolders = string.Join("، ", unmatchedFolderNames.Take(MaxPreviewUnmatchedFolders));
            var moreText = unmatchedFolderNames.Count > 5
                ? $" (+{unmatchedFolderNames.Count - 5} أخرى)"
                : string.Empty;
            warningBuilder.AppendLine();
            warningBuilder.AppendLine($"مجلدات مرفقات زائدة غير موجودة في النسخة ({unmatchedFolderNames.Count}): {previewFolders}{moreText}.");
            warningBuilder.AppendLine("لن يتم حذف هذه المجلدات؛ سيتم نقلها تلقائياً إلى مجلد أرشيف مؤرخ داخل مجلد المرفقات حفاظاً على ملفاتك.");
        }

        warningBuilder.AppendLine();
        warningBuilder.Append("ملاحظة أمان: سيقوم البرنامج تلقائياً بأخذ نسخة احتياطية أمان قبل الاستعادة. هل أنت متأكد من المتابعة؟");

        return new BackupRestorePreview
        {
            Validation = validation,
            IsFullZipBackup = validation.IsFullZipBackup,
            CurrentCasesCount = liveSnapshot.CasesCount,
            CurrentLatestCaseNumber = liveSnapshot.LatestCaseNumber,
            CurrentCorrespondencesCount = liveSnapshot.CorrespondencesCount,
            CurrentLatestCorrespondenceNumber = liveSnapshot.LatestCorrespondenceNumber,
            BackupCasesCount = backupSnapshot.CasesCount,
            BackupLatestCaseNumber = backupSnapshot.LatestCaseNumber,
            BackupCorrespondencesCount = backupSnapshot.CorrespondencesCount,
            BackupLatestCorrespondenceNumber = backupSnapshot.LatestCorrespondenceNumber,
            UnmatchedAttachmentFoldersCount = unmatchedFolderNames.Count,
            UnmatchedAttachmentFolderNames = unmatchedFolderNames,
            BackupAppearsOlder = appearsOlder,
            BackupAppliedMigrationsCount = backupSnapshot.AppliedMigrationsCount,
            PendingMigrationsAfterRestoreCount = backupSnapshot.PendingMigrationsCount,
            FormattedArabicWarning = warningBuilder.ToString()
        };
    }

    private static (bool HasHistoryTable, HashSet<string> AppliedMigrationIds) ReadAppliedMigrationIds(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!SqliteTableExists(connection, "__EFMigrationsHistory"))
        {
            return (false, applied);
        }

        if (!SqliteColumnExists(connection, "__EFMigrationsHistory", "MigrationId"))
        {
            return (true, applied);
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory";""";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsDBNull(0))
            {
                var migrationId = reader.GetString(0)?.Trim();
                if (!string.IsNullOrWhiteSpace(migrationId))
                {
                    applied.Add(migrationId);
                }
            }
        }

        return (true, applied);
    }

    private DatabaseSequenceSnapshot ReadDatabaseSequenceSnapshot(
        string sqliteDbPath,
        CancellationToken cancellationToken)
    {
        var caseIds = new HashSet<int>();
        int casesCount = 0;
        int corrsCount = 0;
        string? latestCaseNumber = null;
        string? latestCorrNumber = null;
        int appliedMigrationsCount = 0;
        int pendingMigrationsCount = 0;

        try
        {
            ExecuteWithReadOnlySqliteInspection(sqliteDbPath, cancellationToken, conn =>
            {
                // Inspect applied vs known migrations using exact case-insensitive set difference (R2)
                var knownIds = KnownMigrationIds.Value;
                var (hasHistoryTable, appliedIds) = ReadAppliedMigrationIds(conn, cancellationToken);
                if (hasHistoryTable)
                {
                    appliedMigrationsCount = appliedIds.Count;
                    pendingMigrationsCount = knownIds
                        .Except(appliedIds, StringComparer.OrdinalIgnoreCase)
                        .Count();
                }
                else if (SqliteTableExists(conn, "Cases"))
                {
                    // Legacy pre-EF-history DB: estimate post-bootstrap pending migrations accurately
                    var bootstrappedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        DatabaseMigrationService.InitialCreateMigrationId,
                        DatabaseMigrationService.AddEnhancedCategoriesMigrationId
                    };

                    if (SqliteTableExists(conn, "Attachments") &&
                        SqliteColumnExists(conn, "Attachments", "FileSize"))
                    {
                        var syncId = knownIds.FirstOrDefault(m =>
                            m.EndsWith(DatabaseMigrationService.SyncExistingSchemaMigrationSuffix, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(syncId))
                        {
                            bootstrappedIds.Add(syncId);
                        }
                    }

                    appliedMigrationsCount = 0;
                    pendingMigrationsCount = knownIds
                        .Except(bootstrappedIds, StringComparer.OrdinalIgnoreCase)
                        .Count();
                }

                // Read ALL Cases (including soft-deleted Recycle Bin cases) so their attachment folders are NEVER treated as unmatched
                if (SqliteTableExists(conn, "Cases"))
                {
                    using (var idCmd = conn.CreateCommand())
                    {
                        idCmd.CommandText = """SELECT "Id" FROM "Cases";""";
                        using var reader = idCmd.ExecuteReader();
                        while (reader.Read())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!reader.IsDBNull(0))
                            {
                                caseIds.Add(reader.GetInt32(0));
                                casesCount++;
                            }
                        }
                    }

                    if (SqliteColumnExists(conn, "Cases", "CaseNumber"))
                    {
                        using var maxCaseCmd = conn.CreateCommand();
                        maxCaseCmd.CommandText = """
                            SELECT "CaseNumber"
                            FROM "Cases"
                            WHERE "CaseNumber" IS NOT NULL AND trim("CaseNumber") <> ''
                            ORDER BY trim("CaseNumber") DESC
                            LIMIT 1;
                            """;
                        var raw = maxCaseCmd.ExecuteScalar() as string;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            latestCaseNumber = raw.Trim();
                        }
                    }
                }

                // Read ALL Correspondences (including soft-deleted)
                if (SqliteTableExists(conn, "Correspondences"))
                {
                    using (var countCmd = conn.CreateCommand())
                    {
                        countCmd.CommandText = """SELECT COUNT(*) FROM "Correspondences";""";
                        corrsCount = Convert.ToInt32(countCmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
                    }

                    if (SqliteColumnExists(conn, "Correspondences", "YearlySequenceNumber"))
                    {
                        using var maxCorrCmd = conn.CreateCommand();
                        maxCorrCmd.CommandText = """
                            SELECT "YearlySequenceNumber"
                            FROM "Correspondences"
                            WHERE "YearlySequenceNumber" IS NOT NULL AND trim("YearlySequenceNumber") <> ''
                            ORDER BY trim("YearlySequenceNumber") DESC
                            LIMIT 1;
                            """;
                        var raw = maxCorrCmd.ExecuteScalar() as string;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            latestCorrNumber = raw.Trim();
                        }
                    }
                }

                // Also inspect SequenceCounters (if present) so deleted high-watermarks are reflected in the pre-restore warning
                if (SqliteTableExists(conn, "SequenceCounters"))
                {
                    using var seqCmd = conn.CreateCommand();
                    seqCmd.CommandText = """SELECT "SequenceKey", "Year", "LastValue" FROM "SequenceCounters";""";
                    using var reader = seqCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var key = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                        var year = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                        var lastVal = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);

                        if (lastVal <= 0)
                        {
                            continue;
                        }

                        if (key.StartsWith("CASE:", StringComparison.OrdinalIgnoreCase) && key.Length == 12)
                        {
                            // CASE:YYYY-MM -> YYYY-MM-NNNN
                            var ymPart = key[5..];
                            var candidate = string.Create(CultureInfo.InvariantCulture, $"{ymPart}-{lastVal:D4}");
                            if (CompareSequenceDisplay(candidate, latestCaseNumber) > 0)
                            {
                                latestCaseNumber = candidate;
                            }
                        }
                        else if (key.StartsWith("CORR:", StringComparison.OrdinalIgnoreCase) && year > 1900)
                        {
                            var candidate = string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{lastVal:D4}");
                            if (CompareSequenceDisplay(candidate, latestCorrNumber) > 0)
                            {
                                latestCorrNumber = candidate;
                            }
                        }
                    }
                }

                return true;
            });
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Unable to inspect sequence snapshot from '{sqliteDbPath}': {ex.Message}");
        }

        return new DatabaseSequenceSnapshot(
            casesCount,
            latestCaseNumber,
            corrsCount,
            latestCorrNumber,
            caseIds,
            appliedMigrationsCount,
            pendingMigrationsCount);
    }

    private HashSet<int> ReadAllCaseIdsFromDatabase(string sqliteDbPath, CancellationToken cancellationToken)
    {
        return ReadDatabaseSequenceSnapshot(sqliteDbPath, cancellationToken).CaseIds;
    }

    private static int CompareSequenceDisplay(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right))
        {
            return 0;
        }

        if (string.IsNullOrWhiteSpace(left))
        {
            return -1;
        }

        if (string.IsNullOrWhiteSpace(right))
        {
            return 1;
        }

        return string.Compare(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseManagedCaseFolderId(string folderName, out int caseId)
    {
        caseId = 0;
        if (string.IsNullOrWhiteSpace(folderName) ||
            !folderName.StartsWith("Case_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var idSegment = folderName[5..];
        return idSegment.Length > 0 &&
               idSegment.All(char.IsAsciiDigit) &&
               int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out caseId) &&
               caseId > 0;
    }

    private static List<string> FindUnmatchedCaseFolderNames(string attachmentsRoot, HashSet<int> validCaseIds)
    {
        var unmatched = new List<string>();
        if (string.IsNullOrWhiteSpace(attachmentsRoot) || !Directory.Exists(attachmentsRoot))
        {
            return unmatched;
        }

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(attachmentsRoot, "Case_*", SearchOption.TopDirectoryOnly))
            {
                var folderName = Path.GetFileName(dirPath);
                if (folderName.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryParseManagedCaseFolderId(folderName, out var caseId) && !validCaseIds.Contains(caseId))
                {
                    unmatched.Add(folderName);
                }
            }
        }
        catch
        {
            // Best-effort folder scan
        }

        unmatched.Sort(StringComparer.OrdinalIgnoreCase);
        return unmatched;
    }

    private async Task<(int ArchivedCount, string? ArchiveDirectory, List<string> ArchivedFolderNames)> ArchiveUnmatchedCaseFoldersAsync(
        IEnumerable<string> directoriesToScan,
        HashSet<int> validRestoredCaseIds,
        string targetAttachmentsRoot,
        CancellationToken cancellationToken)
    {
        var archivedNames = new List<string>();
        string? archiveDir = null;

        try
        {
            Directory.CreateDirectory(targetAttachmentsRoot);

            foreach (var scanDir in directoriesToScan.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(scanDir) || !Directory.Exists(scanDir))
                {
                    continue;
                }

                foreach (var caseDir in Directory.EnumerateDirectories(scanDir, "Case_*", SearchOption.TopDirectoryOnly).ToList())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var folderName = Path.GetFileName(caseDir);
                    if (folderName.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!TryParseManagedCaseFolderId(folderName, out var caseId))
                    {
                        continue;
                    }

                    if (validRestoredCaseIds.Contains(caseId))
                    {
                        continue;
                    }

                    if (archiveDir == null)
                    {
                        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
                        var candidateArchive = Path.Combine(targetAttachmentsRoot, $"{ArchivedRestoreFolderPrefix}{timestamp}");
                        var suffix = 1;
                        while (Directory.Exists(candidateArchive))
                        {
                            candidateArchive = Path.Combine(targetAttachmentsRoot, $"{ArchivedRestoreFolderPrefix}{timestamp}_{suffix}");
                            suffix++;
                        }

                        Directory.CreateDirectory(candidateArchive);
                        archiveDir = candidateArchive;
                    }

                    var destPath = Path.Combine(archiveDir, folderName);
                    var collisionCounter = 1;
                    while (Directory.Exists(destPath))
                    {
                        destPath = Path.Combine(archiveDir, $"{folderName}_{collisionCounter}");
                        collisionCounter++;
                    }

                    try
                    {
                        await MoveDirectoryWithRetryAsync(caseDir, destPath, cancellationToken);
                        archivedNames.Add(Path.GetFileName(destPath));
                    }
                    catch (Exception moveEx)
                    {
                        _loggingService?.LogWarning(
                            $"Failed to archive unmatched attachment folder '{caseDir}' to '{destPath}': {moveEx.Message}");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _loggingService?.LogWarning($"Unmatched attachment folder archiving encountered a non-fatal error: {ex.Message}");
        }

        return (archivedNames.Count, archivedNames.Count > 0 ? archiveDir : null, archivedNames);
    }

    private static bool SqliteTableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() != null;
    }

    private static bool SqliteColumnExists(SqliteConnection conn, string tableName, string columnName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private AppDbContext CreateAuditContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(_explicitDatabasePath) && _contextFactory != null)
        {
            return _contextFactory.CreateDbContext();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath))
            .Options;
        return new AppDbContext(options);
    }

    private async Task<Employee?> ResolveAuditActorAsync(AppDbContext context, CancellationToken cancellationToken = default)
    {
        var currentUser = _currentUserSession?.CurrentUser;
        if (currentUser != null)
        {
            var trimmedPerf = currentUser.PerformanceNumber?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedPerf))
            {
                var normalizedPerfUpper = trimmedPerf.ToUpper();
                var byPerf = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == normalizedPerfUpper,
                        cancellationToken);
                if (byPerf != null)
                {
                    return byPerf;
                }
            }

            if (currentUser.Id > 0)
            {
                var byId = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == currentUser.Id, cancellationToken);
                if (byId != null)
                {
                    return byId;
                }
            }
        }

        var activeAdmin = await context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper)
            .OrderBy(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeAdmin != null)
        {
            return activeAdmin;
        }

        return await context.Employees
            .AsNoTracking()
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static void TryDeleteFileQuietly(string filePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp/sidecar files
        }
    }

    private static void TryDeleteDirectoryQuietly(string dirPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dirPath) && Directory.Exists(dirPath))
            {
                Directory.Delete(dirPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging directories
        }
    }
}
