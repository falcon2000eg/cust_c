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
/// خدمة إدارة التفاصيل الفنية للشكوى (1:0..1) مع التحقق الصارم والتدقيق الكامل؛
/// مصممة للتوسع في Sprint 37 لإضافة العبث بالعداد ونقل رقم المشترك دون كسر التوقيعات الحالية.
/// </summary>
public sealed class CaseTechnicalDetailsService : ICaseTechnicalDetailsService
{
    public const string ActionReadingErrorCreated = "MeterReadingErrorCreated";
    public const string ActionReadingErrorUpdated = "MeterReadingErrorUpdated";
    public const string ActionReadingErrorDeleted = "MeterReadingErrorDeleted";

    public const string ActionTamperingCreated = "MeterTamperingCreated";
    public const string ActionTamperingUpdated = "MeterTamperingUpdated";
    public const string ActionTamperingDeleted = "MeterTamperingDeleted";

    public const string ActionTransferCreated = "SubscriberTransferCreated";
    public const string ActionTransferUpdated = "SubscriberTransferUpdated";
    public const string ActionTransferDeleted = "SubscriberTransferDeleted";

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

                var startFuture = CaseDateValidator.ValidateNotFutureDate(
                    startDate,
                    "تاريخ بداية الخطأ",
                    originalStoredValue: existing?.ErrorStartDate,
                    today: today);
                if (!startFuture.IsValid)
                {
                    throw new ArgumentException(startFuture.ErrorMessage, nameof(request));
                }

                var correctFuture = CaseDateValidator.ValidateNotFutureDate(
                    correctDate,
                    "تاريخ ظهور القراءة الصحيحة",
                    originalStoredValue: existing?.CorrectReadingDate,
                    today: today);
                if (!correctFuture.IsValid)
                {
                    throw new ArgumentException(correctFuture.ErrorMessage, nameof(request));
                }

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

    #region Meter Tampering (1:0..1)

