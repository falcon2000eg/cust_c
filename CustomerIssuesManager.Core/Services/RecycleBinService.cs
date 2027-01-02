using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class RecycleBinService : IRecycleBinService
{
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private IFileManagerService? _fileManagerService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    [ActivatorUtilitiesConstructor]
    public RecycleBinService(
        IDbContextFactory<AppDbContext> contextFactory,
        IFileManagerService? fileManagerService = null,
        ICurrentUserSession? currentUserSession = null,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _fileManagerService = fileManagerService;
        _currentUserSession = currentUserSession;
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public RecycleBinService(
        AppDbContext context,
        IFileManagerService? fileManagerService = null,
        ICurrentUserSession? currentUserSession = null,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _fileManagerService = fileManagerService;
        _currentUserSession = currentUserSession;
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default) =>
        DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);

    private IFileManagerService GetFileManagerService() =>
        _fileManagerService ??= new FileManagerService(timeProvider: _timeProvider);

    public async Task<List<DeletedCaseItem>> GetDeletedCasesAsync()
    {
        _currentUserSession?.EnsureAdmin();

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var deletedCases = await context.Cases
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.IsDeleted)
            .OrderByDescending(c => c.DeletedAt)
            .ThenByDescending(c => c.Id)
            .Select(c => new
            {
                c.Id,
                c.CaseNumber,
                c.CustomerName,
                c.Title,
                c.SubscriberNumber,
                CategoryName = c.Category != null ? c.Category.CategoryName : "غير مصنف",
                c.Status,
                c.DeletedAt,
                c.DeletedById,
                DeletedByName = c.DeletedBy != null ? c.DeletedBy.Name : null,
                AttachmentsCount = context.Attachments.IgnoreQueryFilters().Count(a => a.CaseId == c.Id),
                CorrespondencesCount = context.Correspondences.IgnoreQueryFilters().Count(co => co.CaseId == c.Id)
            })
            .ToListAsync();

        return deletedCases.Select(c => new DeletedCaseItem
        {
            CaseId = c.Id,
            CaseNumber = !string.IsNullOrWhiteSpace(c.CaseNumber)
                ? c.CaseNumber.Trim()
                : string.Create(CultureInfo.InvariantCulture, $"#{c.Id}"),
            CustomerName = c.CustomerName ?? string.Empty,
            Title = c.Title,
            SubscriberNumber = c.SubscriberNumber,
            CategoryName = string.IsNullOrWhiteSpace(c.CategoryName) ? "غير مصنف" : c.CategoryName,
            Status = c.Status ?? string.Empty,
            DeletedAt = c.DeletedAt,
            DeletedById = c.DeletedById,
            DeletedByName = string.IsNullOrWhiteSpace(c.DeletedByName) ? "غير محدد" : c.DeletedByName.Trim(),
            AttachmentsCount = c.AttachmentsCount,
            CorrespondencesCount = c.CorrespondencesCount
        }).ToList();
    }

    public async Task<List<DeletedCorrespondenceItem>> GetDeletedCorrespondencesAsync()
    {
        _currentUserSession?.EnsureAdmin();

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var deletedCorrs = await context.Correspondences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(co => co.IsDeleted)
            .OrderByDescending(co => co.DeletedAt)
            .ThenByDescending(co => co.Id)
            .Select(co => new
            {
                co.Id,
                co.CaseId,
                CaseNumber = co.Case != null ? co.Case.CaseNumber : null,
                CustomerName = co.Case != null ? co.Case.CustomerName : string.Empty,
                IsParentCaseDeleted = co.Case == null || co.Case.IsDeleted,
                co.CaseSequenceNumber,
                co.YearlySequenceNumber,
                co.ManualReferenceNumber,
                co.Sender,
                co.Receiver,
                co.Subject,
                co.SentDate,
                co.DeletedAt,
                co.DeletedById,
                DeletedByName = co.DeletedBy != null ? co.DeletedBy.Name : null
            })
            .ToListAsync();

        return deletedCorrs.Select(co => new DeletedCorrespondenceItem
        {
            CorrespondenceId = co.Id,
            CaseId = co.CaseId,
            CaseNumber = !string.IsNullOrWhiteSpace(co.CaseNumber)
                ? co.CaseNumber.Trim()
                : string.Create(CultureInfo.InvariantCulture, $"#{co.CaseId}"),
            CustomerName = co.CustomerName ?? string.Empty,
            IsParentCaseDeleted = co.IsParentCaseDeleted,
            CaseSequenceNumber = co.CaseSequenceNumber,
            YearlySequenceNumber = co.YearlySequenceNumber ?? string.Empty,
            ManualReferenceNumber = co.ManualReferenceNumber,
            Sender = co.Sender,
            Receiver = co.Receiver,
            Subject = co.Subject,
            SentDate = co.SentDate,
            DeletedAt = co.DeletedAt,
            DeletedById = co.DeletedById,
            DeletedByName = string.IsNullOrWhiteSpace(co.DeletedByName) ? "غير محدد" : co.DeletedByName.Trim()
        }).ToList();
    }

    public async Task RestoreCaseAsync(int caseId, int? actorId = null)
    {
        _currentUserSession?.EnsureAdmin();
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var startedTransaction = context.Database.CurrentTransaction == null;
        await using var transaction = startedTransaction
            ? await context.Database.BeginTransactionAsync()
            : null;

        try
        {
            var deletedCase = await context.Cases
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(c => c.Id == caseId)
                ?? throw new KeyNotFoundException($"الشكوى رقم {caseId} غير موجودة.");

            if (!deletedCase.IsDeleted)
            {
                throw new InvalidOperationException("هذه الشكوى ليست محذوفة ولا تحتاج إلى استرجاع.");
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var resolvedActor = await CaseAuditSerializer.ResolveAuditActorAsync(
                context,
                _currentUserSession,
                actorId ?? _currentUserSession?.CurrentUserId);
            var previousDeletedAt = deletedCase.DeletedAt;
            var previousDeletedById = deletedCase.DeletedById;

            deletedCase.IsDeleted = false;
            deletedCase.DeletedAt = null;
            deletedCase.DeletedById = null;
            deletedCase.RowVersion += 1;

            if (resolvedActor != null)
            {
                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = deletedCase.Id,
                    ActionType = "استرجاع من سلة المحذوفات",
                    ActionDescription = $"تم استرجاع الشكوى رقم {CaseNumberHelper.GetDisplayNumber(deletedCase)} للعميل '{deletedCase.CustomerName}' من سلة المحذوفات بواسطة {resolvedActor.Name}",
                    PerformedById = resolvedActor.Id,
                    PerformedBy = null!,
                    PerformedByName = resolvedActor.Name,
                    Timestamp = now,
                    OldValues = JsonSerializer.Serialize(new
                    {
                        deletedCase.Id,
                        deletedCase.CaseNumber,
                        deletedCase.CustomerName,
                        IsDeleted = true,
                        DeletedAt = previousDeletedAt,
                        DeletedById = previousDeletedById
                    }, CaseAuditSerializer.ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(new
                    {
                        deletedCase.Id,
                        deletedCase.CaseNumber,
                        deletedCase.CustomerName,
                        IsDeleted = false,
                        RestoredAt = now,
                        RestoredById = resolvedActor.Id,
                        RestoredByName = resolvedActor.Name
                    }, CaseAuditSerializer.ReadableAuditJsonOptions)
                });
            }

            await context.SaveChangesAsync();

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        }
        catch (Exception ex)
        {
            await TransactionRollbackHelper.RollbackSafelyAsync(
                transaction,
                ex,
                nameof(RestoreCaseAsync),
                _loggingService);
            throw;
        }
    }

    public async Task RestoreCorrespondenceAsync(int correspondenceId, int? actorId = null)
    {
        _currentUserSession?.EnsureAdmin();
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var startedTransaction = context.Database.CurrentTransaction == null;
        await using var transaction = startedTransaction
            ? await context.Database.BeginTransactionAsync()
            : null;

        try
        {
            var deletedCorr = await context.Correspondences
                .IgnoreQueryFilters()
                .Include(co => co.Case)
                .FirstOrDefaultAsync(co => co.Id == correspondenceId)
                ?? throw new KeyNotFoundException($"المراسلة رقم {correspondenceId} غير موجودة.");

            if (!deletedCorr.IsDeleted)
            {
                throw new InvalidOperationException("هذه المراسلة ليست محذوفة ولا تحتاج إلى استرجاع.");
            }

            if (deletedCorr.Case == null || deletedCorr.Case.IsDeleted)
            {
                throw new InvalidOperationException(
                    "لا يمكن استرجاع هذه المراسلة لأن الشكوى المرتبطة بها موجودة حالياً في سلة المحذوفات. يرجى استرجاع الشكوى أولاً.");
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var resolvedActor = await CaseAuditSerializer.ResolveAuditActorAsync(
                context,
                _currentUserSession,
                actorId ?? _currentUserSession?.CurrentUserId);
            var previousDeletedAt = deletedCorr.DeletedAt;
            var previousDeletedById = deletedCorr.DeletedById;

            deletedCorr.IsDeleted = false;
            deletedCorr.DeletedAt = null;
            deletedCorr.DeletedById = null;

            if (resolvedActor != null)
            {
                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = deletedCorr.CaseId,
                    ActionType = "استرجاع مراسلة من سلة المحذوفات",
                    ActionDescription = $"تم استرجاع المراسلة رقم {deletedCorr.YearlySequenceNumber} من سلة المحذوفات بواسطة {resolvedActor.Name}",
                    PerformedById = resolvedActor.Id,
                    PerformedBy = null!,
                    PerformedByName = resolvedActor.Name,
                    Timestamp = now,
                    OldValues = JsonSerializer.Serialize(new
                    {
                        deletedCorr.Id,
                        deletedCorr.CaseId,
                        deletedCorr.YearlySequenceNumber,
                        IsDeleted = true,
                        DeletedAt = previousDeletedAt,
                        DeletedById = previousDeletedById
                    }, CaseAuditSerializer.ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(new
                    {
                        deletedCorr.Id,
                        deletedCorr.CaseId,
                        deletedCorr.YearlySequenceNumber,
                        IsDeleted = false,
                        RestoredAt = now,
                        RestoredById = resolvedActor.Id,
                        RestoredByName = resolvedActor.Name
                    }, CaseAuditSerializer.ReadableAuditJsonOptions)
                });
            }

            await context.SaveChangesAsync();

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        }
        catch (Exception ex)
        {
            await TransactionRollbackHelper.RollbackSafelyAsync(
                transaction,
                ex,
                nameof(RestoreCorrespondenceAsync),
                _loggingService);
            throw;
        }
    }

    public async Task<PermanentDeleteResult> PermanentDeleteCaseAsync(int caseId, int? actorId = null)
    {
        _currentUserSession?.EnsureAdmin();
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        var fileManager = GetFileManagerService();
        var managedPathsToDelete = new List<string>();
        int deletedCorrespondencesCount;
        int deletedAttachmentsCount;

        await using (var lease = await AcquireContextAsync())
        {
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var caseEntity = await context.Cases
                    .IgnoreQueryFilters()
                    .Include(c => c.Attachments)
                    .Include(c => c.Correspondences)
                    .FirstOrDefaultAsync(c => c.Id == caseId)
                    ?? throw new KeyNotFoundException($"الشكوى رقم {caseId} غير موجودة.");

                if (!caseEntity.IsDeleted)
                {
                    throw new InvalidOperationException(
                        "يجب نقل الشكوى إلى سلة المحذوفات أولاً قبل تنفيذ الحذف النهائي.");
                }

                deletedAttachmentsCount = caseEntity.Attachments.Count;
                deletedCorrespondencesCount = caseEntity.Correspondences.Count;

                // Collect managed physical paths BEFORE removing DB rows (never touch external linked paths)
                foreach (var attachment in caseEntity.Attachments)
                {
                    if (!string.IsNullOrWhiteSpace(attachment.FilePath) &&
                        fileManager.IsManagedAttachmentPath(attachment.FilePath))
                    {
                        managedPathsToDelete.Add(attachment.FilePath);
                    }
                }

                // Detach CaseId on any tracked AuditLogs in shared-context scenarios so EF never cascades deletion
                foreach (var trackedLog in context.ChangeTracker.Entries<AuditLog>()
                    .Where(e => e.Entity.CaseId == caseId))
                {
                    trackedLog.Entity.CaseId = null;
                    trackedLog.Entity.Case = null;
                }

                var oldValues = CaseAuditSerializer.SerializeCaseAuditSnapshot(caseEntity);
                var resolvedActor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (resolvedActor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "حذف نهائي",
                        ActionDescription = $"تم الحذف النهائي للشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} للعميل '{caseEntity.CustomerName}' من سلة المحذوفات بواسطة {resolvedActor.Name}",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = oldValues,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            DeletedCasesCount = 1,
                            DeletedCorrespondencesCount = deletedCorrespondencesCount,
                            DeletedAttachmentsCount = deletedAttachmentsCount
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                context.Cases.Remove(caseEntity);
                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(PermanentDeleteCaseAsync),
                    _loggingService);
                throw;
            }
        }

        // ONLY after DB transaction commits: physically delete managed attachment files & Case_{id} folder
        var (deletedFilesCount, warnings) = CleanupManagedFilesForDeletedCases(
            fileManager,
            new[] { caseId },
            managedPathsToDelete);

        return new PermanentDeleteResult
        {
            DeletedCasesCount = 1,
            DeletedCorrespondencesCount = deletedCorrespondencesCount,
            DeletedAttachmentsCount = deletedAttachmentsCount,
            DeletedPhysicalFilesCount = deletedFilesCount,
            FileCleanupWarnings = warnings
        };
    }

    public async Task PermanentDeleteCorrespondenceAsync(int correspondenceId, int? actorId = null)
    {
        _currentUserSession?.EnsureAdmin();
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var startedTransaction = context.Database.CurrentTransaction == null;
        await using var transaction = startedTransaction
            ? await context.Database.BeginTransactionAsync()
            : null;

        try
        {
            var corr = await context.Correspondences
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(co => co.Id == correspondenceId)
                ?? throw new KeyNotFoundException($"المراسلة رقم {correspondenceId} غير موجودة.");

            if (!corr.IsDeleted)
            {
                throw new InvalidOperationException(
                    "يجب نقل المراسلة إلى سلة المحذوفات أولاً قبل تنفيذ الحذف النهائي.");
            }

            var authorName = await context.Employees
                .AsNoTracking()
                .Where(e => e.Id == corr.CreatedById)
                .Select(e => e.Name)
                .FirstOrDefaultAsync();

            var oldSnapshot = JsonSerializer.Serialize(new
            {
                corr.Id,
                corr.CaseId,
                corr.CaseSequenceNumber,
                corr.YearlySequenceNumber,
                corr.ManualReferenceNumber,
                corr.Sender,
                corr.Receiver,
                corr.Subject,
                corr.MessageContent,
                corr.SentDate,
                corr.DateReceived,
                corr.ResponseContent,
                corr.ResponseDate,
                corr.CreatedById,
                AuthorName = authorName
            }, CaseAuditSerializer.ReadableAuditJsonOptions);

            var resolvedActor = await CaseAuditSerializer.ResolveAuditActorAsync(
                context,
                _currentUserSession,
                actorId ?? _currentUserSession?.CurrentUserId);

            // Detach CorrespondenceId on any tracked Attachments in shared-context scenarios so EF mirrors ON DELETE SET NULL cleanly
            foreach (var trackedAttachment in context.ChangeTracker.Entries<Attachment>()
                .Where(e => e.Entity.CorrespondenceId == correspondenceId))
            {
                trackedAttachment.Entity.CorrespondenceId = null;
                trackedAttachment.Entity.Correspondence = null;
            }

            context.Correspondences.Remove(corr);

            if (resolvedActor != null)
            {
                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = corr.CaseId,
                    ActionType = "حذف نهائي لمراسلة",
                    ActionDescription = $"تم الحذف النهائي للمراسلة رقم {corr.YearlySequenceNumber} من سلة المحذوفات بواسطة {resolvedActor.Name}",
                    PerformedById = resolvedActor.Id,
                    PerformedBy = null!,
                    PerformedByName = resolvedActor.Name,
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
                    OldValues = oldSnapshot,
                    NewValues = null
                });
            }

            await context.SaveChangesAsync();

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }
        }
        catch (Exception ex)
        {
            await TransactionRollbackHelper.RollbackSafelyAsync(
                transaction,
                ex,
                nameof(PermanentDeleteCorrespondenceAsync),
                _loggingService);
            throw;
        }
    }

    public async Task<PermanentDeleteResult> EmptyRecycleBinAsync(int? actorId = null)
    {
        _currentUserSession?.EnsureAdmin();
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        var fileManager = GetFileManagerService();
        var deletedCaseIds = new List<int>();
        var managedPathsToDelete = new List<string>();
        int deletedCasesCount = 0;
        int deletedCorrespondencesCount = 0;
        int deletedAttachmentsCount = 0;

        await using (var lease = await AcquireContextAsync())
        {
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var deletedCases = await context.Cases
                    .IgnoreQueryFilters()
                    .Include(c => c.Attachments)
                    .Include(c => c.Correspondences)
                    .Where(c => c.IsDeleted)
                    .ToListAsync();

                var deletedCaseIdSet = deletedCases.Select(c => c.Id).ToHashSet();

                var standaloneDeletedCorrs = await context.Correspondences
                    .IgnoreQueryFilters()
                    .Where(co => co.IsDeleted && !deletedCaseIdSet.Contains(co.CaseId))
                    .ToListAsync();

                if (deletedCases.Count == 0 && standaloneDeletedCorrs.Count == 0)
                {
                    return new PermanentDeleteResult();
                }

                deletedCasesCount = deletedCases.Count;
                deletedCorrespondencesCount = standaloneDeletedCorrs.Count + deletedCases.Sum(c => c.Correspondences.Count);
                deletedAttachmentsCount = deletedCases.Sum(c => c.Attachments.Count);

                foreach (var caseEntity in deletedCases)
                {
                    deletedCaseIds.Add(caseEntity.Id);
                    foreach (var attachment in caseEntity.Attachments)
                    {
                        if (!string.IsNullOrWhiteSpace(attachment.FilePath) &&
                            fileManager.IsManagedAttachmentPath(attachment.FilePath))
                        {
                            managedPathsToDelete.Add(attachment.FilePath);
                        }
                    }

                    foreach (var trackedLog in context.ChangeTracker.Entries<AuditLog>()
                        .Where(e => e.Entity.CaseId == caseEntity.Id))
                    {
                        trackedLog.Entity.CaseId = null;
                        trackedLog.Entity.Case = null;
                    }
                }

                var resolvedActor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (standaloneDeletedCorrs.Count > 0)
                {
                    var standaloneCorrIdSet = standaloneDeletedCorrs.Select(co => co.Id).ToHashSet();
                    foreach (var trackedAttachment in context.ChangeTracker.Entries<Attachment>()
                        .Where(e => e.Entity.CorrespondenceId.HasValue &&
                                    standaloneCorrIdSet.Contains(e.Entity.CorrespondenceId.Value)))
                    {
                        trackedAttachment.Entity.CorrespondenceId = null;
                        trackedAttachment.Entity.Correspondence = null;
                    }

                    context.Correspondences.RemoveRange(standaloneDeletedCorrs);
                }

                if (deletedCases.Count > 0)
                {
                    context.Cases.RemoveRange(deletedCases);
                }

                if (resolvedActor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "تفريغ سلة المحذوفات",
                        ActionDescription = $"تم تفريغ سلة المحذوفات نهائياً ({deletedCasesCount} شكوى، {deletedCorrespondencesCount} مراسلة، {deletedAttachmentsCount} مرفق) بواسطة {resolvedActor.Name}",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            DeletedCasesCount = deletedCasesCount,
                            DeletedCorrespondencesCount = deletedCorrespondencesCount,
                            DeletedAttachmentsCount = deletedAttachmentsCount
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(EmptyRecycleBinAsync),
                    _loggingService);
                throw;
            }
        }

        // ONLY after DB commit succeeds: delete managed files & Case_{id} folders
        var (deletedFilesCount, warnings) = CleanupManagedFilesForDeletedCases(
            fileManager,
            deletedCaseIds,
            managedPathsToDelete);

        return new PermanentDeleteResult
        {
            DeletedCasesCount = deletedCasesCount,
            DeletedCorrespondencesCount = deletedCorrespondencesCount,
            DeletedAttachmentsCount = deletedAttachmentsCount,
            DeletedPhysicalFilesCount = deletedFilesCount,
            FileCleanupWarnings = warnings
        };
    }

    private static (int DeletedFilesCount, List<string> Warnings) CleanupManagedFilesForDeletedCases(
        IFileManagerService fileManager,
        IEnumerable<int> caseIds,
        IEnumerable<string> managedAttachmentPaths)
    {
        var warnings = new List<string>();
        int deletedFilesCount = 0;

        foreach (var storedPath in managedAttachmentPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (fileManager.DeleteManagedFile(storedPath))
                {
                    deletedFilesCount++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"تعذر حذف الملف '{Path.GetFileName(storedPath)}': {ex.Message}");
            }
        }

        foreach (var caseId in caseIds.Distinct())
        {
            try
            {
                fileManager.DeleteManagedCaseFolder(caseId, out var folderWarnings);
                if (folderWarnings.Count > 0)
                {
                    warnings.AddRange(folderWarnings);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                warnings.Add($"تعذر حذف مجلد Case_{caseId}: {ex.Message}");
            }
        }

        return (deletedFilesCount, warnings);
    }
}
