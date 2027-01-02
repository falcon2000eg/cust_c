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
/// خدمة إدارة السجل الزمني لإجراءات الشكاوى (CaseAction Timeline) بشكل معزول تماماً عن WPF
/// مع توثيق كامل في AuditLogs وحماية المعاملات عبر TransactionRollbackHelper.
/// </summary>
public sealed class CaseActionService : ICaseActionService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public CaseActionService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession? currentUserSession = null,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession;
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<CaseAction>> GetActionsByCaseIdAsync(
        int caseId,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            return new List<CaseAction>();
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.CaseActions
            .AsNoTracking()
            .Include(a => a.PerformedBy)
            .Where(a => a.CaseId == caseId)
            .OrderByDescending(a => a.ActionDate)
            .ThenByDescending(a => a.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<CaseAction> AddActionAsync(
        int caseId,
        DateTime actionDate,
        string actionType,
        string notes,
        int? performedByEmployeeId = null,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(caseId));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);
        var (normalizedType, normalizedNotes, normalizedDate) = ValidateActionInput(actionDate, actionType, notes);

        string lockKey;
        await using (var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        }

        var dbLock = CaseDatabaseLocks.CaseActionOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var targetCase = await context.Cases
                    .AsNoTracking()
                    .Select(c => new { c.Id, c.CaseNumber, c.CustomerName })
                    .FirstOrDefaultAsync(c => c.Id == caseId, cancellationToken);

                if (targetCase == null)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {caseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession?.CurrentUserId);

                int? resolvedPerformerId = performedByEmployeeId ?? actor?.Id;
                Employee? performer = null;
                if (resolvedPerformerId.HasValue)
                {
                    if (resolvedPerformerId.Value <= 0)
                    {
                        throw new ArgumentException("الموظف المنفذ غير صالح.", nameof(performedByEmployeeId));
                    }

                    performer = await context.Employees
                        .AsNoTracking()
                        .FirstOrDefaultAsync(e => e.Id == resolvedPerformerId.Value, cancellationToken)
                        ?? throw new ArgumentException($"الموظف المنفذ رقم {resolvedPerformerId.Value} غير موجود.", nameof(performedByEmployeeId));
                }

                var now = _timeProvider.GetLocalNow().DateTime;
                var action = new CaseAction
                {
                    CaseId = caseId,
                    ActionDate = normalizedDate,
                    ActionType = normalizedType,
                    Notes = normalizedNotes,
                    PerformedByEmployeeId = performer?.Id,
                    CreatedDate = now,
                    ModifiedDate = null,
                    IsDeleted = false
                };

                context.CaseActions.Add(action);
                await context.SaveChangesAsync(cancellationToken);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = "إضافة إجراء زمني",
                        ActionDescription = $"تمت إضافة إجراء ({normalizedType}) في السجل الزمني للشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = null,
                        NewValues = SerializeActionAuditSnapshot(action, performer?.Name)
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                action.PerformedBy = performer;
                return action;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(AddActionAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<CaseAction> UpdateActionAsync(
        int actionId,
        DateTime actionDate,
        string actionType,
        string notes,
        int? performedByEmployeeId = null,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (actionId <= 0)
        {
            throw new ArgumentException("معرّف الإجراء غير صالح.", nameof(actionId));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        string lockKey;
        await using (var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        }

        var dbLock = CaseDatabaseLocks.CaseActionOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var existing = await context.CaseActions
                    .Include(a => a.PerformedBy)
                    .FirstOrDefaultAsync(a => a.Id == actionId, cancellationToken)
                    ?? throw new KeyNotFoundException($"الإجراء رقم {actionId} غير موجود.");

                var (normalizedType, normalizedNotes, normalizedDate) = ValidateActionInput(
                    actionDate,
                    actionType,
                    notes,
                    originalStoredDate: existing.ActionDate);

                Employee? performer = existing.PerformedBy;
                int? targetPerformerId = performedByEmployeeId;
                if (targetPerformerId.HasValue)
                {
                    if (targetPerformerId.Value <= 0)
                    {
                        throw new ArgumentException("الموظف المنفذ غير صالح.", nameof(performedByEmployeeId));
                    }

                    if (performer == null || performer.Id != targetPerformerId.Value)
                    {
                        performer = await context.Employees
                            .AsNoTracking()
                            .FirstOrDefaultAsync(e => e.Id == targetPerformerId.Value, cancellationToken)
                            ?? throw new ArgumentException($"الموظف المنفذ رقم {targetPerformerId.Value} غير موجود.", nameof(performedByEmployeeId));
                    }
                }
                else
                {
                    performer = null;
                }

                var oldSnapshot = SerializeActionAuditSnapshot(existing, existing.PerformedBy?.Name);
                var now = _timeProvider.GetLocalNow().DateTime;

                existing.ActionDate = normalizedDate;
                existing.ActionType = normalizedType;
                existing.Notes = normalizedNotes;
                existing.PerformedByEmployeeId = performer?.Id;
                existing.PerformedBy = null;
                existing.ModifiedDate = now;

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = existing.CaseId,
                        ActionType = "تعديل إجراء زمني",
                        ActionDescription = $"تم تعديل إجراء ({normalizedType}) في السجل الزمني للشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeActionAuditSnapshot(existing, performer?.Name)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);

                if (transaction != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }

                existing.PerformedBy = performer;
                return existing;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(UpdateActionAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task DeleteActionAsync(
        int actionId,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (actionId <= 0)
        {
            throw new ArgumentException("معرّف الإجراء غير صالح.", nameof(actionId));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        string lockKey;
        await using (var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        }

        var dbLock = CaseDatabaseLocks.CaseActionOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync(cancellationToken)
                : null;

            try
            {
                var existing = await context.CaseActions
                    .Include(a => a.PerformedBy)
                    .FirstOrDefaultAsync(a => a.Id == actionId, cancellationToken)
                    ?? throw new KeyNotFoundException($"الإجراء رقم {actionId} غير موجود.");

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeActionAuditSnapshot(existing, existing.PerformedBy?.Name);

                existing.IsDeleted = true;
                existing.ModifiedDate = now;
                existing.PerformedBy = null;

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = existing.CaseId,
                        ActionType = "حذف إجراء زمني",
                        ActionDescription = $"تم حذف إجراء ({existing.ActionType}) من السجل الزمني للشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            existing.Id,
                            existing.CaseId,
                            IsDeleted = true,
                            DeletedAt = now
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);

                if (transaction != null)
                {
                    await transaction.CommitAsync(cancellationToken);
                }
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(DeleteActionAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    private (string ActionType, string Notes, DateTime ActionDate) ValidateActionInput(
        DateTime actionDate,
        string actionType,
        string notes,
        DateTime? originalStoredDate = null)
    {
        var trimmedType = actionType?.Trim() ?? string.Empty;
        if (!CaseActionTypes.IsValid(trimmedType))
        {
            throw new ArgumentException("يرجى اختيار نوع إجراء معتمد من القائمة.", nameof(actionType));
        }

        var trimmedNotes = notes?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedNotes))
        {
            throw new ArgumentException("يرجى إدخال تفاصيل وملاحظات الإجراء.", nameof(notes));
        }

        if (trimmedNotes.Length > CaseAction.MaxNotesLength)
        {
            throw new ArgumentException(
                $"ملاحظات الإجراء لا يمكن أن تزيد عن {CaseAction.MaxNotesLength} حرف.",
                nameof(notes));
        }

        var resolvedDate = actionDate == default || actionDate.Year <= CaseAuditSerializer.MinEffectiveYear
            ? _timeProvider.GetLocalNow().DateTime
            : actionDate;

        var futureCheck = CaseDateValidator.ValidateNotFutureDate(
            resolvedDate,
            "تاريخ الإجراء",
            originalStoredValue: originalStoredDate,
            today: _timeProvider.GetLocalNow().Date);
        if (!futureCheck.IsValid)
        {
            throw new ArgumentException(futureCheck.ErrorMessage, nameof(actionDate));
        }

        return (trimmedType, trimmedNotes, resolvedDate);
    }

    private static string SerializeActionAuditSnapshot(CaseAction action, string? performedByName)
    {
        return JsonSerializer.Serialize(new
        {
            action.Id,
            action.CaseId,
            action.ActionDate,
            action.ActionType,
            action.Notes,
            action.PerformedByEmployeeId,
            PerformedByName = performedByName,
            action.IsDeleted
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
    }
}