    public async Task<CaseMeterTamperingDto?> GetTamperingForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            return null;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.CaseMeterTamperings
            .AsNoTracking()
            .Where(t => t.CaseId == caseId)
            .Select(t => new CaseMeterTamperingDto
            {
                Id = t.Id,
                CaseId = t.CaseId,
                TamperingTypeId = t.TamperingTypeId,
                TamperingTypeName = t.TamperingType != null ? t.TamperingType.Name : string.Empty,
                TamperingTypeIsActive = t.TamperingType != null && t.TamperingType.IsActive,
                DetectedDate = t.DetectedDate,
                Details = t.Details,
                CreatedDate = t.CreatedDate,
                ModifiedDate = t.ModifiedDate
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<CaseMeterTamperingDto> SaveTamperingAsync(
        SaveCaseMeterTamperingRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.CaseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(request));
        }

        if (request.TamperingTypeId <= 0)
        {
            throw new ArgumentException("يرجى اختيار نوع العبث بالعداد.", nameof(request));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        var now = _timeProvider.GetLocalNow().DateTime;
        var today = now.Date;
        var detectedDate = request.DetectedDate.Date;

        var normalizedDetails = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.Details,
            CaseMeterTampering.MaxDetailsLength,
            "تفاصيل واقعة العبث والملاحظات");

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
                    .AnyAsync(c => c.Id == request.CaseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {request.CaseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                var tamperingType = await context.TamperingTypes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(tt => tt.Id == request.TamperingTypeId, cancellationToken);
                if (tamperingType == null)
                {
                    throw new ArgumentException("نوع العبث المحدد غير موجود في القائمة المرجعية.", nameof(request));
                }

                var existing = await context.CaseMeterTamperings
                    .FirstOrDefaultAsync(t => t.CaseId == request.CaseId, cancellationToken);

                ValidateRequiredDateNotFuture(detectedDate, "تاريخ ضبط العبث", today, existing?.DetectedDate);

                bool isNew = existing == null;
                bool isSameTypeAsExisting = existing != null && existing.TamperingTypeId == request.TamperingTypeId;
                if (!tamperingType.IsActive && !isSameTypeAsExisting)
                {
                    throw new InvalidOperationException(
                        $"نوع العبث «{tamperingType.Name}» غير نشط ولا يمكن اختياره لسجل جديد أو تغيير نوع العبث إليه.");
                }

                string? oldSnapshot = null;
                if (existing == null)
                {
                    existing = new CaseMeterTampering
                    {
                        CaseId = request.CaseId,
                        TamperingTypeId = request.TamperingTypeId,
                        DetectedDate = detectedDate,
                        Details = normalizedDetails,
                        CreatedDate = now,
                        ModifiedDate = null
                    };
                    context.CaseMeterTamperings.Add(existing);
                }
                else
                {
                    var oldTypeName = existing.TamperingTypeId == tamperingType.Id
                        ? tamperingType.Name
                        : await context.TamperingTypes
                            .AsNoTracking()
                            .Where(tt => tt.Id == existing.TamperingTypeId)
                            .Select(tt => tt.Name)
                            .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

                    oldSnapshot = SerializeTamperingAuditSnapshot(existing, oldTypeName);
                    existing.TamperingTypeId = request.TamperingTypeId;
                    existing.DetectedDate = detectedDate;
                    existing.Details = normalizedDetails;
                    existing.ModifiedDate = now;
                }

                await context.SaveChangesAsync(cancellationToken);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = request.CaseId,
                        ActionType = isNew ? ActionTamperingCreated : ActionTamperingUpdated,
                        ActionDescription = isNew
                            ? $"تم تسجيل واقعة العبث بالعداد ({tamperingType.Name}) للشكوى بواسطة {actor.Name}"
                            : $"تم تعديل بيانات العبث بالعداد ({tamperingType.Name}) للشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeTamperingAuditSnapshot(existing, tamperingType.Name)
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                return new CaseMeterTamperingDto
                {
                    Id = existing.Id,
                    CaseId = existing.CaseId,
                    TamperingTypeId = existing.TamperingTypeId,
                    TamperingTypeName = tamperingType.Name,
                    TamperingTypeIsActive = tamperingType.IsActive,
                    DetectedDate = existing.DetectedDate,
                    Details = existing.Details,
                    CreatedDate = existing.CreatedDate,
                    ModifiedDate = existing.ModifiedDate
                };
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(SaveTamperingAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<bool> DeleteTamperingAsync(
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

                var existing = await context.CaseMeterTamperings
                    .FirstOrDefaultAsync(t => t.CaseId == caseId, cancellationToken);

                if (existing == null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return false;
                }

                var typeName = await context.TamperingTypes
                    .AsNoTracking()
                    .Where(tt => tt.Id == existing.TamperingTypeId)
                    .Select(tt => tt.Name)
                    .FirstOrDefaultAsync(cancellationToken) ?? string.Empty;

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeTamperingAuditSnapshot(existing, typeName);
                int deletedId = existing.Id;

                context.CaseMeterTamperings.Remove(existing);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = ActionTamperingDeleted,
                        ActionDescription = $"تم حذف سجل العبث بالعداد ({typeName}) من الشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            TamperingId = deletedId,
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
                    nameof(DeleteTamperingAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    #endregion

    #region Subscriber Number Transfer (1:0..1 + Chronological History)

    public async Task<CaseSubscriberTransferDto?> GetTransferForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            return null;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await context.CaseSubscriberTransfers
            .AsNoTracking()
            .FirstOrDefaultAsync(tr => tr.CaseId == caseId, cancellationToken);

        return entity == null ? null : MapTransferToDto(entity);
    }

    public async Task<CaseSubscriberTransferDto> SaveTransferAsync(
        SaveCaseSubscriberTransferRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.CaseId <= 0)
        {
            throw new ArgumentException("معرّف الشكوى غير صالح.", nameof(request));
        }

        actorId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, actorId);

        var rawSub = request.SubscriberNumber?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(rawSub))
        {
            throw new ArgumentException("يرجى إدخال رقم المشترك المنقول.", nameof(request));
        }

        var formattedSubscriberNumber = SubscriberNumberFormatter.TryFormat(rawSub, out var canonical)
            ? canonical
            : rawSub;

        if (formattedSubscriberNumber.Length > CaseSubscriberTransfer.MaxSubscriberNumberLength)
        {
            throw new ArgumentException(
                $"رقم المشترك المنقول لا يمكن أن يزيد عن {CaseSubscriberTransfer.MaxSubscriberNumberLength} حرفاً.",
                nameof(request));
        }

        var normalizedDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(formattedSubscriberNumber);
        if (string.IsNullOrWhiteSpace(normalizedDigits))
        {
            throw new ArgumentException("رقم المشترك المنقول يجب أن يحتوي على أرقام أو رموز صالحة.", nameof(request));
        }

        var previousCustomerName = ValidateRequiredName(
            request.PreviousCustomerName,
            CaseSubscriberTransfer.MaxCustomerNameLength,
            "اسم العميل السابق");

        var newCustomerName = ValidateRequiredName(
            request.NewCustomerName,
            CaseSubscriberTransfer.MaxCustomerNameLength,
            "اسم العميل الجديد");

        var normalizedNotes = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            request.Notes,
            CaseSubscriberTransfer.MaxNotesLength,
            "ملاحظات نقل رقم المشترك");

        var now = _timeProvider.GetLocalNow().DateTime;
        var today = now.Date;

        var transferDate = request.TransferDate.Date;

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
                    .AnyAsync(c => c.Id == request.CaseId, cancellationToken);
                if (!caseExists)
                {
                    throw new KeyNotFoundException($"الشكوى رقم {request.CaseId} غير موجودة أو موجودة في سلة المحذوفات.");
                }

                // Historical Customer Immutability: NEVER modify Customers or any Case row.
                var existing = await context.CaseSubscriberTransfers
                    .FirstOrDefaultAsync(tr => tr.CaseId == request.CaseId, cancellationToken);

                ValidateRequiredDateNotFuture(transferDate, "تاريخ نقل رقم المشترك", today, existing?.TransferDate);

                DateTime? previousContractDate = NormalizeOptionalDateNotFuture(
                    request.PreviousContractDate,
                    "تاريخ تعاقد العميل السابق",
                    today,
                    existing?.PreviousContractDate);
                DateTime? newContractDate = NormalizeOptionalDateNotFuture(
                    request.NewContractDate,
                    "تاريخ تعاقد العميل الجديد",
                    today,
                    existing?.NewContractDate);
                DateTime? actualGasStartDate = NormalizeOptionalDateNotFuture(
                    request.ActualGasConsumptionStartDate,
                    "تاريخ بدء الاستهلاك الفعلي للغاز",
                    today,
                    existing?.ActualGasConsumptionStartDate);

                bool isNew = existing == null;
                string? oldSnapshot = null;

                if (existing == null)
                {
                    existing = new CaseSubscriberTransfer
                    {
                        CaseId = request.CaseId,
                        SubscriberNumber = formattedSubscriberNumber,
                        NormalizedSubscriberDigits = normalizedDigits,
                        PreviousCustomerName = previousCustomerName,
                        PreviousContractDate = previousContractDate,
                        NewCustomerName = newCustomerName,
                        NewContractDate = newContractDate,
                        TransferDate = transferDate,
                        ActualGasConsumptionStartDate = actualGasStartDate,
                        Notes = normalizedNotes,
                        CreatedDate = now,
                        ModifiedDate = null
                    };
                    context.CaseSubscriberTransfers.Add(existing);
                }
                else
                {
                    oldSnapshot = SerializeTransferAuditSnapshot(existing);
                    existing.SubscriberNumber = formattedSubscriberNumber;
                    existing.NormalizedSubscriberDigits = normalizedDigits;
                    existing.PreviousCustomerName = previousCustomerName;
                    existing.PreviousContractDate = previousContractDate;
                    existing.NewCustomerName = newCustomerName;
                    existing.NewContractDate = newContractDate;
                    existing.TransferDate = transferDate;
                    existing.ActualGasConsumptionStartDate = actualGasStartDate;
                    existing.Notes = normalizedNotes;
                    existing.ModifiedDate = now;
                }

                await context.SaveChangesAsync(cancellationToken);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = request.CaseId,
                        ActionType = isNew ? ActionTransferCreated : ActionTransferUpdated,
                        ActionDescription = isNew
                            ? $"تم تسجيل نقل رقم المشترك ({existing.SubscriberNumber}) من «{existing.PreviousCustomerName}» إلى «{existing.NewCustomerName}» بواسطة {actor.Name}"
                            : $"تم تعديل بيانات نقل رقم المشترك ({existing.SubscriberNumber}) من «{existing.PreviousCustomerName}» إلى «{existing.NewCustomerName}» بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeTransferAuditSnapshot(existing)
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return MapTransferToDto(existing);
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(SaveTransferAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<bool> DeleteTransferAsync(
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

                var existing = await context.CaseSubscriberTransfers
                    .FirstOrDefaultAsync(tr => tr.CaseId == caseId, cancellationToken);

                if (existing == null)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return false;
                }

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeTransferAuditSnapshot(existing);
                int deletedId = existing.Id;
                var deletedSubscriberNumber = existing.SubscriberNumber;

                context.CaseSubscriberTransfers.Remove(existing);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = caseId,
                        ActionType = ActionTransferDeleted,
                        ActionDescription = $"تم حذف سجل نقل رقم المشترك ({deletedSubscriberNumber}) من الشكوى بواسطة {actor.Name}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            TransferId = deletedId,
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
                    nameof(DeleteTransferAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<List<SubscriberTransferHistoryItemDto>> GetTransferHistoryBySubscriberNumberAsync(
        string subscriberNumber,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            return new List<SubscriberTransferHistoryItemDto>();
        }

        var normalizedDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber);
        if (string.IsNullOrWhiteSpace(normalizedDigits))
        {
            return new List<SubscriberTransferHistoryItemDto>();
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.CaseSubscriberTransfers
            .AsNoTracking()
            .Where(tr => tr.NormalizedSubscriberDigits == normalizedDigits)
            .OrderBy(tr => tr.TransferDate)
            .ThenBy(tr => tr.Id)
            .Select(tr => new SubscriberTransferHistoryItemDto
            {
                Id = tr.Id,
                CaseId = tr.CaseId,
                CaseNumber = tr.Case != null && tr.Case.CaseNumber != null ? tr.Case.CaseNumber : string.Empty,
                SubscriberNumber = tr.SubscriberNumber,
                PreviousCustomerName = tr.PreviousCustomerName,
                PreviousContractDate = tr.PreviousContractDate,
                NewCustomerName = tr.NewCustomerName,
                NewContractDate = tr.NewContractDate,
                TransferDate = tr.TransferDate,
                ActualGasConsumptionStartDate = tr.ActualGasConsumptionStartDate,
                Notes = tr.Notes
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<SubscriberTransferHistoryItemDto?> GetLatestTransferForSubscriberAsync(
        string subscriberNumber,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            return null;
        }

        var normalizedDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber);
        if (string.IsNullOrWhiteSpace(normalizedDigits))
        {
            return null;
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        return await context.CaseSubscriberTransfers
            .AsNoTracking()
            .Where(tr => tr.NormalizedSubscriberDigits == normalizedDigits)
            .OrderByDescending(tr => tr.TransferDate)
            .ThenByDescending(tr => tr.Id)
            .Select(tr => new SubscriberTransferHistoryItemDto
            {
                Id = tr.Id,
                CaseId = tr.CaseId,
                CaseNumber = tr.Case != null && tr.Case.CaseNumber != null ? tr.Case.CaseNumber : string.Empty,
                SubscriberNumber = tr.SubscriberNumber,
                PreviousCustomerName = tr.PreviousCustomerName,
                PreviousContractDate = tr.PreviousContractDate,
                NewCustomerName = tr.NewCustomerName,
                NewContractDate = tr.NewContractDate,
                TransferDate = tr.TransferDate,
                ActualGasConsumptionStartDate = tr.ActualGasConsumptionStartDate,
                Notes = tr.Notes
            })
            .FirstOrDefaultAsync(cancellationToken);
    }

    #endregion

    private static void ValidateRequiredDateNotFuture(
        DateTime date,
        string fieldLabel,
        DateTime today,
        DateTime? originalStoredValue = null)
    {
        if (date == DateTime.MinValue || date.Year <= CaseAuditSerializer.MinEffectiveYear)
        {
            throw new ArgumentException($"يرجى تحديد {fieldLabel} صالح.");
        }

        var check = CaseDateValidator.ValidateNotFutureDate(date, fieldLabel, originalStoredValue, today: today);
        if (!check.IsValid)
        {
            throw new ArgumentException(check.ErrorMessage);
        }
    }

    private static DateTime? NormalizeOptionalDateNotFuture(
        DateTime? rawDate,
        string fieldLabel,
        DateTime today,
        DateTime? originalStoredValue = null)
    {
        if (!rawDate.HasValue)
        {
            return null;
        }

        var date = rawDate.Value.Date;
        ValidateRequiredDateNotFuture(date, fieldLabel, today, originalStoredValue);
        return date;
    }

    private static string ValidateRequiredName(string? rawName, int maxLength, string fieldLabel)
    {
        var trimmed = rawName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException($"يرجى إدخال {fieldLabel}.");
        }

        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException($"{fieldLabel} لا يمكن أن يزيد عن {maxLength} حرفاً.");
        }

        return trimmed;
    }

    private static CaseSubscriberTransferDto MapTransferToDto(CaseSubscriberTransfer entity) =>
        new()
        {
            Id = entity.Id,
            CaseId = entity.CaseId,
            SubscriberNumber = entity.SubscriberNumber,
            NormalizedSubscriberDigits = entity.NormalizedSubscriberDigits,
            PreviousCustomerName = entity.PreviousCustomerName,
            PreviousContractDate = entity.PreviousContractDate,
            NewCustomerName = entity.NewCustomerName,
            NewContractDate = entity.NewContractDate,
            TransferDate = entity.TransferDate,
            ActualGasConsumptionStartDate = entity.ActualGasConsumptionStartDate,
            Notes = entity.Notes,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };

    private static string SerializeTamperingAuditSnapshot(CaseMeterTampering entity, string tamperingTypeName)
    {
        return JsonSerializer.Serialize(new
        {
            TamperingId = entity.Id,
            entity.CaseId,
            entity.TamperingTypeId,
            TamperingTypeName = tamperingTypeName,
            entity.DetectedDate,
            entity.Details
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
    }

    private static string SerializeTransferAuditSnapshot(CaseSubscriberTransfer entity)
    {
        return JsonSerializer.Serialize(new
        {
            TransferId = entity.Id,
            entity.CaseId,
            entity.SubscriberNumber,
            entity.PreviousCustomerName,
            entity.PreviousContractDate,
            entity.NewCustomerName,
            entity.NewContractDate,
            entity.TransferDate,
            entity.ActualGasConsumptionStartDate,
            entity.Notes
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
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
