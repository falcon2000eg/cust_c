using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class BackupValidationResult
{
    public bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }

    public static BackupValidationResult Valid() => new() { IsValid = true };

    public static BackupValidationResult Invalid(string errorMessage) => new()
    {
        IsValid = false,
        ErrorMessage = errorMessage
    };
}

public sealed class BackupRestoreResult
{
    public string RestoredFromPath { get; init; } = string.Empty;
    public string TargetDatabasePath { get; init; } = string.Empty;
    public string? SafetyBackupPath { get; init; }
    public DatabaseMigrationResult? MigrationResult { get; init; }
}

public sealed class BackupFileInfo
{
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }
    public bool IsSafetyBackup { get; init; }
}

public sealed class BackupArtifactsSummary
{
    public int ZeroByteBackupsCount { get; init; }
    public int OrphanedCompanionsCount { get; init; }
    public int TempFilesCount { get; init; }
    public int TotalArtifactsCount => ZeroByteBackupsCount + OrphanedCompanionsCount + TempFilesCount;
    public long TotalArtifactsSizeBytes { get; init; }
}

public sealed class BackupArtifactCleanupResult
{
    public int DeletedZeroByteBackupsCount { get; init; }
    public int DeletedOrphanedCompanionsCount { get; init; }
    public int DeletedTempFilesCount { get; init; }
    public int TotalDeletedFilesCount => DeletedZeroByteBackupsCount + DeletedOrphanedCompanionsCount + DeletedTempFilesCount;
    public long ReclaimedBytes { get; init; }
    public int SkippedLockedFilesCount { get; init; }
}

public interface IBackupService
{
    string GetBackupDirectory();
    Task CreateBackupAsync();
    Task CreateAutomaticBackupAsync();
    Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null);
    Task<string> CreatePreMaintenanceBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default);
    IReadOnlyList<BackupFileInfo> GetAvailableBackups();
    Task<BackupValidationResult> ValidateBackupFileAsync(string backupFilePath, CancellationToken cancellationToken = default);
    Task<BackupRestoreResult> RestoreBackupAsync(
        string backupFilePath,
        Func<Task>? releaseConnectionsAsync = null,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null,
        CancellationToken cancellationToken = default);
    void CleanupOldBackups();
    void CleanupOldBackupsOnStartup();
    Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default);
}
