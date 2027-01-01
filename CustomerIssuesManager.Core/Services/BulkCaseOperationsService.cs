using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Admin-only transactional bulk complaint operations service.
/// Strictly enforces Admin RBAC, mutates tracked entities so <see cref="AppDbContext"/> automatically
/// keeps <see cref="Case.NormalizedSearchText"/> and <see cref="Case.NormalizedSubscriberDigits"/> in sync,
/// and records both per-complaint and batch-summary <see cref="AuditLog"/> entries.
/// </summary>
public sealed class BulkCaseOperationsService : IBulkCaseOperationsService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public BulkCaseOperationsService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession currentUserSession,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<BulkCaseOperationResult> BulkUpdateStatusAsync(
        IReadOnlyCollection<int> caseIds,
        string newStatus,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        var trimmedStatus = newStatus?.Trim() ?? string.Empty;
        var matchedStatus = CaseStatuses.All.FirstOrDefault(s => string.Equals(s, trimmedStatus, StringComparison.Ordinal));
        if (matchedStatus == null)
        {
            throw new ArgumentException($"حالة الشكوى '{newStatus}' غير معتمدة في النظام.", nameof(newStatus));
        }

        return ExecuteBulkAsync(
            caseIds,
            BulkCaseActionKind.UpdateStatus,
            actionArabicLabel: "تغيير حالة الشكاوى جماعياً",
            perCaseActionType: "تعديل جماعي - تغيير الحالة",
            summaryActionType: "عملية جماعية - تغيير الحالة",
            targetValueDisplay: matchedStatus,
            validateTargetAsync: (_, _) => Task.FromResult<object?>(matchedStatus),
            applyToCase: (caseEntity, _, actor, now, batchId) =>
            {
                var oldStatus = caseEntity.Status;
                var oldSolvedDate = caseEntity.SolvedDate;
                var oldSolvedById = caseEntity.SolvedById;

                DateTime? newSolvedDate;
                int? newSolvedById;

                if (CaseStatuses.IsTerminal(matchedStatus))
                {
                    newSolvedDate = CaseAuditSerializer.IsValidDate(oldSolvedDate) ? oldSolvedDate : now;
                    newSolvedById = oldSolvedById is int existingSolver && existingSolver > 0
                        ? existingSolver
                        : actor.Id;
                }
                else
                {
                    newSolvedDate = null;
                    newSolvedById = null;
                }

                if (string.Equals(oldStatus, matchedStatus, StringComparison.Ordinal) &&
                    oldSolvedDate == newSolvedDate &&
                    oldSolvedById == newSolvedById)
                {
                    return (false, null);
                }

                var oldValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    Status = oldStatus,
                    SolvedDate = oldSolvedDate,
                    SolvedById = oldSolvedById
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                caseEntity.Status = matchedStatus;
                caseEntity.SolvedDate = newSolvedDate;
                caseEntity.SolvedById = newSolvedById;
                caseEntity.ModifiedDate = now;
                caseEntity.ModifiedById = actor.Id;
                caseEntity.RowVersion += 1;

                var newValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    Status = caseEntity.Status,
                    SolvedDate = caseEntity.SolvedDate,
                    SolvedById = caseEntity.SolvedById
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                var audit = new AuditLog
                {
                    CaseId = caseEntity.Id,
                    ActionType = "تعديل جماعي - تغيير الحالة",
                    ActionDescription = $"تغيير حالة الشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} من '{oldStatus}' إلى '{matchedStatus}' (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                return (true, audit);
            },
            progress,
            cancellationToken);
    }

    public Task<BulkCaseOperationResult> BulkAssignEmployeeAsync(
        IReadOnlyCollection<int> caseIds,
        int? responsibleEmployeeId,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        return ExecuteBulkAsync(
            caseIds,
            BulkCaseActionKind.AssignEmployee,
            actionArabicLabel: responsibleEmployeeId.HasValue
                ? "تعيين الموظف المسؤول جماعياً"
                : "إلغاء تعيين الموظف المسؤول جماعياً",
            perCaseActionType: "تعديل جماعي - الموظف المسؤول",
            summaryActionType: "عملية جماعية - تعيين الموظف المسؤول",
            targetValueDisplay: null,
            validateTargetAsync: async (context, ct) =>
            {
                var employees = await context.Employees
                    .AsNoTracking()
                    .ToDictionaryAsync(e => e.Id, ct);

                Employee? targetEmployee = null;
                if (responsibleEmployeeId.HasValue)
                {
                    if (!employees.TryGetValue(responsibleEmployeeId.Value, out targetEmployee))
                    {
                        throw new ArgumentException($"الموظف رقم {responsibleEmployeeId.Value} غير موجود.", nameof(responsibleEmployeeId));
                    }

                    if (!targetEmployee.IsActive)
                    {
                        throw new ArgumentException($"لا يمكن تعيين الشكاوى للموظف '{targetEmployee.Name}' لأنه غير نشط حالياً.", nameof(responsibleEmployeeId));
                    }
                }

                return new AssignTargetContext(targetEmployee, employees);
            },
            applyToCase: (caseEntity, targetObj, actor, now, batchId) =>
            {
                var target = (AssignTargetContext)targetObj!;
                var targetId = target.TargetEmployee?.Id;

                if (caseEntity.ResponsibleEmployeeId == targetId)
                {
                    return (false, null);
                }

                var oldId = caseEntity.ResponsibleEmployeeId;
                var oldName = oldId.HasValue && target.EmployeeMap.TryGetValue(oldId.Value, out var oldEmp)
                    ? oldEmp.Name
                    : "غير محدد";
                var newName = target.TargetEmployee?.Name ?? "غير محدد";

                var oldValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    ResponsibleEmployeeId = oldId,
                    ResponsibleEmployeeName = oldName
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                caseEntity.ResponsibleEmployeeId = targetId;
                caseEntity.ModifiedDate = now;
                caseEntity.ModifiedById = actor.Id;
                caseEntity.RowVersion += 1;

                var newValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    ResponsibleEmployeeId = targetId,
                    ResponsibleEmployeeName = newName
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                var audit = new AuditLog
                {
                    CaseId = caseEntity.Id,
                    ActionType = "تعديل جماعي - الموظف المسؤول",
                    ActionDescription = $"تغيير الموظف المسؤول للشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} من '{oldName}' إلى '{newName}' (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                return (true, audit);
            },
            progress,
            cancellationToken,
            resolveTargetDisplay: targetObj =>
                ((AssignTargetContext)targetObj!).TargetEmployee?.Name ?? "غير محدد (إلغاء التعيين)");
    }

    public Task<BulkCaseOperationResult> BulkUpdateCategoryAsync(
        IReadOnlyCollection<int> caseIds,
        int categoryId,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        if (categoryId <= 0)
        {
            throw new ArgumentException("يرجى اختيار تصنيف صالح للشكاوى.", nameof(categoryId));
        }

        return ExecuteBulkAsync(
            caseIds,
            BulkCaseActionKind.UpdateCategory,
            actionArabicLabel: "تغيير تصنيف الشكاوى جماعياً",
            perCaseActionType: "تعديل جماعي - تغيير التصنيف",
            summaryActionType: "عملية جماعية - تغيير التصنيف",
            targetValueDisplay: null,
            validateTargetAsync: async (context, ct) =>
            {
                var categories = await context.IssueCategories
                    .AsNoTracking()
                    .ToDictionaryAsync(c => c.Id, ct);

                if (!categories.TryGetValue(categoryId, out var targetCategory))
                {
                    throw new ArgumentException($"التصنيف رقم {categoryId} غير موجود.", nameof(categoryId));
                }

                if (!targetCategory.IsActive)
                {
                    throw new ArgumentException($"لا يمكن نقل الشكاوى إلى التصنيف '{targetCategory.CategoryName}' لأنه غير نشط حالياً.", nameof(categoryId));
                }

                return new CategoryTargetContext(targetCategory, categories);
            },
            applyToCase: (caseEntity, targetObj, actor, now, batchId) =>
            {
                var target = (CategoryTargetContext)targetObj!;
                if (caseEntity.CategoryId == target.TargetCategory.Id)
                {
                    return (false, null);
                }

                var oldCategoryId = caseEntity.CategoryId;
                var oldCategoryName = target.CategoryMap.TryGetValue(oldCategoryId, out var oldCat)
                    ? oldCat.CategoryName
                    : $"#{oldCategoryId}";
                var newCategoryName = target.TargetCategory.CategoryName;

                var oldValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    CategoryId = oldCategoryId,
                    CategoryName = oldCategoryName
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                caseEntity.CategoryId = target.TargetCategory.Id;
                caseEntity.ModifiedDate = now;
                caseEntity.ModifiedById = actor.Id;
                caseEntity.RowVersion += 1;

                var newValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    CategoryId = target.TargetCategory.Id,
                    CategoryName = newCategoryName
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                var audit = new AuditLog
                {
                    CaseId = caseEntity.Id,
                    ActionType = "تعديل جماعي - تغيير التصنيف",
                    ActionDescription = $"تغيير تصنيف الشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} من '{oldCategoryName}' إلى '{newCategoryName}' (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                return (true, audit);
            },
            progress,
            cancellationToken,
            resolveTargetDisplay: targetObj => ((CategoryTargetContext)targetObj!).TargetCategory.CategoryName);
    }

    public Task<BulkCaseOperationResult> BulkUpdatePriorityAsync(
        IReadOnlyCollection<int> caseIds,
        string newPriority,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        var trimmedPriority = newPriority?.Trim() ?? string.Empty;
        var matchedPriority = CasePriorities.All.FirstOrDefault(p => string.Equals(p, trimmedPriority, StringComparison.Ordinal));
        if (matchedPriority == null)
        {
            throw new ArgumentException($"أولوية الشكوى '{newPriority}' غير معتمدة في النظام.", nameof(newPriority));
        }

        return ExecuteBulkAsync(
            caseIds,
            BulkCaseActionKind.UpdatePriority,
            actionArabicLabel: "تغيير أولوية الشكاوى جماعياً",
            perCaseActionType: "تعديل جماعي - تغيير الأولوية",
            summaryActionType: "عملية جماعية - تغيير الأولوية",
            targetValueDisplay: matchedPriority,
            validateTargetAsync: (_, _) => Task.FromResult<object?>(matchedPriority),
            applyToCase: (caseEntity, _, actor, now, batchId) =>
            {
                var oldPriority = CasePriorities.Normalize(caseEntity.Priority);
                if (string.Equals(oldPriority, matchedPriority, StringComparison.Ordinal))
                {
                    return (false, null);
                }

                var oldValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    Priority = oldPriority
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                caseEntity.Priority = matchedPriority;
                caseEntity.ModifiedDate = now;
                caseEntity.ModifiedById = actor.Id;
                caseEntity.RowVersion += 1;

                var newValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    Priority = matchedPriority
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                var audit = new AuditLog
                {
                    CaseId = caseEntity.Id,
                    ActionType = "تعديل جماعي - تغيير الأولوية",
                    ActionDescription = $"تغيير أولوية الشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} من '{oldPriority}' إلى '{matchedPriority}' (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                return (true, audit);
            },
            progress,
            cancellationToken);
    }

    public Task<BulkCaseOperationResult> BulkSoftDeleteAsync(
        IReadOnlyCollection<int> caseIds,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        return ExecuteBulkAsync(
            caseIds,
            BulkCaseActionKind.SoftDelete,
            actionArabicLabel: "نقل الشكاوى جماعياً إلى سلة المحذوفات",
            perCaseActionType: "نقل إلى سلة المحذوفات",
            summaryActionType: "عملية جماعية - نقل إلى سلة المحذوفات",
            targetValueDisplay: "سلة المحذوفات",
            validateTargetAsync: (_, _) => Task.FromResult<object?>(null),
            applyToCase: (caseEntity, _, actor, now, batchId) =>
            {
                if (caseEntity.IsDeleted)
                {
                    return (false, null);
                }

                var oldSnapshot = CaseAuditSerializer.SerializeCaseAuditSnapshot(caseEntity);

                // Non-destructive soft-delete: CaseNumber, SequenceCounters, and managed attachment files stay intact
                caseEntity.IsDeleted = true;
                caseEntity.DeletedAt = now;
                caseEntity.DeletedById = actor.Id;
                caseEntity.ModifiedDate = now;
                caseEntity.ModifiedById = actor.Id;
                caseEntity.RowVersion += 1;

                var newValuesJson = JsonSerializer.Serialize(new
                {
                    BatchId = batchId,
                    caseEntity.Id,
                    caseEntity.CaseNumber,
                    caseEntity.CustomerName,
                    IsDeleted = true,
                    DeletedAt = now,
                    DeletedById = actor.Id,
                    DeletedByName = actor.Name
                }, CaseAuditSerializer.ReadableAuditJsonOptions);

                var audit = new AuditLog
                {
                    CaseId = caseEntity.Id,
                    ActionType = "نقل إلى سلة المحذوفات",
                    ActionDescription = $"تم نقل الشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} للعميل '{caseEntity.CustomerName}' إلى سلة المحذوفات جماعياً (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = oldSnapshot,
                    NewValues = newValuesJson
                };

                return (true, audit);
            },
            progress,
            cancellationToken);
    }

    private async Task<BulkCaseOperationResult> ExecuteBulkAsync(
        IReadOnlyCollection<int> caseIds,
        BulkCaseActionKind actionKind,
        string actionArabicLabel,
        string perCaseActionType,
        string summaryActionType,
        string? targetValueDisplay,
        Func<AppDbContext, CancellationToken, Task<object?>> validateTargetAsync,
        Func<Case, object?, Employee, DateTime, string, (bool Modified, AuditLog? Audit)> applyToCase,
        IProgress<BulkCaseOperationProgress>? progress,
        CancellationToken cancellationToken,
        Func<object?, string>? resolveTargetDisplay = null)
    {
        ArgumentNullException.ThrowIfNull(caseIds);
        cancellationToken.ThrowIfCancellationRequested();

        var distinctIds = caseIds
            .Where(id => id > 0)
            .Distinct()
            .ToList();

        if (distinctIds.Count == 0)
        {
            throw new ArgumentException("يرجى تحديد شكوى واحدة على الأقل لتنفيذ العملية الجماعية.", nameof(caseIds));
        }

        var actorId = CaseAuditSerializer.ResolveAuthenticatedActorId(_currentUserSession, 0);

        string lockKey;
        await using (var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        }

        var dbLock = CaseDatabaseLocks.BulkOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var actor = await context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == actorId, cancellationToken)
                ?? throw new UnauthorizedAccessException("تعذر التحقق من حساب المدير المنفذ للعملية.");

            var targetContext = await validateTargetAsync(context, cancellationToken);
            var resolvedTargetDisplay = targetValueDisplay ?? resolveTargetDisplay?.Invoke(targetContext) ?? string.Empty;

            var now = _timeProvider.GetLocalNow().DateTime;
            var batchId = $"BULK-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

            progress?.Report(new BulkCaseOperationProgress
            {
                ProcessedCount = 0,
                TotalCount = distinctIds.Count,
                StageMessage = "جاري تجهيز الشكاوى المحددة..."
            });

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                // Batched large-ID loading (Do-Not-Rebuild §1: avoids SQLite parameter limit)
                var loadedCases = new List<Case>(distinctIds.Count);
                foreach (var batch in distinctIds.Chunk(CaseSequenceHelper.IdQueryBatchSize))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var batchCases = await context.Cases
                        .Where(c => batch.Contains(c.Id))
                        .ToListAsync(cancellationToken);
                    loadedCases.AddRange(batchCases);
                }

                var notFoundCount = distinctIds.Count - loadedCases.Count;
                var updatedCount = 0;
                var skippedCount = 0;
                var affectedIds = new List<int>(loadedCases.Count);
                var auditLogs = new List<AuditLog>(loadedCases.Count + 1);

                for (int i = 0; i < loadedCases.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var caseEntity = loadedCases[i];
                    var (modified, auditLog) = applyToCase(caseEntity, targetContext, actor, now, batchId);

                    if (modified)
                    {
                        updatedCount++;
                        affectedIds.Add(caseEntity.Id);
                        if (auditLog != null)
                        {
                            auditLogs.Add(auditLog);
                        }
                    }
                    else
                    {
                        skippedCount++;
                    }

                    if ((i + 1) % 25 == 0 || i == loadedCases.Count - 1)
                    {
                        progress?.Report(new BulkCaseOperationProgress
                        {
                            ProcessedCount = i + 1,
                            TotalCount = distinctIds.Count,
                            StageMessage = $"جاري تطبيق العملية ({i + 1} من {loadedCases.Count})..."
                        });
                    }
                }

                if (updatedCount > 0)
                {
                    var summaryDescription =
                        $"{actionArabicLabel}: تم تحديث {updatedCount} شكوى" +
                        (skippedCount > 0 ? $"، وتخطي {skippedCount} بدون تغيير" : string.Empty) +
                        (notFoundCount > 0 ? $"، ولم يُعثر على {notFoundCount}" : string.Empty) +
                        $" — القيمة المستهدفة: {resolvedTargetDisplay} (دفعة {batchId})";

                    auditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = summaryActionType,
                        ActionDescription = summaryDescription,
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            BatchId = batchId,
                            BulkActionType = actionArabicLabel,
                            TargetValue = resolvedTargetDisplay,
                            RequestedCount = distinctIds.Count,
                            UpdatedCount = updatedCount,
                            SkippedCount = skippedCount,
                            NotFoundCount = notFoundCount
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });

                    context.AuditLogs.AddRange(auditLogs);
                    cancellationToken.ThrowIfCancellationRequested();
                    await context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                var resultSummary = updatedCount > 0
                    ? $"تم تنفيذ «{actionArabicLabel}» بنجاح على {updatedCount} شكوى" +
                      (skippedCount > 0 ? $" (تم تخطي {skippedCount} شكوى كانت تحمل نفس القيمة بالفعل)" : string.Empty) +
                      (notFoundCount > 0 ? $" (غير موجودة/محذوفة مسبقاً: {notFoundCount})" : string.Empty) + "."
                    : $"لم يلزم تعديل أي شكوى (تطابقت {skippedCount} شكوى مع القيمة الحالية" +
                      (notFoundCount > 0 ? $"، وغير موجودة: {notFoundCount}" : string.Empty) + ").";

                return new BulkCaseOperationResult
                {
                    BatchId = batchId,
                    ActionKind = actionKind,
                    ActionArabicLabel = actionArabicLabel,
                    RequestedCount = distinctIds.Count,
                    UpdatedCount = updatedCount,
                    SkippedCount = skippedCount,
                    NotFoundCount = notFoundCount,
                    SummaryMessage = resultSummary,
                    AffectedCaseIds = affectedIds
                };
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    $"{nameof(BulkCaseOperationsService)}.{actionKind}",
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    private sealed record AssignTargetContext(
        Employee? TargetEmployee,
        Dictionary<int, Employee> EmployeeMap);

    private sealed record CategoryTargetContext(
        IssueCategory TargetCategory,
        Dictionary<int, IssueCategory> CategoryMap);
}
