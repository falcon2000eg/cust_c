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
    public async Task<BackupRestoreResult> RestoreBackupAsync(
        string backupFilePath,
        Func<Task>? releaseConnectionsAsync = null,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var validation = await ValidateBackupFileAsync(backupFilePath, cancellationToken);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                validation.ErrorMessage ?? "ملف النسخة الاحتياطية المختار غير صالح ولا يمكن استعادته.");
        }

        var fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        if (validation.IsFullZipBackup)
        {
            return await RestoreFullZipBackupAsync(
                fullBackupPath,
                releaseConnectionsAsync,
                runPostRestoreMigrationsAsync,
                cancellationToken);
        }

        return await RestoreLegacyDbBackupAsync(
            fullBackupPath,
            releaseConnectionsAsync,
            runPostRestoreMigrationsAsync,
            cancellationToken);
    }

    private async Task<BackupRestoreResult> RestoreLegacyDbBackupAsync(
        string fullBackupPath,
        Func<Task>? releaseConnectionsAsync,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync,
        CancellationToken cancellationToken)
    {
        var targetDbPath = ResolveDatabasePath();
        DatabasePathResolver.EnsureDatabaseDirectoryExists(targetDbPath);

        string? safetyBackupPath = null;
        if (File.Exists(targetDbPath) && new FileInfo(targetDbPath).Length > 0)
        {
            try
            {
                safetyBackupPath = await Task.Run(() => CreatePreRestoreSafetyBackupAsync(targetDbPath), cancellationToken);
                _loggingService?.LogInformation($"Pre-restore safety backup created at: {safetyBackupPath}");
            }
            catch (Exception ex)
            {
                _loggingService?.LogError("Automatic pre-restore safety backup failed; aborting restore.", ex);
                throw new InvalidOperationException(
                    $"فشل إنشاء نسخة احتياطية أمان لقاعدة البيانات الحالية قبل الاستعادة. تم إلغاء العملية لحماية بياناتك.\nالتفاصيل: {ex.Message}",
                    ex);
            }
        }

        var targetDirectory = Path.GetDirectoryName(targetDbPath) ?? DatabasePathResolver.DataRootPath;
        var stagedDbPath = Path.Combine(targetDirectory, $".restore_staging_{Guid.NewGuid():N}.db");
        var targetReplaced = false;

        try
        {
            // Stage a clean standalone SQLite copy from the selected backup (strictly ReadOnly) before touching live connections
            await Task.Run(async () =>
            {
                await CreateSqliteBackupFileAsync(fullBackupPath, stagedDbPath, SqliteOpenMode.ReadOnly, cancellationToken);
                if (!File.Exists(stagedDbPath) || new FileInfo(stagedDbPath).Length < MinimumSqliteFileSizeBytes)
                {
                    throw new IOException("تعذر تجهيز ملف النسخة الاحتياطية للاستعادة.");
                }
            }, cancellationToken);

            // Release all active EF/SQLite handles before replacing the database file on Windows
            if (releaseConnectionsAsync != null)
            {
                await releaseConnectionsAsync();
            }

            SqliteConnection.ClearAllPools();

            await Task.Run(async () =>
            {
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
                await MoveFileWithRetryAsync(stagedDbPath, targetDbPath, cancellationToken);
                targetReplaced = true;
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
            }, cancellationToken);

            DatabaseMigrationResult migrationResult;
            if (runPostRestoreMigrationsAsync != null)
            {
                migrationResult = await runPostRestoreMigrationsAsync();
            }
            else
            {
                migrationResult = await RunStandalonePostRestoreMigrationsAsync(targetDbPath, cancellationToken);
            }

            SqliteConnection.ClearAllPools();

            // Archive any unmatched Case_{id} folders inside managed Attachments directory (never silently delete)
            var targetAttachmentsDir = ResolveManagedAttachmentsDirectory();
            var restoredCaseIds = ReadAllCaseIdsFromDatabase(targetDbPath, cancellationToken);
            var (archivedCount, archivedDir, archivedNames) = await ArchiveUnmatchedCaseFoldersAsync(
                new[] { targetAttachmentsDir },
                restoredCaseIds,
                targetAttachmentsDir,
                cancellationToken);

            await TryWriteRestoreAuditIntoRestoredDbAsync(
                targetDbPath,
                fullBackupPath,
                safetyBackupPath,
                migrationResult,
                isFullZipRestore: false,
                restoredAttachmentsCount: 0,
                archivedUnmatchedFoldersCount: archivedCount,
                archivedUnmatchedFoldersDirectory: archivedDir,
                cancellationToken);
            SqliteConnection.ClearAllPools();
            _loggingService?.LogInformation($"Database restored successfully from '{fullBackupPath}' to '{targetDbPath}' (archivedUnmatchedFolders={archivedCount}).");

            return new BackupRestoreResult
            {
                RestoredFromPath = fullBackupPath,
                TargetDatabasePath = targetDbPath,
                SafetyBackupPath = safetyBackupPath,
                MigrationResult = migrationResult,
                IsFullZipRestore = false,
                RestoredAttachmentsCount = 0,
                ArchivedUnmatchedFoldersCount = archivedCount,
                ArchivedUnmatchedFoldersDirectory = archivedDir,
                ArchivedUnmatchedFolderNames = archivedNames
            };
        }
        catch (Exception ex)
        {
            _loggingService?.LogError($"Database restore failed from '{fullBackupPath}'.", ex);

            var rollbackFailedNote = string.Empty;
            if (targetReplaced && !string.IsNullOrWhiteSpace(safetyBackupPath) && File.Exists(safetyBackupPath))
            {
                var rolledBack = await TryRollbackFromSafetyBackupAsync(safetyBackupPath, targetDbPath);
                if (!rolledBack)
                {
                    rollbackFailedNote = "\nتنبيه: تعذر التراجع التلقائي عن قاعدة البيانات. يرجى استعادة ملف نسخة الأمان يدوياً أو إعادة المحاولة بعد إغلاق البرامج المفتوحة.";
                }
            }

            if (ex is InvalidOperationException && string.IsNullOrEmpty(rollbackFailedNote))
            {
                throw;
            }

            var safetyHint = !string.IsNullOrWhiteSpace(safetyBackupPath)
                ? $"\nتم الاحتفاظ بنسخة أمان من قاعدة البيانات السابقة في:\n{safetyBackupPath}"
                : string.Empty;

            throw new InvalidOperationException(
                $"فشل استعادة النسخة الاحتياطية: {ex.Message}{rollbackFailedNote}{safetyHint}",
                ex);
        }
        finally
        {
            TryDeleteFileQuietly(stagedDbPath);
            TryDeleteSidecarFilesQuietly(stagedDbPath);
            SqliteConnection.ClearAllPools();
        }
    }

    private async Task<BackupRestoreResult> RestoreFullZipBackupAsync(
        string fullZipPath,
        Func<Task>? releaseConnectionsAsync,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync,
        CancellationToken cancellationToken)
    {
        var targetDbPath = ResolveDatabasePath();
        DatabasePathResolver.EnsureDatabaseDirectoryExists(targetDbPath);
        var targetDbDirectory = Path.GetDirectoryName(targetDbPath) ?? DatabasePathResolver.DataRootPath;
        var targetAttachmentsDir = ResolveManagedAttachmentsDirectory();

        // Hard pre-restore safety guard (AUD-009): never allow full ZIP restore to move/delete DataRootPath, active DB, Backups/, AppBase, or a drive root.
        if (!SettingsService.TryValidateCustomAttachmentsFolder(
                targetAttachmentsDir,
                DatabasePathResolver.DataRootPath,
                targetDbPath,
                _backupDirectory,
                DatabasePathResolver.AppBaseDirectory,
                out var unsafeAttachmentsError))
        {
            _loggingService?.LogError(
                $"Aborted full ZIP restore because target attachments directory '{targetAttachmentsDir}' violates isolation rules: {unsafeAttachmentsError}");
            throw new InvalidOperationException(
                $"تعذر تنفيذ استعادة النسخة الاحتياطية الكاملة لحماية بيانات البرنامج: {unsafeAttachmentsError}");
        }

        var attachmentsParentDir = Path.GetDirectoryName(targetAttachmentsDir);
        if (string.IsNullOrWhiteSpace(attachmentsParentDir))
        {
            throw new InvalidOperationException(
                "تعذر تنفيذ استعادة النسخة الاحتياطية الكاملة لأن مسار مجلد المرفقات لا يحتوي على مجلد أب صالح.");
        }

        Directory.CreateDirectory(attachmentsParentDir);

        string? safetyZipPath = null;
        string? safetyRawDbRollbackPath = null;
        if (File.Exists(targetDbPath) && new FileInfo(targetDbPath).Length > 0)
        {
            try
            {
                var safetyResult = await Task.Run(
                    () => CreateFullZipBackupInternalAsync(explicitDestinationZipPath: null, isSafetyBackup: true, progress: null, cancellationToken),
                    cancellationToken);
                safetyZipPath = safetyResult.ZipFilePath;

                // Keep a quick local DB snapshot in staging for guaranteed fast rollback even if ZIP rollback were needed
                safetyRawDbRollbackPath = Path.Combine(targetDbDirectory, $".restore_db_rollback_{Guid.NewGuid():N}.db");
                await Task.Run(
                    () => CreateSqliteBackupFileAsync(targetDbPath, safetyRawDbRollbackPath, SqliteOpenMode.ReadWrite, cancellationToken),
                    cancellationToken);

                _loggingService?.LogInformation($"Pre-restore full ZIP safety backup created at: {safetyZipPath}");
            }
            catch (Exception ex)
            {
                TryDeleteFileQuietly(safetyRawDbRollbackPath ?? string.Empty);
                _loggingService?.LogError("Automatic pre-restore full ZIP safety backup failed; aborting restore.", ex);
                throw new InvalidOperationException(
                    $"فشل إنشاء نسخة احتياطية أمان كاملة لقاعدة البيانات والمرفقات قبل الاستعادة. تم إلغاء العملية لحماية بياناتك.\nالتفاصيل: {ex.Message}",
                    ex);
            }
        }

        var stagingRoot = Path.Combine(attachmentsParentDir, $".restore_zip_stage_{Guid.NewGuid():N}");
        var stagedDbPath = Path.Combine(targetDbDirectory, $".restore_zip_db_{Guid.NewGuid():N}.db");
        var stagedAttachmentsDir = Path.Combine(stagingRoot, "attachments");
        var previousAttachmentsRollbackDir = Path.Combine(attachmentsParentDir, $".attachments_rollback_{Guid.NewGuid():N}");

        var targetDbReplaced = false;
        var liveAttachmentsMovedToRollback = false;
        var attachmentsReplaced = false;
        var restoredAttachmentsCount = 0;

        try
        {
            // Step 1: Extract & re-verify entire ZIP (Zip Slip + SHA-256 + PRAGMA integrity_check) into staging BEFORE touching live state
            restoredAttachmentsCount = await Task.Run(async () =>
            {
                Directory.CreateDirectory(stagingRoot);
                Directory.CreateDirectory(stagedAttachmentsDir);
                var extracted = ExtractAndVerifyFullZipToStaging(fullZipPath, stagingRoot, stagedAttachmentsDir, cancellationToken);
                await CreateSqliteBackupFileAsync(extracted.ExtractedDbPath, stagedDbPath, SqliteOpenMode.ReadOnly, cancellationToken);
                return extracted.RestoredAttachmentsCount;
            }, cancellationToken);

            // Step 2: Release all active EF/SQLite connections & clear pools
            if (releaseConnectionsAsync != null)
            {
                await releaseConnectionsAsync();
            }

            SqliteConnection.ClearAllPools();

            // Step 3: Remove stale WAL/SHM sidecars, swap DB, then swap Attachments/ directory
            await Task.Run(async () =>
            {
                // Swap SQLite DB first (removing stale WAL/SHM before & after)
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
                await MoveFileWithRetryAsync(stagedDbPath, targetDbPath, cancellationToken);
                targetDbReplaced = true;
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);

                // Swap managed Attachments/ folder safely (detecting locked files like open PDF/Word viewers)
                if (Directory.Exists(targetAttachmentsDir))
                {
                    try
                    {
                        await MoveDirectoryWithRetryAsync(targetAttachmentsDir, previousAttachmentsRollbackDir, cancellationToken);
                        liveAttachmentsMovedToRollback = true;
                    }
                    catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                    {
                        throw new InvalidOperationException(
                            "تعذر استبدال مجلد المرفقات لأن أحد الملفات مفتوح حالياً في برنامج آخر (مثل قارئ PDF أو Word). تم التراجع عن الاستعادة بأمان وإبقاء بياناتك كما هي. يرجى إغلاق جميع المرفقات المفتوحة والمحاولة مرة أخرى.",
                            moveEx);
                    }
                }

                try
                {
                    await MoveDirectoryWithRetryAsync(stagedAttachmentsDir, targetAttachmentsDir, cancellationToken);
                    attachmentsReplaced = true;
                }
                catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        "تعذر نقل المرفقات المستعادة إلى مجلد المرفقات النشط. تم التراجع عن الاستعادة بأمان. يرجى إغلاق أي برامج تستخدم مجلد المرفقات والمحاولة مرة أخرى.",
                        moveEx);
                }
            }, cancellationToken);

            // Step 4: Run post-restore EF Core migrations (including MigrateAttachmentPathsToRelative on older schemas)
            DatabaseMigrationResult migrationResult;
            if (runPostRestoreMigrationsAsync != null)
            {
                migrationResult = await runPostRestoreMigrationsAsync();
            }
            else
            {
                migrationResult = await RunStandalonePostRestoreMigrationsAsync(targetDbPath, cancellationToken);
            }

            SqliteConnection.ClearAllPools();

            // Archive any unmatched Case_{id} folders from the previous live Attachments (and any stray unmatched in target)
            var restoredCaseIds = ReadAllCaseIdsFromDatabase(targetDbPath, cancellationToken);
            var scanSources = new List<string>();
            if (liveAttachmentsMovedToRollback && Directory.Exists(previousAttachmentsRollbackDir))
            {
                scanSources.Add(previousAttachmentsRollbackDir);
            }
            if (Directory.Exists(targetAttachmentsDir))
            {
                scanSources.Add(targetAttachmentsDir);
            }

            var (archivedCount, archivedDir, archivedNames) = await ArchiveUnmatchedCaseFoldersAsync(
                scanSources,
                restoredCaseIds,
                targetAttachmentsDir,
                cancellationToken);

            // Step 5: Write post-restore audit entry safely inside try/catch
            await TryWriteRestoreAuditIntoRestoredDbAsync(
                targetDbPath,
                fullZipPath,
                safetyZipPath,
                migrationResult,
                isFullZipRestore: true,
                restoredAttachmentsCount: restoredAttachmentsCount,
                archivedUnmatchedFoldersCount: archivedCount,
                archivedUnmatchedFoldersDirectory: archivedDir,
                cancellationToken);

            SqliteConnection.ClearAllPools();

            // Restore succeeded — remove temporary rollback directory AFTER preserving any unmatched folders
            if (liveAttachmentsMovedToRollback &&
                !IsProtectedSystemDirectory(previousAttachmentsRollbackDir, targetDbPath, _backupDirectory, DatabasePathResolver.DataRootPath))
            {
                TryDeleteDirectoryQuietly(previousAttachmentsRollbackDir);
            }

            _loggingService?.LogInformation(
                $"Full ZIP backup restored successfully from '{fullZipPath}' to '{targetDbPath}' ({restoredAttachmentsCount} attachments, archivedUnmatchedFolders={archivedCount}).");

            return new BackupRestoreResult
            {
                RestoredFromPath = fullZipPath,
                TargetDatabasePath = targetDbPath,
                SafetyBackupPath = safetyZipPath,
                MigrationResult = migrationResult,
                IsFullZipRestore = true,
                RestoredAttachmentsCount = restoredAttachmentsCount,
                ArchivedUnmatchedFoldersCount = archivedCount,
                ArchivedUnmatchedFoldersDirectory = archivedDir,
                ArchivedUnmatchedFolderNames = archivedNames
            };
        }
        catch (Exception ex)
        {
            _loggingService?.LogError($"Full ZIP restore failed from '{fullZipPath}'. Rolling back live DB and Attachments.", ex);

            // Guaranteed rollback of Attachments directory
            if (attachmentsReplaced || liveAttachmentsMovedToRollback)
            {
                await TryRollbackAttachmentsDirectoryAsync(
                    targetAttachmentsDir,
                    previousAttachmentsRollbackDir,
                    liveAttachmentsMovedToRollback);
            }

            // Guaranteed rollback of SQLite DB
            var rollbackFailedNote = string.Empty;
            if (targetDbReplaced && !string.IsNullOrWhiteSpace(safetyRawDbRollbackPath) && File.Exists(safetyRawDbRollbackPath))
            {
                var rolledBack = await TryRollbackFromSafetyBackupAsync(safetyRawDbRollbackPath, targetDbPath);
                if (!rolledBack)
                {
                    rollbackFailedNote = "\nتنبيه: تعذر التراجع التلقائي عن قاعدة البيانات. يرجى استعادة نسخة الأمان الكاملة يدوياً أو إعادة المحاولة بعد إغلاق البرامج المفتوحة.";
                }
            }

            if (ex is InvalidOperationException && string.IsNullOrEmpty(rollbackFailedNote))
            {
                throw;
            }

            var safetyHint = !string.IsNullOrWhiteSpace(safetyZipPath)
                ? $"\nتم الاحتفاظ بنسخة أمان كاملة من بياناتك السابقة في:\n{safetyZipPath}"
                : string.Empty;

            throw new InvalidOperationException(
                $"فشل استعادة النسخة الاحتياطية الكاملة: {ex.Message}{rollbackFailedNote}{safetyHint}",
                ex);
        }
        finally
        {
            TryDeleteFileQuietly(stagedDbPath);
            TryDeleteSidecarFilesQuietly(stagedDbPath);
            TryDeleteFileQuietly(safetyRawDbRollbackPath ?? string.Empty);
            TryDeleteSidecarFilesQuietly(safetyRawDbRollbackPath ?? string.Empty);
            TryDeleteDirectoryQuietly(stagingRoot);
            SqliteConnection.ClearAllPools();
        }
    }

    private async Task TryRollbackAttachmentsDirectoryAsync(
        string liveAttachmentsDir,
        string rollbackSourceDir,
        bool hadPreviousLiveDirectory)
    {
        try
        {
            if (Directory.Exists(liveAttachmentsDir))
            {
                await DeleteDirectoryWithRetryAsync(liveAttachmentsDir, CancellationToken.None);
            }

            if (hadPreviousLiveDirectory && Directory.Exists(rollbackSourceDir))
            {
                await MoveDirectoryWithRetryAsync(rollbackSourceDir, liveAttachmentsDir, CancellationToken.None);
                _loggingService?.LogInformation("Rolled back managed Attachments directory to pre-restore state.");
            }
        }
        catch (Exception rollbackEx)
        {
            _loggingService?.LogError("Failed to roll back Attachments directory after restore error.", rollbackEx);
        }
    }

    private (string ExtractedDbPath, int RestoredAttachmentsCount) ExtractAndVerifyFullZipToStaging(
        string zipFilePath,
        string stagingRoot,
        string stagedAttachmentsDir,
        CancellationToken cancellationToken)
    {
        using var zipStream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

        // Enforce Zip Slip validation across ALL entries BEFORE extracting anything
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryValidateZipEntryPath(entry.FullName, stagingRoot, out _, out var pathError))
            {
                throw new InvalidOperationException(pathError);
            }
        }

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidOperationException("ملف النسخة المضغوطة لا يحتوي على ملف الفهرس (manifest.json) المطلوب.");

        BackupManifest? manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(ms, ManifestJsonOptions);
        }

        if (manifest == null ||
            manifest.FormatVersion < 1 ||
            string.IsNullOrWhiteSpace(manifest.DatabaseEntryName) ||
            string.IsNullOrWhiteSpace(manifest.DatabaseSha256))
        {
            throw new InvalidOperationException("ملف الفهرس (manifest.json) داخل النسخة الاحتياطية غير مكتمل أو تالف.");
        }

        var dbEntry = archive.GetEntry(manifest.DatabaseEntryName)
            ?? throw new InvalidOperationException("ملف قاعدة البيانات غير موجود داخل الأرشيف المضغوط.");

        if (!TryValidateZipEntryPath(dbEntry.FullName, stagingRoot, out var extractedDbPath, out var dbPathErr))
        {
            throw new InvalidOperationException(dbPathErr);
        }

        var dbParent = Path.GetDirectoryName(extractedDbPath);
        if (!string.IsNullOrWhiteSpace(dbParent))
        {
            Directory.CreateDirectory(dbParent);
        }

        using (var src = dbEntry.Open())
        using (var dst = new FileStream(extractedDbPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            src.CopyTo(dst);
            dst.Flush(flushToDisk: true);
        }

        var actualDbHash = ComputeFileSha256(extractedDbPath);
        if (!string.Equals(actualDbHash, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("فشل التحقق من بصمة الأمان (SHA-256) لملف قاعدة البيانات داخل النسخة المضغوطة.");
        }

        var dbValidation = ValidateSqliteFileInternal(extractedDbPath, checkSelfPath: false, cancellationToken);
        if (!dbValidation.IsValid)
        {
            throw new InvalidOperationException(dbValidation.ErrorMessage ?? "قاعدة البيانات داخل النسخة المضغوطة تالفة.");
        }

        // Extract and verify every attachment listed in manifest
        var extractedAttachmentCount = 0;
        var manifestEntries = manifest.Attachments ?? new List<BackupManifestAttachmentEntry>();
        foreach (var attEntryMeta in manifestEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(attEntryMeta.EntryName) ||
                string.IsNullOrWhiteSpace(attEntryMeta.RelativePath) ||
                string.IsNullOrWhiteSpace(attEntryMeta.Sha256))
            {
                throw new InvalidOperationException("بيانات أحد المرفقات في ملف الفهرس (manifest.json) غير صالحة.");
            }

            if (!TryValidateZipEntryPath(attEntryMeta.RelativePath, stagedAttachmentsDir, out var destAttachmentPath, out var attPathErr))
            {
                throw new InvalidOperationException(attPathErr);
            }

            var zipAttEntry = archive.GetEntry(attEntryMeta.EntryName)
                ?? throw new InvalidOperationException($"المرفق '{attEntryMeta.RelativePath}' مسجّل في الفهرس لكنه مفقود من الأرشيف المضغوط.");

            var attDir = Path.GetDirectoryName(destAttachmentPath);
            if (!string.IsNullOrWhiteSpace(attDir))
            {
                Directory.CreateDirectory(attDir);
            }

            using (var src = zipAttEntry.Open())
            using (var dst = new FileStream(destAttachmentPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                src.CopyTo(dst);
                dst.Flush(flushToDisk: true);
            }

            var actualAttHash = ComputeFileSha256(destAttachmentPath);
            if (!string.Equals(actualAttHash, attEntryMeta.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"فشل التحقق من سلامة المرفق '{attEntryMeta.RelativePath}' (بصمة SHA-256 غير مطابقة). تم إلغاء الاستعادة.");
            }

            extractedAttachmentCount++;
        }

        return (extractedDbPath, extractedAttachmentCount);
    }

    internal static bool TryValidateZipEntryPath(
        string? entryPath,
        string destinationRootDirectory,
        out string fullResolvedPath,
        out string errorMessage)
    {
        fullResolvedPath = string.Empty;
        errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(entryPath))
        {
            errorMessage = "تم رفض الأرشيف المضغوط لاحتوائه على مسار فارغ غير صالح.";
            return false;
        }

        if (entryPath.IndexOf('\0') >= 0 || entryPath.Contains(':', StringComparison.Ordinal))
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (مسار غير مسموح به: '{entryPath}').";
            return false;
        }

        if (entryPath.StartsWith("/", StringComparison.Ordinal) ||
            entryPath.StartsWith("\\", StringComparison.Ordinal))
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (مسار مطلق غير مسموح به: '{entryPath}').";
            return false;
        }

        var normalized = entryPath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.None);
        var isDirectoryEntry = normalized.EndsWith("/", StringComparison.Ordinal);
        var effectiveSegmentCount = isDirectoryEntry ? segments.Length - 1 : segments.Length;

        for (int i = 0; i < effectiveSegmentCount; i++)
        {
            var seg = segments[i];
            if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..")
            {
                errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (محاولة اختراق مسار Zip Slip: '{entryPath}').";
                return false;
            }
        }

        try
        {
            var normalizedRoot = Path.GetFullPath(destinationRootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

            var combined = Path.GetFullPath(Path.Combine(normalizedRoot, normalized.TrimEnd('/')));
            if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (المسار يتجاوز مجلد الاستخراج المسموح: '{entryPath}').";
                return false;
            }

            fullResolvedPath = combined;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لاحتوائه على مسار غير صالح: {ex.Message}";
            return false;
        }
    }


    private async Task<string> CreatePreRestoreSafetyBackupAsync(string currentDatabasePath)
    {
        Directory.CreateDirectory(_backupDirectory);

        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
        var safetyBackupPath = Path.Combine(_backupDirectory, $"pre_restore_{timestamp}_{uniqueSuffix}.db");

        await CreateSqliteBackupFileAsync(currentDatabasePath, safetyBackupPath, SqliteOpenMode.ReadWrite, CancellationToken.None);

        if (!File.Exists(safetyBackupPath) || new FileInfo(safetyBackupPath).Length < MinimumSqliteFileSizeBytes)
        {
            throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية التلقائية قبل الاستعادة.");
        }

        return safetyBackupPath;
    }

    private async Task<DatabaseMigrationResult> RunStandalonePostRestoreMigrationsAsync(
        string targetDbPath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(targetDbPath))
            .Options;

        await using var migrationContext = new AppDbContext(options);
        var migrationService = new DatabaseMigrationService(this, _loggingService);
        var result = await migrationService.InitializeDatabaseAsync(migrationContext, _backupDirectory, cancellationToken);
        await migrationContext.Database.CloseConnectionAsync();
        return result;
    }

}
