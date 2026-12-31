using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class AttachmentsHealthService : IAttachmentsHealthService
{
    public const string OrphanedArchiveFolderPrefix = "Archived_Orphaned_";

    private static readonly JsonSerializerOptions CompactAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IFileManagerService _fileManagerService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public AttachmentsHealthService(
        IDbContextFactory<AppDbContext> contextFactory,
        IFileManagerService fileManagerService,
        ICurrentUserSession currentUserSession,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<AttachmentsHealthReport> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        var managedRoot = Path.GetFullPath(_fileManagerService.GetManagedAttachmentsBasePath());
        var checkedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;

        List<Attachment> allAttachments;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            // IgnoreQueryFilters is mandatory so soft-deleted Recycle Bin cases' attachments are
            // recognized as DB-referenced and never falsely classified as orphaned physical files.
            allAttachments = await context.Attachments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(a => a.Case)
                .ToListAsync(cancellationToken);
        }

        return await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var referencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missingFiles = new List<MissingAttachmentEntry>();
            int activeCount = 0;
            int softDeletedCount = 0;
            int validCount = 0;

            foreach (var att in allAttachments)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool isSoftDeleted = att.Case?.IsDeleted == true;
                if (isSoftDeleted)
                {
                    softDeletedCount++;
                }
                else
                {
                    activeCount++;
                }

                string resolved = _fileManagerService.ResolveAttachmentPath(att.FilePath);
                if (!string.IsNullOrWhiteSpace(resolved) && File.Exists(resolved))
                {
                    referencedPaths.Add(Path.GetFullPath(resolved));
                    validCount++;
                }
                else
                {
                    string displayCaseNumber = att.Case != null
                        ? CaseNumberHelper.GetDisplayNumber(att.Case)
                        : $"#{att.CaseId}";

                    missingFiles.Add(new MissingAttachmentEntry
                    {
                        AttachmentId = att.Id,
                        CaseId = att.CaseId,
                        CaseNumber = displayCaseNumber,
                        FileName = !string.IsNullOrWhiteSpace(att.FileName)
                            ? att.FileName.Trim()
                            : Path.GetFileName(att.FilePath ?? string.Empty),
                        StoredPath = att.FilePath ?? string.Empty,
                        ResolvedPath = resolved,
                        IsCaseSoftDeleted = isSoftDeleted
                    });
                }
            }

            var orphanedFiles = new List<OrphanedAttachmentFileEntry>();
            long totalOrphanedBytes = 0;

            if (Directory.Exists(managedRoot))
            {
                foreach (var filePath in EnumerateEligibleManagedFiles(managedRoot, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var normalizedPath = Path.GetFullPath(filePath);
                    if (referencedPaths.Contains(normalizedPath))
                    {
                        continue;
                    }

                    try
                    {
                        var info = new FileInfo(normalizedPath);
                        long size = info.Exists ? info.Length : 0;
                        totalOrphanedBytes += size;

                        orphanedFiles.Add(new OrphanedAttachmentFileEntry
                        {
                            FileName = info.Name,
                            RelativePath = Path.GetRelativePath(managedRoot, normalizedPath).Replace('\\', '/'),
                            FullPath = normalizedPath,
                            SizeBytes = size,
                            LastModifiedUtc = info.Exists ? info.LastWriteTimeUtc : DateTime.MinValue
                        });
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _loggingService?.LogWarning($"Attachments health check skipped unreadable file '{normalizedPath}': {ex.Message}");
                    }
                }
            }

            return new AttachmentsHealthReport
            {
                CheckedAtUtc = checkedAtUtc,
                ManagedAttachmentsRoot = managedRoot,
                TotalDbAttachments = allAttachments.Count,
                ActiveCaseAttachmentsCount = activeCount,
                SoftDeletedCaseAttachmentsCount = softDeletedCount,
                ValidAttachmentsCount = validCount,
                MissingFiles = missingFiles.OrderBy(m => m.CaseId).ThenBy(m => m.FileName, StringComparer.OrdinalIgnoreCase).ToList(),
                OrphanedFiles = orphanedFiles.OrderBy(o => o.RelativePath, StringComparer.OrdinalIgnoreCase).ToList(),
                TotalOrphanedBytes = totalOrphanedBytes
            };
        }, cancellationToken);
    }

    public async Task<OrphanedFilesCleanupResult> QuarantineOrphanedFilesAsync(
        IReadOnlyList<string> orphanedFullPaths,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();
        ArgumentNullException.ThrowIfNull(orphanedFullPaths);

        if (orphanedFullPaths.Count == 0)
        {
            return new OrphanedFilesCleanupResult();
        }

        var managedRoot = Path.GetFullPath(_fileManagerService.GetManagedAttachmentsBasePath());

        // Re-verify against a fresh DB snapshot (.IgnoreQueryFilters) immediately before moving any file
        // so files attached after the health scan are NEVER quarantined.
        HashSet<string> freshReferencedPaths;
        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var dbPaths = await context.Attachments
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Select(a => a.FilePath)
                .ToListAsync(cancellationToken);

            freshReferencedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var stored in dbPaths)
            {
                var resolved = _fileManagerService.ResolveAttachmentPath(stored);
                if (!string.IsNullOrWhiteSpace(resolved))
                {
                    try
                    {
                        freshReferencedPaths.Add(Path.GetFullPath(resolved));
                    }
                    catch
                    {
                        // Ignore malformed legacy paths
                    }
                }
            }
        }

        var distinctCandidates = orphanedFullPaths
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var quarantineRoot = Path.Combine(managedRoot, $"{OrphanedArchiveFolderPrefix}{timestamp}");
        var counter = 1;
        while (Directory.Exists(quarantineRoot))
        {
            quarantineRoot = Path.Combine(managedRoot, $"{OrphanedArchiveFolderPrefix}{timestamp}_{counter}");
            counter++;
        }

        var moveResult = await Task.Run(() =>
        {
            int quarantinedCount = 0;
            int skippedCount = 0;
            long quarantinedBytes = 0;
            var errors = new List<string>();
            bool quarantineDirCreated = false;

            foreach (var rawCandidate in distinctCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string fullCandidate;
                try
                {
                    fullCandidate = Path.GetFullPath(rawCandidate.Trim());
                }
                catch
                {
                    skippedCount++;
                    continue;
                }

                // Strict path-boundary enforcement: must reside inside ManagedAttachmentsBasePath,
                // outside excluded safety folders, not a .tmp file, and still unreferenced in DB.
                if (!IsStrictlyInsideDirectory(fullCandidate, managedRoot) ||
                    IsExcludedRelativePath(Path.GetRelativePath(managedRoot, fullCandidate)) ||
                    fullCandidate.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                    freshReferencedPaths.Contains(fullCandidate) ||
                    !File.Exists(fullCandidate))
                {
                    skippedCount++;
                    continue;
                }

                try
                {
                    if (!quarantineDirCreated)
                    {
                        Directory.CreateDirectory(quarantineRoot);
                        quarantineDirCreated = true;
                    }

                    var relativePath = Path.GetRelativePath(managedRoot, fullCandidate);
                    var destPath = Path.Combine(quarantineRoot, relativePath);
                    var destDir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrWhiteSpace(destDir))
                    {
                        Directory.CreateDirectory(destDir);
                    }

                    destPath = EnsureUniqueDestinationPath(destPath);
                    long fileSize = new FileInfo(fullCandidate).Length;

                    File.Move(fullCandidate, destPath, overwrite: false);
                    quarantinedCount++;
                    quarantinedBytes += fileSize;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(fullCandidate)}: {ex.Message}");
                }
            }

            return new OrphanedFilesCleanupResult
            {
                RequestedCount = distinctCandidates.Count,
                QuarantinedCount = quarantinedCount,
                SkippedNowReferencedOrInvalidCount = skippedCount,
                QuarantinedBytes = quarantinedBytes,
                QuarantineDirectoryPath = quarantineDirCreated && quarantinedCount > 0 ? quarantineRoot : null,
                Errors = errors
            };
        }, cancellationToken);

        if (moveResult.QuarantinedCount > 0)
        {
            await TryWriteAuditLogAsync(moveResult, cancellationToken);
        }

        return moveResult;
    }

    private async Task TryWriteAuditLogAsync(OrphanedFilesCleanupResult result, CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var performer = await ResolveAuditPerformerAsync(context, cancellationToken);
            if (!performer.EmployeeId.HasValue)
            {
                return;
            }

            var payload = new
            {
                quarantinedCount = result.QuarantinedCount,
                skippedCount = result.SkippedNowReferencedOrInvalidCount,
                quarantinedBytes = result.QuarantinedBytes,
                quarantineFolder = string.IsNullOrWhiteSpace(result.QuarantineDirectoryPath)
                    ? null
                    : Path.GetFileName(result.QuarantineDirectoryPath),
                errorsCount = result.Errors.Count
            };

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "AttachmentsHealthCleanup",
                ActionDescription = $"أرشفة {result.QuarantinedCount} ملف مرفق يتيم بأمان ({FileManagerService.FormatFileSizeBytes(result.QuarantinedBytes)})",
                PerformedById = performer.EmployeeId.Value,
                PerformedBy = null!,
                PerformedByName = performer.EmployeeName,
                Timestamp = _timeProvider.GetLocalNow().DateTime,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(payload, CompactAuditJsonOptions)
            });

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Orphaned attachments quarantine succeeded, but writing the audit log failed: {ex.Message}");
        }
    }

    private async Task<(int? EmployeeId, string? EmployeeName)> ResolveAuditPerformerAsync(
        AppDbContext context,
        CancellationToken cancellationToken)
    {
        var sessionUser = _currentUserSession.CurrentUser;
        if (sessionUser != null && sessionUser.Id > 0)
        {
            var emp = await context.Employees
                .AsNoTracking()
                .Where(e => e.Id == sessionUser.Id)
                .Select(e => new { e.Id, e.Name })
                .FirstOrDefaultAsync(cancellationToken);

            if (emp != null)
            {
                return (emp.Id, emp.Name);
            }
        }

        var fallback = await context.Employees
            .AsNoTracking()
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.Name })
            .FirstOrDefaultAsync(cancellationToken);

        return fallback != null ? (fallback.Id, fallback.Name) : (null, null);
    }

    private static IEnumerable<string> EnumerateEligibleManagedFiles(string managedRoot, CancellationToken cancellationToken)
    {
        var pendingDirs = new Stack<string>();
        pendingDirs.Push(managedRoot);

        while (pendingDirs.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = pendingDirs.Pop();

            IEnumerable<string> subDirs;
            try
            {
                subDirs = Directory.EnumerateDirectories(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var subDir in subDirs)
            {
                var relDir = Path.GetRelativePath(managedRoot, subDir);
                if (IsExcludedRelativePath(relDir))
                {
                    continue;
                }

                pendingDirs.Push(subDir);
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(currentDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                yield return file;
            }
        }
    }

    private static bool IsExcludedRelativePath(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return true;
        }

        var segments = relativePath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return true;
        }

        var topSegment = segments[0];
        return topSegment.StartsWith(BackupService.ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase)
            || topSegment.StartsWith(OrphanedArchiveFolderPrefix, StringComparison.OrdinalIgnoreCase)
            || string.Equals(topSegment, DatabasePathResolver.DefaultBackupsFolderName, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsStrictlyInsideDirectory(string normalizedFilePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        var normalizedRoot = Path.GetFullPath(directoryPath)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;

        return normalizedFilePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
               normalizedFilePath.Length > normalizedRoot.Length;
    }

    private static string EnsureUniqueDestinationPath(string candidatePath)
    {
        if (!File.Exists(candidatePath))
        {
            return candidatePath;
        }

        var dir = Path.GetDirectoryName(candidatePath) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(candidatePath);
        var ext = Path.GetExtension(candidatePath);
        int counter = 1;
        while (true)
        {
            var next = Path.Combine(dir, $"{stem}_{counter}{ext}");
            if (!File.Exists(next))
            {
                return next;
            }
            counter++;
        }
    }
}
