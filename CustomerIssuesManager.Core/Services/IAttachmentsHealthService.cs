using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class MissingAttachmentEntry
{
    public int AttachmentId { get; init; }
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string StoredPath { get; init; } = string.Empty;
    public string ResolvedPath { get; init; } = string.Empty;
    public bool IsCaseSoftDeleted { get; init; }
}

public sealed class OrphanedAttachmentFileEntry
{
    public string FileName { get; init; } = string.Empty;
    public string RelativePath { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public DateTime LastModifiedUtc { get; init; }
}

public sealed class AttachmentsHealthReport
{
    public DateTime CheckedAtUtc { get; init; }
    public string ManagedAttachmentsRoot { get; init; } = string.Empty;
    public int TotalDbAttachments { get; init; }
    public int ActiveCaseAttachmentsCount { get; init; }
    public int SoftDeletedCaseAttachmentsCount { get; init; }
    public int ValidAttachmentsCount { get; init; }
    public List<MissingAttachmentEntry> MissingFiles { get; init; } = new();
    public List<OrphanedAttachmentFileEntry> OrphanedFiles { get; init; } = new();
    public long TotalOrphanedBytes { get; init; }
}

public sealed class OrphanedFilesCleanupResult
{
    public int RequestedCount { get; init; }
    public int QuarantinedCount { get; init; }
    public int SkippedNowReferencedOrInvalidCount { get; init; }
    public long QuarantinedBytes { get; init; }
    public string? QuarantineDirectoryPath { get; init; }
    public List<string> Errors { get; init; } = new();
}

public interface IAttachmentsHealthService
{
    Task<AttachmentsHealthReport> CheckHealthAsync(CancellationToken cancellationToken = default);

    Task<OrphanedFilesCleanupResult> QuarantineOrphanedFilesAsync(
        IReadOnlyList<string> orphanedFullPaths,
        CancellationToken cancellationToken = default);
}
