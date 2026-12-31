using System;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class DatabaseMaintenanceOptions
{
    public const int DefaultBloatThresholdBytes = 65536;

    public bool SanitizeBloatedAuditLogs { get; init; } = true;
    public bool CompactDatabase { get; init; } = true;
    public bool CreatePreMaintenanceBackup { get; init; } = true;
    public int BloatThresholdBytes { get; init; } = DefaultBloatThresholdBytes;
}

public sealed class DatabaseMaintenanceStats
{
    public string DatabasePath { get; init; } = string.Empty;
    public long DatabaseFileSizeBytes { get; init; }
    public long WalFileSizeBytes { get; init; }
    public long ShmFileSizeBytes { get; init; }
    public long TotalDatabaseSizeBytes => DatabaseFileSizeBytes + WalFileSizeBytes + ShmFileSizeBytes;
    public int BloatedAuditLogCount { get; init; }
    public long BloatedAuditPayloadBytes { get; init; }
    public int CorruptedOrOrphanedBackupArtifactsCount { get; init; }
    public long CorruptedOrOrphanedBackupArtifactsSizeBytes { get; init; }
    public int ValidBackupsCount { get; init; }
    public long AvailableDiskSpaceBytes { get; init; }
    public int BloatThresholdBytes { get; init; } = DatabaseMaintenanceOptions.DefaultBloatThresholdBytes;
}

public sealed class DatabaseMaintenanceResult
{
    public long SizeBeforeBytes { get; init; }
    public long SizeAfterBytes { get; init; }
    public long ReclaimedBytes { get; init; }
    public int SanitizedAuditRowsCount { get; init; }
    public bool VacuumExecuted { get; init; }
    public string? PreMaintenanceBackupPath { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed class SqliteWalCheckpointResult
{
    public int BusyFrames { get; init; }
    public int LogFrames { get; init; }
    public int CheckpointedFrames { get; init; }
    public long SizeBeforeBytes { get; init; }
    public long SizeAfterBytes { get; init; }
    public long WalSizeBeforeBytes { get; init; }
    public long WalSizeAfterBytes { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed class SqliteVacuumResult
{
    public long SizeBeforeBytes { get; init; }
    public long SizeAfterBytes { get; init; }
    public long ReclaimedBytes { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed class SqliteOptimizeResult
{
    public TimeSpan Duration { get; init; }
}

public interface IDatabaseMaintenanceService
{
    Task<DatabaseMaintenanceStats> GetMaintenanceStatsAsync(
        int bloatThresholdBytes = DatabaseMaintenanceOptions.DefaultBloatThresholdBytes,
        CancellationToken cancellationToken = default);

    Task<DatabaseMaintenanceResult> RunMaintenanceAsync(
        DatabaseMaintenanceOptions? options = null,
        CancellationToken cancellationToken = default);

    Task<SqliteWalCheckpointResult> RunWalCheckpointAsync(CancellationToken cancellationToken = default);

    Task<SqliteVacuumResult> RunVacuumAsync(CancellationToken cancellationToken = default);

    Task<SqliteOptimizeResult> RunOptimizeAsync(CancellationToken cancellationToken = default);
}
