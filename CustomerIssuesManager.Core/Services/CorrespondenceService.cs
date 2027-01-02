using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class CorrespondenceService : ICorrespondenceService
{
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    [ActivatorUtilitiesConstructor]
    public CorrespondenceService(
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

    public CorrespondenceService(
        AppDbContext context,
        ICurrentUserSession? currentUserSession = null,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _currentUserSession = currentUserSession;
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default) =>
        DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);

    public Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence)
    {
        if (correspondence == null)
            throw new ArgumentNullException(nameof(correspondence));

        return AddCorrespondenceAsync(correspondence, correspondence.CreatedById, correspondence.CreatedById);
    }

    public async Task<Correspondence> AddCorrespondenceAsync(
        Correspondence correspondence,
        int modifierId,
        int? authorEmployeeId = null)
    {
        if (correspondence == null)
            throw new ArgumentNullException(nameof(correspondence));

        modifierId = CaseAuditSerializer.ResolveAuthenticatedActorId(_currentUserSession, modifierId);

        int resolvedAuthorId = authorEmployeeId ?? correspondence.CreatedById;
        if (resolvedAuthorId <= 0)
            throw new ArgumentException("يرجى اختيار كاتب مراسلة صحيح.", nameof(authorEmployeeId));

        if (modifierId <= 0)
            throw new ArgumentException("تعذر تحديد الموظف المنفذ للعملية.", nameof(modifierId));

        correspondence.ManualReferenceNumber = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            correspondence.ManualReferenceNumber,
            CaseService.MaxManualReferenceNumberLength,
            "رقم المراسلة الورقي / المرجعي");
        correspondence.Sender = CaseAuditSerializer.NormalizeOptionalText(correspondence.Sender);
        correspondence.Receiver = CaseAuditSerializer.NormalizeOptionalText(correspondence.Receiver);
        correspondence.Subject = CaseAuditSerializer.NormalizeOptionalText(correspondence.Subject);
        correspondence.MessageContent = correspondence.MessageContent?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(correspondence.MessageContent))
            throw new ArgumentException("محتوى المراسلة مطلوب ولا يمكن أن يكون فارغاً.", nameof(correspondence));

        correspondence.DateReceived = CaseAuditSerializer.NormalizeOptionalDate(correspondence.DateReceived);
        correspondence.ResponseContent = CaseAuditSerializer.NormalizeOptionalText(correspondence.ResponseContent);
        correspondence.ResponseDate = CaseAuditSerializer.NormalizeOptionalDate(correspondence.ResponseDate);
        correspondence.ExpectedReplyDate = correspondence.RequiresReply
            ? CaseAuditSerializer.NormalizeOptionalDate(correspondence.ExpectedReplyDate)
            : null;

        var todayLocal = _timeProvider.GetLocalNow().Date;
        if (correspondence.SentDate != default && correspondence.SentDate.Year > CaseAuditSerializer.MinEffectiveYear)
        {
            var sentCheck = CaseDateValidator.ValidateNotFutureDate(correspondence.SentDate, "تاريخ الإرسال", today: todayLocal);
            if (!sentCheck.IsValid)
                throw new ArgumentException(sentCheck.ErrorMessage, nameof(correspondence));
        }

        var receivedCheck = CaseDateValidator.ValidateNotFutureDate(correspondence.DateReceived, "تاريخ الاستلام", today: todayLocal);
        if (!receivedCheck.IsValid)
            throw new ArgumentException(receivedCheck.ErrorMessage, nameof(correspondence));

        var responseCheck = CaseDateValidator.ValidateNotFutureDate(correspondence.ResponseDate, "تاريخ الرد", today: todayLocal);
        if (!responseCheck.IsValid)
            throw new ArgumentException(responseCheck.ErrorMessage, nameof(correspondence));
        var effectiveSentDateForValidation =
            correspondence.SentDate != default && correspondence.SentDate.Year > CaseAuditSerializer.MinEffectiveYear
                ? correspondence.SentDate.Date
                : todayLocal;
        if (correspondence.RequiresReply &&
            correspondence.ExpectedReplyDate.HasValue &&
            correspondence.ExpectedReplyDate.Value.Date < effectiveSentDateForValidation)
        {
            throw new ArgumentException(
                "موعد الرد المتوقع لا يمكن أن يكون أقدم من تاريخ الإرسال.",
                nameof(correspondence));
        }

        string lockKey;
        await using (var probeLease = await AcquireContextAsync())
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
        }

        var dbLock = CaseDatabaseLocks.CorrespondenceSequenceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync();
        try
        {
            for (int attempt = 1; attempt <= CaseSequenceHelper.MaxCorrespondenceSequenceRetries; attempt++)
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var author = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == resolvedAuthorId);
                if (author == null)
                    throw new ArgumentException($"كاتب المراسلة رقم {resolvedAuthorId} غير موجود في قاعدة البيانات.", nameof(authorEmployeeId));
                if (!author.IsActive)
                    throw new ArgumentException($"لا يمكن تعيين الموظف غير النشط '{author.Name}' ككاتب لمراسلة جديدة.", nameof(authorEmployeeId));

                var modifier = await context.Employees.FindAsync(modifierId);
                if (modifier == null)
                    throw new ArgumentException($"الموظف رقم {modifierId} غير موجود في قاعدة البيانات.", nameof(modifierId));

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                AuditLog? auditLog = null;
                SequenceCounter? yearlyCounter = null;
                SequenceCounter? caseCorrCounter = null;
                try
                {
                    var targetCaseExists = await context.Cases
                        .AsNoTracking()
                        .AnyAsync(c => c.Id == correspondence.CaseId);
                    if (!targetCaseExists)
                    {
                        throw new ArgumentException($"القضية رقم {correspondence.CaseId} غير موجودة أو موجودة حالياً في سلة المحذوفات.", nameof(correspondence));
                    }

                    var now = _timeProvider.GetLocalNow().DateTime;

                    // ترقيم تسلسلي تراكمي للحالة عبر SequenceCounters بدون إعادة استخدام بعد الحذف
                    var (nextCaseSequence, trackedCaseCorrCounter) =
                        await CaseSequenceHelper.AllocateNextCaseCorrespondenceSequenceAsync(context, correspondence.CaseId, now);
                    caseCorrCounter = trackedCaseCorrCounter;
                    correspondence.CaseSequenceNumber = nextCaseSequence;

                    // الحفاظ على تاريخ الإرسال الصحيح المدخل من المستخدم والرجوع للتاريخ الحالي فقط عند القيم الفارغة/القديمة غير الصالحة
                    if (correspondence.SentDate == default || correspondence.SentDate.Year <= CaseAuditSerializer.MinEffectiveYear)
                    {
                        correspondence.SentDate = now;
                    }

                    // ترقيم سنوي تلقائي تراكمي عبر SequenceCounters بنفس الصيغة المعتمدة (YYYY-NNNN) لسنة SentDate
                    var year = correspondence.SentDate.Year;
                    var (allocatedYearlyNumber, trackedYearlyCounter) =
                        await CaseSequenceHelper.AllocateNextYearlySequenceNumberAsync(context, year, now);
                    yearlyCounter = trackedYearlyCounter;
                    correspondence.YearlySequenceNumber = allocatedYearlyNumber;
                    correspondence.CreatedById = resolvedAuthorId;
                    correspondence.IsDeleted = false;
                    correspondence.DeletedAt = null;
                    correspondence.DeletedById = null;
                    correspondence.DeletedBy = null;

                    // تجنب إعادة تتبع مراجع منفصلة عند استخدام سياق قصير العمر
                    correspondence.Case = null;
                    correspondence.CreatedBy = null;

                    context.Correspondences.Add(correspondence);
                    await context.SaveChangesAsync();

                    var newSnapshot = new
                    {
                        correspondence.Id,
                        correspondence.CaseId,
                        correspondence.CaseSequenceNumber,
                        correspondence.YearlySequenceNumber,
                        correspondence.ManualReferenceNumber,
                        correspondence.Sender,
                        correspondence.Receiver,
                        correspondence.Subject,
                        correspondence.MessageContent,
                        correspondence.SentDate,
                        correspondence.DateReceived,
                        correspondence.ResponseContent,
                        correspondence.ResponseDate,
                        correspondence.RequiresReply,
                        correspondence.ExpectedReplyDate,
                        CreatedById = resolvedAuthorId,
                        AuthorName = author.Name
                    };

                    auditLog = new AuditLog
                    {
                        CaseId = correspondence.CaseId,
                        ActionType = "إضافة مراسلة",
                        ActionDescription = $"تمت إضافة المراسلة رقم {correspondence.YearlySequenceNumber} بواسطة {modifier.Name}",
                        PerformedById = modifier.Id,
                        PerformedBy = modifier,
                        PerformedByName = modifier.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        NewValues = JsonSerializer.Serialize(newSnapshot, CaseAuditSerializer.ReadableAuditJsonOptions)
                    };
                    context.AuditLogs.Add(auditLog);
                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return correspondence;
                }
                catch (Exception ex) when (attempt < CaseSequenceHelper.MaxCorrespondenceSequenceRetries &&
                                           CaseSequenceHelper.IsTransientSqliteConcurrencyException(ex))
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(AddCorrespondenceAsync),
                        _loggingService);

                    // Reset tracking state if reusing a legacy shared context before retrying
                    if (_contextFactory == null)
                    {
                        context.Entry(correspondence).State = EntityState.Detached;
                        if (auditLog != null)
                        {
                            context.Entry(auditLog).State = EntityState.Detached;
                        }
                        if (yearlyCounter != null)
                        {
                            context.Entry(yearlyCounter).State = EntityState.Detached;
                        }
                        if (caseCorrCounter != null)
                        {
                            context.Entry(caseCorrCounter).State = EntityState.Detached;
                        }
                    }

                    correspondence.Id = 0;
                    await Task.Delay(attempt * CaseSequenceHelper.TransientRetryDelayStepMs);
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(AddCorrespondenceAsync),
                        _loggingService);
                    throw;
                }
            }

            throw new InvalidOperationException("تعذر حفظ المراسلة وتوليد رقم سنوي فريد بعد عدة محاولات.");
        }
        finally
        {
            dbLock.Release();
        }
    }

    public Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId) =>
        UpdateCorrespondenceCoreAsync(correspondenceToUpdate, modifierId, explicitAuthorEmployeeId: null);

    public Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId, int authorEmployeeId) =>
        UpdateCorrespondenceCoreAsync(correspondenceToUpdate, modifierId, explicitAuthorEmployeeId: authorEmployeeId);

    private async Task<Correspondence> UpdateCorrespondenceCoreAsync(
        Correspondence correspondenceToUpdate,
        int modifierId,
        int? explicitAuthorEmployeeId)
    {
        if (correspondenceToUpdate == null)
            throw new ArgumentNullException(nameof(correspondenceToUpdate));

        modifierId = CaseAuditSerializer.ResolveAuthenticatedActorId(_currentUserSession, modifierId);

        if (string.IsNullOrWhiteSpace(correspondenceToUpdate.MessageContent))
            throw new ArgumentException("محتوى المراسلة مطلوب ولا يمكن أن يكون فارغاً.", nameof(correspondenceToUpdate));

        var newManualReferenceNumber = CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(
            correspondenceToUpdate.ManualReferenceNumber,
            CaseService.MaxManualReferenceNumberLength,
            "رقم المراسلة الورقي / المرجعي");

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var original = await context.Correspondences
            .AsNoTracking()
            .Include(c => c.CreatedBy)
            .FirstOrDefaultAsync(c => c.Id == correspondenceToUpdate.Id);
        if (original == null)
            throw new ArgumentException($"لم يتم العثور على المراسلة رقم {correspondenceToUpdate.Id}.", nameof(correspondenceToUpdate));

        var modifier = await context.Employees.FindAsync(modifierId);
        if (modifier == null)
            throw new ArgumentException($"لم يتم العثور على الموظف رقم {modifierId}.", nameof(modifierId));

        int targetAuthorId = original.CreatedById;
        string? targetAuthorName = original.CreatedBy?.Name;
        if (explicitAuthorEmployeeId.HasValue)
        {
            if (explicitAuthorEmployeeId.Value <= 0)
                throw new ArgumentException("يرجى اختيار كاتب مراسلة صحيح.", nameof(explicitAuthorEmployeeId));

            var requestedAuthor = await context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == explicitAuthorEmployeeId.Value);
            if (requestedAuthor == null)
                throw new ArgumentException($"كاتب المراسلة رقم {explicitAuthorEmployeeId.Value} غير موجود في قاعدة البيانات.", nameof(explicitAuthorEmployeeId));

            if (requestedAuthor.Id != original.CreatedById && !requestedAuthor.IsActive)
                throw new ArgumentException($"لا يمكن تغيير كاتب المراسلة إلى الموظف غير النشط '{requestedAuthor.Name}'.", nameof(explicitAuthorEmployeeId));

            targetAuthorId = requestedAuthor.Id;
            targetAuthorName = requestedAuthor.Name;
        }

        var newSender = CaseAuditSerializer.NormalizeOptionalText(correspondenceToUpdate.Sender);
        var newReceiver = CaseAuditSerializer.NormalizeOptionalText(correspondenceToUpdate.Receiver);
        var newSubject = CaseAuditSerializer.NormalizeOptionalText(correspondenceToUpdate.Subject);
        var newMessageContent = correspondenceToUpdate.MessageContent.Trim();
        var newDateReceived = CaseAuditSerializer.NormalizeOptionalDate(correspondenceToUpdate.DateReceived);
        var newResponseContent = CaseAuditSerializer.NormalizeOptionalText(correspondenceToUpdate.ResponseContent);
        var newResponseDate = CaseAuditSerializer.NormalizeOptionalDate(correspondenceToUpdate.ResponseDate);
        var todayLocal = _timeProvider.GetLocalNow().Date;

        var receivedDateCheck = CaseDateValidator.ValidateNotFutureDate(
            newDateReceived,
            "تاريخ الاستلام",
            originalStoredValue: original.DateReceived,
            today: todayLocal);
        if (!receivedDateCheck.IsValid)
            throw new ArgumentException(receivedDateCheck.ErrorMessage, nameof(correspondenceToUpdate));

        var responseDateCheck = CaseDateValidator.ValidateNotFutureDate(
            newResponseDate,
            "تاريخ الرد",
            originalStoredValue: original.ResponseDate,
            today: todayLocal);
        if (!responseDateCheck.IsValid)
            throw new ArgumentException(responseDateCheck.ErrorMessage, nameof(correspondenceToUpdate));
        var newRequiresReply = correspondenceToUpdate.RequiresReply;
        var newExpectedReplyDate = newRequiresReply
            ? CaseAuditSerializer.NormalizeOptionalDate(correspondenceToUpdate.ExpectedReplyDate)
            : null;
        var oldExpectedReplyDateNormalized = CaseAuditSerializer.NormalizeOptionalDate(original.ExpectedReplyDate);

        if (newRequiresReply &&
            newExpectedReplyDate.HasValue &&
            original.SentDate != default &&
            original.SentDate.Year > CaseAuditSerializer.MinEffectiveYear &&
            !Nullable.Equals(oldExpectedReplyDateNormalized, newExpectedReplyDate) &&
            newExpectedReplyDate.Value.Date < original.SentDate.Date)
        {
            throw new ArgumentException(
                "موعد الرد المتوقع لا يمكن أن يكون أقدم من تاريخ الإرسال.",
                nameof(correspondenceToUpdate));
        }

        var existing = await context.Correspondences
            .FirstAsync(c => c.Id == correspondenceToUpdate.Id);

        // الحفاظ الصارم على الترقيم السنوي والتسلسلي والبيانات غير القابلة للتعديل
        existing.CaseId = original.CaseId;
        existing.CaseSequenceNumber = original.CaseSequenceNumber;
        existing.YearlySequenceNumber = original.YearlySequenceNumber;
        existing.SentDate = original.SentDate;
        existing.CreatedById = original.CreatedById;
        existing.CreatedDate = original.CreatedDate;

        var oldManualRefNormalized = CaseAuditSerializer.NormalizeOptionalText(original.ManualReferenceNumber);
        var oldSenderNormalized = CaseAuditSerializer.NormalizeOptionalText(original.Sender);
        var oldReceiverNormalized = CaseAuditSerializer.NormalizeOptionalText(original.Receiver);
        var oldSubjectNormalized = CaseAuditSerializer.NormalizeOptionalText(original.Subject);
        var oldMessageContentNormalized = original.MessageContent?.Trim() ?? string.Empty;
        var oldDateReceivedNormalized = CaseAuditSerializer.NormalizeOptionalDate(original.DateReceived);
        var oldResponseContentNormalized = CaseAuditSerializer.NormalizeOptionalText(original.ResponseContent);
        var oldResponseDateNormalized = CaseAuditSerializer.NormalizeOptionalDate(original.ResponseDate);

        if (string.Equals(oldManualRefNormalized, newManualReferenceNumber, StringComparison.Ordinal) &&
            string.Equals(oldSenderNormalized, newSender, StringComparison.Ordinal) &&
            string.Equals(oldReceiverNormalized, newReceiver, StringComparison.Ordinal) &&
            string.Equals(oldSubjectNormalized, newSubject, StringComparison.Ordinal) &&
            string.Equals(oldMessageContentNormalized, newMessageContent, StringComparison.Ordinal) &&
            Nullable.Equals(oldDateReceivedNormalized, newDateReceived) &&
            string.Equals(oldResponseContentNormalized, newResponseContent, StringComparison.Ordinal) &&
            Nullable.Equals(oldResponseDateNormalized, newResponseDate) &&
            original.RequiresReply == newRequiresReply &&
            Nullable.Equals(oldExpectedReplyDateNormalized, newExpectedReplyDate) &&
            original.CreatedById == targetAuthorId)
        {
            existing.ManualReferenceNumber = original.ManualReferenceNumber;
            existing.Sender = original.Sender;
            existing.Receiver = original.Receiver;
            existing.Subject = original.Subject;
            existing.MessageContent = original.MessageContent ?? string.Empty;
            existing.DateReceived = original.DateReceived;
            existing.ResponseContent = original.ResponseContent;
            existing.ResponseDate = original.ResponseDate;
            existing.RequiresReply = original.RequiresReply;
            existing.ExpectedReplyDate = original.ExpectedReplyDate;
            context.Entry(existing).State = EntityState.Unchanged;
            return existing;
        }

        var oldSnapshot = new
        {
            original.Id,
            original.CaseId,
            original.CaseSequenceNumber,
            original.YearlySequenceNumber,
            ManualReferenceNumber = oldManualRefNormalized,
            original.Sender,
            original.Receiver,
            original.Subject,
            original.MessageContent,
            original.SentDate,
            DateReceived = oldDateReceivedNormalized,
            original.ResponseContent,
            ResponseDate = oldResponseDateNormalized,
            original.RequiresReply,
            ExpectedReplyDate = oldExpectedReplyDateNormalized,
            original.CreatedById,
            AuthorName = original.CreatedBy?.Name
        };

        var newSnapshot = new
        {
            original.Id,
            original.CaseId,
            original.CaseSequenceNumber,
            original.YearlySequenceNumber,
            ManualReferenceNumber = newManualReferenceNumber,
            Sender = newSender,
            Receiver = newReceiver,
            Subject = newSubject,
            MessageContent = newMessageContent,
            original.SentDate,
            DateReceived = newDateReceived,
            ResponseContent = newResponseContent,
            ResponseDate = newResponseDate,
            RequiresReply = newRequiresReply,
            ExpectedReplyDate = newExpectedReplyDate,
            CreatedById = targetAuthorId,
            AuthorName = targetAuthorName
        };

        var startedTransaction = context.Database.CurrentTransaction == null;
        await using var transaction = startedTransaction
            ? await context.Database.BeginTransactionAsync()
            : null;

        try
        {
            existing.ManualReferenceNumber = newManualReferenceNumber;
            existing.Sender = newSender;
            existing.Receiver = newReceiver;
            existing.Subject = newSubject;
            existing.MessageContent = newMessageContent;
            existing.DateReceived = newDateReceived;
            existing.ResponseContent = newResponseContent;
            existing.ResponseDate = newResponseDate;
            existing.RequiresReply = newRequiresReply;
            existing.ExpectedReplyDate = newExpectedReplyDate;
            existing.CreatedById = targetAuthorId;

            var auditLog = new AuditLog
            {
                CaseId = original.CaseId,
                ActionType = "تعديل مراسلة",
                ActionDescription = $"تم تعديل المراسلة رقم {original.YearlySequenceNumber} بواسطة {modifier.Name}",
                PerformedById = modifier.Id,
                PerformedBy = modifier,
                PerformedByName = modifier.Name,
                Timestamp = _timeProvider.GetLocalNow().DateTime,
                OldValues = JsonSerializer.Serialize(oldSnapshot, CaseAuditSerializer.ReadableAuditJsonOptions),
                NewValues = JsonSerializer.Serialize(newSnapshot, CaseAuditSerializer.ReadableAuditJsonOptions)
            };
            context.AuditLogs.Add(auditLog);

            await context.SaveChangesAsync();

            if (transaction != null)
            {
                await transaction.CommitAsync();
            }

            return existing;
        }
        catch (Exception ex)
        {
            await TransactionRollbackHelper.RollbackSafelyAsync(
                transaction,
                ex,
                nameof(UpdateCorrespondenceAsync),
                _loggingService);
            throw;
        }
    }

    public Task DeleteCorrespondenceAsync(int correspondenceId) =>
        DeleteCorrespondenceAsync(correspondenceId, deleterId: null);

    public async Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterId)
    {
        deleterId = CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, deleterId);

        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var startedTransaction = context.Database.CurrentTransaction == null;
        await using var transaction = startedTransaction
            ? await context.Database.BeginTransactionAsync()
            : null;

        try
        {
            var corr = await context.Correspondences
                .FirstOrDefaultAsync(c => c.Id == correspondenceId);
            if (corr != null)
            {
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
                    deleterId ?? _currentUserSession?.CurrentUserId ?? (corr.CreatedById > 0 ? corr.CreatedById : null));

                var now = _timeProvider.GetLocalNow().DateTime;
                corr.IsDeleted = true;
                corr.DeletedAt = now;
                corr.DeletedById = resolvedActor?.Id;

                if (resolvedActor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = corr.CaseId,
                        ActionType = "نقل مراسلة إلى سلة المحذوفات",
                        ActionDescription = $"تم نقل المراسلة رقم {corr.YearlySequenceNumber} إلى سلة المحذوفات بواسطة {resolvedActor.Name}",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            corr.Id,
                            corr.CaseId,
                            corr.YearlySequenceNumber,
                            IsDeleted = true,
                            DeletedAt = now,
                            DeletedById = resolvedActor.Id,
                            DeletedByName = resolvedActor.Name
                        }, CaseAuditSerializer.ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync();
            }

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
                nameof(DeleteCorrespondenceAsync),
                _loggingService);
            throw;
        }
    }

    /// <summary>
    /// الحصول على الرقم السنوي التالي للمراسلات
    /// </summary>
    public async Task<string> GetNextYearlySequenceNumberAsync(int year)
    {
        await using var lease = await AcquireContextAsync();
        return await CaseSequenceHelper.PreviewNextYearlySequenceNumberAsync(lease.Context, year);
    }

    /// <summary>
    /// البحث في المراسلات بالرقم السنوي
    /// </summary>
    public async Task<IEnumerable<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber)
    {
        await using var lease = await AcquireContextAsync();
        return await lease.Context.Correspondences
            .AsNoTrackingWithIdentityResolution()
            .AsSplitQuery()
            .Include(c => c.Case)
            .Include(c => c.CreatedBy)
            .Include(c => c.Attachments)
                .ThenInclude(a => a.UploadedBy)
            .Where(c => c.YearlySequenceNumber.Contains(yearlyNumber))
            .OrderByDescending(c => c.SentDate)
            .ToListAsync();
    }

    /// <summary>
    /// الحصول على جميع المراسلات مع بيانات الشكوى المرتبطة ومنشئ المراسلة والمرفقات المرتبطة بها
    /// </summary>
    public async Task<IEnumerable<Correspondence>> GetAllCorrespondencesAsync()
    {
        await using var lease = await AcquireContextAsync();
        return await lease.Context.Correspondences
            .AsNoTrackingWithIdentityResolution()
            .AsSplitQuery()
            .Include(c => c.Case)
            .Include(c => c.CreatedBy)
            .Include(c => c.Attachments)
                .ThenInclude(a => a.UploadedBy)
            .OrderByDescending(c => c.SentDate)
            .ThenByDescending(c => c.YearlySequenceNumber)
            .ToListAsync();
    }

    /// <summary>
    /// جلب مراسلة واحدة كاملة مع بيانات الشكوى والكاتب والمرفقات المرتبطة بها
    /// </summary>
    public async Task<Correspondence?> GetCorrespondenceByIdAsync(int correspondenceId)
    {
        if (correspondenceId <= 0)
        {
            return null;
        }

        await using var lease = await AcquireContextAsync();
        return await lease.Context.Correspondences
            .AsNoTrackingWithIdentityResolution()
            .AsSplitQuery()
            .Include(c => c.Case)
            .Include(c => c.CreatedBy)
            .Include(c => c.Attachments)
                .ThenInclude(a => a.UploadedBy)
            .FirstOrDefaultAsync(c => c.Id == correspondenceId);
    }

    /// <summary>
    /// جلب المرفقات المرتبطة بمراسلة محددة غير محذوفة
    /// </summary>
    public async Task<List<Attachment>> GetCorrespondenceAttachmentsAsync(int correspondenceId)
    {
        if (correspondenceId <= 0)
        {
            return new List<Attachment>();
        }

        await using var lease = await AcquireContextAsync();
        return await lease.Context.Attachments
            .AsNoTrackingWithIdentityResolution()
            .Include(a => a.UploadedBy)
            .Include(a => a.Correspondence)
            .Where(a => a.CorrespondenceId == correspondenceId &&
                        a.Correspondence != null &&
                        !a.Correspondence.IsDeleted)
            .OrderBy(a => a.UploadDate)
            .ThenBy(a => a.Id)
            .ToListAsync();
    }

    /// <summary>
    /// الحصول على المراسلات التي لم يُسجَّل لها رد بعد مرتبة من الأقدم إرسالاً (الأطول انتظاراً أولاً)
    /// </summary>
    public async Task<List<PendingCorrespondenceItem>> GetPendingReplyCorrespondencesAsync()
    {
        await using var lease = await AcquireContextAsync();
        var candidates = await lease.Context.Correspondences
            .AsNoTracking()
            .Where(co => co.RequiresReply && co.ResponseDate == null)
            .OrderBy(co => co.SentDate)
            .ThenBy(co => co.Id)
            .Select(co => new
            {
                co.Id,
                co.CaseId,
                CaseNumber = co.Case != null ? co.Case.CaseNumber : null,
                CustomerName = co.Case != null ? co.Case.CustomerName : string.Empty,
                SubscriberNumber = co.Case != null ? co.Case.SubscriberNumber : null,
                co.YearlySequenceNumber,
                co.ManualReferenceNumber,
                co.Sender,
                co.Receiver,
                co.Subject,
                co.SentDate,
                co.RequiresReply,
                co.ExpectedReplyDate,
                co.ResponseContent,
                CaseStatus = co.Case != null ? co.Case.Status : string.Empty,
                CasePriority = co.Case != null ? co.Case.Priority : null,
                AttachmentsCount = co.Attachments.Count()
            })
            .ToListAsync();

        var today = _timeProvider.GetLocalNow().Date;
        var results = new List<PendingCorrespondenceItem>(candidates.Count);

        foreach (var row in candidates)
        {
            if (!string.IsNullOrWhiteSpace(row.ResponseContent))
            {
                continue;
            }

            var displayCaseNumber = !string.IsNullOrWhiteSpace(row.CaseNumber)
                ? row.CaseNumber.Trim()
                : string.Create(CultureInfo.InvariantCulture, $"#{row.CaseId}");

            var (isOverdueExpected, daysPastExpected) =
                PendingCorrespondenceItem.ComputeExpectedReplyStatus(row.ExpectedReplyDate, today);

            results.Add(new PendingCorrespondenceItem
            {
                CorrespondenceId = row.Id,
                CaseId = row.CaseId,
                CaseNumber = displayCaseNumber,
                CustomerName = row.CustomerName ?? string.Empty,
                SubscriberNumber = row.SubscriberNumber,
                YearlySequenceNumber = row.YearlySequenceNumber ?? string.Empty,
                ManualReferenceNumber = row.ManualReferenceNumber,
                Sender = row.Sender,
                Receiver = row.Receiver,
                Subject = row.Subject,
                SentDate = row.SentDate,
                RequiresReply = row.RequiresReply,
                ExpectedReplyDate = row.ExpectedReplyDate,
                IsOverdueExpectedReply = isOverdueExpected,
                DaysPastExpectedReply = daysPastExpected,
                WaitingDays = PendingCorrespondenceItem.ComputeWaitingDays(row.SentDate, today),
                CaseStatus = row.CaseStatus ?? string.Empty,
                CasePriority = CasePriorities.Normalize(row.CasePriority),
                AttachmentsCount = row.AttachmentsCount
            });
        }

        return results;
    }
}
