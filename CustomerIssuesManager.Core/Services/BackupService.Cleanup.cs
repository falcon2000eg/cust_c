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
    public void CleanupOldBackups()
    {
        _currentUserSession?.EnsureAdmin();
        CleanupOldBackupsInternal(_backupDirectory);
    }

    public void CleanupOldBackupsOnStartup()
    {
        // System startup maintenance; runs before login and must not be blocked by RBAC.
        CleanupOldBackupsInternal(_backupDirectory);
    }

    public Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();
        return Task.Run(() => CleanupBackupArtifactsInternal(_backupDirectory, cancellationToken), cancellationToken);
    }

    internal static BackupArtifactsSummary InspectBackupArtifacts(string backupDirectory, string? activeDatabasePath)
    {
        if (string.IsNullOrWhiteSpace(backupDirectory) || !Directory.Exists(backupDirectory))
        {
            return new BackupArtifactsSummary();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(activeDatabasePath);
        int zeroByteCount = 0;
        int orphanedCompanionsCount = 0;
        int tempFilesCount = 0;
        long totalSizeBytes = 0;

        try
        {
            var zeroByteDbPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new DirectoryInfo(backupDirectory).GetFiles();

            // Pass 1: Identify 0-byte .db/.zip files and leftover .tmp / .tmp-* files
            foreach (var file in files)
            {
                try
                {
                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (IsTempBackupArtifact(file.Name))
                    {
                        tempFilesCount++;
                        totalSizeBytes += file.Length;
                        continue;
                    }

                    if ((string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(file.Extension, ".zip", StringComparison.OrdinalIgnoreCase)) &&
                        file.Length == 0)
                    {
                        if (string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase))
                        {
                            zeroByteDbPaths.Add(fullPath);
                        }
                        zeroByteCount++;
                        totalSizeBytes += file.Length;
                    }
                }
                catch
                {
                    // Skip files that cannot be inspected
                }
            }

            // Pass 2: Identify orphaned *.db-journal / *.db-wal / *.db-shm files
            foreach (var file in files)
            {
                try
                {
                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (!TryGetParentDbPathForSidecar(fullPath, out var parentDbPath))
                    {
                        continue;
                    }

                    if (protectedPaths.Contains(parentDbPath))
                    {
                        continue;
                    }

                    if (!File.Exists(parentDbPath) || zeroByteDbPaths.Contains(parentDbPath))
                    {
                        orphanedCompanionsCount++;
                        totalSizeBytes += file.Length;
                    }
                }
                catch
                {
                    // Skip files that cannot be inspected
                }
            }
        }
        catch
        {
            return new BackupArtifactsSummary();
        }

        return new BackupArtifactsSummary
        {
            ZeroByteBackupsCount = zeroByteCount,
            OrphanedCompanionsCount = orphanedCompanionsCount,
            TempFilesCount = tempFilesCount,
            TotalArtifactsSizeBytes = totalSizeBytes
        };
    }

    private BackupArtifactCleanupResult CleanupBackupArtifactsInternal(
        string targetBackupDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetBackupDirectory) || !Directory.Exists(targetBackupDirectory))
        {
            return new BackupArtifactCleanupResult();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var handledPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int deletedZeroByteCount = 0;
        int deletedOrphanedCompanionsCount = 0;
        int deletedTempFilesCount = 0;
        long reclaimedBytes = 0;
        int skippedLockedCount = 0;

        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(targetBackupDirectory).GetFiles();
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Failed to enumerate backup directory '{targetBackupDirectory}' for artifact cleanup: {ex.Message}");
            return new BackupArtifactCleanupResult();
        }

        // Step 1: Delete corrupted 0-byte .db/.zip files and their companion sidecars
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            long fileLength;
            bool isDb;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                isDb = string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase);
                var isZip = string.Equals(file.Extension, ".zip", StringComparison.OrdinalIgnoreCase);
                if (!isDb && !isZip)
                {
                    continue;
                }

                fileLength = file.Length;
            }
            catch
            {
                continue;
            }

            if (fileLength != 0)
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedZeroByteCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }

            if (isDb)
            {
                foreach (var suffix in SidecarSuffixes)
                {
                    var companionPath = fullPath + suffix;
                    if (protectedPaths.Contains(companionPath) || !File.Exists(companionPath) || !handledPaths.Add(companionPath))
                    {
                        continue;
                    }

                    if (TryDeleteArtifactFile(companionPath, out var companionBytes, out var companionLocked))
                    {
                        deletedOrphanedCompanionsCount++;
                        reclaimedBytes += companionBytes;
                    }
                    else if (companionLocked)
                    {
                        skippedLockedCount++;
                    }
                }
            }
        }

        // Step 2: Delete leftover *.tmp files and their companion .tmp-journal / .tmp-wal / .tmp-shm files
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                if (!IsTempBackupArtifact(file.Name))
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedTempFilesCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }

            if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var suffix in SidecarSuffixes)
                {
                    var companionPath = fullPath + suffix;
                    if (protectedPaths.Contains(companionPath) || !File.Exists(companionPath) || !handledPaths.Add(companionPath))
                    {
                        continue;
                    }

                    if (TryDeleteArtifactFile(companionPath, out var companionBytes, out var companionLocked))
                    {
                        deletedTempFilesCount++;
                        reclaimedBytes += companionBytes;
                    }
                    else if (companionLocked)
                    {
                        skippedLockedCount++;
                    }
                }
            }
        }

        // Step 3: Delete orphaned *.db-journal / *.db-wal / *.db-shm files whose parent .db does not exist
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                if (!TryGetParentDbPathForSidecar(fullPath, out var parentDbPath))
                {
                    continue;
                }

                if (protectedPaths.Contains(parentDbPath) || File.Exists(parentDbPath))
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedOrphanedCompanionsCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }
        }

        return new BackupArtifactCleanupResult
        {
            DeletedZeroByteBackupsCount = deletedZeroByteCount,
            DeletedOrphanedCompanionsCount = deletedOrphanedCompanionsCount,
            DeletedTempFilesCount = deletedTempFilesCount,
            ReclaimedBytes = reclaimedBytes,
            SkippedLockedFilesCount = skippedLockedCount
        };
    }

    private void CleanupOldBackupsInternal(string targetBackupDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetBackupDirectory) || !Directory.Exists(targetBackupDirectory))
        {
            return;
        }

        // First scrub corrupted 0-byte backup files, leftover .tmp files, and orphaned companion journals
        CleanupBackupArtifactsInternal(targetBackupDirectory);

        var maxBackupsToKeep = _settingsService?.GetBackupCount() is int configuredCount && configuredCount >= 1
            ? configuredCount
            : DefaultMaxBackupsToKeep;

        int? configuredDailyRetentionDays = _settingsService?.GetBackupRetention() is int configuredRetention && configuredRetention >= 1
            ? configuredRetention
            : null;

        int weeklyRetentionWeeks = _settingsService?.GetWeeklyBackupRetentionWeeks() is int configuredWeeks && configuredWeeks > 0
            ? configuredWeeks
            : 0;

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var dirInfo = new DirectoryInfo(targetBackupDirectory);

        // Pool 1: Regular DB backups (strictly backup_*.db; NEVER safety pre_* or arbitrary user files)
        var regularDbBackups = dirInfo
            .GetFiles("backup_*.db")
            .Where(f =>
                string.Equals(f.Extension, ".db", StringComparison.OrdinalIgnoreCase) &&
                f.Length > 0 &&
                !protectedPaths.Contains(Path.GetFullPath(f.FullName)) &&
                f.Name.StartsWith("backup_", StringComparison.OrdinalIgnoreCase) &&
                !IsSafetyBackupFileName(f.Name))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PruneRegularBackupPool(
            regularDbBackups,
            maxBackupsToKeep,
            configuredDailyRetentionDays,
            weeklyRetentionWeeks,
            protectedPaths,
            deleteSidecars: true);

        // Pool 2: Regular Full ZIP backups (strictly full_backup_*.zip; NEVER safety pre_* or arbitrary user files)
        var regularZipBackups = dirInfo
            .GetFiles("full_backup_*.zip")
            .Where(f =>
                string.Equals(f.Extension, ".zip", StringComparison.OrdinalIgnoreCase) &&
                f.Length > 0 &&
                !protectedPaths.Contains(Path.GetFullPath(f.FullName)) &&
                f.Name.StartsWith("full_backup_", StringComparison.OrdinalIgnoreCase) &&
                !IsSafetyBackupFileName(f.Name))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PruneRegularBackupPool(
            regularZipBackups,
            maxBackupsToKeep,
            configuredDailyRetentionDays,
            weeklyRetentionWeeks,
            protectedPaths,
            deleteSidecars: false);
    }

    private void PruneRegularBackupPool(
        List<FileInfo> orderedNewestFirst,
        int maxBackupsToKeep,
        int? configuredDailyRetentionDays,
        int weeklyRetentionWeeks,
        HashSet<string> protectedPaths,
        bool deleteSidecars)
    {
        if (orderedNewestFirst.Count <= 1)
        {
            return; // Always protect the single newest valid backup
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var filesToKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Always keep the single newest valid regular backup regardless of age
        filesToKeep.Add(Path.GetFullPath(orderedNewestFirst[0].FullName));

        if (weeklyRetentionWeeks <= 0)
        {
            // Classic count + retention mode
            DateTime? retentionCutoffUtc = configuredDailyRetentionDays.HasValue
                ? nowUtc.AddDays(-configuredDailyRetentionDays.Value)
                : null;

            for (int i = 1; i < orderedNewestFirst.Count; i++)
            {
                var file = orderedNewestFirst[i];
                var withinCount = i < maxBackupsToKeep;
                var withinRetention = !retentionCutoffUtc.HasValue || file.CreationTimeUtc >= retentionCutoffUtc.Value;
                if (withinCount && withinRetention)
                {
                    filesToKeep.Add(Path.GetFullPath(file.FullName));
                }
            }
        }
        else
        {
            // GFS Retention Policy:
            // - Keep top maxBackupsToKeep newest backups within daily window
            // - Keep newest backup per calendar day within daily window (default 30 days)
            // - Keep newest backup per ISO calendar week beyond daily window up to weeklyRetentionWeeks (default 12 weeks)
            var dailyDays = configuredDailyRetentionDays ?? 30;
            var dailyCutoffUtc = nowUtc.AddDays(-dailyDays);
            var weeklyCutoffUtc = nowUtc.AddDays(-(weeklyRetentionWeeks * DaysPerWeek));

            var keptDays = new HashSet<DateTime>();
            var keptIsoWeeks = new HashSet<(int IsoYear, int IsoWeek)>();

            // Seed day bucket with index 0 if within daily window
            var newestTs = orderedNewestFirst[0].CreationTimeUtc;
            if (newestTs >= dailyCutoffUtc)
            {
                keptDays.Add(newestTs.Date);
            }
            else if (newestTs >= weeklyCutoffUtc)
            {
                keptIsoWeeks.Add((ISOWeek.GetYear(newestTs), ISOWeek.GetWeekOfYear(newestTs)));
            }

            for (int i = 1; i < orderedNewestFirst.Count; i++)
            {
                var file = orderedNewestFirst[i];
                var fullPath = Path.GetFullPath(file.FullName);
                var ts = file.CreationTimeUtc;

                if (ts >= dailyCutoffUtc)
                {
                    if (i < maxBackupsToKeep || keptDays.Add(ts.Date))
                    {
                        filesToKeep.Add(fullPath);
                        keptDays.Add(ts.Date);
                    }
                }
                else if (ts >= weeklyCutoffUtc)
                {
                    var weekKey = (ISOWeek.GetYear(ts), ISOWeek.GetWeekOfYear(ts));
                    if (keptIsoWeeks.Add(weekKey))
                    {
                        filesToKeep.Add(fullPath);
                    }
                }
            }
        }

        foreach (var file in orderedNewestFirst)
        {
            var fullPath = Path.GetFullPath(file.FullName);
            if (filesToKeep.Contains(fullPath))
            {
                continue;
            }

            try
            {
                file.Delete();

                if (deleteSidecars)
                {
                    foreach (var suffix in SidecarSuffixes)
                    {
                        var companionPath = fullPath + suffix;
                        if (!protectedPaths.Contains(companionPath))
                        {
                            TryDeleteFileQuietly(companionPath);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _loggingService?.LogWarning($"Failed to delete old backup file '{file.Name}': {ex.Message}");
            }
        }
    }

    private async Task<(bool Attempted, bool Succeeded, string? CopiedPath, string? ErrorMessage)> TryReplicateToSecondaryFolderAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        var secondaryFolder = _settingsService?.GetSecondaryBackupFolder()?.Trim();
        if (string.IsNullOrWhiteSpace(secondaryFolder))
        {
            return (false, false, null, null);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullSecondaryDir = Path.GetFullPath(secondaryFolder);
            var fullSourceDir = Path.GetDirectoryName(Path.GetFullPath(sourceBackupPath));
            if (string.Equals(fullSecondaryDir.TrimEnd('\\', '/'), fullSourceDir?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return (true, true, sourceBackupPath, null);
            }

            Directory.CreateDirectory(fullSecondaryDir);

            var sourceSha256 = ComputeFileSha256(sourceBackupPath, cancellationToken);
            var fileName = Path.GetFileName(sourceBackupPath);
            var destPath = Path.Combine(fullSecondaryDir, fileName);
            var tempDestPath = $"{destPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                using (var src = new FileStream(sourceBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize))
                using (var dst = new FileStream(tempDestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ZipCopyBufferSize, FileOptions.WriteThrough))
                {
                    var buffer = new byte[ZipCopyBufferSize];
                    int read;
                    while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        dst.Write(buffer, 0, read);
                    }
                    dst.Flush(flushToDisk: true);
                }

                // Verify bit-for-bit SHA-256 parity on the secondary volume BEFORE atomic move
                var copiedSha256 = ComputeFileSha256(tempDestPath, cancellationToken);
                if (!string.Equals(copiedSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("فشل التحقق من تطابق بصمة SHA-256 للنسخة الاحتياطية على المسار الخارجي.");
                }

                if (string.Equals(Path.GetExtension(sourceBackupPath), ".db", StringComparison.OrdinalIgnoreCase))
                {
                    VerifyTempSqliteBackupHeader(tempDestPath);
                    VerifyTempSqliteBackupIntegrity(tempDestPath);
                    await DeleteSidecarFilesWithRetryAsync(tempDestPath, cancellationToken);
                }

                await MoveFileWithRetryAsync(tempDestPath, destPath, cancellationToken);
            }
            finally
            {
                await TryDeleteFileWithRetryQuietlyAsync(tempDestPath);
                await TryDeleteSidecarFilesWithRetryQuietlyAsync(tempDestPath);
            }

            // Apply safe GFS cleanup inside secondary backup folder as well (best-effort)
            try
            {
                CleanupOldBackupsInternal(fullSecondaryDir);
            }
            catch (Exception cleanupEx)
            {
                _loggingService?.LogWarning($"Secondary backup cleanup skipped: {cleanupEx.Message}");
            }

            _loggingService?.LogInformation($"Replicated verified backup '{fileName}' to secondary folder '{fullSecondaryDir}'.");
            return (true, true, destPath, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = $"تعذر نسخ النسخة الاحتياطية إلى المسار الخارجي ({secondaryFolder}): {ex.Message}";
            _loggingService?.LogWarning(message);
            return (true, false, null, message);
        }
    }

    private static bool IsSafetyBackupFileName(string fileName)
    {
        return fileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_migration_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_maintenance_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_import_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTempBackupArtifact(string fileName)
    {
        return fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-journal", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-wal", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-shm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetParentDbPathForSidecar(string fullPath, out string parentDbPath)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            var dbSidecarSuffix = ".db" + suffix;
            if (fullPath.EndsWith(dbSidecarSuffix, StringComparison.OrdinalIgnoreCase))
            {
                parentDbPath = fullPath[..^suffix.Length];
                return true;
            }
        }

        parentDbPath = string.Empty;
        return false;
    }

    private static HashSet<string> BuildProtectedActiveDatabasePaths(string? activeDatabasePath)
    {
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(activeDatabasePath))
        {
            return protectedPaths;
        }

        try
        {
            var fullActiveDbPath = Path.GetFullPath(activeDatabasePath);
            protectedPaths.Add(fullActiveDbPath);
            foreach (var suffix in SidecarSuffixes)
            {
                protectedPaths.Add(fullActiveDbPath + suffix);
            }
        }
        catch
        {
            // Ignore invalid path
        }

        return protectedPaths;
    }

    private static bool TryDeleteArtifactFile(string filePath, out long bytesFreed, out bool wasLocked)
    {
        bytesFreed = 0;
        wasLocked = false;

        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            long length = 0;
            try
            {
                length = new FileInfo(filePath).Length;
            }
            catch
            {
                // Keep 0 if size cannot be read
            }

            File.Delete(filePath);
            bytesFreed = length;
            return true;
        }
        catch (IOException)
        {
            wasLocked = true;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            wasLocked = true;
            return false;
        }
        catch
        {
            return false;
        }
    }

}
