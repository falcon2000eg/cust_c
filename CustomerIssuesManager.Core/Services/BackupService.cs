using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class BackupService : IBackupService
{
    private const int DefaultMaxBackupsToKeep = 10;
    private const int MinimumSqliteFileSizeBytes = 100;
    private const int MaxFileOperationRetries = 6;
    private static readonly byte[] SqliteHeaderMagic = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly string[] RequiredCoreTables = { "Cases", "Employees", "IssueCategories" };
    private static readonly string[] SidecarSuffixes = { "-journal", "-wal", "-shm" };

    private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ISettingsService? _settingsService;
    private readonly ILoggingService? _loggingService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly string? _explicitDatabasePath;
    private readonly string _backupDirectory;

    [ActivatorUtilitiesConstructor]
    public BackupService(
        ICurrentUserSession currentUserSession,
        ISettingsService? settingsService = null,
        ILoggingService? loggingService = null,
        IDbContextFactory<AppDbContext>? contextFactory = null)
    {
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _settingsService = settingsService;
        _loggingService = loggingService;
        _contextFactory = contextFactory;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory();
    }

    public BackupService(
        string databasePath,
        string backupDirectory,
        ILoggingService? loggingService = null,
        ICurrentUserSession? currentUserSession = null,
        ISettingsService? settingsService = null,
        IDbContextFactory<AppDbContext>? contextFactory = null)
    {
        _explicitDatabasePath = databasePath;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory(backupDirectory);
        _loggingService = loggingService;
        _currentUserSession = currentUserSession;
        _settingsService = settingsService;
        _contextFactory = contextFactory;
    }

    public string GetBackupDirectory() => _backupDirectory;

    public async Task CreateBackupAsync()
    {
        _currentUserSession?.EnsureAdmin();
        var createdBackupPath = await CreateRegularBackupInternalAsync();
        if (!string.IsNullOrWhiteSpace(createdBackupPath))
        {
            await TryWriteBackupAuditAsync(ResolveDatabasePath(), createdBackupPath, mode: "يدوي");
        }
    }

    public async Task CreateAutomaticBackupAsync()
    {
        // System startup/exit lifecycle backup; runs before login or on app exit and must not be blocked by RBAC.
        _ = await CreateRegularBackupInternalAsync();
    }

    private Task<string?> CreateRegularBackupInternalAsync()
    {
        return Task.Run<string?>(() =>
        {
            var dbPath = ResolveDatabasePath();
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            {
                return null; // No database to backup
            }

            Directory.CreateDirectory(_backupDirectory);

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}.db");
            var counter = 1;
            while (File.Exists(backupPath))
            {
                backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}_{counter}.db");
                counter++;
            }

            CreateSqliteBackupFile(dbPath, backupPath, SqliteOpenMode.ReadWrite);
            return backupPath;
        });
    }

    public Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null)
    {
        return Task.Run(() =>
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

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
            var backupFileName = $"pre_migration_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            CreateSqliteBackupFile(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite);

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

        return Task.Run(() =>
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

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
            var backupFileName = $"pre_maintenance_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            CreateSqliteBackupFile(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length < MinimumSqliteFileSizeBytes)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل الصيانة.");
            }

            return backupPath;
        }, cancellationToken);
    }

    public IReadOnlyList<BackupFileInfo> GetAvailableBackups()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return Array.Empty<BackupFileInfo>();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var results = new List<BackupFileInfo>();

        try
        {
            foreach (var file in new DirectoryInfo(_backupDirectory).EnumerateFiles())
            {
                try
                {
                    if (!string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (file.Length <= 0)
                    {
                        continue;
                    }

                    results.Add(new BackupFileInfo
                    {
                        FileName = file.Name,
                        FullPath = fullPath,
                        SizeBytes = file.Length,
                        CreatedAtUtc = file.CreationTimeUtc,
                        LastWriteTimeUtc = file.LastWriteTimeUtc,
                        IsSafetyBackup = IsSafetyBackupFileName(file.Name)
                    });
                }
                catch
                {
                    // Skip files that vanish or cannot be inspected concurrently
                }
            }
        }
        catch
        {
            return Array.Empty<BackupFileInfo>();
        }

        return results
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<BackupValidationResult> ValidateBackupFileAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ValidateBackupFileInternal(backupFilePath, cancellationToken), cancellationToken);
    }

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
        var targetDbPath = ResolveDatabasePath();
        DatabasePathResolver.EnsureDatabaseDirectoryExists(targetDbPath);

        string? safetyBackupPath = null;
        if (File.Exists(targetDbPath) && new FileInfo(targetDbPath).Length > 0)
        {
            try
            {
                safetyBackupPath = await Task.Run(() => CreatePreRestoreSafetyBackup(targetDbPath), cancellationToken);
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

        var targetDirectory = Path.GetDirectoryName(targetDbPath) ?? AppContext.BaseDirectory;
        var stagedDbPath = Path.Combine(targetDirectory, $".restore_staging_{Guid.NewGuid():N}.db");
        var targetReplaced = false;

        try
        {
            // Stage a clean standalone SQLite copy from the selected backup (strictly ReadOnly) before touching live connections
            await Task.Run(() =>
            {
                CreateSqliteBackupFile(fullBackupPath, stagedDbPath, SqliteOpenMode.ReadOnly);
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

            await Task.Run(() =>
            {
                DeleteSidecarFilesWithRetry(targetDbPath);
                MoveFileWithRetry(stagedDbPath, targetDbPath);
                targetReplaced = true;
                DeleteSidecarFilesWithRetry(targetDbPath);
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
            await TryWriteRestoreAuditIntoRestoredDbAsync(
                targetDbPath,
                fullBackupPath,
                safetyBackupPath,
                migrationResult,
                cancellationToken);
            SqliteConnection.ClearAllPools();
            _loggingService?.LogInformation($"Database restored successfully from '{fullBackupPath}' to '{targetDbPath}'.");

            return new BackupRestoreResult
            {
                RestoredFromPath = fullBackupPath,
                TargetDatabasePath = targetDbPath,
                SafetyBackupPath = safetyBackupPath,
                MigrationResult = migrationResult
            };
        }
        catch (Exception ex)
        {
            _loggingService?.LogError($"Database restore failed from '{fullBackupPath}'.", ex);

            if (targetReplaced && !string.IsNullOrWhiteSpace(safetyBackupPath) && File.Exists(safetyBackupPath))
            {
                TryRollbackFromSafetyBackup(safetyBackupPath, targetDbPath);
            }

            if (ex is InvalidOperationException)
            {
                throw;
            }

            var safetyHint = !string.IsNullOrWhiteSpace(safetyBackupPath)
                ? $"\nتم الاحتفاظ بنسخة أمان من قاعدة البيانات السابقة في:\n{safetyBackupPath}"
                : string.Empty;

            throw new InvalidOperationException(
                $"فشل استعادة النسخة الاحتياطية: {ex.Message}{safetyHint}",
                ex);
        }
        finally
        {
            TryDeleteFileQuietly(stagedDbPath);
            TryDeleteSidecarFilesQuietly(stagedDbPath);
            SqliteConnection.ClearAllPools();
        }
    }

    public void CleanupOldBackups()
    {
        _currentUserSession?.EnsureAdmin();
        CleanupOldBackupsInternal();
    }

    public void CleanupOldBackupsOnStartup()
    {
        // System startup maintenance; runs before login and must not be blocked by RBAC.
        CleanupOldBackupsInternal();
    }

    public Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();
        return Task.Run(() => CleanupBackupArtifactsInternal(cancellationToken), cancellationToken);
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

            // Pass 1: Identify 0-byte .db files and leftover .tmp / .tmp-* files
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

                    if (string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase) && file.Length == 0)
                    {
                        zeroByteDbPaths.Add(fullPath);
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
            // (parent .db missing OR parent .db is a corrupted 0-byte file)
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

    private BackupArtifactCleanupResult CleanupBackupArtifactsInternal(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_backupDirectory))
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
            files = new DirectoryInfo(_backupDirectory).GetFiles();
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Failed to enumerate backup directory '{_backupDirectory}' for artifact cleanup: {ex.Message}");
            return new BackupArtifactCleanupResult();
        }

        // Step 1: Delete corrupted 0-byte .db files and their companion sidecars
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            long fileLength;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                if (!string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase))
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

            // Also delete companions of this 0-byte .db file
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

    private void CleanupOldBackupsInternal()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return;
        }

        // First scrub corrupted 0-byte .db files, leftover .tmp files, and orphaned companion journals
        CleanupBackupArtifactsInternal();

        var maxBackupsToKeep = _settingsService?.GetBackupCount() is int configuredCount && configuredCount >= 1
            ? configuredCount
            : DefaultMaxBackupsToKeep;

        DateTime? retentionCutoffUtc = _settingsService?.GetBackupRetention() is int configuredRetentionDays && configuredRetentionDays >= 1
            ? DateTime.UtcNow.AddDays(-configuredRetentionDays)
            : null;

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());

        // Strictly target valid regular backup_*.db files; NEVER delete pre_restore_*.db, pre_migration_*.db, or pre_maintenance_*.db safety backups.
        var regularBackups = new DirectoryInfo(_backupDirectory)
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

        // Always keep at least the single newest valid regular backup when maxBackupsToKeep >= 1,
        // even if every regular backup is older than BackupRetention days.
        var filesToDelete = regularBackups
            .Select((file, index) => new { File = file, Index = index })
            .Where(x =>
                x.Index >= 1 &&
                (x.Index >= maxBackupsToKeep ||
                 (retentionCutoffUtc.HasValue && x.File.CreationTimeUtc < retentionCutoffUtc.Value)))
            .Select(x => x.File);

        foreach (var file in filesToDelete)
        {
            try
            {
                var fullPath = Path.GetFullPath(file.FullName);
                file.Delete();

                // Always remove any companion journal/wal/shm files belonging to the deleted backup
                foreach (var suffix in SidecarSuffixes)
                {
                    var companionPath = fullPath + suffix;
                    if (!protectedPaths.Contains(companionPath))
                    {
                        TryDeleteFileQuietly(companionPath);
                    }
                }
            }
            catch (Exception ex)
            {
                // Log the error but don't throw to avoid breaking the cleanup process
                System.Diagnostics.Debug.WriteLine($"Error deleting old backup file {file.Name}: {ex.Message}");
            }
        }
    }

    private static bool IsSafetyBackupFileName(string fileName)
    {
        return fileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_migration_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_maintenance_", StringComparison.OrdinalIgnoreCase);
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

        var targetDbPath = ResolveDatabasePath();
        if (string.Equals(fullBackupPath, targetDbPath, StringComparison.OrdinalIgnoreCase))
        {
            return BackupValidationResult.Invalid(
                "لا يمكن استعادة ملف قاعدة البيانات النشط حالياً على نفسه. يرجى اختيار ملف نسخة احتياطية آخر.");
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
                        "الملف المختار ليس قاعدة بيانات SQLite صالحة (ترويسة الملف غير صحيحة). يرجى اختيار ملف .db سليم.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupValidationResult.Invalid(
                $"تعذر قراءة ملف النسخة الاحتياطية المختار. تأكد أن الملف غير مفتوح في برنامج آخر.\nالتفاصيل: {ex.Message}");
        }

        var readOnlyConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullBackupPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            using var connection = new SqliteConnection(readOnlyConnectionString);
            connection.Open();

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

            return BackupValidationResult.Valid();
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
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private string CreatePreRestoreSafetyBackup(string currentDatabasePath)
    {
        Directory.CreateDirectory(_backupDirectory);

        var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
        var safetyBackupPath = Path.Combine(_backupDirectory, $"pre_restore_{timestamp}_{uniqueSuffix}.db");

        CreateSqliteBackupFile(currentDatabasePath, safetyBackupPath, SqliteOpenMode.ReadWrite);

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

    private string ResolveDatabasePath()
    {
        return DatabasePathResolver.ResolveDatabasePath(
            _explicitDatabasePath ?? _settingsService?.GetDatabasePath());
    }

    private static void CreateSqliteBackupFile(
        string sourceDatabasePath,
        string destinationBackupPath,
        SqliteOpenMode sourceOpenMode)
    {
        var destinationDirectory = Path.GetDirectoryName(destinationBackupPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        // Write to a temporary file inside the target directory first so failed/interrupted backups
        // can NEVER leave 0-byte .db files or stray journals behind.
        var tempBackupPath = $"{destinationBackupPath}.{Guid.NewGuid():N}.tmp";

        var sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourceDatabasePath,
            Mode = sourceOpenMode,
            Pooling = false
        }.ToString();

        var destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = tempBackupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        try
        {
            using (var sourceConnection = new SqliteConnection(sourceConnectionString))
            using (var destinationConnection = new SqliteConnection(destinationConnectionString))
            {
                sourceConnection.Open();
                destinationConnection.Open();
                sourceConnection.BackupDatabase(destinationConnection);

                SqliteConnection.ClearPool(destinationConnection);
                SqliteConnection.ClearPool(sourceConnection);
            }

            // Ensure native SQLite handles are fully released on Windows before verifying and moving
            SqliteConnection.ClearAllPools();

            VerifyTempSqliteBackupHeader(tempBackupPath);

            // Delete any companion files generated next to the temp file (or existing destination)
            DeleteSidecarFilesWithRetry(tempBackupPath);
            DeleteSidecarFilesWithRetry(destinationBackupPath);

            // Atomic move into the final backup path
            MoveFileWithRetry(tempBackupPath, destinationBackupPath);
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFileWithRetryQuietly(tempBackupPath);
            TryDeleteSidecarFilesWithRetryQuietly(tempBackupPath);
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static void TryDeleteSidecarFilesWithRetryQuietly(string databasePath)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            TryDeleteFileWithRetryQuietly(databasePath + suffix);
        }
    }

    private static void VerifyTempSqliteBackupHeader(string tempBackupPath)
    {
        if (!File.Exists(tempBackupPath))
        {
            throw new IOException("تعذر العثور على ملف النسخة الاحتياطية المؤقت بعد انتهاء النسخ.");
        }

        var fileInfo = new FileInfo(tempBackupPath);
        if (fileInfo.Length < SqliteHeaderMagic.Length)
        {
            throw new IOException("ملف النسخة الاحتياطية المؤقت فارغ أو غير مكتمل.");
        }

        var headerBuffer = new byte[SqliteHeaderMagic.Length];
        using (var stream = new FileStream(tempBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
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
                throw new IOException("ملف النسخة الاحتياطية المؤقت لا يحتوي على ترويسة SQLite صالحة.");
            }
        }
    }

    private static void TryDeleteFileWithRetryQuietly(string filePath)
    {
        try
        {
            DeleteFileWithRetry(filePath);
        }
        catch
        {
            TryDeleteFileQuietly(filePath);
        }
    }

    private static void DeleteSidecarFilesWithRetry(string databasePath)
    {
        DeleteFileWithRetry(databasePath + "-wal");
        DeleteFileWithRetry(databasePath + "-shm");
        DeleteFileWithRetry(databasePath + "-journal");
    }

    private static void DeleteFileWithRetry(string filePath)
    {
        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            try
            {
                File.Delete(filePath);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                ReleasePendingSqliteHandles(attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                ReleasePendingSqliteHandles(attempt);
            }
        }
    }

    private static void MoveFileWithRetry(string sourcePath, string destinationPath)
    {
        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                ReleasePendingSqliteHandles(attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                ReleasePendingSqliteHandles(attempt);
            }
        }
    }

    private void TryRollbackFromSafetyBackup(string safetyBackupPath, string targetDbPath)
    {
        try
        {
            SqliteConnection.ClearAllPools();
            DeleteSidecarFilesWithRetry(targetDbPath);

            for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
            {
                try
                {
                    File.Copy(safetyBackupPath, targetDbPath, overwrite: true);
                    _loggingService?.LogInformation($"Rolled back database from safety backup '{safetyBackupPath}'.");
                    return;
                }
                catch (IOException) when (attempt < MaxFileOperationRetries)
                {
                    ReleasePendingSqliteHandles(attempt);
                }
                catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
                {
                    ReleasePendingSqliteHandles(attempt);
                }
            }
        }
        catch (Exception rollbackEx)
        {
            _loggingService?.LogError("Failed to roll back database from safety backup.", rollbackEx);
        }
    }

    private static void ReleasePendingSqliteHandles(int attempt)
    {
        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SqliteConnection.ClearAllPools();
        Thread.Sleep(attempt * 100);
    }

    private static void TryDeleteSidecarFilesQuietly(string databasePath)
    {
        TryDeleteFileQuietly(databasePath + "-wal");
        TryDeleteFileQuietly(databasePath + "-shm");
        TryDeleteFileQuietly(databasePath + "-journal");
    }

    private async Task TryWriteBackupAuditAsync(string databasePath, string backupFilePath, string mode)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            {
                return;
            }

            long sizeBytes = File.Exists(backupFilePath) ? new FileInfo(backupFilePath).Length : 0;
            var backupFileName = Path.GetFileName(backupFilePath);

            await using var context = CreateAuditContext(databasePath);
            var actor = await ResolveAuditActorAsync(context);
            if (actor == null)
            {
                return;
            }

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "نسخ احتياطي",
                ActionDescription = $"تم إنشاء نسخة احتياطية ({mode}): {backupFileName}",
                PerformedById = actor.Id,
                PerformedBy = null!,
                PerformedByName = actor.Name,
                Timestamp = DateTime.Now,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(new
                {
                    BackupFileName = backupFileName,
                    FileSizeBytes = sizeBytes,
                    Mode = mode
                }, ReadableAuditJsonOptions)
            });

            await context.SaveChangesAsync();
            await context.Database.CloseConnectionAsync();
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Failed to write backup audit entry: {ex.Message}");
        }
    }

    private async Task TryWriteRestoreAuditIntoRestoredDbAsync(
        string restoredDbPath,
        string sourceBackupPath,
        string? safetyBackupPath,
        DatabaseMigrationResult migrationResult,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(restoredDbPath) || !File.Exists(restoredDbPath))
            {
                return;
            }

            await using var context = CreateAuditContext(restoredDbPath);
            var actor = await ResolveAuditActorAsync(context, cancellationToken);
            if (actor == null)
            {
                _loggingService?.LogWarning("Skipped restore audit entry because no employee record exists in the restored database.");
                return;
            }

            var sourceFileName = Path.GetFileName(sourceBackupPath);
            var safetyFileName = !string.IsNullOrWhiteSpace(safetyBackupPath)
                ? Path.GetFileName(safetyBackupPath)
                : null;

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "استعادة نسخة احتياطية",
                ActionDescription = $"تمت استعادة قاعدة البيانات من النسخة الاحتياطية '{sourceFileName}'",
                PerformedById = actor.Id,
                PerformedBy = null!,
                PerformedByName = actor.Name,
                Timestamp = DateTime.Now,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(new
                {
                    RestoredFromFileName = sourceFileName,
                    SafetyBackupFileName = safetyFileName,
                    MigrationsApplied = migrationResult?.AppliedMigrations?.Count ?? 0
                }, ReadableAuditJsonOptions)
            });

            await context.SaveChangesAsync(cancellationToken);
            await context.Database.CloseConnectionAsync();
        }
        catch (Exception ex)
        {
            // Non-fatal: a legacy restored DB schema edge case must never fail an already-completed valid restore
            _loggingService?.LogError("Failed to write post-restore audit entry into restored database.", ex);
        }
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
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp/sidecar files
        }
    }
}
