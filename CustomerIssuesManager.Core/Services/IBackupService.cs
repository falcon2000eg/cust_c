using System;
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

public interface IBackupService
{
    string GetBackupDirectory();
    Task CreateBackupAsync();
    Task CreateAutomaticBackupAsync();
    Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null);
    Task<BackupValidationResult> ValidateBackupFileAsync(string backupFilePath, CancellationToken cancellationToken = default);
    Task<BackupRestoreResult> RestoreBackupAsync(
        string backupFilePath,
        Func<Task>? releaseConnectionsAsync = null,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null,
        CancellationToken cancellationToken = default);
    void CleanupOldBackups();
    void CleanupOldBackupsOnStartup();
}
