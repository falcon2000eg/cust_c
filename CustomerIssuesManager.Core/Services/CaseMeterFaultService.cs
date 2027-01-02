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
/// خدمة إدارة أعطال العداد (1:N) مع التحقق من التداخل، منع أكثر من عطل مستمر واحد،
/// احترام العناصر المعطّلة في القوائم المرجعية عند تعديل السجلات السابقة، والتدقيق الكامل.
/// </summary>
public sealed class CaseMeterFaultService : ICaseMeterFaultService
{
    public const string ActionMeterFaultCreated = "MeterFaultCreated";
    public const string ActionMeterFaultUpdated = "MeterFaultUpdated";
    public const string ActionMeterFaultDeleted = "MeterFaultDeleted";

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggingService? _loggingService;

    public CaseMeterFaultService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null,
        ILoggingService? loggingService = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _loggingService = loggingService;
    }

    public async Task<CaseMeterFaultsOverviewDto> GetFaultsForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            return new CaseMeterFaultsOverviewDto { CaseId = caseId };
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.CaseMeterFaults
            .AsNoTracking()
            .Include(f => f.FaultType)
            .Where(f => f.CaseId == caseId)
            .OrderBy(f => f.FaultStartDate)
            .ThenBy(f => f.Id)
            .ToListAsync(cancellationToken);

        var today = _timeProvider.GetLocalNow().Date;
        var dtos = new List<CaseMeterFaultDto>(rows.Count);
        int totalDays = 0;
        bool hasOngoing = false;

        foreach (var row in rows)
        {
            var dto = MapToDto(row, row.FaultType, today);
            dtos.Add(dto);
            totalDays += dto.FaultDays;
            if (dto.IsOngoing)
            {
                hasOngoing = true;
            }
        }

        return new CaseMeterFaultsOverviewDto
        {
            CaseId = caseId,
            Faults = dtos,
            TotalFaultDays = totalDays,
            HasOngoingFault = hasOngoing
        };
    }

    public async Task<CaseMeterFaultDto> AddFaultAsync(
        int caseId,
        SaveCaseMeterFaultRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(caseId));
        }

        ArgumentNullException.ThrowIfNull(request);
        if (request.FaultTypeId <= 0)
        {
            throw new ArgumentException("يرجى اختيار نوع عطل العداد.", nameof(request));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);
        var normalizedNotes = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.Notes,
            CaseMeterFault.MaxNotesLength,
            "ملاحظات العطل");

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var caseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == caseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {caseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var faultType = await context.MeterFaultTypes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(ft => ft.Id == request.FaultTypeId, cancellationToken)
                    ?? throw new ArgumentException("نوع عطل العداد المحدد غير موجود.", nameof(request));

                if (!faultType.IsActive)
                {
                    throw new InvalidOperationException(
                        $"نوع العطل «{faultType.Name}» غير نشط ولا يمكن اختياره لعطل جديد.");
                }

                var existingIntervals = await context.CaseMeterFaults
                    .AsNoTracking()
                    .Where(f => f.CaseId == caseId)
                    .Select(f => new MeterFaultInterval(f.Id, f.FaultStartDate, f.MeterReturnDate))
                    .ToListAsync(cancellationToken);

                var now = _timeProvider.GetLocalNow().DateTime;
                var today = now.Date;
                var startDate = request.FaultStartDate.Date;
                DateTime? returnDate = request.MeterReturnDate?.Date;
                DateTime? billingFrom = CaseAuditSerializer.NormalizeOptionalDate(request.BillingPeriodFrom)?.Date;
                DateTime? billingTo = CaseAuditSerializer.NormalizeOptionalDate(request.BillingPeriodTo)?.Date;

                var validation = CaseMeterFaultCalculator.ValidateFault(
                    startDate,
                    returnDate,
                    billingFrom,
                    billingTo,
                    today,
                    existingIntervals,
                    excludeFaultId: null);
                if (!validation.IsValid)
                {
                    throw new ArgumentException(validation.ErrorMessage, nameof(request));
                }

                var entity = new CaseMeterFault
                {
                    CaseId = caseId,
                    FaultTypeId = faultType.Id,
                    FaultStartDate = startDate,
                    MeterReturnDate = returnDate,
                    BillingPeriodFrom = billingFrom,
                    BillingPeriodTo = billingTo,
                    Notes = normalizedNotes,
                    CreatedDate = now,
                    ModifiedDate = null,
                    IsDeleted = false
                };

                context.CaseMeterFaults.Add(entity);
                await context.SaveChangesAsync(cancellationToken);

                var dto = MapToDto(entity, faultType, today);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = ActionMeterFaultCreated,
                        ActionDescription = $"تمت إضافة عطل عداد ({faultType.Name}) للشكوى بتاريخ بداية {DateDisplayFormatter.FormatDate(startDate)} بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = null,
                        NewValues = SerializeFaultAuditSnapshot(entity, faultType.Name, dto.FaultDays)
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return dto;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(AddFaultAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<CaseMeterFaultDto> UpdateFaultAsync(
        int faultId,
        SaveCaseMeterFaultRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (faultId <= 0)
        {
            throw new ArgumentException("معرّف عطل العداد غير صالح.", nameof(faultId));
        }

        ArgumentNullException.ThrowIfNull(request);
        if (request.FaultTypeId <= 0)
        {
            throw new ArgumentException("يرجى اختيار نوع عطل العداد.", nameof(request));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);
        var normalizedNotes = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.Notes,
            CaseMeterFault.MaxNotesLength,
            "ملاحظات العطل");

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var existing = await context.CaseMeterFaults
                    .FirstOrDefaultAsync(f => f.Id == faultId, cancellationToken)
                    ?? throw new KeyNotFoundException($"سجل عطل العداد رقم {faultId} غير موجود أو أن الشكوى محذوفة.");

                var caseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == existing.CaseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {existing.CaseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var previousFaultTypeName = await context.MeterFaultTypes
                    .AsNoTracking()
                    .Where(ft => ft.Id == existing.FaultTypeId)
                    .Select(ft => ft.Name)
                    .FirstOrDefaultAsync(cancellationToken);

                var targetFaultType = await context.MeterFaultTypes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(ft => ft.Id == request.FaultTypeId, cancellationToken)
                    ?? throw new ArgumentException("نوع عطل العداد المحدد غير موجود.", nameof(request));

                if (request.FaultTypeId != existing.FaultTypeId && !targetFaultType.IsActive)
                {
                    throw new InvalidOperationException(
                        $"نوع العطل «{targetFaultType.Name}» غير نشط ولا يمكن تعيينه عند التعديل.");
                }

                var existingIntervals = await context.CaseMeterFaults
                    .AsNoTracking()
                    .Where(f => f.CaseId == existing.CaseId)
                    .Select(f => new MeterFaultInterval(f.Id, f.FaultStartDate, f.MeterReturnDate))
                    .ToListAsync(cancellationToken);

                var now = _timeProvider.GetLocalNow().DateTime;
                var today = now.Date;
                var startDate = request.FaultStartDate.Date;
                DateTime? returnDate = request.MeterReturnDate?.Date;
                DateTime? billingFrom = CaseAuditSerializer.NormalizeOptionalDate(request.BillingPeriodFrom)?.Date;
                DateTime? billingTo = CaseAuditSerializer.NormalizeOptionalDate(request.BillingPeriodTo)?.Date;

                var validation = CaseMeterFaultCalculator.ValidateFault(
                    startDate,
                    returnDate,
                    billingFrom,
                    billingTo,
                    today,
                    existingIntervals,
                    excludeFaultId: existing.Id,
                    originalFaultStartDate: existing.FaultStartDate,
                    originalMeterReturnDate: existing.MeterReturnDate);
                if (!validation.IsValid)
                {
                    throw new ArgumentException(validation.ErrorMessage, nameof(request));
                }

                int oldDays = SafeComputeDaysForAudit(existing.FaultStartDate, existing.MeterReturnDate, today);
                var oldSnapshot = SerializeFaultAuditSnapshot(existing, previousFaultTypeName, oldDays);

                existing.FaultTypeId = targetFaultType.Id;
                existing.FaultStartDate = startDate;
                existing.MeterReturnDate = returnDate;
                existing.BillingPeriodFrom = billingFrom;
                existing.BillingPeriodTo = billingTo;
                existing.Notes = normalizedNotes;
                existing.ModifiedDate = now;

                var dto = MapToDto(existing, targetFaultType, today);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = existing.CaseId,
                        ActionType = ActionMeterFaultUpdated,
                        ActionDescription = $"تم تعديل عطل عداد ({targetFaultType.Name}) للشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeFaultAuditSnapshot(existing, targetFaultType.Name, dto.FaultDays)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return dto;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(UpdateFaultAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task SoftDeleteFaultAsync(
        int faultId,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (faultId <= 0)
        {
            throw new ArgumentException("معرّف عطل العداد غير صالح.", nameof(faultId));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var existing = await context.CaseMeterFaults
                    .FirstOrDefaultAsync(f => f.Id == faultId, cancellationToken)
                    ?? throw new KeyNotFoundException($"سجل عطل العداد رقم {faultId} غير موجود أو أن الشكوى محذوفة.");

                var caseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == existing.CaseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {existing.CaseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var now = _timeProvider.GetLocalNow().DateTime;
                var today = now.Date;
                int oldDays = SafeComputeDaysForAudit(existing.FaultStartDate, existing.MeterReturnDate, today);
                var oldFaultTypeName = await context.MeterFaultTypes
                    .AsNoTracking()
                    .Where(ft => ft.Id == existing.FaultTypeId)
                    .Select(ft => ft.Name)
                    .FirstOrDefaultAsync(cancellationToken) ?? $"#{existing.FaultTypeId}";
                var oldSnapshot = SerializeFaultAuditSnapshot(existing, oldFaultTypeName, oldDays);

                existing.IsDeleted = true;
                existing.ModifiedDate = now;

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = existing.CaseId,
                        ActionType = ActionMeterFaultDeleted,
                        ActionDescription = $"تم حذف سجل عطل عداد ({oldFaultTypeName}) من الشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            FaultId = existing.Id,
                            existing.CaseId,
                            IsDeleted = true,
                            DeletedAt = now
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(SoftDeleteFaultAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    private async Task<SemaphoreSlim> AcquireDatabaseLockAsync(CancellationToken cancellationToken)
    {
        await using var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        return CaseDatabaseLocks.MeterFaultOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
    }

    private CaseMeterFaultDto MapToDto(CaseMeterFault entity, MeterFaultType? faultType, DateTime today)
    {
        bool isOngoing = !entity.MeterReturnDate.HasValue;
        var effectiveEndDate = entity.MeterReturnDate?.Date ?? today.Date;
        int days;
        if (effectiveEndDate < entity.FaultStartDate.Date)
        {
            _loggingService?.LogWarning(
                $"Clamped meter fault duration to 0 days on read (FaultId={entity.Id}, CaseId={entity.CaseId}, " +
                $"FaultStartDate={entity.FaultStartDate:yyyy-MM-dd}, MeterReturnDate={entity.MeterReturnDate?.ToString("yyyy-MM-dd") ?? "ongoing"}, " +
                $"LocalToday={today:yyyy-MM-dd}).");
            days = 0;
        }
        else
        {
            days = CaseMeterFaultCalculator.ComputeFaultDays(entity.FaultStartDate, entity.MeterReturnDate, today);
        }

        return new CaseMeterFaultDto
        {
            Id = entity.Id,
            CaseId = entity.CaseId,
            FaultTypeId = entity.FaultTypeId,
            FaultTypeName = faultType?.Name ?? $"نوع عطل #{entity.FaultTypeId}",
            IsFaultTypeActive = faultType?.IsActive ?? true,
            FaultStartDate = entity.FaultStartDate,
            MeterReturnDate = entity.MeterReturnDate,
            BillingPeriodFrom = entity.BillingPeriodFrom,
            BillingPeriodTo = entity.BillingPeriodTo,
            Notes = entity.Notes,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate,
            IsOngoing = isOngoing,
            FaultDays = days,
            ReturnDateDisplay = isOngoing
                ? CaseMeterFaultCalculator.OngoingDisplayLabel
                : DateDisplayFormatter.FormatDate(entity.MeterReturnDate),
            BillingPeriodDisplay = CaseMeterFaultCalculator.FormatBillingPeriod(entity.BillingPeriodFrom, entity.BillingPeriodTo)
        };
    }

    private static int SafeComputeDaysForAudit(DateTime start, DateTime? ret, DateTime today)
    {
        try
        {
            return CaseMeterFaultCalculator.ComputeFaultDays(start, ret, today);
        }
        catch
        {
            return 0;
        }
    }

    private static string SerializeFaultAuditSnapshot(CaseMeterFault entity, string? faultTypeName, int computedDays)
    {
        return JsonSerializer.Serialize(new
        {
            FaultId = entity.Id,
            entity.CaseId,
            entity.FaultTypeId,
            FaultTypeName = faultTypeName,
            entity.FaultStartDate,
            entity.MeterReturnDate,
            IsOngoing = !entity.MeterReturnDate.HasValue,
            FaultDays = computedDays,
            entity.BillingPeriodFrom,
            entity.BillingPeriodTo,
            entity.Notes,
            entity.IsDeleted
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
    }
}
