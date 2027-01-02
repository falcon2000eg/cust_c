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
    public async Task CreateBackupAsync()
    {
        _currentUserSession?.EnsureAdmin();
        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(createdBackupPath))
            {
                var (secAttempted, secSucceeded, _, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, CancellationToken.None);
                await TryWriteBackupAuditAsync(ResolveDatabasePath(), createdBackupPath, mode: "يدوي (.db)");

                var dbFingerprint = CaptureActiveDatabaseFingerprint();
                RecordVerifiedBackupOutcome(
                    dbFingerprint,
                    secondaryAttempted: secAttempted,
                    secondarySucceeded: secSucceeded,
                    secondaryError: secError);

                // Prune old backups ONLY after the new backup has been verified and committed
                CleanupOldBackupsInternal(_backupDirectory);
            }
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public async Task CreateAutomaticBackupAsync()
    {
        // System startup/exit lifecycle backup; runs before login or on app exit and must not be blocked by RBAC.
        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(createdBackupPath))
            {
                var (secAttempted, secSucceeded, _, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, CancellationToken.None);
                var dbFingerprint = CaptureActiveDatabaseFingerprint();
                RecordVerifiedBackupOutcome(
                    dbFingerprint,
                    secondaryAttempted: secAttempted,
                    secondarySucceeded: secSucceeded,
                    secondaryError: secError);

                // Prune old backups ONLY after the new backup has been verified and committed
                CleanupOldBackupsInternal(_backupDirectory);
            }
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public async Task<AutomaticBackupResult> CreateStartupBackupIfNeededAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var recentCutoffUtc = nowUtc - StartupBackupSkipWindow;

        var recentCandidates = GetAvailableBackups()
            .Where(b => !b.IsSafetyBackup)
            .Where(b => GetEffectiveBackupTimestampUtc(b) >= recentCutoffUtc)
            .OrderByDescending(GetEffectiveBackupTimestampUtc)
            .ToList();

        foreach (var candidate in recentCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validation = await ValidateBackupFileAsync(candidate.FullPath, cancellationToken);
            if (validation.IsValid)
            {
                // Guardrail: Do NOT overwrite LastVerifiedBackupDbFingerprint when skipping startup backup
                // so any edits made after that earlier backup are still detected on exit.
                _loggingService?.LogInformation(
                    $"Skipped automatic startup backup: verified valid backup '{candidate.FileName}' already exists within the last {StartupBackupSkipWindow.TotalHours:F0} hours.");
                return AutomaticBackupResult.SkippedResult(
                    candidate.FullPath,
                    $"توجد نسخة احتياطية سليمة حديثة ({candidate.FileName}) خلال آخر {StartupBackupSkipWindow.TotalHours:F0} ساعات.");
            }

            _loggingService?.LogWarning(
                $"Recent backup '{candidate.FileName}' failed integrity validation ({validation.ErrorMessage}); it will not satisfy the 6-hour startup skip window.");
        }

        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(createdBackupPath))
            {
                return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
            }

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, cancellationToken);
            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            // Prune old backups ONLY after the new backup has been verified and committed
            CleanupOldBackupsInternal(_backupDirectory);

            return AutomaticBackupResult.CreatedResult(
                createdBackupPath,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryPath: secPath,
                secondaryError: secError);
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogWarning("Automatic startup backup was cancelled; temporary files cleaned up.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public bool HasDatabaseChangedSinceLastBackup()
    {
        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return false;
        }

        var lastFingerprint = _settingsService?.GetLastVerifiedBackupDbFingerprint()
            ?? Volatile.Read(ref _lastVerifiedBackupDbFingerprint);

        if (string.IsNullOrWhiteSpace(lastFingerprint))
        {
            return true;
        }

        if (!GetAvailableBackups().Any(b => !b.IsSafetyBackup))
        {
            return true;
        }

        var currentFingerprint = ComputeDatabaseChangeFingerprint(dbPath);
        if (string.IsNullOrWhiteSpace(currentFingerprint))
        {
            return true;
        }

        return !string.Equals(currentFingerprint, lastFingerprint, StringComparison.Ordinal);
    }

    public async Task<AutomaticBackupResult> CreateExitBackupIfChangedAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HasDatabaseChangedSinceLastBackup())
        {
            _loggingService?.LogInformation("Skipped automatic exit backup: no database changes detected since last verified backup.");
            return AutomaticBackupResult.SkippedResult(null, "لم تحدث تغييرات على البيانات منذ آخر نسخة احتياطية سليمة.");
        }

        try
        {
            progress?.Report("جاري إنشاء نسخة احتياطية لقاعدة البيانات والتحقق من سلامتها...");
            var createdBackupPath = await CreateRegularBackupInternalAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(createdBackupPath))
            {
                return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
            }

            if (!string.IsNullOrWhiteSpace(_settingsService?.GetSecondaryBackupFolder()))
            {
                progress?.Report("جاري نسخ النسخة الاحتياطية إلى المسار الخارجي...");
            }

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, cancellationToken);
            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            progress?.Report("جاري تطبيق سياسة الاحتفاظ بالنسخ الاحتياطية...");
            CleanupOldBackupsInternal(_backupDirectory);

            _loggingService?.LogInformation($"Automatic exit backup completed and verified at '{createdBackupPath}'.");
            return AutomaticBackupResult.CreatedResult(
                createdBackupPath,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryPath: secPath,
                secondaryError: secError);
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogWarning("Automatic exit backup was cancelled; temporary files cleaned up.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public Task<FullBackupEstimate> EstimateFullBackupAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dbPath = ResolveDatabasePath();
            long dbSizeBytes = 0;
            if (File.Exists(dbPath))
            {
                dbSizeBytes = new FileInfo(dbPath).Length;
                var walPath = dbPath + "-wal";
                if (File.Exists(walPath))
                {
                    try
                    {
                        dbSizeBytes += new FileInfo(walPath).Length;
                    }
                    catch
                    {
                        // Ignore transient WAL inspection error
                    }
                }
            }

            var attachmentsRoot = ResolveManagedAttachmentsDirectory();
            var (eligibleFiles, excludedCount) = EnumerateEligibleAttachmentFiles(
                attachmentsRoot,
                targetZipPath: null,
                tempZipPath: null,
                cancellationToken);

            long attachmentsTotalBytes = 0;
            foreach (var item in eligibleFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attachmentsTotalBytes += item.SizeBytes;
            }

            return new FullBackupEstimate
            {
                DatabasePath = dbPath,
                DatabaseSizeBytes = dbSizeBytes,
                AttachmentsDirectory = attachmentsRoot,
                AttachmentFileCount = eligibleFiles.Count,
                AttachmentsTotalSizeBytes = attachmentsTotalBytes,
                ExcludedFilesCount = excludedCount
            };
        }, cancellationToken);
    }

    public Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath = null,
        CancellationToken cancellationToken = default)
    {
        return CreateFullBackupAsync(destinationZipPath, progress: null, cancellationToken);
    }

    public async Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath,
        IProgress<FullBackupProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        try
        {
            var result = await Task.Run(
                () => CreateFullZipBackupInternalAsync(destinationZipPath, isSafetyBackup: false, progress, cancellationToken),
                cancellationToken);

            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري نسخ النسخة الكاملة إلى المسار الخارجي (إن وُجد)...",
                ProcessedFiles = result.AttachmentCount + 1,
                TotalFiles = result.AttachmentCount + 1,
                ProcessedBytes = result.SizeBytes,
                TotalBytes = Math.Max(1, result.SizeBytes),
                Percentage = 96,
                IsIndeterminate = false
            });

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(result.ZipFilePath, cancellationToken);

            await TryWriteBackupAuditAsync(
                ResolveDatabasePath(),
                result.ZipFilePath,
                mode: "نسخة كاملة تشمل المرفقات (ZIP)",
                attachmentCount: result.AttachmentCount,
                missingAttachmentsCount: result.MissingAttachmentFiles.Count);

            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            // Prune old backups ONLY after the new backup has been verified and committed
            CleanupOldBackupsInternal(_backupDirectory);

            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "اكتمل إنشاء النسخة الكاملة والتحقق من سلامتها بنجاح.",
                ProcessedFiles = result.AttachmentCount + 1,
                TotalFiles = result.AttachmentCount + 1,
                ProcessedBytes = result.SizeBytes,
                TotalBytes = Math.Max(1, result.SizeBytes),
                Percentage = 100,
                IsIndeterminate = false
            });

            return new FullBackupResult
            {
                ZipFilePath = result.ZipFilePath,
                SizeBytes = result.SizeBytes,
                AttachmentCount = result.AttachmentCount,
                MissingAttachmentFiles = result.MissingAttachmentFiles,
                SecondaryCopyAttempted = secAttempted,
                SecondaryCopySucceeded = secSucceeded,
                SecondaryCopyPath = secPath,
                SecondaryCopyError = secError
            };
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogInformation("Full ZIP backup cancelled by user; temporary files cleaned up and existing backups preserved.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    private Task<string?> CreateRegularBackupInternalAsync(CancellationToken cancellationToken)
    {
        return Task.Run<string?>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dbPath = ResolveDatabasePath();
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            {
                return null; // No database to backup
            }

            Directory.CreateDirectory(_backupDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}.db");
            var counter = 1;
            while (File.Exists(backupPath))
            {
                backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}_{counter}.db");
                counter++;
            }

            // Always run full PRAGMA integrity_check on the .tmp file before atomic rename
            await CreateSqliteBackupFileAsync(dbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);
            return backupPath;
        }, cancellationToken);
    }

    private void RecordVerifiedBackupOutcome(
        string? dbFingerprint,
        bool secondaryAttempted,
        bool secondarySucceeded,
        string? secondaryError)
    {
        if (!string.IsNullOrWhiteSpace(dbFingerprint))
        {
            Volatile.Write(ref _lastVerifiedBackupDbFingerprint, dbFingerprint);
        }

        _settingsService?.RecordBackupOutcome(
            primarySucceeded: true,
            secondaryAttempted: secondaryAttempted,
            secondarySucceeded: secondarySucceeded,
            secondaryError: secondaryError,
            verifiedDatabaseFingerprint: dbFingerprint);
    }

    private string? CaptureActiveDatabaseFingerprint()
    {
        SqliteConnection.ClearAllPools();
        return ComputeDatabaseChangeFingerprint(ResolveDatabasePath());
    }

    internal static string? ComputeDatabaseChangeFingerprint(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return null;
        }

        try
        {
            var dbInfo = new FileInfo(databasePath);
            if (dbInfo.Length <= 0)
            {
                return null;
            }

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ZipCopyBufferSize];

            // 1. Stream-hash the entire SQLite .db file so writes in both rollback-journal and
            //    post-checkpoint WAL mode (where header change_counter may stay unchanged) are always detected.
            hasher.AppendData(BitConverter.GetBytes(dbInfo.Length));
            using (var dbStream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize))
            {
                int bytesRead;
                while ((bytesRead = dbStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hasher.AppendData(buffer, 0, bytesRead);
                }
            }

            // 2. Include WAL frames when present (> 32-byte WAL header means at least one committed frame exists).
            //    Treat missing or empty (<= 32 bytes) -wal files identically so read-only pooled connections never cause false positives.
            var walPath = databasePath + "-wal";
            long effectiveWalLength = 0;
            if (File.Exists(walPath))
            {
                var walInfo = new FileInfo(walPath);
                if (walInfo.Length > 32)
                {
                    effectiveWalLength = walInfo.Length;
                }
            }

            hasher.AppendData(BitConverter.GetBytes(effectiveWalLength));
            if (effectiveWalLength > 0)
            {
                using var walStream = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize);
                int bytesRead;
                while ((bytesRead = walStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hasher.AppendData(buffer, 0, bytesRead);
                }
            }

            return "v2:" + Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static DateTime GetEffectiveBackupTimestampUtc(BackupFileInfo backup)
    {
        return backup.LastWriteTimeUtc > backup.CreatedAtUtc
            ? backup.LastWriteTimeUtc
            : backup.CreatedAtUtc;
    }

    private sealed record EligibleAttachmentFile(string FullPath, string RelativePath, long SizeBytes);

    private static bool IsExcludedSensitiveOrSystemFile(string fileName, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(relativePath))
        {
            return true;
        }

        if (relativePath.StartsWith("..", StringComparison.Ordinal))
        {
            return true;
        }

        var firstSegment = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstSegment) &&
            firstSegment.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsTempBackupArtifact(fileName))
        {
            return true;
        }

        if (ExcludedSensitiveFileNames.Contains(fileName))
        {
            return true;
        }

        if (fileName.StartsWith("settings.json.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && ExcludedSensitiveExtensions.Contains(ext))
        {
            return true;
        }

        foreach (var suffix in SidecarSuffixes)
        {
            if (fileName.EndsWith(".db" + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (List<EligibleAttachmentFile> Files, int ExcludedCount) EnumerateEligibleAttachmentFiles(
        string attachmentsRoot,
        string? targetZipPath,
        string? tempZipPath,
        CancellationToken cancellationToken)
    {
        var files = new List<EligibleAttachmentFile>();
        int excludedCount = 0;

        if (string.IsNullOrWhiteSpace(attachmentsRoot) || !Directory.Exists(attachmentsRoot))
        {
            return (files, excludedCount);
        }

        var normalizedRoot = Path.GetFullPath(attachmentsRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var filePath in Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullFilePath = Path.GetFullPath(filePath);
            if ((!string.IsNullOrWhiteSpace(targetZipPath) &&
                 string.Equals(fullFilePath, targetZipPath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(tempZipPath) &&
                 string.Equals(fullFilePath, tempZipPath, StringComparison.OrdinalIgnoreCase)))
            {
                excludedCount++;
                continue;
            }

            var fileName = Path.GetFileName(fullFilePath);
            var relativePath = Path.GetRelativePath(normalizedRoot, fullFilePath).Replace('\\', '/');
            if (IsExcludedSensitiveOrSystemFile(fileName, relativePath))
            {
                excludedCount++;
                continue;
            }

            long sizeBytes = 0;
            try
            {
                sizeBytes = new FileInfo(fullFilePath).Length;
            }
            catch
            {
                // Keep 0 if size cannot be read momentarily
            }

            files.Add(new EligibleAttachmentFile(fullFilePath, relativePath, sizeBytes));
        }

        return (files, excludedCount);
    }

    private async Task<FullBackupResult> CreateFullZipBackupInternalAsync(
        string? explicitDestinationZipPath,
        bool isSafetyBackup,
        IProgress<FullBackupProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ لإنشاء نسخة احتياطية كاملة.", dbPath);
        }

        string targetZipPath;
        if (!string.IsNullOrWhiteSpace(explicitDestinationZipPath))
        {
            targetZipPath = Path.GetFullPath(explicitDestinationZipPath.Trim());
            var parentDir = Path.GetDirectoryName(targetZipPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }
        }
        else
        {
            Directory.CreateDirectory(_backupDirectory);
            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var prefix = isSafetyBackup ? $"pre_restore_{timestamp}_{Guid.NewGuid():N}"[..39] : $"full_backup_{timestamp}";
            targetZipPath = Path.Combine(_backupDirectory, $"{prefix}.zip");
            var counter = 1;
            while (File.Exists(targetZipPath))
            {
                targetZipPath = Path.Combine(_backupDirectory, $"{prefix}_{counter}.zip");
                counter++;
            }
        }

        var stagingDir = Path.Combine(
            Path.GetDirectoryName(targetZipPath) ?? _backupDirectory,
            $".full_backup_stage_{Guid.NewGuid():N}");
        var tempZipPath = $"{targetZipPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري تجهيز نسخة قاعدة البيانات والتحقق من سلامتها...",
                ProcessedFiles = 0,
                TotalFiles = 1,
                Percentage = 5,
                IsIndeterminate = false
            });

            Directory.CreateDirectory(stagingDir);
            var dbFileName = Path.GetFileName(dbPath);
            if (string.IsNullOrWhiteSpace(dbFileName))
            {
                dbFileName = DatabasePathResolver.DefaultDatabaseFileName;
            }

            var stagedDbPath = Path.Combine(stagingDir, dbFileName);
            await CreateSqliteBackupFileAsync(dbPath, stagedDbPath, SqliteOpenMode.ReadWrite, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var stagedDbSize = new FileInfo(stagedDbPath).Length;
            var dbSha256 = ComputeFileSha256(stagedDbPath, cancellationToken);
            var attachmentsRoot = ResolveManagedAttachmentsDirectory();
            var manifestAttachments = new List<BackupManifestAttachmentEntry>();
            var missingAttachments = InspectMissingAttachmentsFromDatabase(stagedDbPath, attachmentsRoot, cancellationToken);

            var (eligibleAttachments, _) = EnumerateEligibleAttachmentFiles(
                attachmentsRoot,
                targetZipPath,
                tempZipPath,
                cancellationToken);

            var totalFilesToPack = eligibleAttachments.Count + 1;
            var totalBytesToPack = stagedDbSize + eligibleAttachments.Sum(f => f.SizeBytes);
            long processedBytes = 0;
            int processedFiles = 0;

            var dbEntryName = ZipDatabaseEntryPrefix + dbFileName;

            using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                progress?.Report(new FullBackupProgressInfo
                {
                    StageMessage = "جاري ضغط ملف قاعدة البيانات...",
                    ProcessedFiles = 0,
                    TotalFiles = totalFilesToPack,
                    ProcessedBytes = 0,
                    TotalBytes = Math.Max(1, totalBytesToPack),
                    Percentage = 15,
                    IsIndeterminate = false
                });

                // 1. Add consistent verified SQLite snapshot
                AddFileToZipArchiveAndComputeSha256(archive, stagedDbPath, dbEntryName, cancellationToken);
                processedFiles++;
                processedBytes += stagedDbSize;

                // 2. Add managed Attachments directory preserving relative folder structure (excluding secrets & temp artifacts)
                foreach (var item in eligibleAttachments)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entryName = ZipAttachmentsEntryPrefix + item.RelativePath;
                    var (fileLength, fileSha256) = AddFileToZipArchiveAndComputeSha256(
                        archive,
                        item.FullPath,
                        entryName,
                        cancellationToken);

                    manifestAttachments.Add(new BackupManifestAttachmentEntry
                    {
                        RelativePath = item.RelativePath,
                        EntryName = entryName,
                        SizeBytes = fileLength,
                        Sha256 = fileSha256
                    });

                    processedFiles++;
                    processedBytes += fileLength;

                    var packRatio = totalBytesToPack > 0
                        ? Math.Min(1.0, (double)processedBytes / totalBytesToPack)
                        : (double)processedFiles / Math.Max(1, totalFilesToPack);
                    var pct = 15.0 + (packRatio * 65.0);

                    progress?.Report(new FullBackupProgressInfo
                    {
                        StageMessage = $"جاري ضغط المرفقات ({processedFiles - 1} من {eligibleAttachments.Count})...",
                        ProcessedFiles = processedFiles,
                        TotalFiles = totalFilesToPack,
                        ProcessedBytes = processedBytes,
                        TotalBytes = Math.Max(1, totalBytesToPack),
                        Percentage = Math.Min(80, pct),
                        IsIndeterminate = false
                    });
                }

                // 3. Write manifest.json with checksums & metadata
                var manifest = new BackupManifest
                {
                    FormatVersion = CurrentManifestFormatVersion,
                    CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    AppVersion = GetCurrentAppVersion(),
                    DatabaseFileName = dbFileName,
                    DatabaseEntryName = dbEntryName,
                    DatabaseSha256 = dbSha256,
                    AttachmentCount = manifestAttachments.Count,
                    Attachments = manifestAttachments,
                    MissingAttachments = missingAttachments
                };

                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var manifestStream = manifestEntry.Open())
                using (var writer = new StreamWriter(manifestStream, new UTF8Encoding(false)))
                {
                    writer.Write(JsonSerializer.Serialize(manifest, ManifestJsonOptions));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 4. Verify the closed .tmp ZIP archive (Zip-Slip + Manifest + SHA-256 of DB & every attachment) BEFORE atomic rename
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري التحقق من سلامة الأرشيف وبصمات SHA-256 قبل الحفظ النهائي...",
                ProcessedFiles = totalFilesToPack,
                TotalFiles = totalFilesToPack,
                ProcessedBytes = processedBytes,
                TotalBytes = Math.Max(1, totalBytesToPack),
                Percentage = 85,
                IsIndeterminate = false
            });

            VerifyGeneratedFullZipTempFile(tempZipPath, stagingDir, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // 5. Atomic move into final ZIP destination only after verification passes
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري حفظ ملف النسخة الكاملة نهائياً...",
                ProcessedFiles = totalFilesToPack,
                TotalFiles = totalFilesToPack,
                ProcessedBytes = processedBytes,
                TotalBytes = Math.Max(1, totalBytesToPack),
                Percentage = 92,
                IsIndeterminate = false
            });

            await MoveFileWithRetryAsync(tempZipPath, targetZipPath, cancellationToken);

            return new FullBackupResult
            {
                ZipFilePath = targetZipPath,
                SizeBytes = new FileInfo(targetZipPath).Length,
                AttachmentCount = manifestAttachments.Count,
                MissingAttachmentFiles = missingAttachments
            };
        }
        finally
        {
            await TryDeleteFileWithRetryQuietlyAsync(tempZipPath);
            TryDeleteDirectoryQuietly(stagingDir);
        }
    }

    private static void VerifyGeneratedFullZipTempFile(
        string tempZipPath,
        string validationRootDirectory,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(tempZipPath) || new FileInfo(tempZipPath).Length < 22)
        {
            throw new IOException("تعذر التحقق من سلامة ملف النسخة الاحتياطية المضغوط (ZIP).");
        }

        using var zipStream = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryValidateZipEntryPath(entry.FullName, validationRootDirectory, out _, out var pathError))
            {
                throw new InvalidOperationException(pathError);
            }
        }

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new IOException("تعذر العثور على ملف الفهرس (manifest.json) أثناء التحقق من النسخة الكاملة.");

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
            throw new IOException("ملف الفهرس (manifest.json) غير مكتمل داخل ملف النسخة الكاملة المؤقت.");
        }

        var dbEntry = archive.GetEntry(manifest.DatabaseEntryName)
            ?? throw new IOException("ملف قاعدة البيانات مفقود داخل الأرشيف المؤقت.");

        var actualDbSha256 = ComputeStreamSha256(dbEntry.Open(), cancellationToken);
        if (!string.Equals(actualDbSha256, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("فشل التحقق من بصمة SHA-256 لملف قاعدة البيانات داخل الأرشيف المؤقت.");
        }

        foreach (var att in manifest.Attachments ?? Enumerable.Empty<BackupManifestAttachmentEntry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var zipAttEntry = archive.GetEntry(att.EntryName)
                ?? throw new IOException($"المرفق '{att.RelativePath}' مفقود داخل الأرشيف المؤقت.");

            var actualAttSha256 = ComputeStreamSha256(zipAttEntry.Open(), cancellationToken);
            if (!string.Equals(actualAttSha256, att.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"فشل التحقق من بصمة SHA-256 للمرفق '{att.RelativePath}' داخل الأرشيف المؤقت.");
            }
        }
    }

    private static string ComputeStreamSha256(Stream stream, CancellationToken cancellationToken)
    {
        using (stream)
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[ZipCopyBufferSize];
            int bytesRead;
            while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, bytesRead);
            }

            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
    }

    private List<string> InspectMissingAttachmentsFromDatabase(
        string sqliteDbPath,
        string attachmentsRoot,
        CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = sqliteDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            using var conn = new SqliteConnection(cs);
            conn.Open();

            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'Attachments' LIMIT 1;";
                if (checkCmd.ExecuteScalar() == null)
                {
                    return missing;
                }
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """SELECT "CaseId", "FileName", "FilePath" FROM "Attachments";""";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var caseId = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                var fileName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var storedPath = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

                var resolvedPath = ResolveStoredAttachmentPathForInspection(storedPath, attachmentsRoot);
                if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                {
                    var label = !string.IsNullOrWhiteSpace(fileName) ? fileName : storedPath;
                    missing.Add($"شكوى #{caseId}: {label}");
                }
            }
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Unable to inspect missing attachments during full backup: {ex.Message}");
        }

        return missing;
    }

    private string ResolveStoredAttachmentPathForInspection(string? storedPath, string attachmentsRoot)
    {
        if (_fileManagerService != null)
        {
            return _fileManagerService.ResolveAttachmentPath(storedPath);
        }

        return FileManagerService.ResolveAttachmentPathStatic(storedPath, attachmentsRoot, attachmentsRoot);
    }

    public Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null)
    {
        return Task.Run(async () =>
        {
            var resolvedDbPath = DatabasePathResolver.ResolveDatabasePath(databasePath);
            if (!File.Exists(resolvedDbPath))
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء نسخة احتياطية قبل التحديث.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_migration_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, CancellationToken.None);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل تحديث قاعدة البيانات.");
            }

            return backupPath;
        });
    }

    public Task<string> CreatePreMaintenanceBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedDbPath = string.IsNullOrWhiteSpace(databasePath)
                ? ResolveDatabasePath()
                : DatabasePathResolver.ResolveDatabasePath(databasePath);

            if (!File.Exists(resolvedDbPath) || new FileInfo(resolvedDbPath).Length == 0)
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء نسخة احتياطية قبل الصيانة.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_maintenance_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length < MinimumSqliteFileSizeBytes)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل الصيانة.");
            }

            return backupPath;
        }, cancellationToken);
    }

    public Task<string> CreatePreImportBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedDbPath = string.IsNullOrWhiteSpace(databasePath)
                ? ResolveDatabasePath()
                : DatabasePathResolver.ResolveDatabasePath(databasePath);

            if (!File.Exists(resolvedDbPath) || new FileInfo(resolvedDbPath).Length == 0)
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء النسخة الاحتياطية الإلزامية قبل الاستيراد.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_import_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length < MinimumSqliteFileSizeBytes)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل الاستيراد.");
            }

            return backupPath;
        }, cancellationToken);
    }
}
