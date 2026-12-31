using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class DatabaseMaintenanceService : IDatabaseMaintenanceService
{
    private const int MaintenanceCommandTimeoutSeconds = 300;
    private const int BusyTimeoutMilliseconds = 15000;
    private const double VacuumOnlySpaceMultiplier = 1.2;
    private const double BackupOnlySpaceMultiplier = 1.1;
    private const double BackupAndVacuumSameDriveSpaceMultiplier = 2.2;

    private static readonly JsonSerializerOptions CompactAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ISettingsService? _settingsService;
    private readonly IBackupService _backupService;
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;
    private readonly string? _explicitDatabasePath;
    private readonly Func<string, long> _availableFreeSpaceProvider;

    [ActivatorUtilitiesConstructor]
    public DatabaseMaintenanceService(
        ICurrentUserSession currentUserSession,
        ISettingsService settingsService,
        IBackupService backupService,
        IDbContextFactory<AppDbContext> contextFactory,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _availableFreeSpaceProvider = GetDriveAvailableFreeSpaceBytes;
    }

    public DatabaseMaintenanceService(
        string databasePath,
        IBackupService backupService,
        ILoggingService? loggingService = null,
        ICurrentUserSession? currentUserSession = null,
        Func<string, long>? availableFreeSpaceProvider = null,
        TimeProvider? timeProvider = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("مسار قاعدة البيانات غير صالح.", nameof(databasePath));
        }

        _explicitDatabasePath = DatabasePathResolver.ResolveDatabasePath(databasePath);
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _loggingService = loggingService;
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _availableFreeSpaceProvider = availableFreeSpaceProvider ?? GetDriveAvailableFreeSpaceBytes;
    }

    public Task<DatabaseMaintenanceStats> GetMaintenanceStatsAsync(
        int bloatThresholdBytes = DatabaseMaintenanceOptions.DefaultBloatThresholdBytes,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var effectiveThreshold = bloatThresholdBytes > 0
            ? bloatThresholdBytes
            : DatabaseMaintenanceOptions.DefaultBloatThresholdBytes;

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dbPath = ResolveDatabasePath();
            var (dbSize, walSize, shmSize) = MeasureDatabaseFileSizes(dbPath);
            var (bloatedCount, bloatedBytes) = QueryBloatedAuditLogStats(dbPath, effectiveThreshold, cancellationToken);

            var backupDir = _backupService.GetBackupDirectory();
            var artifactsSummary = BackupService.InspectBackupArtifacts(backupDir, dbPath);
            var validBackupsCount = _backupService.GetAvailableBackups().Count;
            var freeSpaceBytes = SafeGetAvailableFreeSpaceBytes(dbPath);

            return new DatabaseMaintenanceStats
            {
                DatabasePath = dbPath,
                DatabaseFileSizeBytes = dbSize,
                WalFileSizeBytes = walSize,
                ShmFileSizeBytes = shmSize,
                BloatedAuditLogCount = bloatedCount,
                BloatedAuditPayloadBytes = bloatedBytes,
                CorruptedOrOrphanedBackupArtifactsCount = artifactsSummary.TotalArtifactsCount,
                CorruptedOrOrphanedBackupArtifactsSizeBytes = artifactsSummary.TotalArtifactsSizeBytes,
                ValidBackupsCount = validBackupsCount,
                AvailableDiskSpaceBytes = freeSpaceBytes,
                BloatThresholdBytes = effectiveThreshold
            };
        }, cancellationToken);
    }

    public async Task<DatabaseMaintenanceResult> RunMaintenanceAsync(
        DatabaseMaintenanceOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var effectiveOptions = options ?? new DatabaseMaintenanceOptions();
        var effectiveThreshold = effectiveOptions.BloatThresholdBytes > 0
            ? effectiveOptions.BloatThresholdBytes
            : DatabaseMaintenanceOptions.DefaultBloatThresholdBytes;

        var stopwatch = Stopwatch.StartNew();
        var dbPath = ResolveDatabasePath();

        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ ولا يمكن تنفيذ الصيانة.", dbPath);
        }

        var (dbBefore, walBefore, shmBefore) = MeasureDatabaseFileSizes(dbPath);
        var sizeBeforeBytes = dbBefore + walBefore + shmBefore;

        // 1. Upfront disk-space safety check before creating backups or running VACUUM
        ValidateSufficientDiskSpace(dbPath, _backupService.GetBackupDirectory(), sizeBeforeBytes, effectiveOptions);

        // 2. Create verified atomic pre-maintenance backup before modifying the database
        string? preMaintenanceBackupPath = null;
        if (effectiveOptions.CreatePreMaintenanceBackup)
        {
            try
            {
                preMaintenanceBackupPath = await _backupService.CreatePreMaintenanceBackupAsync(
                    dbPath,
                    cancellationToken: cancellationToken);
                _loggingService?.LogInformation($"Pre-maintenance backup created at: {preMaintenanceBackupPath}");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _loggingService?.LogError("Pre-maintenance backup failed; aborting database maintenance.", ex);
                throw new InvalidOperationException(
                    $"فشل إنشاء النسخة الاحتياطية قبل الصيانة. تم إلغاء العملية لحماية بياناتك بدون تعديل قاعدة البيانات.\nالتفاصيل: {ex.Message}",
                    ex);
            }
        }

        // 3. Execute SQL-only bloated AuditLog sanitization & SQLite VACUUM off the UI thread
        var (sanitizedRowsCount, vacuumExecuted, sizeAfterBytes, reclaimedBytes) = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            int sanitizedCount = 0;
            bool didVacuum = false;

            if (effectiveOptions.SanitizeBloatedAuditLogs)
            {
                sanitizedCount = SanitizeBloatedAuditLogsSqlOnly(dbPath, effectiveThreshold, cancellationToken);
            }

            if (effectiveOptions.CompactDatabase)
            {
                CompactDatabaseWithVacuum(dbPath, cancellationToken);
                didVacuum = true;
            }
            else
            {
                SqliteConnection.ClearAllPools();
            }

            // Measure final database size immediately after VACUUM + WAL checkpoint + pool clear
            var (dbAfter, walAfter, shmAfter) = MeasureDatabaseFileSizes(dbPath);
            var totalAfter = dbAfter + walAfter + shmAfter;
            var reclaimed = Math.Max(0L, sizeBeforeBytes - totalAfter);

            // Log a single compact flat JSON AuditLog entry recording the maintenance outcome
            // Never fail an already-completed compaction if audit log writing hits a transient error
            try
            {
                WriteMaintenanceAuditLog(
                    dbPath,
                    sizeBeforeBytes,
                    totalAfter,
                    reclaimed,
                    sanitizedCount,
                    didVacuum,
                    preMaintenanceBackupPath);
            }
            catch (Exception auditEx)
            {
                _loggingService?.LogWarning(
                    $"Database maintenance succeeded, but writing the maintenance audit log failed: {auditEx.Message}");
            }

            return (sanitizedCount, didVacuum, totalAfter, reclaimed);
        }, cancellationToken);

        stopwatch.Stop();

        _loggingService?.LogInformation(
            $"Database maintenance completed in {stopwatch.Elapsed.TotalSeconds:F1}s: " +
            $"before={sizeBeforeBytes}B, after={sizeAfterBytes}B, reclaimed={reclaimedBytes}B, " +
            $"sanitizedAuditRows={sanitizedRowsCount}, vacuum={vacuumExecuted}.");

        return new DatabaseMaintenanceResult
        {
            SizeBeforeBytes = sizeBeforeBytes,
            SizeAfterBytes = sizeAfterBytes,
            ReclaimedBytes = reclaimedBytes,
            SanitizedAuditRowsCount = sanitizedRowsCount,
            VacuumExecuted = vacuumExecuted,
            PreMaintenanceBackupPath = preMaintenanceBackupPath,
            Duration = stopwatch.Elapsed
        };
    }

    public async Task<SqliteWalCheckpointResult> RunWalCheckpointAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ.", dbPath);
        }

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopwatch = Stopwatch.StartNew();

            var (dbBefore, walBefore, shmBefore) = MeasureDatabaseFileSizes(dbPath);
            var totalBefore = dbBefore + walBefore + shmBefore;

            SqliteConnection.ClearAllPools();

            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = MaintenanceCommandTimeoutSeconds
            }.ToString();

            int busyFrames = 0;
            int logFrames = 0;
            int checkpointedFrames = 0;

            try
            {
                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");

                using var cmd = connection.CreateCommand();
                cmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    busyFrames = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                    logFrames = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                    checkpointedFrames = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                }

                SqliteConnection.ClearPool(connection);
            }
            catch (SqliteException ex) when (IsSqliteBusyOrLocked(ex))
            {
                throw new InvalidOperationException(
                    "تعذر دمج سجل WAL حالياً لأن قاعدة البيانات مشغولة بعملية أخرى. يرجى الانتظار لحظة ثم إعادة المحاولة.",
                    ex);
            }
            finally
            {
                SqliteConnection.ClearAllPools();
            }

            var (dbAfter, walAfter, shmAfter) = MeasureDatabaseFileSizes(dbPath);
            var totalAfter = dbAfter + walAfter + shmAfter;
            stopwatch.Stop();

            try
            {
                WriteCustomMaintenanceAuditLog(
                    dbPath,
                    actionType: "DatabaseWalCheckpoint",
                    description: $"تنفيذ دمج سجل WAL (Checkpoint) — إطارات مدمجة: {checkpointedFrames} من {logFrames}، حجم WAL قبل: {FileManagerService.FormatFileSizeBytes(walBefore)} وبعد: {FileManagerService.FormatFileSizeBytes(walAfter)}",
                    payload: new
                    {
                        busyFrames,
                        logFrames,
                        checkpointedFrames,
                        sizeBeforeBytes = totalBefore,
                        sizeAfterBytes = totalAfter,
                        walSizeBeforeBytes = walBefore,
                        walSizeAfterBytes = walAfter
                    });
            }
            catch (Exception auditEx)
            {
                _loggingService?.LogWarning($"WAL checkpoint succeeded, but writing audit log failed: {auditEx.Message}");
            }

            _loggingService?.LogInformation(
                $"SQLite WAL Checkpoint completed in {stopwatch.Elapsed.TotalMilliseconds:F0}ms: busy={busyFrames}, log={logFrames}, checkpointed={checkpointedFrames}, walBefore={walBefore}B, walAfter={walAfter}B.");

            return new SqliteWalCheckpointResult
            {
                BusyFrames = busyFrames,
                LogFrames = logFrames,
                CheckpointedFrames = checkpointedFrames,
                SizeBeforeBytes = totalBefore,
                SizeAfterBytes = totalAfter,
                WalSizeBeforeBytes = walBefore,
                WalSizeAfterBytes = walAfter,
                Duration = stopwatch.Elapsed
            };
        }, cancellationToken);
    }

    public async Task<SqliteVacuumResult> RunVacuumAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ.", dbPath);
        }

        var (dbBefore, walBefore, shmBefore) = MeasureDatabaseFileSizes(dbPath);
        var totalBefore = dbBefore + walBefore + shmBefore;

        ValidateSufficientDiskSpace(
            dbPath,
            _backupService.GetBackupDirectory(),
            totalBefore,
            new DatabaseMaintenanceOptions
            {
                SanitizeBloatedAuditLogs = false,
                CompactDatabase = true,
                CreatePreMaintenanceBackup = false
            });

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopwatch = Stopwatch.StartNew();

            try
            {
                CompactDatabaseWithVacuum(dbPath, cancellationToken);
            }
            catch (SqliteException ex) when (IsSqliteBusyOrLocked(ex))
            {
                throw new InvalidOperationException(
                    "تعذر تنفيذ ضغط قاعدة البيانات (VACUUM) لأن قاعدة البيانات مشغولة حالياً بعملية أخرى. يرجى إغلاق النوافذ المفتوحة والانتظار لحظة ثم إعادة المحاولة.",
                    ex);
            }

            var (dbAfter, walAfter, shmAfter) = MeasureDatabaseFileSizes(dbPath);
            var totalAfter = dbAfter + walAfter + shmAfter;
            var reclaimed = Math.Max(0L, totalBefore - totalAfter);
            stopwatch.Stop();

            try
            {
                WriteCustomMaintenanceAuditLog(
                    dbPath,
                    actionType: "DatabaseVacuum",
                    description: $"تنفيذ ضغط قاعدة البيانات (VACUUM) — قبل: {FileManagerService.FormatFileSizeBytes(totalBefore)}، بعد: {FileManagerService.FormatFileSizeBytes(totalAfter)}، المساحة الموفّرة: {FileManagerService.FormatFileSizeBytes(reclaimed)}",
                    payload: new
                    {
                        sizeBeforeBytes = totalBefore,
                        sizeAfterBytes = totalAfter,
                        reclaimedBytes = reclaimed
                    });
            }
            catch (Exception auditEx)
            {
                _loggingService?.LogWarning($"SQLite VACUUM succeeded, but writing audit log failed: {auditEx.Message}");
            }

            _loggingService?.LogInformation(
                $"SQLite VACUUM completed in {stopwatch.Elapsed.TotalSeconds:F2}s: before={totalBefore}B, after={totalAfter}B, reclaimed={reclaimed}B.");

            return new SqliteVacuumResult
            {
                SizeBeforeBytes = totalBefore,
                SizeAfterBytes = totalAfter,
                ReclaimedBytes = reclaimed,
                Duration = stopwatch.Elapsed
            };
        }, cancellationToken);
    }

    public async Task<SqliteOptimizeResult> RunOptimizeAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ.", dbPath);
        }

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var stopwatch = Stopwatch.StartNew();

            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
                DefaultTimeout = MaintenanceCommandTimeoutSeconds
            }.ToString();

            try
            {
                using var connection = new SqliteConnection(connectionString);
                connection.Open();
                ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");
                ExecuteNonQuery(connection, "PRAGMA optimize;");
                SqliteConnection.ClearPool(connection);
            }
            catch (SqliteException ex) when (IsSqliteBusyOrLocked(ex))
            {
                throw new InvalidOperationException(
                    "تعذر تنفيذ تحسين قاعدة البيانات (PRAGMA optimize) لأن القاعدة مشغولة حالياً بعملية أخرى. يرجى إعادة المحاولة بعد لحظة.",
                    ex);
            }

            stopwatch.Stop();

            try
            {
                WriteCustomMaintenanceAuditLog(
                    dbPath,
                    actionType: "DatabaseOptimize",
                    description: $"تنفيذ تحسين استعلامات وفهارس قاعدة البيانات (PRAGMA optimize) خلال {stopwatch.Elapsed.TotalMilliseconds:F0} مللي ثانية",
                    payload: new
                    {
                        durationMs = Math.Round(stopwatch.Elapsed.TotalMilliseconds, 1)
                    });
            }
            catch (Exception auditEx)
            {
                _loggingService?.LogWarning($"SQLite PRAGMA optimize succeeded, but writing audit log failed: {auditEx.Message}");
            }

            _loggingService?.LogInformation($"SQLite PRAGMA optimize completed in {stopwatch.Elapsed.TotalMilliseconds:F0}ms.");

            return new SqliteOptimizeResult
            {
                Duration = stopwatch.Elapsed
            };
        }, cancellationToken);
    }

    private static bool IsSqliteBusyOrLocked(SqliteException ex)
    {
        // SQLITE_BUSY = 5, SQLITE_LOCKED = 6
        return ex.SqliteErrorCode is 5 or 6;
    }

    private void WriteCustomMaintenanceAuditLog(
        string dbPath,
        string actionType,
        string description,
        object payload)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = MaintenanceCommandTimeoutSeconds
        }.ToString();

        try
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");

            if (!TableExists(connection, "AuditLogs"))
            {
                SqliteConnection.ClearPool(connection);
                return;
            }

            var (performedById, performedByName) = ResolveAuditPerformer(connection);
            if (!performedById.HasValue)
            {
                SqliteConnection.ClearPool(connection);
                return;
            }

            var newValuesJson = JsonSerializer.Serialize(payload, CompactAuditJsonOptions);
            var timestampText = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

            using (var insertCmd = connection.CreateCommand())
            {
                insertCmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                insertCmd.CommandText = """
                    INSERT INTO "AuditLogs"
                        ("CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp", "OldValues", "NewValues")
                    VALUES
                        (NULL, $actionType, $actionDescription, $performedById, $performedByName, $timestamp, NULL, $newValues);
                    """;
                insertCmd.Parameters.AddWithValue("$actionType", actionType);
                insertCmd.Parameters.AddWithValue("$actionDescription", description);
                insertCmd.Parameters.AddWithValue("$performedById", performedById.Value);
                insertCmd.Parameters.AddWithValue("$performedByName", (object?)performedByName ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$timestamp", timestampText);
                insertCmd.Parameters.AddWithValue("$newValues", newValuesJson);
                insertCmd.ExecuteNonQuery();
            }

            ExecuteNonQuery(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            SqliteConnection.ClearPool(connection);
        }
        finally
        {
            // Non-pooled connection already closed & cleared above; avoid disturbing unrelated connections.
        }
    }

    private void ValidateSufficientDiskSpace(
        string dbPath,
        string backupDirectory,
        long currentDatabaseSizeBytes,
        DatabaseMaintenanceOptions options)
    {
        if (currentDatabaseSizeBytes <= 0 || (!options.CompactDatabase && !options.CreatePreMaintenanceBackup))
        {
            return;
        }

        var dbDriveRoot = TryGetDriveRoot(dbPath);
        var backupDriveRoot = TryGetDriveRoot(backupDirectory);
        var sameDrive = !string.IsNullOrWhiteSpace(dbDriveRoot)
            && !string.IsNullOrWhiteSpace(backupDriveRoot)
            && string.Equals(dbDriveRoot, backupDriveRoot, StringComparison.OrdinalIgnoreCase);

        if (sameDrive)
        {
            var multiplier = (options.CreatePreMaintenanceBackup, options.CompactDatabase) switch
            {
                (true, true) => BackupAndVacuumSameDriveSpaceMultiplier,
                (false, true) => VacuumOnlySpaceMultiplier,
                (true, false) => BackupOnlySpaceMultiplier,
                _ => 0.0
            };

            var requiredBytes = (long)Math.Ceiling(currentDatabaseSizeBytes * multiplier);
            var availableBytes = SafeGetAvailableFreeSpaceBytes(dbPath);
            if (availableBytes >= 0 && availableBytes < requiredBytes)
            {
                throw new IOException(
                    $"المساحة الفارغة على القرص ({dbDriveRoot}) غير كافية لإتمام الصيانة بأمان.\n" +
                    $"المساحة المطلوبة تقريباً: {FileManagerService.FormatFileSizeBytes(requiredBytes)}\n" +
                    $"المساحة المتاحة حالياً: {FileManagerService.FormatFileSizeBytes(availableBytes)}\n" +
                    "يرجى توفير مساحة إضافية على القرص ثم المحاولة مرة أخرى.");
            }

            return;
        }

        if (options.CreatePreMaintenanceBackup)
        {
            var requiredBackupBytes = (long)Math.Ceiling(currentDatabaseSizeBytes * BackupOnlySpaceMultiplier);
            var availableBackupBytes = SafeGetAvailableFreeSpaceBytes(backupDirectory);
            if (availableBackupBytes >= 0 && availableBackupBytes < requiredBackupBytes)
            {
                throw new IOException(
                    $"المساحة الفارغة على قرص النسخ الاحتياطي ({backupDriveRoot}) غير كافية لإنشاء نسخة احتياطية قبل الصيانة.\n" +
                    $"المساحة المطلوبة تقريباً: {FileManagerService.FormatFileSizeBytes(requiredBackupBytes)}\n" +
                    $"المساحة المتاحة حالياً: {FileManagerService.FormatFileSizeBytes(availableBackupBytes)}");
            }
        }

        if (options.CompactDatabase)
        {
            var requiredVacuumBytes = (long)Math.Ceiling(currentDatabaseSizeBytes * VacuumOnlySpaceMultiplier);
            var availableDbBytes = SafeGetAvailableFreeSpaceBytes(dbPath);
            if (availableDbBytes >= 0 && availableDbBytes < requiredVacuumBytes)
            {
                throw new IOException(
                    $"المساحة الفارغة على قرص قاعدة البيانات ({dbDriveRoot}) غير كافية لتنفيذ الضغط (VACUUM).\n" +
                    $"المساحة المطلوبة تقريباً: {FileManagerService.FormatFileSizeBytes(requiredVacuumBytes)}\n" +
                    $"المساحة المتاحة حالياً: {FileManagerService.FormatFileSizeBytes(availableDbBytes)}");
            }
        }
    }

    private static (int BloatedRowCount, long BloatedPayloadBytes) QueryBloatedAuditLogStats(
        string dbPath,
        int thresholdBytes,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return (0, 0);
        }

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();

            if (!TableExists(connection, "AuditLogs"))
            {
                return (0, 0);
            }

            using var cmd = connection.CreateCommand();
            cmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
            cmd.CommandText = """
                SELECT
                    COUNT(*),
                    COALESCE(SUM(
                        CASE WHEN LENGTH(COALESCE("OldValues", '')) > $threshold THEN LENGTH("OldValues") ELSE 0 END +
                        CASE WHEN LENGTH(COALESCE("NewValues", '')) > $threshold THEN LENGTH("NewValues") ELSE 0 END
                    ), 0)
                FROM "AuditLogs"
                WHERE LENGTH(COALESCE("OldValues", '')) > $threshold
                   OR LENGTH(COALESCE("NewValues", '')) > $threshold;
                """;
            cmd.Parameters.AddWithValue("$threshold", thresholdBytes);

            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                var bytes = reader.IsDBNull(1) ? 0L : reader.GetInt64(1);
                SqliteConnection.ClearPool(connection);
                return (count, bytes);
            }

            SqliteConnection.ClearPool(connection);
            return (0, 0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static int SanitizeBloatedAuditLogsSqlOnly(
        string dbPath,
        int thresholdBytes,
        CancellationToken cancellationToken)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = MaintenanceCommandTimeoutSeconds
        }.ToString();

        try
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();

            ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");

            if (!TableExists(connection, "AuditLogs"))
            {
                SqliteConnection.ClearPool(connection);
                return 0;
            }

            using var transaction = connection.BeginTransaction();

            int affectedDistinctRows;
            using (var countCmd = connection.CreateCommand())
            {
                countCmd.Transaction = transaction;
                countCmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                countCmd.CommandText = """
                    SELECT COUNT(*)
                    FROM "AuditLogs"
                    WHERE LENGTH(COALESCE("OldValues", '')) > $threshold
                       OR LENGTH(COALESCE("NewValues", '')) > $threshold;
                    """;
                countCmd.Parameters.AddWithValue("$threshold", thresholdBytes);
                affectedDistinctRows = Convert.ToInt32(countCmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (affectedDistinctRows > 0)
            {
                using (var updateOldCmd = connection.CreateCommand())
                {
                    updateOldCmd.Transaction = transaction;
                    updateOldCmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                    updateOldCmd.CommandText = """
                        UPDATE "AuditLogs"
                        SET "OldValues" = '{"sanitized":true,"reason":"pre_sprint12_bloat_cleanup","originalLength":' || LENGTH("OldValues") || '}'
                        WHERE LENGTH(COALESCE("OldValues", '')) > $threshold;
                        """;
                    updateOldCmd.Parameters.AddWithValue("$threshold", thresholdBytes);
                    updateOldCmd.ExecuteNonQuery();
                }

                cancellationToken.ThrowIfCancellationRequested();

                using (var updateNewCmd = connection.CreateCommand())
                {
                    updateNewCmd.Transaction = transaction;
                    updateNewCmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                    updateNewCmd.CommandText = """
                        UPDATE "AuditLogs"
                        SET "NewValues" = '{"sanitized":true,"reason":"pre_sprint12_bloat_cleanup","originalLength":' || LENGTH("NewValues") || '}'
                        WHERE LENGTH(COALESCE("NewValues", '')) > $threshold;
                        """;
                    updateNewCmd.Parameters.AddWithValue("$threshold", thresholdBytes);
                    updateNewCmd.ExecuteNonQuery();
                }
            }

            transaction.Commit();
            SqliteConnection.ClearPool(connection);
            return affectedDistinctRows;
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static void CompactDatabaseWithVacuum(string dbPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Release any idle pooled EF Core connections before executing VACUUM
        SqliteConnection.ClearAllPools();

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = MaintenanceCommandTimeoutSeconds
        }.ToString();

        try
        {
            using (var connection = new SqliteConnection(connectionString))
            {
                connection.Open();
                ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");
                ExecuteNonQuery(connection, "PRAGMA wal_checkpoint(TRUNCATE);");

                cancellationToken.ThrowIfCancellationRequested();
                ExecuteNonQuery(connection, "VACUUM;");

                ExecuteNonQuery(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
                SqliteConnection.ClearPool(connection);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private void WriteMaintenanceAuditLog(
        string dbPath,
        long sizeBeforeBytes,
        long sizeAfterBytes,
        long reclaimedBytes,
        int sanitizedAuditRows,
        bool vacuumExecuted,
        string? preMaintenanceBackupPath)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = MaintenanceCommandTimeoutSeconds
        }.ToString();

        try
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            ExecuteNonQuery(connection, $"PRAGMA busy_timeout = {BusyTimeoutMilliseconds};");

            if (!TableExists(connection, "AuditLogs"))
            {
                SqliteConnection.ClearPool(connection);
                return;
            }

            var (performedById, performedByName) = ResolveAuditPerformer(connection);
            if (!performedById.HasValue)
            {
                SqliteConnection.ClearPool(connection);
                return;
            }

            var payload = new
            {
                sizeBeforeBytes,
                sizeAfterBytes,
                reclaimedBytes,
                sanitizedAuditRows,
                vacuumExecuted,
                backupFileName = string.IsNullOrWhiteSpace(preMaintenanceBackupPath)
                    ? null
                    : Path.GetFileName(preMaintenanceBackupPath)
            };

            var newValuesJson = JsonSerializer.Serialize(payload, CompactAuditJsonOptions);
            var description = $"صيانة وضغط قاعدة البيانات (قبل: {FileManagerService.FormatFileSizeBytes(sizeBeforeBytes)}، بعد: {FileManagerService.FormatFileSizeBytes(sizeAfterBytes)}، تم تنظيف {sanitizedAuditRows} سجل)";
            var timestampText = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture);

            using (var insertCmd = connection.CreateCommand())
            {
                insertCmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
                insertCmd.CommandText = """
                    INSERT INTO "AuditLogs"
                        ("CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp", "OldValues", "NewValues")
                    VALUES
                        (NULL, $actionType, $actionDescription, $performedById, $performedByName, $timestamp, NULL, $newValues);
                    """;
                insertCmd.Parameters.AddWithValue("$actionType", "DatabaseMaintenance");
                insertCmd.Parameters.AddWithValue("$actionDescription", description);
                insertCmd.Parameters.AddWithValue("$performedById", performedById.Value);
                insertCmd.Parameters.AddWithValue("$performedByName", (object?)performedByName ?? DBNull.Value);
                insertCmd.Parameters.AddWithValue("$timestamp", timestampText);
                insertCmd.Parameters.AddWithValue("$newValues", newValuesJson);
                insertCmd.ExecuteNonQuery();
            }

            ExecuteNonQuery(connection, "PRAGMA wal_checkpoint(TRUNCATE);");
            SqliteConnection.ClearPool(connection);
        }
        finally
        {
            // Non-pooled connection already closed & cleared above; avoid disturbing unrelated connections.
        }
    }

    private (int? EmployeeId, string? EmployeeName) ResolveAuditPerformer(SqliteConnection connection)
    {
        var sessionUser = _currentUserSession?.CurrentUser;
        if (sessionUser != null && sessionUser.Id > 0)
        {
            using var checkCmd = connection.CreateCommand();
            checkCmd.CommandText = """SELECT "Id", "Name" FROM "Employees" WHERE "Id" = $id LIMIT 1;""";
            checkCmd.Parameters.AddWithValue("$id", sessionUser.Id);
            using var reader = checkCmd.ExecuteReader();
            if (reader.Read())
            {
                return (reader.GetInt32(0), reader.IsDBNull(1) ? sessionUser.Name : reader.GetString(1));
            }
        }

        if (!TableExists(connection, "Employees"))
        {
            return (null, null);
        }

        // Fallback for headless/test invocations without an authenticated session: prefer active Admin, then first Employee
        using var fallbackCmd = connection.CreateCommand();
        fallbackCmd.CommandText = """
            SELECT "Id", "Name"
            FROM "Employees"
            ORDER BY CASE WHEN "IsActive" = 1 THEN 0 ELSE 1 END, "Id" ASC
            LIMIT 1;
            """;
        using var fallbackReader = fallbackCmd.ExecuteReader();
        if (fallbackReader.Read())
        {
            return (fallbackReader.GetInt32(0), fallbackReader.IsDBNull(1) ? null : fallbackReader.GetString(1));
        }

        return (null, null);
    }

    private string ResolveDatabasePath()
    {
        if (!string.IsNullOrWhiteSpace(_explicitDatabasePath))
        {
            return _explicitDatabasePath;
        }

        if (_settingsService != null)
        {
            return DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());
        }

        if (_contextFactory != null)
        {
            using var context = _contextFactory.CreateDbContext();
            return DatabasePathResolver.ResolveDatabasePath(context.Database.GetConnectionString());
        }

        return DatabasePathResolver.GetDefaultDatabasePath();
    }

    private static (long DbSize, long WalSize, long ShmSize) MeasureDatabaseFileSizes(string dbPath)
    {
        return (
            GetFileLengthOrZero(dbPath),
            GetFileLengthOrZero(dbPath + "-wal"),
            GetFileLengthOrZero(dbPath + "-shm")
        );
    }

    private static long GetFileLengthOrZero(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0L;
        }
        catch
        {
            return 0L;
        }
    }

    private long SafeGetAvailableFreeSpaceBytes(string path)
    {
        try
        {
            return _availableFreeSpaceProvider(path);
        }
        catch
        {
            return -1L;
        }
    }

    private static long GetDriveAvailableFreeSpaceBytes(string path)
    {
        var root = TryGetDriveRoot(path);
        if (string.IsNullOrWhiteSpace(root))
        {
            return -1L;
        }

        var driveInfo = new DriveInfo(root);
        return driveInfo.IsReady ? driveInfo.AvailableFreeSpace : -1L;
    }

    private static string? TryGetDriveRoot(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root) || root.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return null;
            }

            return root;
        }
        catch
        {
            return null;
        }
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        var result = cmd.ExecuteScalar();
        return result != null && result != DBNull.Value;
    }

    private static void ExecuteNonQuery(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandTimeout = MaintenanceCommandTimeoutSeconds;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
