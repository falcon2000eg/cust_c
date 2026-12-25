using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

    private readonly ISettingsService? _settingsService;
    private readonly ILoggingService? _loggingService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly string? _explicitDatabasePath;
    private readonly string _backupDirectory;

    [ActivatorUtilitiesConstructor]
    public BackupService(
        ICurrentUserSession currentUserSession,
        ISettingsService? settingsService = null,
        ILoggingService? loggingService = null)
    {
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _settingsService = settingsService;
        _loggingService = loggingService;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory();
    }

    public BackupService(
        string databasePath,
        string backupDirectory,
        ILoggingService? loggingService = null,
        ICurrentUserSession? currentUserSession = null)
    {
        _explicitDatabasePath = databasePath;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory(backupDirectory);
        _loggingService = loggingService;
        _currentUserSession = currentUserSession;
    }

    public string GetBackupDirectory() => _backupDirectory;

    public Task CreateBackupAsync()
    {
        _currentUserSession?.EnsureAdmin();
        return CreateRegularBackupInternalAsync();
    }

    public Task CreateAutomaticBackupAsync()
    {
        // System startup/exit lifecycle backup; runs before login or on app exit and must not be blocked by RBAC.
        return CreateRegularBackupInternalAsync();
    }

    private Task CreateRegularBackupInternalAsync()
    {
        return Task.Run(() =>
        {
            var dbPath = ResolveDatabasePath();
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            {
                return; // No database to backup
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

    private void CleanupOldBackupsInternal()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return;
        }

        var maxBackupsToKeep = _settingsService?.GetBackupCount() is int configuredCount && configuredCount >= 1
            ? configuredCount
            : DefaultMaxBackupsToKeep;

        // Strictly target regular backup_*.db files; NEVER delete pre_restore_*.db or pre_migration_*.db safety backups.
        var backupFiles = new DirectoryInfo(_backupDirectory)
            .GetFiles("backup_*.db")
            .Where(f =>
                f.Name.StartsWith("backup_", StringComparison.OrdinalIgnoreCase) &&
                !f.Name.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase) &&
                !f.Name.StartsWith("pre_migration_", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => f.CreationTimeUtc)
            .Skip(maxBackupsToKeep);

        foreach (var file in backupFiles)
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex)
            {
                // Log the error but don't throw to avoid breaking the cleanup process
                System.Diagnostics.Debug.WriteLine($"Error deleting old backup file {file.Name}: {ex.Message}");
            }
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
        var sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourceDatabasePath,
            Mode = sourceOpenMode,
            Pooling = false
        }.ToString();

        var destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = destinationBackupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        try
        {
            using var sourceConnection = new SqliteConnection(sourceConnectionString);
            using var destinationConnection = new SqliteConnection(destinationConnectionString);

            sourceConnection.Open();
            destinationConnection.Open();
            sourceConnection.BackupDatabase(destinationConnection);
        }
        catch
        {
            SqliteConnection.ClearAllPools();
            TryDeleteFileQuietly(destinationBackupPath);
            TryDeleteSidecarFilesQuietly(destinationBackupPath);
            throw;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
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
