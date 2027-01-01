using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة إدارة التفاصيل الفنية للشكوى (1:0..1) مع التحقق الصارم والتدقيق الكامل؛
/// مصممة للتوسع في Sprint 37 لإضافة العبث بالعداد ونقل رقم المشترك دون كسر التوقيعات الحالية.
/// </summary>
public sealed class CaseTechnicalDetailsService : ICaseTechnicalDetailsService
{
    public const string ActionReadingErrorCreated = "MeterReadingErrorCreated";
    public const string ActionReadingErrorUpdated = "MeterReadingErrorUpdated";
    public const string ActionReadingErrorDeleted = "MeterReadingErrorDeleted";

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggingService? _loggingService;

    public CaseTechnicalDetailsService(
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

    public async Task<CaseMeterReadingErrorDto?> GetReadingErrorForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            return null;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await context.CaseMeterReadingErrors
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.CaseId == caseId, cancellationToken);

        return entity == null ? null : MapReadingErrorToDto(entity);
    }

    public async Task<CaseMeterReadingErrorDto> SaveReadingErrorAsync(
        int caseId,
        SaveMeterReadingErrorRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(caseId));
        }

        ArgumentNullException.ThrowIfNull(request);
        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        if (request.WrongReading < 0m)
        {
            throw new ArgumentException("القراءة الخاطئة لا يمكن أن تكون قيمة سالبة.", nameof(request));
        }

        if (request.CorrectReading < 0m)
        {
            throw new ArgumentException("القراءة الصحيحة لا يمكن أن تكون قيمة سالبة.", nameof(request));
        }

        var now = _timeProvider.GetLocalNow().DateTime;
        var today = now.Date;

        var startDate = request.ErrorStartDate.Date;
        var correctDate = request.CorrectReadingDate.Date;

        if (startDate == DateTime.MinValue || startDate.Year <= CaseAuditSerializer.MinEffectiveYear)
        {
            throw new ArgumentException("يرجى تحديد تاريخ بداية خطأ صالح.", nameof(request));
        }

        if (correctDate == DateTime.MinValue || correctDate.Year <= CaseAuditSerializer.MinEffectiveYear)
        {
            throw new ArgumentException("يرجى تحديد تاريخ ظهور قراءة صحيحة صالح.", nameof(request));
        }

        var startFuture = CaseDateValidator.ValidateNotFutureDate(startDate, "تاريخ بداية الخطأ", today: today);
        if (!startFuture.IsValid)
        {
            throw new ArgumentException(startFuture.ErrorMessage, nameof(request));
        }

        var correctFuture = CaseDateValidator.ValidateNotFutureDate(correctDate, "تاريخ ظهور القراءة الصحيحة", today: today);
        if (!correctFuture.IsValid)
        {
            throw new ArgumentException(correctFuture.ErrorMessage, nameof(request));
        }

        if (correctDate < startDate)
        {
            throw new ArgumentException("تاريخ ظهور القراءة الصحيحة لا يمكن أن يكون قبل تاريخ بداية الخطأ.", nameof(request));
        }

        var normalizedCausedBy = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.CausedBy,
            CaseMeterReadingError.MaxCausedByLength,
            "المتسبب في الخطأ");

        var normalizedHandling = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.ConsumptionDifferenceHandling,
            CaseMeterReadingError.MaxHandlingLength,
            "طريقة معالجة فرق الاستهلاك");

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

                var existing = await context.CaseMeterReadingErrors
                    .FirstOrDefaultAsync(e => e.CaseId == caseId, cancellationToken);

                bool isNew = existing == null;
                string? oldSnapshot = null;

                if (existing == null)
                {
                    existing = new CaseMeterReadingError
                    {
                        CaseId = caseId,
                        WrongReading = request.WrongReading,
                        CorrectReading = request.CorrectReading,
                        CausedBy = normalizedCausedBy,
                        ErrorStartDate = startDate,
                        CorrectReadingDate = correctDate,
                        ConsumptionDifferenceHandling = normalizedHandling,
                        CreatedDate = now,
                        ModifiedDate = null
                    };
                    context.CaseMeterReadingErrors.Add(existing);
                }
                else
                {
                    oldSnapshot = SerializeReadingErrorAuditSnapshot(existing);
                    existing.WrongReading = request.WrongReading;
                    existing.CorrectReading = request.CorrectReading;
                    existing.CausedBy = normalizedCausedBy;
                    existing.ErrorStartDate = startDate;
                    existing.CorrectReadingDate = correctDate;
                    existing.ConsumptionDifferenceHandling = normalizedHandling;
                    existing.ModifiedDate = now;
                }

                await context.SaveChangesAsync(cancellationToken);

                var dto = MapReadingErrorToDto(existing);
                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = isNew ? ActionReadingErrorCreated : ActionReadingErrorUpdated,
                        ActionDescription = isNew
                            ? $"تم تسجيل بيانات خطأ القراءة للشكوى (الفرق: {dto.AbsoluteDifference} — {dto.DirectionDisplayArabic}) بواسطة {actor.Name}"
                            : $"تم تعديل بيانات خطأ القراءة للشكوى (الفرق: {dto.AbsoluteDifference} — {dto.DirectionDisplayArabic}) بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeReadingErrorAuditSnapshot(existing)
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
                    nameof(SaveReadingErrorAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<bool> DeleteReadingErrorAsync(
        int caseId,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(caseId));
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
                var caseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == caseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {caseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var existing = await context.CaseMeterReadingErrors
                    .FirstOrDefaultAsync(e => e.CaseId == caseId, cancellationToken);

                if (existing == null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return false;
                }

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeReadingErrorAuditSnapshot(existing);
                int deletedId = existing.Id;

                context.CaseMeterReadingErrors.Remove(existing);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = ActionReadingErrorDeleted,
                        ActionDescription = $"تم حذف سجل خطأ القراءة من الشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            ReadingErrorId = deletedId,
                            CaseId = caseId,
                            DeletedAt = now
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return true;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(DeleteReadingErrorAsync),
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
        return CaseDatabaseLocks.TechnicalDetailsOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
    }

    private static CaseMeterReadingErrorDto MapReadingErrorToDto(CaseMeterReadingError entity)
    {
        var calc = MeterReadingErrorCalculator.Calculate(
            entity.WrongReading,
            entity.CorrectReading,
            entity.ErrorStartDate,
            entity.CorrectReadingDate);

        return new CaseMeterReadingErrorDto
        {
            Id = entity.Id,
            CaseId = entity.CaseId,
            WrongReading = entity.WrongReading,
            CorrectReading = entity.CorrectReading,
            CausedBy = entity.CausedBy,
            ErrorStartDate = entity.ErrorStartDate,
            CorrectReadingDate = entity.CorrectReadingDate,
            ConsumptionDifferenceHandling = entity.ConsumptionDifferenceHandling,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate,
            TotalDays = calc.TotalDays,
            CalendarMonths = calc.CalendarMonths,
            RemainingDays = calc.RemainingDays,
            DurationDisplayArabic = calc.DurationDisplayArabic,
            AbsoluteDifference = calc.AbsoluteDifference,
            Direction = calc.Direction,
            DirectionDisplayArabic = calc.DirectionDisplayArabic
        };
    }

    private static string SerializeReadingErrorAuditSnapshot(CaseMeterReadingError entity)
    {
        var calc = MeterReadingErrorCalculator.Calculate(
            entity.WrongReading,
            entity.CorrectReading,
            entity.ErrorStartDate,
            entity.CorrectReadingDate);

        return JsonSerializer.Serialize(new
        {
            ReadingErrorId = entity.Id,
            entity.CaseId,
            entity.WrongReading,
            entity.CorrectReading,
            AbsoluteDifference = calc.AbsoluteDifference,
            Direction = calc.DirectionDisplayArabic,
            entity.CausedBy,
            entity.ErrorStartDate,
            entity.CorrectReadingDate,
            DurationDisplay = calc.DurationDisplayArabic,
            entity.ConsumptionDifferenceHandling
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
    }
}
