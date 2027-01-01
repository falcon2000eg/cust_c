using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class BackupValidationResult
{
    public bool IsValid { get; init; }
    public string? ErrorMessage { get; init; }
    public bool IsFullZipBackup { get; init; }
    public int AttachmentCount { get; init; }
    public string? SummaryDetails { get; init; }

    public static BackupValidationResult Valid(
        bool isFullZipBackup = false,
        int attachmentCount = 0,
        string? summaryDetails = null) => new()
    {
        IsValid = true,
        IsFullZipBackup = isFullZipBackup,
        AttachmentCount = attachmentCount,
        SummaryDetails = summaryDetails
    };

    public static BackupValidationResult Invalid(string errorMessage) => new()
    {
        IsValid = false,
        ErrorMessage = errorMessage
    };
}

public sealed class BackupManifestAttachmentEntry
{
    public string RelativePath { get; init; } = string.Empty;
    public string EntryName { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public string Sha256 { get; init; } = string.Empty;
}

public sealed class BackupManifest
{
    public int FormatVersion { get; init; } = 1;
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public string AppVersion { get; init; } = BackupService.GetCurrentAppVersion();
    public string DatabaseFileName { get; init; } = "CustomerIssues.db";
    public string DatabaseEntryName { get; init; } = "database/CustomerIssues.db";
    public string DatabaseSha256 { get; init; } = string.Empty;
    public int AttachmentCount { get; init; }
    public List<BackupManifestAttachmentEntry> Attachments { get; init; } = new();
    public List<string> MissingAttachments { get; init; } = new();
}

public sealed class FullBackupEstimate
{
    public string DatabasePath { get; init; } = string.Empty;
    public long DatabaseSizeBytes { get; init; }
    public string AttachmentsDirectory { get; init; } = string.Empty;
    public int AttachmentFileCount { get; init; }
    public long AttachmentsTotalSizeBytes { get; init; }
    public long TotalEstimatedSizeBytes => DatabaseSizeBytes + AttachmentsTotalSizeBytes;
    public int ExcludedFilesCount { get; init; }
}

public sealed class FullBackupProgressInfo
{
    public string StageMessage { get; init; } = string.Empty;
    public int ProcessedFiles { get; init; }
    public int TotalFiles { get; init; }
    public long ProcessedBytes { get; init; }
    public long TotalBytes { get; init; }
    public double Percentage { get; init; }
    public bool IsIndeterminate { get; init; }
}

public sealed class AutomaticBackupResult
{
    public bool Created { get; init; }
    public bool Skipped { get; init; }
    public string? BackupFilePath { get; init; }
    public string? VerifiedExistingBackupPath { get; init; }
    public string? SkipReason { get; init; }
    public bool SecondaryCopyAttempted { get; init; }
    public bool SecondaryCopySucceeded { get; init; }
    public string? SecondaryCopyPath { get; init; }
    public string? SecondaryCopyError { get; init; }

    public static AutomaticBackupResult SkippedResult(string? existingBackupPath, string reason) => new()
    {
        Created = false,
        Skipped = true,
        VerifiedExistingBackupPath = existingBackupPath,
        SkipReason = reason
    };

    public static AutomaticBackupResult CreatedResult(
        string backupFilePath,
        bool secondaryAttempted = false,
        bool secondarySucceeded = false,
        string? secondaryPath = null,
        string? secondaryError = null) => new()
    {
        Created = true,
        Skipped = false,
        BackupFilePath = backupFilePath,
        SecondaryCopyAttempted = secondaryAttempted,
        SecondaryCopySucceeded = secondarySucceeded,
        SecondaryCopyPath = secondaryPath,
        SecondaryCopyError = secondaryError
    };
}

public sealed class FullBackupResult
{
    public string ZipFilePath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public int AttachmentCount { get; init; }
    public List<string> MissingAttachmentFiles { get; init; } = new();
    public bool SecondaryCopyAttempted { get; init; }
    public bool SecondaryCopySucceeded { get; init; }
    public string? SecondaryCopyPath { get; init; }
    public string? SecondaryCopyError { get; init; }
}

public sealed class BackupHealthStatus
{
    public bool HasWarning { get; init; }
    public bool IsStale { get; init; }
    public bool IsSecondaryStale { get; init; }
    public bool HasPrimaryFailure { get; init; }
    public bool HasSecondaryFailure { get; init; }
    public bool SecondaryFolderConfigured { get; init; }
    public DateTime? LastSuccessfulBackupUtc { get; init; }
    public DateTime? LastSecondaryBackupUtc { get; init; }
    public int? DaysSinceLastSecondaryBackup { get; init; }
    public string? LastPrimaryError { get; init; }
    public string? LastSecondaryError { get; init; }
    public string? ExternalBackupReminderMessage { get; init; }
    public string? WarningMessage { get; init; }
}

public sealed class BackupRestoreResult
{
    public string RestoredFromPath { get; init; } = string.Empty;
    public string TargetDatabasePath { get; init; } = string.Empty;
    public string? SafetyBackupPath { get; init; }
    public DatabaseMigrationResult? MigrationResult { get; init; }
    public bool IsFullZipRestore { get; init; }
    public int RestoredAttachmentsCount { get; init; }
    public int ArchivedUnmatchedFoldersCount { get; init; }
    public string? ArchivedUnmatchedFoldersDirectory { get; init; }
    public List<string> ArchivedUnmatchedFolderNames { get; init; } = new();
}

public sealed class BackupRestorePreview
{
    public required BackupValidationResult Validation { get; init; }
    public bool IsFullZipBackup { get; init; }
    public int CurrentCasesCount { get; init; }
    public string? CurrentLatestCaseNumber { get; init; }
    public int CurrentCorrespondencesCount { get; init; }
    public string? CurrentLatestCorrespondenceNumber { get; init; }
    public int BackupCasesCount { get; init; }
    public string? BackupLatestCaseNumber { get; init; }
    public int BackupCorrespondencesCount { get; init; }
    public string? BackupLatestCorrespondenceNumber { get; init; }
    public int UnmatchedAttachmentFoldersCount { get; init; }
    public List<string> UnmatchedAttachmentFolderNames { get; init; } = new();
    public bool BackupAppearsOlder { get; init; }
    public int BackupAppliedMigrationsCount { get; init; }
    public int PendingMigrationsAfterRestoreCount { get; init; }
    public bool RequiresSchemaUpgrade => PendingMigrationsAfterRestoreCount > 0;
    public string FormattedArabicWarning { get; init; } = string.Empty;
}

public sealed class BackupFileInfo
{
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }
    public bool IsSafetyBackup { get; init; }
    public bool IsFullZipBackup { get; init; }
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
    Task<AutomaticBackupResult> CreateStartupBackupIfNeededAsync(CancellationToken cancellationToken = default);
    Task<AutomaticBackupResult> CreateExitBackupIfChangedAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);
    bool HasDatabaseChangedSinceLastBackup();
    Task<FullBackupEstimate> EstimateFullBackupAsync(CancellationToken cancellationToken = default);
    Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath = null,
        CancellationToken cancellationToken = default);
    Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath,
        IProgress<FullBackupProgressInfo>? progress,
        CancellationToken cancellationToken = default);
    Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null);
    Task<string> CreatePreMaintenanceBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default);
    Task<string> CreatePreImportBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default);
    IReadOnlyList<BackupFileInfo> GetAvailableBackups();
    BackupHealthStatus GetBackupHealthStatus();
    Task<BackupValidationResult> ValidateBackupFileAsync(string backupFilePath, CancellationToken cancellationToken = default);
    Task<BackupRestorePreview> InspectRestoreImpactAsync(string backupFilePath, CancellationToken cancellationToken = default);
    Task<BackupRestoreResult> RestoreBackupAsync(
        string backupFilePath,
        Func<Task>? releaseConnectionsAsync = null,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null,
        CancellationToken cancellationToken = default);
    void CleanupOldBackups();
    void CleanupOldBackupsOnStartup();
    Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default);
}
