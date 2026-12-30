using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Encodings.Web;
using System.Text.Json;
using System;
using System.Globalization;

namespace CustomerIssuesManager.Core.Services
{
    public class CaseService : ICaseService
    {
        public const int MaxCaseTitleLength = 200;
        public const int MaxManualReferenceNumberLength = 100;
        private const string SolvedStatus = "تم حلها";
        private const string ClosedStatus = "مغلقة";
        private const int IdQueryBatchSize = 500;

        private static bool IsSolvedStatus(string? status) =>
            string.Equals(status?.Trim(), SolvedStatus, StringComparison.Ordinal);

        private static bool IsClosedStatus(string? status) =>
            string.Equals(status?.Trim(), ClosedStatus, StringComparison.Ordinal);

        private static bool IsValidDate(DateTime? value) =>
            value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > 1;

        private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static string SerializeCaseAuditSnapshot(Case caseEntity)
        {
            var snapshot = new
            {
                caseEntity.Id,
                caseEntity.CaseNumber,
                caseEntity.CustomerName,
                caseEntity.Title,
                caseEntity.SubscriberNumber,
                caseEntity.Phone,
                caseEntity.Address,
                caseEntity.CategoryId,
                caseEntity.Status,
                Priority = CasePriorities.Normalize(caseEntity.Priority),
                caseEntity.ProblemDescription,
                caseEntity.ActionsTaken,
                caseEntity.LastMeterReading,
                caseEntity.LastReadingDate,
                caseEntity.DebtAmount,
                caseEntity.ReceivedDate,
                caseEntity.CreatedDate,
                caseEntity.CreatedById,
                caseEntity.ModifiedDate,
                caseEntity.ModifiedById,
                caseEntity.SolvedDate,
                caseEntity.SolvedById,
                caseEntity.ResponsibleEmployeeId
            };

            return JsonSerializer.Serialize(snapshot, ReadableAuditJsonOptions);
        }

        private const int MaxCorrespondenceSequenceRetries = 5;
        private const int MaxCaseNumberRetries = 5;
        public const string DefaultCategoryColorCode = "#1D4ED8";
        public const string LastActiveCategoryGuardMessage =
            "لا يمكن تعطيل أو حذف آخر تصنيف نشط في النظام. يجب أن يظل تصنيف واحد نشط على الأقل.";
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> CorrespondenceSequenceLocks =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> CaseNumberSequenceLocks =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> CategoryOperationLocks =
            new(StringComparer.OrdinalIgnoreCase);

        private readonly IDbContextFactory<AppDbContext>? _contextFactory;
        private readonly AppDbContext? _sharedContext;
        private IFileManagerService? _fileManagerService;
        private readonly ICurrentUserSession? _currentUserSession;

        [ActivatorUtilitiesConstructor]
        public CaseService(
            IDbContextFactory<AppDbContext> contextFactory,
            IFileManagerService? fileManagerService = null,
            ICurrentUserSession? currentUserSession = null)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _fileManagerService = fileManagerService;
            _currentUserSession = currentUserSession;
        }

        public CaseService(
            AppDbContext context,
            IFileManagerService? fileManagerService = null,
            ICurrentUserSession? currentUserSession = null)
        {
            _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
            _fileManagerService = fileManagerService;
            _currentUserSession = currentUserSession;
        }

        private IFileManagerService GetFileManagerService()
        {
            return _fileManagerService ??= new FileManagerService();
        }

        private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default)
        {
            return DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);
        }

        private int ResolveAuthenticatedActorId(int requestedActorId)
        {
            if (_currentUserSession != null)
            {
                if (!_currentUserSession.IsAuthenticated || _currentUserSession.CurrentUserId is not int sessionUserId)
                {
                    throw new UnauthorizedAccessException("يجب تسجيل الدخول أولاً لتنفيذ هذه العملية.");
                }

                return sessionUserId;
            }

            return requestedActorId;
        }

        private int? ResolveAuthenticatedOptionalActorId(int? requestedActorId)
        {
            if (_currentUserSession != null)
            {
                if (!_currentUserSession.IsAuthenticated || _currentUserSession.CurrentUserId is not int sessionUserId)
                {
                    throw new UnauthorizedAccessException("يجب تسجيل الدخول أولاً لتنفيذ هذه العملية.");
                }

                return sessionUserId;
            }

            return requestedActorId;
        }

        private static string GetCorrespondenceLockKey(AppDbContext context)
        {
            var connectionString = context.Database.GetConnectionString();
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                try
                {
                    var builder = new SqliteConnectionStringBuilder(connectionString);
                    var dataSource = builder.DataSource?.Trim();
                    if (!string.IsNullOrWhiteSpace(dataSource))
                    {
                        if (string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
                            dataSource.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase) ||
                            builder.Mode == SqliteOpenMode.Memory)
                        {
                            return $"memory:{context.Database.GetDbConnection().GetHashCode()}";
                        }

                        if (!dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                return Path.GetFullPath(dataSource);
                            }
                            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                            {
                                return dataSource;
                            }
                        }

                        return dataSource;
                    }
                }
                catch
                {
                    return connectionString.Trim();
                }
            }

            return $"connection:{context.Database.GetDbConnection().GetHashCode()}";
        }

        private static string BuildCaseSequenceKey(int year, int month) =>
            string.Create(CultureInfo.InvariantCulture, $"CASE:{year:D4}-{month:D2}");

        private static string BuildCorrespondenceYearSequenceKey(int year) =>
            string.Create(CultureInfo.InvariantCulture, $"CORR:{year:D4}");

        private static string BuildCaseCorrespondenceSequenceKey(int caseId) =>
            string.Create(CultureInfo.InvariantCulture, $"CASE_CORR:{caseId}");

        private static bool TryParseLeadingPositiveInt(string? text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var trimmed = text.Trim();
            int len = 0;
            while (len < trimmed.Length && trimmed[len] >= '0' && trimmed[len] <= '9')
            {
                len++;
            }

            return len > 0 &&
                   int.TryParse(trimmed[..len], NumberStyles.Integer, CultureInfo.InvariantCulture, out value) &&
                   value > 0;
        }

        private static async Task<SequenceCounter> UpsertSequenceCounterAsync(
            AppDbContext context,
            string sequenceKey,
            int year,
            int lastValue,
            DateTime now)
        {
            var counter = await context.SequenceCounters
                .FirstOrDefaultAsync(sc => sc.SequenceKey == sequenceKey);

            if (counter == null)
            {
                counter = new SequenceCounter
                {
                    SequenceKey = sequenceKey,
                    Year = year,
                    LastValue = lastValue,
                    UpdatedAt = now
                };
                context.SequenceCounters.Add(counter);
            }
            else
            {
                counter.Year = year;
                if (lastValue > counter.LastValue)
                {
                    counter.LastValue = lastValue;
                }
                counter.UpdatedAt = now;
            }

            return counter;
        }

        private static async Task<(string CaseNumber, SequenceCounter Counter)> AllocateNextCaseNumberAsync(
            AppDbContext context,
            int year,
            int month,
            DateTime now)
        {
            var prefix = CaseNumberHelper.FormatPrefix(year, month);
            var existingNumbers = await context.Cases
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.CaseNumber != null && c.CaseNumber.StartsWith(prefix))
                .Select(c => c.CaseNumber!)
                .ToListAsync();

            var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
            var maxSequence = 0;

            foreach (var existingNumber in existingNumbers)
            {
                if (!string.IsNullOrWhiteSpace(existingNumber) &&
                    existingNumber.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var suffix = existingNumber[prefix.Length..];
                    if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                    {
                        maxSequence = parsed;
                    }
                }
            }

            var seqKey = BuildCaseSequenceKey(year, month);
            var existingCounter = await context.SequenceCounters
                .AsNoTracking()
                .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
            if (existingCounter != null && existingCounter.LastValue > maxSequence)
            {
                maxSequence = existingCounter.LastValue;
            }

            var nextSequence = maxSequence + 1;
            var candidate = CaseNumberHelper.Format(year, month, nextSequence);
            while (existingSet.Contains(candidate))
            {
                nextSequence++;
                candidate = CaseNumberHelper.Format(year, month, nextSequence);
            }

            var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, year, nextSequence, now);
            return (candidate, trackedCounter);
        }

        private static async Task<string> PreviewNextYearlySequenceNumberAsync(AppDbContext context, int year)
        {
            var yearPrefix = $"{year:D4}-";
            var existingNumbers = await context.Correspondences
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.SentDate.Year == year || c.YearlySequenceNumber.StartsWith(yearPrefix))
                .Select(c => c.YearlySequenceNumber)
                .ToListAsync();

            var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
            var maxSequence = 0;

            foreach (var existingNumber in existingNumbers)
            {
                if (!string.IsNullOrWhiteSpace(existingNumber) &&
                    existingNumber.StartsWith(yearPrefix, StringComparison.Ordinal))
                {
                    var suffix = existingNumber[yearPrefix.Length..];
                    if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                    {
                        maxSequence = parsed;
                    }
                }
            }

            var seqKey = BuildCorrespondenceYearSequenceKey(year);
            var existingCounter = await context.SequenceCounters
                .AsNoTracking()
                .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
            if (existingCounter != null && existingCounter.LastValue > maxSequence)
            {
                maxSequence = existingCounter.LastValue;
            }

            var nextSequence = maxSequence + 1;
            var candidate = $"{year:D4}-{nextSequence:D4}";
            while (existingSet.Contains(candidate))
            {
                nextSequence++;
                candidate = $"{year:D4}-{nextSequence:D4}";
            }

            return candidate;
        }

        private static async Task<(string YearlyNumber, SequenceCounter Counter)> AllocateNextYearlySequenceNumberAsync(
            AppDbContext context,
            int year,
            DateTime now)
        {
            var yearPrefix = $"{year:D4}-";
            var existingNumbers = await context.Correspondences
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.SentDate.Year == year || c.YearlySequenceNumber.StartsWith(yearPrefix))
                .Select(c => c.YearlySequenceNumber)
                .ToListAsync();

            var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
            var maxSequence = 0;

            foreach (var existingNumber in existingNumbers)
            {
                if (!string.IsNullOrWhiteSpace(existingNumber) &&
                    existingNumber.StartsWith(yearPrefix, StringComparison.Ordinal))
                {
                    var suffix = existingNumber[yearPrefix.Length..];
                    if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                    {
                        maxSequence = parsed;
                    }
                }
            }

            var seqKey = BuildCorrespondenceYearSequenceKey(year);
            var existingCounter = await context.SequenceCounters
                .AsNoTracking()
                .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
            if (existingCounter != null && existingCounter.LastValue > maxSequence)
            {
                maxSequence = existingCounter.LastValue;
            }

            var nextSequence = maxSequence + 1;
            var candidate = $"{year:D4}-{nextSequence:D4}";
            while (existingSet.Contains(candidate))
            {
                nextSequence++;
                candidate = $"{year:D4}-{nextSequence:D4}";
            }

            var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, year, nextSequence, now);
            return (candidate, trackedCounter);
        }

        private static async Task<(int CaseSequence, SequenceCounter Counter)> AllocateNextCaseCorrespondenceSequenceAsync(
            AppDbContext context,
            int caseId,
            DateTime now)
        {
            var maxCaseSequence = await context.Correspondences
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(c => c.CaseId == caseId)
                .Select(c => (int?)c.CaseSequenceNumber)
                .MaxAsync() ?? 0;

            var seqKey = BuildCaseCorrespondenceSequenceKey(caseId);
            var existingCounter = await context.SequenceCounters
                .AsNoTracking()
                .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
            if (existingCounter != null && existingCounter.LastValue > maxCaseSequence)
            {
                maxCaseSequence = existingCounter.LastValue;
            }

            var nextSeq = maxCaseSequence + 1;
            var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, 0, nextSeq, now);
            return (nextSeq, trackedCounter);
        }

        private static bool IsTransientSqliteConcurrencyException(Exception ex)
        {
            if (ex is SqliteException sqliteEx)
            {
                return sqliteEx.SqliteErrorCode is 5 or 6 or 19; // SQLITE_BUSY, SQLITE_LOCKED, SQLITE_CONSTRAINT
            }

            if (ex is DbUpdateException dbUpdateEx && dbUpdateEx.InnerException is SqliteException innerSqliteEx)
            {
                return innerSqliteEx.SqliteErrorCode is 5 or 6 or 19;
            }

            return false;
        }

        public async Task<IEnumerable<Case>> GetAllCasesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();
        }

        public async Task<IEnumerable<Case>> GetActiveCasesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .Where(c => c.Status != SolvedStatus && c.Status != ClosedStatus)
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();
        }

        public async Task<Case> GetCaseByIdAsync(int caseId)
        {
            await using var lease = await AcquireContextAsync();
            return (await lease.Context.Cases
                .AsNoTracking()
                .AsSplitQuery()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .Include(c => c.Correspondences)
                    .ThenInclude(co => co.CreatedBy)
                .Include(c => c.Attachments)
                    .ThenInclude(a => a.UploadedBy)
                .Include(c => c.AuditLogs)
                    .ThenInclude(l => l.PerformedBy)
                .FirstOrDefaultAsync(c => c.Id == caseId))!;
        }

        public async Task<Case> CreateCaseAsync(Case newCase, int creatorId)
        {
            if (newCase == null)
                throw new ArgumentNullException(nameof(newCase));

            creatorId = ResolveAuthenticatedActorId(creatorId);

            var receivedDateCheck = CaseDateValidator.ValidateNotFutureDate(newCase.ReceivedDate, "تاريخ الاستلام");
            if (!receivedDateCheck.IsValid)
            {
                throw new ArgumentException(receivedDateCheck.ErrorMessage, nameof(newCase));
            }

            var lastReadingDateCheck = CaseDateValidator.ValidateNotFutureDate(newCase.LastReadingDate, "تاريخ آخر قراءة");
            if (!lastReadingDateCheck.IsValid)
            {
                throw new ArgumentException(lastReadingDateCheck.ErrorMessage, nameof(newCase));
            }

            var normalizedTitle = NormalizeOptionalTextWithMaxLength(newCase.Title, MaxCaseTitleLength, "عنوان القضية");
            var normalizedPriority = CasePriorities.Normalize(newCase.Priority);
            var suppliedSolvedDate = newCase.SolvedDate;
            var suppliedSolvedById = newCase.SolvedById;

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CaseNumberSequenceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                for (int attempt = 1; attempt <= MaxCaseNumberRetries; attempt++)
                {
                    await using var lease = await AcquireContextAsync();
                    var context = lease.Context;

                    var creator = await context.Employees.FindAsync(creatorId);
                    if (creator == null)
                        throw new ArgumentException($"Employee with ID {creatorId} not found", nameof(creatorId));

                    var category = await context.IssueCategories.FindAsync(newCase.CategoryId);
                    if (category == null)
                        throw new ArgumentException($"Category with ID {newCase.CategoryId} not found", nameof(newCase));

                    Employee? responsibleEmployee = null;
                    if (newCase.ResponsibleEmployeeId.HasValue)
                    {
                        responsibleEmployee = await context.Employees.FindAsync(newCase.ResponsibleEmployeeId.Value);
                        if (responsibleEmployee == null)
                            throw new ArgumentException($"Employee with ID {newCase.ResponsibleEmployeeId.Value} not found", nameof(newCase));
                    }

                    var startedTransaction = context.Database.CurrentTransaction == null;
                    await using var transaction = startedTransaction
                        ? await context.Database.BeginTransactionAsync()
                        : null;

                    AuditLog? auditLog = null;
                    SequenceCounter? allocatedCounter = null;
                    try
                    {
                        var now = System.DateTime.Now;
                        if (!newCase.CreatedDate.HasValue)
                        {
                            newCase.CreatedDate = now;
                        }

                        var (caseYear, caseMonth) = CaseNumberHelper.ResolveYearMonth(newCase.CreatedDate, now);
                        var (allocatedCaseNumber, counter) = await AllocateNextCaseNumberAsync(context, caseYear, caseMonth, now);
                        allocatedCounter = counter;
                        newCase.CaseNumber = allocatedCaseNumber;
                        newCase.RowVersion = 1;
                        newCase.IsDeleted = false;
                        newCase.DeletedAt = null;
                        newCase.DeletedById = null;
                        newCase.DeletedBy = null;
                        newCase.Title = normalizedTitle;
                        newCase.Priority = normalizedPriority;
                        newCase.CreatedById = creatorId;
                        newCase.CreatedBy = creator;
                        newCase.Category = category;
                        newCase.ModifiedBy = null;
                        newCase.ResponsibleEmployee = responsibleEmployee;

                        if (IsSolvedStatus(newCase.Status))
                        {
                            newCase.SolvedDate = IsValidDate(suppliedSolvedDate) ? suppliedSolvedDate : now;

                            int resolvedSolvedById = suppliedSolvedById is int providedSolvedById && providedSolvedById > 0
                                ? providedSolvedById
                                : creatorId;
                            var solvedBy = resolvedSolvedById == creatorId
                                ? creator
                                : await context.Employees.FindAsync(resolvedSolvedById) ?? creator;
                            newCase.SolvedById = solvedBy.Id;
                            newCase.SolvedBy = solvedBy;
                        }
                        else if (IsClosedStatus(newCase.Status))
                        {
                            newCase.SolvedDate = IsValidDate(suppliedSolvedDate) ? suppliedSolvedDate : null;
                            if (suppliedSolvedById is int providedSolvedById && providedSolvedById > 0)
                            {
                                var solvedBy = providedSolvedById == creatorId
                                    ? creator
                                    : await context.Employees.FindAsync(providedSolvedById);
                                newCase.SolvedById = solvedBy?.Id;
                                newCase.SolvedBy = solvedBy;
                            }
                            else
                            {
                                newCase.SolvedById = null;
                                newCase.SolvedBy = null;
                            }
                        }
                        else
                        {
                            newCase.SolvedDate = null;
                            newCase.SolvedById = null;
                            newCase.SolvedBy = null;
                        }

                        context.Cases.Add(newCase);

                        // Save the case first to get the ID
                        await context.SaveChangesAsync();

                        auditLog = new AuditLog
                        {
                            Case = newCase,
                            CaseId = newCase.Id,
                            ActionType = "إنشاء",
                            ActionDescription = $"تم إنشاء مشكلة جديدة رقم {newCase.CaseNumber} للعميل: {newCase.CustomerName}",
                            PerformedById = creatorId,
                            PerformedBy = creator,
                            PerformedByName = creator.Name,
                            Timestamp = System.DateTime.Now,
                            NewValues = SerializeCaseAuditSnapshot(newCase)
                        };
                        context.AuditLogs.Add(auditLog);

                        await context.SaveChangesAsync();

                        if (transaction != null)
                        {
                            await transaction.CommitAsync();
                        }

                        return newCase;
                    }
                    catch (Exception ex) when (attempt < MaxCaseNumberRetries && IsTransientSqliteConcurrencyException(ex))
                    {
                        if (transaction != null)
                        {
                            try
                            {
                                await transaction.RollbackAsync();
                            }
                            catch
                            {
                                // Preserve retry flow if rollback fails on a closed/aborted transaction
                            }
                        }

                        if (_contextFactory == null)
                        {
                            context.Entry(newCase).State = EntityState.Detached;
                            if (auditLog != null)
                            {
                                context.Entry(auditLog).State = EntityState.Detached;
                            }
                            if (allocatedCounter != null)
                            {
                                context.Entry(allocatedCounter).State = EntityState.Detached;
                            }
                        }

                        newCase.Id = 0;
                        newCase.CaseNumber = null;
                        await Task.Delay(attempt * 25);
                    }
                    catch
                    {
                        if (transaction != null)
                        {
                            try
                            {
                                await transaction.RollbackAsync();
                            }
                            catch
                            {
                                // Preserve original exception
                            }
                        }

                        throw;
                    }
                }

                throw new InvalidOperationException("تعذر حفظ المشكلة وتوليد رقم شكوى فريد بعد عدة محاولات.");
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task UpdateCaseAsync(Case caseToUpdate, int modifierId)
        {
            if (caseToUpdate == null)
                throw new ArgumentNullException(nameof(caseToUpdate));

            modifierId = ResolveAuthenticatedActorId(modifierId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var originalCase = await context.Cases
                .AsNoTracking()
                .Include(c => c.ResponsibleEmployee)
                .FirstOrDefaultAsync(c => c.Id == caseToUpdate.Id);
            if (originalCase == null)
                throw new ArgumentException($"Case with ID {caseToUpdate.Id} not found", nameof(caseToUpdate));

            var receivedDateCheck = CaseDateValidator.ValidateNotFutureDate(
                caseToUpdate.ReceivedDate,
                "تاريخ الاستلام",
                originalStoredValue: originalCase.ReceivedDate);
            if (!receivedDateCheck.IsValid)
            {
                throw new ArgumentException(receivedDateCheck.ErrorMessage, nameof(caseToUpdate));
            }

            var lastReadingDateCheck = CaseDateValidator.ValidateNotFutureDate(
                caseToUpdate.LastReadingDate,
                "تاريخ آخر قراءة",
                originalStoredValue: originalCase.LastReadingDate);
            if (!lastReadingDateCheck.IsValid)
            {
                throw new ArgumentException(lastReadingDateCheck.ErrorMessage, nameof(caseToUpdate));
            }

            var modifier = await context.Employees.FindAsync(modifierId);
            if (modifier == null)
                throw new ArgumentException($"Employee with ID {modifierId} not found", nameof(modifierId));

            var category = await context.IssueCategories.FindAsync(caseToUpdate.CategoryId);
            if (category == null)
                throw new ArgumentException($"Category with ID {caseToUpdate.CategoryId} not found", nameof(caseToUpdate));

            Employee? newResponsibleEmployee = null;
            if (caseToUpdate.ResponsibleEmployeeId.HasValue)
            {
                newResponsibleEmployee = await context.Employees.FindAsync(caseToUpdate.ResponsibleEmployeeId.Value);
                if (newResponsibleEmployee == null)
                    throw new ArgumentException($"Employee with ID {caseToUpdate.ResponsibleEmployeeId.Value} not found", nameof(caseToUpdate));
            }

            var existing = await context.Cases.FirstAsync(c => c.Id == caseToUpdate.Id);

            var expectedRowVersion = caseToUpdate.RowVersion;
            if (expectedRowVersion != existing.RowVersion)
            {
                throw new CaseConcurrencyConflictException(
                    caseToUpdate.Id,
                    expectedRowVersion,
                    existing.RowVersion);
            }

            var normalizedTitle = NormalizeOptionalTextWithMaxLength(caseToUpdate.Title, MaxCaseTitleLength, "عنوان القضية");
            var originalPriority = CasePriorities.Normalize(originalCase.Priority);
            var normalizedNewPriority = CasePriorities.Normalize(caseToUpdate.Priority);
            var now = System.DateTime.Now;
            var wasSolved = IsSolvedStatus(originalCase.Status);
            var isNowSolved = IsSolvedStatus(caseToUpdate.Status);
            var isNowClosed = IsClosedStatus(caseToUpdate.Status);

            DateTime? resolvedSolvedDate;
            int? resolvedSolvedById;
            Employee? resolvedSolvedBy = null;

            if (isNowSolved)
            {
                if (!wasSolved)
                {
                    // Transition INTO "تم حلها" -> stamp SolvedDate = now (if null/invalid) & SolvedById = modifierId (if null)
                    resolvedSolvedDate = IsValidDate(caseToUpdate.SolvedDate) ? caseToUpdate.SolvedDate : now;
                    resolvedSolvedById = caseToUpdate.SolvedById is int suppliedSolvedId && suppliedSolvedId > 0
                        ? suppliedSolvedId
                        : modifierId;
                    resolvedSolvedBy = resolvedSolvedById == modifierId
                        ? modifier
                        : await context.Employees.FindAsync(resolvedSolvedById.Value) ?? modifier;
                    resolvedSolvedById = resolvedSolvedBy.Id;
                }
                else
                {
                    // Stays "تم حلها" -> preserve existing SolvedDate/SolvedById (or backfill if previously null/invalid)
                    resolvedSolvedDate = IsValidDate(originalCase.SolvedDate) ? originalCase.SolvedDate : now;
                    resolvedSolvedById = originalCase.SolvedById is int origSolvedId && origSolvedId > 0
                        ? origSolvedId
                        : modifierId;
                    resolvedSolvedBy = resolvedSolvedById == modifierId
                        ? modifier
                        : await context.Employees.FindAsync(resolvedSolvedById.Value);
                }
            }
            else if (isNowClosed)
            {
                // Transition to / staying "مغلقة" -> preserve existing SolvedDate & SolvedById untouched
                resolvedSolvedDate = originalCase.SolvedDate;
                resolvedSolvedById = originalCase.SolvedById;
                if (resolvedSolvedById.HasValue)
                {
                    resolvedSolvedBy = resolvedSolvedById.Value == modifierId
                        ? modifier
                        : await context.Employees.FindAsync(resolvedSolvedById.Value);
                }
            }
            else
            {
                // Reopened / active status -> clear SolvedDate & SolvedById
                resolvedSolvedDate = null;
                resolvedSolvedById = null;
                resolvedSolvedBy = null;
            }

            // Explicitly copy only editable fields onto the loaded entity
            existing.CustomerName = caseToUpdate.CustomerName;
            existing.Title = normalizedTitle;
            existing.SubscriberNumber = caseToUpdate.SubscriberNumber;
            existing.Phone = caseToUpdate.Phone;
            existing.Address = caseToUpdate.Address;
            existing.CategoryId = category.Id;
            existing.Category = category;
            existing.Status = caseToUpdate.Status;
            existing.Priority = normalizedNewPriority;
            existing.ProblemDescription = caseToUpdate.ProblemDescription;
            existing.ActionsTaken = caseToUpdate.ActionsTaken;
            existing.LastMeterReading = caseToUpdate.LastMeterReading;
            existing.LastReadingDate = caseToUpdate.LastReadingDate;
            existing.DebtAmount = caseToUpdate.DebtAmount;
            existing.ReceivedDate = caseToUpdate.ReceivedDate;
            existing.SolvedDate = resolvedSolvedDate;
            existing.SolvedById = resolvedSolvedById;
            existing.SolvedBy = resolvedSolvedBy;
            existing.ResponsibleEmployeeId = caseToUpdate.ResponsibleEmployeeId;
            existing.ResponsibleEmployee = newResponsibleEmployee;

            // Unconditionally protect immutable creation metadata & official CaseNumber
            existing.CaseNumber = originalCase.CaseNumber;
            existing.CreatedDate = originalCase.CreatedDate;
            existing.CreatedById = originalCase.CreatedById;
            var entry = context.Entry(existing);
            entry.Property(c => c.CaseNumber).IsModified = false;
            entry.Property(c => c.CreatedDate).IsModified = false;
            entry.Property(c => c.CreatedById).IsModified = false;

            // Update modification metadata & advance optimistic concurrency token
            existing.ModifiedById = modifierId;
            existing.ModifiedDate = now;
            entry.Property(c => c.RowVersion).OriginalValue = expectedRowVersion;
            existing.RowVersion = expectedRowVersion + 1;

            var auditLog = new AuditLog
            {
                Case = existing,
                CaseId = existing.Id,
                ActionType = "تعديل",
                ActionDescription = $"تم تعديل المشكلة الخاصة بالعميل: {existing.CustomerName}",
                PerformedById = modifierId,
                PerformedBy = modifier,
                PerformedByName = modifier.Name,
                Timestamp = now,
                OldValues = SerializeCaseAuditSnapshot(originalCase),
                NewValues = SerializeCaseAuditSnapshot(existing)
            };
            context.AuditLogs.Add(auditLog);

            if (!string.Equals(originalPriority, normalizedNewPriority, StringComparison.Ordinal))
            {
                var priorityAuditLog = new AuditLog
                {
                    Case = existing,
                    CaseId = existing.Id,
                    ActionType = "تغيير الأولوية",
                    ActionDescription = $"تم تغيير أولوية المشكلة من '{originalPriority}' إلى '{normalizedNewPriority}'",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = JsonSerializer.Serialize(new { Priority = originalPriority }, ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(new { Priority = normalizedNewPriority }, ReadableAuditJsonOptions)
                };
                context.AuditLogs.Add(priorityAuditLog);
            }

            if (originalCase.ResponsibleEmployeeId != existing.ResponsibleEmployeeId)
            {
                var oldResponsibleName = !string.IsNullOrWhiteSpace(originalCase.ResponsibleEmployee?.Name)
                    ? originalCase.ResponsibleEmployee.Name
                    : "غير محدد";
                var newResponsibleName = !string.IsNullOrWhiteSpace(newResponsibleEmployee?.Name)
                    ? newResponsibleEmployee.Name
                    : "غير محدد";

                var responsibleAuditLog = new AuditLog
                {
                    Case = existing,
                    CaseId = existing.Id,
                    ActionType = "تغيير الموظف المسؤول",
                    ActionDescription = $"تم تغيير الموظف المسؤول من '{oldResponsibleName}' إلى '{newResponsibleName}'",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = JsonSerializer.Serialize(new
                    {
                        ResponsibleEmployeeId = originalCase.ResponsibleEmployeeId,
                        ResponsibleEmployeeName = oldResponsibleName
                    }, ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(new
                    {
                        ResponsibleEmployeeId = existing.ResponsibleEmployeeId,
                        ResponsibleEmployeeName = newResponsibleName
                    }, ReadableAuditJsonOptions)
                };
                context.AuditLogs.Add(responsibleAuditLog);
            }

            try
            {
                await context.SaveChangesAsync();
            }
            catch (DbUpdateConcurrencyException ex)
            {
                throw new CaseConcurrencyConflictException(
                    caseToUpdate.Id,
                    expectedRowVersion,
                    actualRowVersion: null,
                    innerException: ex);
            }

            // Sync caller reference ONLY after database commit succeeds
            caseToUpdate.CaseNumber = originalCase.CaseNumber;
            caseToUpdate.Title = normalizedTitle;
            caseToUpdate.CreatedDate = originalCase.CreatedDate;
            caseToUpdate.CreatedById = originalCase.CreatedById;
            caseToUpdate.Priority = normalizedNewPriority;
            caseToUpdate.ResponsibleEmployee = newResponsibleEmployee;
            caseToUpdate.ModifiedById = modifierId;
            caseToUpdate.ModifiedBy = modifier;
            caseToUpdate.ModifiedDate = now;
            caseToUpdate.SolvedDate = resolvedSolvedDate;
            caseToUpdate.SolvedById = resolvedSolvedById;
            caseToUpdate.SolvedBy = resolvedSolvedBy;
            caseToUpdate.RowVersion = existing.RowVersion;
        }

        public async Task DeleteCaseAsync(int caseId, int deleterId)
        {
            deleterId = ResolveAuthenticatedActorId(deleterId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var caseToDelete = await context.Cases
                    .FirstOrDefaultAsync(c => c.Id == caseId);
                if (caseToDelete == null)
                    throw new ArgumentException($"Case with ID {caseId} not found", nameof(caseId));

                var deleter = await context.Employees.FindAsync(deleterId);
                if (deleter == null)
                    throw new ArgumentException($"Employee with ID {deleterId} not found", nameof(deleterId));

                var oldValues = SerializeCaseAuditSnapshot(caseToDelete);
                var now = System.DateTime.Now;

                // Soft-delete: keep DB row and managed attachment files intact until Admin permanently deletes from Recycle Bin
                caseToDelete.IsDeleted = true;
                caseToDelete.DeletedAt = now;
                caseToDelete.DeletedById = deleterId;
                caseToDelete.RowVersion += 1;

                var auditLog = new AuditLog
                {
                    CaseId = caseToDelete.Id,
                    ActionType = "نقل إلى سلة المحذوفات",
                    ActionDescription = $"تم نقل المشكلة رقم {CaseNumberHelper.GetDisplayNumber(caseToDelete)} للعميل '{caseToDelete.CustomerName}' إلى سلة المحذوفات",
                    PerformedById = deleterId,
                    PerformedBy = deleter,
                    PerformedByName = deleter.Name,
                    Timestamp = now,
                    OldValues = oldValues,
                    NewValues = JsonSerializer.Serialize(new
                    {
                        caseToDelete.Id,
                        caseToDelete.CaseNumber,
                        caseToDelete.CustomerName,
                        IsDeleted = true,
                        DeletedAt = now,
                        DeletedById = deleterId,
                        DeletedByName = deleter.Name
                    }, ReadableAuditJsonOptions)
                };
                context.AuditLogs.Add(auditLog);

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public Task<Attachment> AddAttachmentAsync(Attachment attachment)
        {
            return AddAttachmentAsync(attachment, actorId: null, isCopiedToCaseFolder: null);
        }

        public async Task<Attachment> AddAttachmentAsync(
            Attachment attachment,
            int? actorId,
            bool? isCopiedToCaseFolder = null)
        {
            if (attachment == null)
                throw new ArgumentNullException(nameof(attachment));

            actorId = ResolveAuthenticatedOptionalActorId(actorId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var targetCaseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == attachment.CaseId);
                if (!targetCaseExists)
                {
                    throw new ArgumentException($"القضية رقم {attachment.CaseId} غير موجودة أو موجودة حالياً في سلة المحذوفات.", nameof(attachment));
                }

                attachment.Case = null;
                attachment.UploadedBy = null;

                var fileManager = GetFileManagerService();
                bool isManagedCopy = isCopiedToCaseFolder
                    ?? fileManager.IsManagedAttachmentPath(attachment.FilePath);

                // Normalize managed attachment paths to portable relative format (Case_{id}/{fileName})
                if (isManagedCopy && !string.IsNullOrWhiteSpace(attachment.FilePath))
                {
                    attachment.FilePath = fileManager.ToStoredManagedPath(attachment.FilePath);
                }

                context.Attachments.Add(attachment);
                await context.SaveChangesAsync();

                var resolvedActor = await ResolveAuditActorAsync(
                    context,
                    actorId ?? _currentUserSession?.CurrentUserId ?? (attachment.UploadedById > 0 ? attachment.UploadedById : null));

                if (resolvedActor != null)
                {
                    string storageMode = isManagedCopy ? "نسخ" : "ربط";

                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = attachment.CaseId,
                        ActionType = "إضافة مرفق",
                        ActionDescription = $"تمت إضافة المرفق '{attachment.FileName}' ({(isManagedCopy ? "نسخ لمجلد القضية" : "ربط بالملف الأصلي")})",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = DateTime.Now,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            AttachmentId = attachment.Id,
                            attachment.CaseId,
                            attachment.FileName,
                            attachment.FileType,
                            attachment.FileSize,
                            StorageMode = storageMode,
                            IsManagedCopy = isManagedCopy,
                            attachment.Description,
                            attachment.UploadedById
                        }, ReadableAuditJsonOptions)
                    });

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return attachment;
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public async Task<Attachment> MoveAttachmentToCaseAsync(int attachmentId, int targetCaseId, int modifierId)
        {
            modifierId = ResolveAuthenticatedActorId(modifierId);

            if (attachmentId <= 0)
                throw new ArgumentException("رقم المرفق غير صالح.", nameof(attachmentId));

            if (targetCaseId <= 0)
                throw new ArgumentException("رقم القضية المستهدفة غير صالح.", nameof(targetCaseId));

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var attachment = await context.Attachments
                .FirstOrDefaultAsync(a => a.Id == attachmentId);
            if (attachment == null)
                throw new ArgumentException($"المرفق رقم {attachmentId} غير موجود في قاعدة البيانات.", nameof(attachmentId));

            int sourceCaseId = attachment.CaseId;
            if (sourceCaseId == targetCaseId)
                throw new InvalidOperationException("لا يمكن نقل المرفق إلى نفس القضية الحالية.");

            var sourceCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == sourceCaseId);

            var targetCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == targetCaseId);
            if (targetCase == null)
                throw new ArgumentException($"القضية المستهدفة رقم {targetCaseId} غير موجودة.", nameof(targetCaseId));

            var modifier = await context.Employees.FindAsync(modifierId);
            if (modifier == null)
                throw new ArgumentException($"الموظف رقم {modifierId} غير موجود.", nameof(modifierId));

            var fileManager = GetFileManagerService();
            string originalPath = attachment.FilePath?.Trim() ?? string.Empty;
            string resolvedOriginalPhysicalPath = fileManager.ResolveAttachmentPath(originalPath);
            string originalFileName = !string.IsNullOrWhiteSpace(attachment.FileName)
                ? attachment.FileName.Trim()
                : Path.GetFileName(originalPath);
            bool isManagedFile = fileManager.IsManagedAttachmentPath(originalPath);

            if (isManagedFile && (string.IsNullOrWhiteSpace(resolvedOriginalPhysicalPath) || !File.Exists(resolvedOriginalPhysicalPath)))
            {
                throw new FileNotFoundException(
                    $"تعذر نقل المرفق '{originalFileName}' لأن الملف الأصلي غير موجود حالياً داخل مجلد مرفقات القضية.",
                    resolvedOriginalPhysicalPath);
            }

            string? movedPhysicalFilePath = null;
            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                string finalFilePath = originalPath;
                string finalFileName = originalFileName;

                if (isManagedFile)
                {
                    movedPhysicalFilePath = fileManager.MoveFileToCaseFolder(resolvedOriginalPhysicalPath, targetCaseId);
                    finalFilePath = fileManager.ToStoredManagedPath(movedPhysicalFilePath);
                    finalFileName = Path.GetFileName(movedPhysicalFilePath);
                    attachment.FilePath = finalFilePath;
                    attachment.FileName = finalFileName;
                }

                attachment.CaseId = targetCaseId;

                var now = DateTime.Now;
                string sourceCustomerName = !string.IsNullOrWhiteSpace(sourceCase?.CustomerName)
                    ? sourceCase.CustomerName
                    : $"قضية #{sourceCaseId}";
                string targetCustomerName = !string.IsNullOrWhiteSpace(targetCase.CustomerName)
                    ? targetCase.CustomerName
                    : $"قضية #{targetCaseId}";

                // Serialize flat anonymous DTOs only (never EF entities with navigation properties)
                string oldValuesJson = JsonSerializer.Serialize(new
                {
                    AttachmentId = attachment.Id,
                    CaseId = sourceCaseId,
                    FileName = originalFileName,
                    FilePath = originalPath,
                    IsManagedFile = isManagedFile
                }, ReadableAuditJsonOptions);

                string newValuesJson = JsonSerializer.Serialize(new
                {
                    AttachmentId = attachment.Id,
                    CaseId = targetCaseId,
                    FileName = finalFileName,
                    FilePath = finalFilePath,
                    IsManagedFile = isManagedFile
                }, ReadableAuditJsonOptions);

                var sourceAuditLog = new AuditLog
                {
                    CaseId = sourceCaseId,
                    ActionType = "نقل مرفق",
                    ActionDescription = $"تم نقل المرفق '{originalFileName}' إلى القضية رقم {targetCaseId} ({targetCustomerName})",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                var targetAuditLog = new AuditLog
                {
                    CaseId = targetCaseId,
                    ActionType = "نقل مرفق",
                    ActionDescription = $"تم نقل المرفق '{finalFileName}' من القضية رقم {sourceCaseId} ({sourceCustomerName})",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                context.AuditLogs.Add(sourceAuditLog);
                context.AuditLogs.Add(targetAuditLog);

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return attachment;
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                // Restore tracked entity state if reusing a legacy shared DbContext
                if (_contextFactory == null)
                {
                    attachment.CaseId = sourceCaseId;
                    attachment.FilePath = originalPath;
                    attachment.FileName = originalFileName;
                    context.Entry(attachment).State = EntityState.Unchanged;
                }

                // Roll back physical file move if DB save or commit failed after moving on disk
                if (!string.IsNullOrWhiteSpace(movedPhysicalFilePath) &&
                    !string.IsNullOrWhiteSpace(resolvedOriginalPhysicalPath) &&
                    !string.Equals(movedPhysicalFilePath, resolvedOriginalPhysicalPath, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(movedPhysicalFilePath))
                {
                    try
                    {
                        string? originalDir = Path.GetDirectoryName(resolvedOriginalPhysicalPath);
                        if (!string.IsNullOrWhiteSpace(originalDir) && !Directory.Exists(originalDir))
                        {
                            Directory.CreateDirectory(originalDir);
                        }

                        if (!File.Exists(resolvedOriginalPhysicalPath))
                        {
                            File.Move(movedPhysicalFilePath, resolvedOriginalPhysicalPath, overwrite: false);
                        }
                    }
                    catch (Exception rollbackEx)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"Failed to roll back physical move from '{movedPhysicalFilePath}' to '{resolvedOriginalPhysicalPath}': {rollbackEx.Message}");
                    }
                }

                throw;
            }
        }

        private static string? NormalizeOptionalText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static string? NormalizeOptionalTextWithMaxLength(string? value, int maxLength, string fieldLabel)
        {
            var normalized = NormalizeOptionalText(value);
            if (normalized != null && normalized.Length > maxLength)
            {
                throw new ArgumentException($"{fieldLabel} لا يمكن أن يزيد عن {maxLength} حرف.");
            }

            return normalized;
        }

        private static DateTime? NormalizeOptionalDate(DateTime? value)
        {
            return value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > 1
                ? value.Value
                : null;
        }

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

            modifierId = ResolveAuthenticatedActorId(modifierId);

            int resolvedAuthorId = authorEmployeeId ?? correspondence.CreatedById;
            if (resolvedAuthorId <= 0)
                throw new ArgumentException("يرجى اختيار كاتب مراسلة صحيح.", nameof(authorEmployeeId));

            if (modifierId <= 0)
                throw new ArgumentException("تعذر تحديد الموظف المنفذ للعملية.", nameof(modifierId));

            correspondence.ManualReferenceNumber = NormalizeOptionalTextWithMaxLength(
                correspondence.ManualReferenceNumber,
                MaxManualReferenceNumberLength,
                "رقم المراسلة الورقي / المرجعي");
            correspondence.Sender = NormalizeOptionalText(correspondence.Sender);
            correspondence.Receiver = NormalizeOptionalText(correspondence.Receiver);
            correspondence.Subject = NormalizeOptionalText(correspondence.Subject);
            correspondence.MessageContent = correspondence.MessageContent?.Trim() ?? string.Empty;
            correspondence.DateReceived = NormalizeOptionalDate(correspondence.DateReceived);
            correspondence.ResponseContent = NormalizeOptionalText(correspondence.ResponseContent);
            correspondence.ResponseDate = NormalizeOptionalDate(correspondence.ResponseDate);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CorrespondenceSequenceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                for (int attempt = 1; attempt <= MaxCorrespondenceSequenceRetries; attempt++)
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

                        var now = DateTime.Now;

                        // ترقيم تسلسلي تراكمي للحالة عبر SequenceCounters بدون إعادة استخدام بعد الحذف
                        var (nextCaseSequence, trackedCaseCorrCounter) =
                            await AllocateNextCaseCorrespondenceSequenceAsync(context, correspondence.CaseId, now);
                        caseCorrCounter = trackedCaseCorrCounter;
                        correspondence.CaseSequenceNumber = nextCaseSequence;

                        // الحفاظ على تاريخ الإرسال الصحيح المدخل من المستخدم والرجوع للتاريخ الحالي فقط عند القيم الفارغة/القديمة غير الصالحة
                        if (correspondence.SentDate == default || correspondence.SentDate.Year <= 1900)
                        {
                            correspondence.SentDate = now;
                        }

                        // ترقيم سنوي تلقائي تراكمي عبر SequenceCounters بنفس الصيغة المعتمدة (YYYY-NNNN) لسنة SentDate
                        var year = correspondence.SentDate.Year;
                        var (allocatedYearlyNumber, trackedYearlyCounter) =
                            await AllocateNextYearlySequenceNumberAsync(context, year, now);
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
                            Timestamp = DateTime.Now,
                            NewValues = JsonSerializer.Serialize(newSnapshot, ReadableAuditJsonOptions)
                        };
                        context.AuditLogs.Add(auditLog);
                        await context.SaveChangesAsync();

                        if (transaction != null)
                        {
                            await transaction.CommitAsync();
                        }

                        return correspondence;
                    }
                    catch (Exception ex) when (attempt < MaxCorrespondenceSequenceRetries && IsTransientSqliteConcurrencyException(ex))
                    {
                        if (transaction != null)
                        {
                            try
                            {
                                await transaction.RollbackAsync();
                            }
                            catch
                            {
                                // Preserve retry flow if rollback fails on a closed/aborted transaction
                            }
                        }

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
                        await Task.Delay(attempt * 25);
                    }
                    catch
                    {
                        if (transaction != null)
                        {
                            try
                            {
                                await transaction.RollbackAsync();
                            }
                            catch
                            {
                                // Preserve original exception
                            }
                        }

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

        public Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId)
        {
            return UpdateCorrespondenceCoreAsync(correspondenceToUpdate, modifierId, explicitAuthorEmployeeId: null);
        }

        public Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId, int authorEmployeeId)
        {
            return UpdateCorrespondenceCoreAsync(correspondenceToUpdate, modifierId, explicitAuthorEmployeeId: authorEmployeeId);
        }

        private async Task<Correspondence> UpdateCorrespondenceCoreAsync(
            Correspondence correspondenceToUpdate,
            int modifierId,
            int? explicitAuthorEmployeeId)
        {
            if (correspondenceToUpdate == null)
                throw new ArgumentNullException(nameof(correspondenceToUpdate));

            modifierId = ResolveAuthenticatedActorId(modifierId);

            if (string.IsNullOrWhiteSpace(correspondenceToUpdate.MessageContent))
                throw new ArgumentException("محتوى المراسلة مطلوب ولا يمكن أن يكون فارغاً.", nameof(correspondenceToUpdate));

            var newManualReferenceNumber = NormalizeOptionalTextWithMaxLength(
                correspondenceToUpdate.ManualReferenceNumber,
                MaxManualReferenceNumberLength,
                "رقم المراسلة الورقي / المرجعي");

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var original = await context.Correspondences
                .AsNoTracking()
                .Include(c => c.CreatedBy)
                .FirstOrDefaultAsync(c => c.Id == correspondenceToUpdate.Id);
            if (original == null)
                throw new ArgumentException($"Correspondence with ID {correspondenceToUpdate.Id} not found", nameof(correspondenceToUpdate));

            var modifier = await context.Employees.FindAsync(modifierId);
            if (modifier == null)
                throw new ArgumentException($"Employee with ID {modifierId} not found", nameof(modifierId));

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

            var newSender = NormalizeOptionalText(correspondenceToUpdate.Sender);
            var newReceiver = NormalizeOptionalText(correspondenceToUpdate.Receiver);
            var newSubject = NormalizeOptionalText(correspondenceToUpdate.Subject);
            var newMessageContent = correspondenceToUpdate.MessageContent.Trim();
            var newDateReceived = NormalizeOptionalDate(correspondenceToUpdate.DateReceived);
            var newResponseContent = NormalizeOptionalText(correspondenceToUpdate.ResponseContent);
            var newResponseDate = NormalizeOptionalDate(correspondenceToUpdate.ResponseDate);

            var existing = await context.Correspondences
                .FirstAsync(c => c.Id == correspondenceToUpdate.Id);

            // الحفاظ الصارم على الترقيم السنوي والتسلسلي والبيانات غير القابلة للتعديل
            existing.CaseId = original.CaseId;
            existing.CaseSequenceNumber = original.CaseSequenceNumber;
            existing.YearlySequenceNumber = original.YearlySequenceNumber;
            existing.SentDate = original.SentDate;
            existing.CreatedById = original.CreatedById;
            existing.CreatedDate = original.CreatedDate;

            var oldManualRefNormalized = NormalizeOptionalText(original.ManualReferenceNumber);
            var oldSenderNormalized = NormalizeOptionalText(original.Sender);
            var oldReceiverNormalized = NormalizeOptionalText(original.Receiver);
            var oldSubjectNormalized = NormalizeOptionalText(original.Subject);
            var oldMessageContentNormalized = original.MessageContent?.Trim() ?? string.Empty;
            var oldDateReceivedNormalized = NormalizeOptionalDate(original.DateReceived);
            var oldResponseContentNormalized = NormalizeOptionalText(original.ResponseContent);
            var oldResponseDateNormalized = NormalizeOptionalDate(original.ResponseDate);

            if (string.Equals(oldManualRefNormalized, newManualReferenceNumber, StringComparison.Ordinal) &&
                string.Equals(oldSenderNormalized, newSender, StringComparison.Ordinal) &&
                string.Equals(oldReceiverNormalized, newReceiver, StringComparison.Ordinal) &&
                string.Equals(oldSubjectNormalized, newSubject, StringComparison.Ordinal) &&
                string.Equals(oldMessageContentNormalized, newMessageContent, StringComparison.Ordinal) &&
                Nullable.Equals(oldDateReceivedNormalized, newDateReceived) &&
                string.Equals(oldResponseContentNormalized, newResponseContent, StringComparison.Ordinal) &&
                Nullable.Equals(oldResponseDateNormalized, newResponseDate) &&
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
                existing.CreatedById = targetAuthorId;

                var auditLog = new AuditLog
                {
                    CaseId = original.CaseId,
                    ActionType = "تعديل مراسلة",
                    ActionDescription = $"تم تعديل المراسلة رقم {original.YearlySequenceNumber} بواسطة {modifier.Name}",
                    PerformedById = modifier.Id,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = DateTime.Now,
                    OldValues = JsonSerializer.Serialize(oldSnapshot, ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(newSnapshot, ReadableAuditJsonOptions)
                };
                context.AuditLogs.Add(auditLog);

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return existing;
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        /// <summary>
        /// الحصول على الرقم السنوي التالي للمراسلات
        /// </summary>
        public async Task<string> GetNextYearlySequenceNumberAsync(int year)
        {
            await using var lease = await AcquireContextAsync();
            return await PreviewNextYearlySequenceNumberAsync(lease.Context, year);
        }

        /// <summary>
        /// البحث في المراسلات بالرقم السنوي
        /// </summary>
        public async Task<IEnumerable<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber)
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Correspondences
                .AsNoTracking()
                .Include(c => c.Case)
                .Include(c => c.CreatedBy)
                .Where(c => c.YearlySequenceNumber.Contains(yearlyNumber))
                .OrderByDescending(c => c.SentDate)
                .ToListAsync();
        }

        /// <summary>
        /// الحصول على جميع المراسلات مع بيانات المشكلة المرتبطة ومنشئ المراسلة
        /// </summary>
        public async Task<IEnumerable<Correspondence>> GetAllCorrespondencesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Correspondences
                .AsNoTracking()
                .Include(c => c.Case)
                .Include(c => c.CreatedBy)
                .OrderByDescending(c => c.SentDate)
                .ThenByDescending(c => c.YearlySequenceNumber)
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
                .Where(co => co.ResponseDate == null)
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
                    co.ResponseContent,
                    CaseStatus = co.Case != null ? co.Case.Status : string.Empty,
                    CasePriority = co.Case != null ? co.Case.Priority : null
                })
                .ToListAsync();

            var today = DateTime.Today;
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
                    WaitingDays = PendingCorrespondenceItem.ComputeWaitingDays(row.SentDate, today),
                    CaseStatus = row.CaseStatus ?? string.Empty,
                    CasePriority = CasePriorities.Normalize(row.CasePriority)
                });
            }

            return results;
        }

        public async Task<IEnumerable<IssueCategory>> GetAllCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.CategoryName)
                .ToListAsync();
        }

        public async Task<List<IssueCategory>> GetActiveCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.CategoryName)
                .ToListAsync();
        }

        public async Task<List<CategorySummary>> GetCategorySummariesAsync()
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var categories = await context.IssueCategories
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.CategoryName)
                .ToListAsync();

            var counts = await context.Cases
                .AsNoTracking()
                .GroupBy(c => c.CategoryId)
                .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

            return categories.Select(cat => new CategorySummary
            {
                Id = cat.Id,
                CategoryName = cat.CategoryName,
                Description = cat.Description,
                ColorCode = NormalizeCategoryColorCode(cat.ColorCode),
                IsActive = cat.IsActive,
                CaseCount = counts.TryGetValue(cat.Id, out var count) ? count : 0
            }).ToList();
        }

        private static string NormalizeCategoryColorCode(string? colorCode)
        {
            var trimmed = colorCode?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return DefaultCategoryColorCode;
            }

            if (!trimmed.StartsWith('#'))
            {
                trimmed = "#" + trimmed;
            }

            if (trimmed.Length == 7 &&
                trimmed.Skip(1).All(ch => Uri.IsHexDigit(ch)))
            {
                return trimmed.ToUpperInvariant();
            }

            throw new ArgumentException("كود اللون غير صالح. يرجى استخدام صيغة سداسية مثل #1D4ED8.", nameof(colorCode));
        }

        private static string SerializeCategoryAuditSnapshot(IssueCategory category)
        {
            return JsonSerializer.Serialize(new
            {
                CategoryId = category.Id,
                category.CategoryName,
                category.Description,
                category.ColorCode,
                category.IsActive
            }, ReadableAuditJsonOptions);
        }

        private static async Task EnsureCategoryNameUniqueAsync(
            AppDbContext context,
            string trimmedName,
            int? excludeCategoryId = null)
        {
            var existingCategories = await context.IssueCategories
                .AsNoTracking()
                .Select(c => new { c.Id, c.CategoryName, c.IsActive })
                .ToListAsync();

            var conflict = existingCategories.FirstOrDefault(c =>
                (!excludeCategoryId.HasValue || c.Id != excludeCategoryId.Value) &&
                string.Equals(c.CategoryName?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase));

            if (conflict != null)
            {
                throw new InvalidOperationException(conflict.IsActive
                    ? $"التصنيف '{trimmedName}' موجود بالفعل."
                    : $"التصنيف '{trimmedName}' موجود بالفعل (غير نشط حالياً). يمكنك إعادة تفعيله بدلاً من إضافة تصنيف مكرر.");
            }
        }

        public async Task<IssueCategory> CreateCategoryAsync(
            string categoryName,
            string? description = null,
            string? colorCode = null,
            int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                await EnsureCategoryNameUniqueAsync(context, trimmedName);

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var category = new IssueCategory
                    {
                        CategoryName = trimmedName,
                        Description = normalizedDescription,
                        ColorCode = normalizedColor,
                        IsActive = true
                    };

                    context.IssueCategories.Add(category);
                    await context.SaveChangesAsync();

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "إضافة تصنيف",
                            ActionDescription = $"تمت إضافة تصنيف المشاكل '{category.CategoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = DateTime.Now,
                            OldValues = null,
                            NewValues = SerializeCategoryAuditSnapshot(category)
                        });
                        await context.SaveChangesAsync();
                    }

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return category;
                }
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<IssueCategory> UpdateCategoryAsync(
            int categoryId,
            string categoryName,
            string? description,
            string? colorCode,
            bool isActive,
            int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    await EnsureCategoryNameUniqueAsync(context, trimmedName, excludeCategoryId: existing.Id);

                    if (existing.IsActive && !isActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var oldIsActive = existing.IsActive;
                    var metadataChanged =
                        !string.Equals(existing.CategoryName, trimmedName, StringComparison.Ordinal) ||
                        !string.Equals(existing.Description, normalizedDescription, StringComparison.Ordinal) ||
                        !string.Equals(existing.ColorCode, normalizedColor, StringComparison.OrdinalIgnoreCase);

                    existing.CategoryName = trimmedName;
                    existing.Description = normalizedDescription;
                    existing.ColorCode = normalizedColor;
                    existing.IsActive = isActive;

                    var newSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);

                    if (actor != null)
                    {
                        string actionType;
                        string actionDescription;
                        if (oldIsActive != isActive && !metadataChanged)
                        {
                            actionType = isActive ? "تفعيل تصنيف" : "تعطيل تصنيف";
                            actionDescription = isActive
                                ? $"تم إعادة تفعيل التصنيف '{existing.CategoryName}'"
                                : $"تم تعطيل (أرشفة) التصنيف '{existing.CategoryName}'";
                        }
                        else
                        {
                            actionType = "تعديل تصنيف";
                            actionDescription = $"تم تعديل بيانات التصنيف '{existing.CategoryName}'";
                        }

                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = actionType,
                            ActionDescription = actionDescription,
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = DateTime.Now,
                            OldValues = oldSnapshot,
                            NewValues = newSnapshot
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return existing;
                }
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<IssueCategory> ToggleCategoryActiveAsync(int categoryId, bool isActive, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    if (existing.IsActive == isActive)
                    {
                        return existing;
                    }

                    if (!isActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    existing.IsActive = isActive;
                    var newSnapshot = SerializeCategoryAuditSnapshot(existing);

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = isActive ? "تفعيل تصنيف" : "تعطيل تصنيف",
                            ActionDescription = isActive
                                ? $"تم إعادة تفعيل التصنيف '{existing.CategoryName}'"
                                : $"تم تعطيل (أرشفة) التصنيف '{existing.CategoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = DateTime.Now,
                            OldValues = oldSnapshot,
                            NewValues = newSnapshot
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return existing;
                }
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task DeleteCategoryAsync(int categoryId, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = GetCorrespondenceLockKey(probeLease.Context);
            }

            var dbLock = CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    var activeLinkedCount = await context.Cases
                        .AsNoTracking()
                        .CountAsync(c => c.CategoryId == categoryId);

                    var totalLinkedCount = await context.Cases
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .CountAsync(c => c.CategoryId == categoryId);

                    if (totalLinkedCount > 0)
                    {
                        var deletedLinkedCount = totalLinkedCount - activeLinkedCount;
                        if (activeLinkedCount == 0 && deletedLinkedCount > 0)
                        {
                            throw new InvalidOperationException(
                                $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {deletedLinkedCount} مشكلة موجودة حالياً في سلة المحذوفات. يُنصح بتعطيله (أرشفته) أو تفريغ سلة المحذوفات أولاً.");
                        }

                        var recycleNote = deletedLinkedCount > 0
                            ? $" (منها {deletedLinkedCount} في سلة المحذوفات)"
                            : string.Empty;

                        throw new InvalidOperationException(
                            $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {totalLinkedCount} مشكلة حالياً{recycleNote}. يُنصح بتعطيله (أرشفته) بدلاً من الحذف للحفاظ على المشاكل القديمة.");
                    }

                    if (existing.IsActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var categoryName = existing.CategoryName;

                    context.IssueCategories.Remove(existing);

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "حذف تصنيف",
                            ActionDescription = $"تم حذف التصنيف '{categoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = DateTime.Now,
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
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<List<Case>> FindCasesBySubscriberNumberAsync(string subscriberNumber, int? excludeCaseId = null)
        {
            var normalized = SubscriberNumberFormatter.StripSlashes(subscriberNumber);
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return new List<Case>();
            }

            await using var lease = await AcquireContextAsync();
            var query = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Where(c =>
                    c.SubscriberNumber != null &&
                    c.SubscriberNumber
                        .Replace("/", "").Replace(" ", "")
                        .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                        .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                        .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                        .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                    == normalized);

            if (excludeCaseId.HasValue)
            {
                query = query.Where(c => c.Id != excludeCaseId.Value);
            }

            return await query
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();
        }

        private static IQueryable<Case> ApplyLeanListIncludes(IQueryable<Case> query)
        {
            return query
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee);
        }

        private static IQueryable<Case> ApplySubscriberNumberSqlFilter(IQueryable<Case> query, string subscriberNumber)
        {
            var trimmedSub = subscriberNumber.Trim();
            var normalizedSub = SubscriberNumberFormatter.StripSlashes(subscriberNumber);
            var hasNormalizedSub = !string.IsNullOrEmpty(normalizedSub);
            return query.Where(c =>
                c.SubscriberNumber != null && (
                    c.SubscriberNumber.Contains(trimmedSub) ||
                    (hasNormalizedSub &&
                     c.SubscriberNumber
                         .Replace("/", "").Replace(" ", "")
                         .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                         .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                         .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                         .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                         .Contains(normalizedSub))));
        }

        private static async Task<List<Case>> FetchCasesByIdsAsync(AppDbContext context, IReadOnlyCollection<int> ids)
        {
            if (ids.Count == 0)
            {
                return new List<Case>();
            }

            if (ids.Count <= IdQueryBatchSize)
            {
                return await ApplyLeanListIncludes(context.Cases)
                    .Where(c => ids.Contains(c.Id))
                    .ToListAsync();
            }

            var results = new List<Case>(ids.Count);
            foreach (var batch in ids.Chunk(IdQueryBatchSize))
            {
                var batchList = await ApplyLeanListIncludes(context.Cases)
                    .Where(c => batch.Contains(c.Id))
                    .ToListAsync();
                results.AddRange(batchList);
            }

            return results;
        }

        private static async Task<HashSet<int>> FindCaseIdsMatchingCorrespondenceTextAsync(
            AppDbContext context,
            IReadOnlyCollection<int> candidateCaseIds,
            string normalizedQuery)
        {
            var matchedIds = new HashSet<int>();
            if (candidateCaseIds.Count == 0 || string.IsNullOrEmpty(normalizedQuery))
            {
                return matchedIds;
            }

            foreach (var batch in candidateCaseIds.Chunk(IdQueryBatchSize))
            {
                var rows = await context.Correspondences
                    .AsNoTracking()
                    .Where(co => batch.Contains(co.CaseId))
                    .Select(co => new
                    {
                        co.CaseId,
                        co.MessageContent,
                        co.ManualReferenceNumber,
                        co.Subject,
                        co.Receiver,
                        co.ResponseContent
                    })
                    .ToListAsync();

                foreach (var co in rows)
                {
                    if (matchedIds.Contains(co.CaseId))
                    {
                        continue;
                    }

                    if (ArabicTextNormalizer.ContainsPreNormalized(co.MessageContent, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.ManualReferenceNumber, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.Subject, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.Receiver, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.ResponseContent, normalizedQuery))
                    {
                        matchedIds.Add(co.CaseId);
                    }
                }
            }

            return matchedIds;
        }

        private static async Task<HashSet<int>> FindCaseIdsMatchingAttachmentTextAsync(
            AppDbContext context,
            IReadOnlyCollection<int> candidateCaseIds,
            string normalizedQuery)
        {
            var matchedIds = new HashSet<int>();
            if (candidateCaseIds.Count == 0 || string.IsNullOrEmpty(normalizedQuery))
            {
                return matchedIds;
            }

            foreach (var batch in candidateCaseIds.Chunk(IdQueryBatchSize))
            {
                var rows = await context.Attachments
                    .AsNoTracking()
                    .Where(a => batch.Contains(a.CaseId))
                    .Select(a => new
                    {
                        a.CaseId,
                        a.Description,
                        a.FileName
                    })
                    .ToListAsync();

                foreach (var a in rows)
                {
                    if (matchedIds.Contains(a.CaseId))
                    {
                        continue;
                    }

                    if (ArabicTextNormalizer.ContainsPreNormalized(a.Description, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(a.FileName, normalizedQuery))
                    {
                        matchedIds.Add(a.CaseId);
                    }
                }
            }

            return matchedIds;
        }

        public async Task<IEnumerable<Case>> SearchCasesAsync(string searchTerm)
        {
            if (string.IsNullOrWhiteSpace(searchTerm))
            {
                return await GetAllCasesAsync();
            }

            var normalizedQuery = ArabicTextNormalizer.Normalize(searchTerm);
            if (string.IsNullOrEmpty(normalizedQuery))
            {
                return await GetAllCasesAsync();
            }

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var candidates = await context.Cases
                .AsNoTracking()
                .Select(c => new
                {
                    c.Id,
                    c.CaseNumber,
                    c.CustomerName,
                    c.Title,
                    c.SubscriberNumber,
                    c.Phone,
                    CategoryName = c.Category != null ? c.Category.CategoryName : null,
                    c.Status,
                    ResponsibleName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null
                })
                .ToListAsync();

            var matchedIds = new List<int>();
            foreach (var c in candidates)
            {
                if (CaseNumberHelper.MatchesSearch(c.CaseNumber, searchTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Title, normalizedQuery) ||
                    SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, searchTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Phone, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.CategoryName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Status, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleName, normalizedQuery))
                {
                    matchedIds.Add(c.Id);
                }
            }

            var matchedCases = await FetchCasesByIdsAsync(context, matchedIds);
            return matchedCases
                .OrderByDescending(c => c.CreatedDate)
                .ToList();
        }

        public async Task<IEnumerable<Case>> AdvancedSearchCasesAsync(
            string? customerName,
            string? subscriberNumber,
            string? address,
            string? status,
            int? year,
            string? dateField,
            string? category,
            string? correspondenceText,
            string? attachmentText,
            string? title = null,
            int? month = null,
            string? caseNumber = null)
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var query = context.Cases.AsNoTracking().AsQueryable();

            // Stage 1: Push all structured/exact filters directly to SQLite
            if (!string.IsNullOrWhiteSpace(subscriberNumber))
                query = ApplySubscriberNumberSqlFilter(query, subscriberNumber);
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(category))
                query = query.Where(c => c.Category.CategoryName == category);

            // فلترة بالسنة والشهر حسب الحقل المختار
            var effectiveDateField = string.IsNullOrWhiteSpace(dateField) ? "CreatedDate" : dateField;
            if (year.HasValue)
            {
                if (effectiveDateField == "CreatedDate")
                    query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == year.Value);
                else if (effectiveDateField == "ReceivedDate")
                    query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year == year.Value);
            }

            if (month.HasValue && month.Value >= 1 && month.Value <= 12)
            {
                if (effectiveDateField == "CreatedDate")
                    query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1900 && c.CreatedDate.Value.Month == month.Value);
                else if (effectiveDateField == "ReceivedDate")
                    query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900 && c.ReceivedDate.Value.Month == month.Value);
            }

            var trimmedCaseNumber = caseNumber?.Trim();
            var normCustomer = ArabicTextNormalizer.Normalize(customerName);
            var normTitle = ArabicTextNormalizer.Normalize(title);
            var normAddress = ArabicTextNormalizer.Normalize(address);
            var normCorrespondence = ArabicTextNormalizer.Normalize(correspondenceText);
            var normAttachment = ArabicTextNormalizer.Normalize(attachmentText);

            bool hasTextFilters =
                !string.IsNullOrEmpty(trimmedCaseNumber) ||
                !string.IsNullOrEmpty(normCustomer) ||
                !string.IsNullOrEmpty(normTitle) ||
                !string.IsNullOrEmpty(normAddress) ||
                !string.IsNullOrEmpty(normCorrespondence) ||
                !string.IsNullOrEmpty(normAttachment);

            if (!hasTextFilters)
            {
                return await ApplyLeanListIncludes(query)
                    .OrderByDescending(c => c.CreatedDate)
                    .ToListAsync();
            }

            // Stage 2: Lightweight projection (no child graph Includes) + Arabic normalization
            var candidates = await query
                .Select(c => new
                {
                    c.Id,
                    c.CaseNumber,
                    c.CustomerName,
                    c.Title,
                    c.Address
                })
                .ToListAsync();

            var matchedIds = new List<int>(candidates.Count);
            foreach (var c in candidates)
            {
                if (!string.IsNullOrEmpty(trimmedCaseNumber) &&
                    !CaseNumberHelper.MatchesSearch(c.CaseNumber, trimmedCaseNumber))
                    continue;
                if (!string.IsNullOrEmpty(normCustomer) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normCustomer))
                    continue;
                if (!string.IsNullOrEmpty(normTitle) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Title, normTitle))
                    continue;
                if (!string.IsNullOrEmpty(normAddress) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Address, normAddress))
                    continue;

                matchedIds.Add(c.Id);
            }

            if (matchedIds.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, matchedIds, normCorrespondence);
                matchedIds = matchedIds.Where(id => corrMatched.Contains(id)).ToList();
            }

            if (matchedIds.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, matchedIds, normAttachment);
                matchedIds = matchedIds.Where(id => attMatched.Contains(id)).ToList();
            }

            // Stage 3: Lean chunked fetch without hydrating Correspondences/Attachments
            var matchedCases = await FetchCasesByIdsAsync(context, matchedIds);
            return matchedCases
                .OrderByDescending(c => c.CreatedDate)
                .ToList();
        }

        public Task DeleteAttachmentAsync(int attachmentId)
        {
            return DeleteAttachmentAsync(attachmentId, actorId: null);
        }

        public async Task DeleteAttachmentAsync(int attachmentId, int? actorId)
        {
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var att = await context.Attachments.FindAsync(attachmentId);
                if (att != null)
                {
                    bool isManagedCopy = GetFileManagerService().IsManagedAttachmentPath(att.FilePath);
                    string storageMode = isManagedCopy ? "نسخ" : "ربط";

                    var oldSnapshot = JsonSerializer.Serialize(new
                    {
                        AttachmentId = att.Id,
                        att.CaseId,
                        att.FileName,
                        att.FileType,
                        att.FileSize,
                        StorageMode = storageMode,
                        IsManagedCopy = isManagedCopy,
                        att.Description,
                        att.UploadedById
                    }, ReadableAuditJsonOptions);

                    var resolvedActor = await ResolveAuditActorAsync(
                        context,
                        actorId ?? _currentUserSession?.CurrentUserId ?? (att.UploadedById > 0 ? att.UploadedById : null));

                    context.Attachments.Remove(att);

                    if (resolvedActor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = att.CaseId,
                            ActionType = "حذف مرفق",
                            ActionDescription = $"تم حذف المرفق '{att.FileName}' بواسطة {resolvedActor.Name}",
                            PerformedById = resolvedActor.Id,
                            PerformedBy = null!,
                            PerformedByName = resolvedActor.Name,
                            Timestamp = DateTime.Now,
                            OldValues = oldSnapshot,
                            NewValues = null
                        });
                    }

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public Task DeleteCorrespondenceAsync(int correspondenceId)
        {
            return DeleteCorrespondenceAsync(correspondenceId, deleterId: null);
        }

        public async Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterId)
        {
            deleterId = ResolveAuthenticatedOptionalActorId(deleterId);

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
                    }, ReadableAuditJsonOptions);

                    var resolvedActor = await ResolveAuditActorAsync(
                        context,
                        deleterId ?? _currentUserSession?.CurrentUserId ?? (corr.CreatedById > 0 ? corr.CreatedById : null));

                    var now = DateTime.Now;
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
                            }, ReadableAuditJsonOptions)
                        });
                    }

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        // New comprehensive search methods
        public async Task<IEnumerable<Case>> SearchCasesComprehensiveAsync(SearchCriteria criteria)
        {
            ArgumentNullException.ThrowIfNull(criteria);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var query = context.Cases.AsNoTracking().AsQueryable();

            // Stage 1: Push structured/exact SQL filters first
            var effectiveDateField = string.IsNullOrWhiteSpace(criteria.DateField)
                ? DateFieldTypes.CreatedDate
                : criteria.DateField;

            if (criteria.Year.HasValue)
            {
                switch (effectiveDateField)
                {
                    case DateFieldTypes.CreatedDate:
                        query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.ReceivedDate:
                        query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.ModifiedDate:
                        query = query.Where(c => c.ModifiedDate.HasValue && c.ModifiedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.SolvedDate:
                        query = query.Where(c => c.SolvedDate.HasValue && c.SolvedDate.Value.Year == criteria.Year.Value);
                        break;
                }
            }

            if (criteria.Month.HasValue && criteria.Month.Value >= 1 && criteria.Month.Value <= 12)
            {
                switch (effectiveDateField)
                {
                    case DateFieldTypes.CreatedDate:
                        query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1900 && c.CreatedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.ReceivedDate:
                        query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900 && c.ReceivedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.ModifiedDate:
                        query = query.Where(c => c.ModifiedDate.HasValue && c.ModifiedDate.Value.Year > 1900 && c.ModifiedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.SolvedDate:
                        query = query.Where(c => c.SolvedDate.HasValue && c.SolvedDate.Value.Year > 1900 && c.SolvedDate.Value.Month == criteria.Month.Value);
                        break;
                }
            }

            bool isComprehensive = criteria.SearchField == SearchFieldTypes.Comprehensive &&
                                   !string.IsNullOrWhiteSpace(criteria.SearchValue);

            if (!isComprehensive)
            {
                if (!string.IsNullOrWhiteSpace(criteria.SubscriberNumber))
                    query = ApplySubscriberNumberSqlFilter(query, criteria.SubscriberNumber);

                if (!string.IsNullOrWhiteSpace(criteria.Status))
                    query = query.Where(c => c.Status == criteria.Status);

                if (!string.IsNullOrWhiteSpace(criteria.Category))
                    query = query.Where(c => c.Category.CategoryName == criteria.Category);

                if (!string.IsNullOrWhiteSpace(criteria.EmployeeName))
                    query = query.Where(c =>
                        c.CreatedBy.Name == criteria.EmployeeName ||
                        (c.ModifiedBy != null && c.ModifiedBy.Name == criteria.EmployeeName) ||
                        (c.ResponsibleEmployee != null && c.ResponsibleEmployee.Name == criteria.EmployeeName));
            }

            if (isComprehensive)
            {
                var rawSearchValue = criteria.SearchValue!;
                var normSearch = ArabicTextNormalizer.Normalize(rawSearchValue);
                if (string.IsNullOrEmpty(normSearch))
                {
                    return await ApplyLeanListIncludes(query)
                        .OrderByDescending(c => c.ModifiedDate)
                        .ThenByDescending(c => c.CreatedDate)
                        .ToListAsync();
                }

                var candidates = await query
                    .Select(c => new
                    {
                        c.Id,
                        c.CaseNumber,
                        c.CustomerName,
                        c.Title,
                        c.SubscriberNumber,
                        c.Address,
                        c.ProblemDescription,
                        c.ActionsTaken,
                        ResponsibleName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null
                    })
                    .ToListAsync();

                var matchedSet = new HashSet<int>();
                var remainingIds = new List<int>();
                foreach (var c in candidates)
                {
                    if (CaseNumberHelper.MatchesSearch(c.CaseNumber, rawSearchValue) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Title, normSearch) ||
                        SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, rawSearchValue) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Address, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleName, normSearch))
                    {
                        matchedSet.Add(c.Id);
                    }
                    else
                    {
                        remainingIds.Add(c.Id);
                    }
                }

                if (remainingIds.Count > 0)
                {
                    var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, remainingIds, normSearch);
                    foreach (var id in corrMatched)
                    {
                        matchedSet.Add(id);
                    }

                    var stillRemaining = remainingIds.Where(id => !matchedSet.Contains(id)).ToList();
                    if (stillRemaining.Count > 0)
                    {
                        var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, stillRemaining, normSearch);
                        foreach (var id in attMatched)
                        {
                            matchedSet.Add(id);
                        }
                    }
                }

                var matchedCases = await FetchCasesByIdsAsync(context, matchedSet);
                return matchedCases
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList();
            }

            var trimmedCaseNumber = criteria.CaseNumber?.Trim();
            var normCustomer = ArabicTextNormalizer.Normalize(criteria.CustomerName);
            var normTitle = ArabicTextNormalizer.Normalize(criteria.Title);
            var normAddress = ArabicTextNormalizer.Normalize(criteria.Address);
            var normProblem = ArabicTextNormalizer.Normalize(criteria.ProblemDescription);
            var normActions = ArabicTextNormalizer.Normalize(criteria.ActionsTaken);
            var normCorrespondence = ArabicTextNormalizer.Normalize(criteria.CorrespondenceText);
            var normAttachment = ArabicTextNormalizer.Normalize(criteria.AttachmentText);

            bool hasTextFilters =
                !string.IsNullOrEmpty(trimmedCaseNumber) ||
                !string.IsNullOrEmpty(normCustomer) ||
                !string.IsNullOrEmpty(normTitle) ||
                !string.IsNullOrEmpty(normAddress) ||
                !string.IsNullOrEmpty(normProblem) ||
                !string.IsNullOrEmpty(normActions) ||
                !string.IsNullOrEmpty(normCorrespondence) ||
                !string.IsNullOrEmpty(normAttachment);

            if (!hasTextFilters)
            {
                return await ApplyLeanListIncludes(query)
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToListAsync();
            }

            var specificCandidates = await query
                .Select(c => new
                {
                    c.Id,
                    c.CaseNumber,
                    c.CustomerName,
                    c.Title,
                    c.Address,
                    c.ProblemDescription,
                    c.ActionsTaken
                })
                .ToListAsync();

            var matchedIds = new List<int>(specificCandidates.Count);
            foreach (var c in specificCandidates)
            {
                if (!string.IsNullOrEmpty(trimmedCaseNumber) &&
                    !CaseNumberHelper.MatchesSearch(c.CaseNumber, trimmedCaseNumber))
                    continue;
                if (!string.IsNullOrEmpty(normCustomer) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normCustomer))
                    continue;
                if (!string.IsNullOrEmpty(normTitle) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Title, normTitle))
                    continue;
                if (!string.IsNullOrEmpty(normAddress) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Address, normAddress))
                    continue;
                if (!string.IsNullOrEmpty(normProblem) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normProblem))
                    continue;
                if (!string.IsNullOrEmpty(normActions) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normActions))
                    continue;

                matchedIds.Add(c.Id);
            }

            if (matchedIds.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, matchedIds, normCorrespondence);
                matchedIds = matchedIds.Where(id => corrMatched.Contains(id)).ToList();
            }

            if (matchedIds.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, matchedIds, normAttachment);
                matchedIds = matchedIds.Where(id => attMatched.Contains(id)).ToList();
            }

            var finalCases = await FetchCasesByIdsAsync(context, matchedIds);
            return finalCases
                .OrderByDescending(c => c.ModifiedDate)
                .ThenByDescending(c => c.CreatedDate)
                .ToList();
        }

        public async Task<IEnumerable<Case>> GetCasesByYearAsync(int? year = null)
        {
            await using var lease = await AcquireContextAsync();
            var query = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .AsQueryable();

            if (year.HasValue)
            {
                query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == year.Value);
            }

            return await query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate).ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableYearsAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1)
                .Select(c => c.CreatedDate!.Value.Year.ToString())
                .Distinct()
                .OrderByDescending(y => y)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .Select(c => c.CategoryName)
                .OrderBy(c => c)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableStatusesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Select(c => c.Status)
                .Distinct()
                .OrderBy(s => s)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableEmployeesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .Select(e => e.Name)
                .Distinct()
                .ToListAsync();
        }

        public async Task<string> GenerateCaseReportAsync(int caseId)
        {
            var caseData = await GetCaseByIdAsync(caseId);
            if (caseData == null)
                throw new ArgumentException("Case not found", nameof(caseId));

            var report = new System.Text.StringBuilder();
            report.AppendLine("========== تقرير حالة عميل ==========");
            report.AppendLine();
            report.AppendLine("--- بيانات المشكلة ---");
            report.AppendLine($"رقم الشكوى: {CaseNumberHelper.GetDisplayNumber(caseData)}");
            report.AppendLine($"اسم العميل: {caseData.CustomerName}");
            report.AppendLine($"عنوان القضية: {(string.IsNullOrWhiteSpace(caseData.Title) ? "—" : caseData.Title.Trim())}");
            report.AppendLine($"رقم المشترك: {SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber)}");
            report.AppendLine($"الهاتف: {caseData.Phone ?? ""}");
            report.AppendLine($"العنوان: {caseData.Address ?? ""}");
            report.AppendLine($"تصنيف المشكلة: {caseData.Category?.CategoryName ?? ""}");
            report.AppendLine($"حالة المشكلة: {caseData.Status}");
            report.AppendLine($"الأولوية: {CasePriorities.Normalize(caseData.Priority)}");
            report.AppendLine($"وصف المشكلة: {caseData.ProblemDescription ?? ""}");
            report.AppendLine($"الإجراءات المتخذة: {caseData.ActionsTaken ?? ""}");
            report.AppendLine($"آخر قراءة عداد: {caseData.LastMeterReading}");
            report.AppendLine($"تاريخ آخر قراءة: {caseData.LastReadingDate}");
            report.AppendLine($"مبلغ الدين: {caseData.DebtAmount}");
            report.AppendLine($"تاريخ الورود: {caseData.ReceivedDate}");
            report.AppendLine($"تاريخ الإنشاء: {caseData.CreatedDate}");
            report.AppendLine($"أنشئ بواسطة: {caseData.CreatedBy?.Name ?? ""}");
            report.AppendLine($"تاريخ التعديل: {caseData.ModifiedDate}");
            report.AppendLine($"عدل بواسطة: {caseData.ModifiedBy?.Name ?? ""}");
            report.AppendLine($"الموظف المسؤول: {caseData.ResponsibleEmployee?.Name ?? "غير محدد"}");
            report.AppendLine($"تم الحل بواسطة: {caseData.SolvedBy?.Name ?? ""}");
            report.AppendLine($"تاريخ الحل: {caseData.SolvedDate}");

            report.AppendLine();
            report.AppendLine("--- المرفقات ---");
            if (caseData.Attachments?.Any() == true)
            {
                foreach (var attachment in caseData.Attachments)
                {
                    report.AppendLine($"ملف: {attachment.FileName} | الوصف: {attachment.Description ?? ""} | التاريخ: {attachment.UploadDate}");
                }
            }
            else
            {
                report.AppendLine("لا يوجد مرفقات");
            }

            report.AppendLine();
            report.AppendLine("--- المراسلات ---");
            if (caseData.Correspondences?.Any() == true)
            {
                foreach (var correspondence in caseData.Correspondences)
                {
                    report.AppendLine($"مرسل: {correspondence.Sender} | التاريخ: {correspondence.SentDate}");
                    if (!string.IsNullOrWhiteSpace(correspondence.ManualReferenceNumber))
                        report.AppendLine($"رقم المراسلة الورقي / المرجعي: {correspondence.ManualReferenceNumber.Trim()}");
                    if (!string.IsNullOrWhiteSpace(correspondence.CreatedBy?.Name))
                        report.AppendLine($"كاتب المراسلة: {correspondence.CreatedBy.Name.Trim()}");
                    if (!string.IsNullOrWhiteSpace(correspondence.Subject))
                        report.AppendLine($"الموضوع: {correspondence.Subject.Trim()}");
                    if (!string.IsNullOrWhiteSpace(correspondence.Receiver))
                        report.AppendLine($"المستلم: {correspondence.Receiver.Trim()}");
                    if (NormalizeOptionalDate(correspondence.DateReceived) is DateTime receivedDate)
                        report.AppendLine($"تاريخ الاستلام: {receivedDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)}");
                    report.AppendLine($"المحتوى: {correspondence.MessageContent}");
                    if (!string.IsNullOrWhiteSpace(correspondence.ResponseContent))
                        report.AppendLine($"محتوى الرد: {correspondence.ResponseContent.Trim()}");
                    if (NormalizeOptionalDate(correspondence.ResponseDate) is DateTime responseDate)
                        report.AppendLine($"تاريخ الرد: {responseDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)}");
                    report.AppendLine("---");
                }
            }
            else
            {
                report.AppendLine("لا يوجد مراسلات");
            }

            report.AppendLine();
            report.AppendLine("--- سجل التعديلات ---");
            if (caseData.AuditLogs?.Any() == true)
            {
                foreach (var log in caseData.AuditLogs)
                {
                    report.AppendLine($"{log.ActionType} | {log.ActionDescription} | {log.PerformedByName} | {log.Timestamp}");
                }
            }
            else
            {
                report.AppendLine("لا يوجد سجل تعديلات");
            }

            return report.ToString();
        }

        private static readonly string[] ExportHeaders =
        {
            "رقم الشكوى",
            "اسم العميل",
            "رقم المشترك",
            "تصنيف المشكلة",
            "حالة المشكلة",
            "الأولوية",
            "تاريخ الإضافة",
            "آخر تعديل",
            "أنشئ بواسطة",
            "عدل بواسطة",
            "الموظف المسؤول",
            "رقم الهاتف",
            "تاريخ الاستلام",
            "تاريخ الحل",
            "عنوان القضية"
        };

        private static string[] MapCaseToExportRow(Case caseItem)
        {
            return new[]
            {
                caseItem.CaseNumber?.Trim() ?? string.Empty,
                caseItem.CustomerName ?? string.Empty,
                SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber),
                caseItem.Category?.CategoryName ?? string.Empty,
                caseItem.Status ?? string.Empty,
                CasePriorities.Normalize(caseItem.Priority),
                FormatExportDate(caseItem.CreatedDate),
                FormatExportDate(caseItem.ModifiedDate),
                caseItem.CreatedBy?.Name ?? string.Empty,
                caseItem.ModifiedBy?.Name ?? string.Empty,
                caseItem.ResponsibleEmployee?.Name ?? string.Empty,
                caseItem.Phone ?? string.Empty,
                FormatExportDate(caseItem.ReceivedDate),
                FormatExportDate(caseItem.SolvedDate),
                caseItem.Title?.Trim() ?? string.Empty
            };
        }

        internal static string FormatExportDate(DateTime? date)
        {
            if (!date.HasValue || date.Value == DateTime.MinValue || date.Value.Year <= 1)
            {
                return string.Empty;
            }

            return date.Value.TimeOfDay == TimeSpan.Zero
                ? date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : date.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        internal static bool StartsWithFormulaTrigger(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            // OWASP CSV/Excel formula injection check: raw leading tab/CR must be caught BEFORE TrimStart()
            if (value[0] is '\t' or '\r')
            {
                return true;
            }

            var trimmedStart = value.TrimStart();
            if (trimmedStart.Length == 0)
            {
                return false;
            }

            return trimmedStart[0] is '=' or '+' or '-' or '@';
        }

        internal static string SanitizeXmlString(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            StringBuilder? sb = null;
            for (int i = 0; i < value.Length; i++)
            {
                char ch = value[i];
                bool isInvalidXmlControl = ch <= 0x1F && ch is not ('\t' or '\n' or '\r');
                if (isInvalidXmlControl)
                {
                    sb ??= new StringBuilder(value, 0, i, value.Length);
                }
                else
                {
                    sb?.Append(ch);
                }
            }

            return sb?.ToString() ?? value;
        }

        private static string FormatCsvField(string? rawValue)
        {
            var value = rawValue ?? string.Empty;
            if (StartsWithFormulaTrigger(value))
            {
                value = "'" + value;
            }

            if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
            {
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            }

            return value;
        }

        private static void ApplyFallbackColumnWidths(IXLWorksheet worksheet, IReadOnlyList<string[]> rows, double minWidth, double maxWidth)
        {
            for (int col = 0; col < ExportHeaders.Length; col++)
            {
                int maxLength = ExportHeaders[col].Length;
                for (int row = 0; row < rows.Count; row++)
                {
                    int len = rows[row][col].Length;
                    if (len > maxLength)
                    {
                        maxLength = len;
                    }
                }

                worksheet.Column(col + 1).Width = Math.Clamp(maxLength + 4, minWidth, maxWidth);
            }
        }

        public async Task<string> ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath)
        {
            ArgumentNullException.ThrowIfNull(cases);
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            var rows = cases.Select(MapCaseToExportRow).ToList();

            await Task.Run(() =>
            {
                var directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))
                {
                    NewLine = "\r\n"
                };

                writer.WriteLine(string.Join(",", ExportHeaders.Select(FormatCsvField)));

                foreach (var row in rows)
                {
                    writer.WriteLine(string.Join(",", row.Select(FormatCsvField)));
                }
            });

            await TryLogExportAuditAsync("CSV", rows.Count, filePath, scope: "قائمة المشاكل");
            return filePath;
        }

        public async Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath)
        {
            ArgumentNullException.ThrowIfNull(cases);
            ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

            var rows = cases.Select(MapCaseToExportRow).ToList();

            await Task.Run(() =>
            {
                var directory = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("الحالات");
                worksheet.RightToLeft = true;
                worksheet.Style.Font.FontName = "Segoe UI";
                worksheet.Style.Font.FontSize = 11;

                // Header row
                for (int col = 0; col < ExportHeaders.Length; col++)
                {
                    var headerCell = worksheet.Cell(1, col + 1);
                    headerCell.Value = ExportHeaders[col];
                    headerCell.Style.NumberFormat.Format = "@";
                }

                var headerRange = worksheet.Range(1, 1, 1, ExportHeaders.Length);
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontName = "Segoe UI";
                headerRange.Style.Font.FontSize = 11;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                headerRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#1F4E79");
                headerRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#1F4E79");
                worksheet.Row(1).Height = 26;
                worksheet.SheetView.FreezeRows(1);

                // Data rows
                for (int rowIndex = 0; rowIndex < rows.Count; rowIndex++)
                {
                    int excelRow = rowIndex + 2;
                    var rowValues = rows[rowIndex];
                    bool isAlternateRow = rowIndex % 2 == 1;

                    for (int col = 0; col < ExportHeaders.Length; col++)
                    {
                        var cell = worksheet.Cell(excelRow, col + 1);
                        var rawText = rowValues[col];
                        var text = SanitizeXmlString(rawText);

                        // Store exact literal string as text; never evaluate formulas
                        cell.Value = text;
                        cell.Style.NumberFormat.Format = "@";
                        if (StartsWithFormulaTrigger(text) || StartsWithFormulaTrigger(rawText))
                        {
                            cell.Style.IncludeQuotePrefix = true;
                        }

                        cell.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                        cell.Style.Alignment.Horizontal = col is 0 or 2 or 4 or 5 or 6 or 7 or 11 or 12 or 13
                            ? XLAlignmentHorizontalValues.Center
                            : XLAlignmentHorizontalValues.Right;

                        cell.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                        cell.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");

                        if (isAlternateRow)
                        {
                            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#F7F9FC");
                        }
                    }

                    worksheet.Row(excelRow).Height = 22;
                }

                // AutoFilter over header + data
                worksheet.Range(1, 1, Math.Max(1, rows.Count + 1), ExportHeaders.Length).SetAutoFilter();

                // Auto-adjust column widths with safe min/max clamps and fallback
                const double minColumnWidth = 12;
                const double maxColumnWidth = 45;
                try
                {
                    worksheet.Columns(1, ExportHeaders.Length).AdjustToContents(minColumnWidth, maxColumnWidth);
                    for (int col = 1; col <= ExportHeaders.Length; col++)
                    {
                        var column = worksheet.Column(col);
                        column.Width = Math.Clamp(column.Width + 3, minColumnWidth, maxColumnWidth);
                    }
                }
                catch
                {
                    ApplyFallbackColumnWidths(worksheet, rows, minColumnWidth, maxColumnWidth);
                }

                workbook.SaveAs(filePath);
            });

            await TryLogExportAuditAsync("Excel", rows.Count, filePath, scope: "قائمة المشاكل");
            return filePath;
        }

        public async Task<IEnumerable<Case>> GetCasesForExportAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();
        }

        public async Task<CaseStatistics> GetCaseStatisticsAsync()
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var currentDate = DateTime.Now;
            var currentMonth = currentDate.Month;
            var currentYear = currentDate.Year;

            // SQL-side status breakdown
            var statusCounts = await context.Cases
                .AsNoTracking()
                .GroupBy(c => c.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync();

            var totalCases = statusCounts.Sum(x => x.Count);
            var newCases = statusCounts.Where(x => x.Status == "جديدة").Sum(x => x.Count);
            var inProgressCases = statusCounts.Where(x => x.Status == "قيد التنفيذ").Sum(x => x.Count);
            var solvedCasesCount = statusCounts.Where(x => x.Status == SolvedStatus).Sum(x => x.Count);
            var closedCasesCount = statusCounts.Where(x => x.Status == ClosedStatus).Sum(x => x.Count);
            var activeCasesCount = statusCounts.Where(x => x.Status != SolvedStatus && x.Status != ClosedStatus).Sum(x => x.Count);

            // SQL-side date aggregates (excluding null / DateTime.MinValue / Year <= 1)
            var casesThisYear = await context.Cases
                .AsNoTracking()
                .CountAsync(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == currentYear);

            var casesThisMonth = await context.Cases
                .AsNoTracking()
                .CountAsync(c => c.CreatedDate.HasValue &&
                                 c.CreatedDate.Value.Year == currentYear &&
                                 c.CreatedDate.Value.Month == currentMonth);

            var lastCaseDate = await context.Cases
                .AsNoTracking()
                .Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1)
                .MaxAsync(c => c.CreatedDate) ?? DateTime.MinValue;

            var statistics = new CaseStatistics
            {
                TotalCases = totalCases,
                NewCases = newCases,
                InProgressCases = inProgressCases,
                SolvedCases = solvedCasesCount,
                ClosedCases = closedCasesCount,
                ActiveCases = activeCasesCount,
                CasesThisMonth = casesThisMonth,
                CasesThisYear = casesThisYear,
                LastCaseDate = lastCaseDate
            };

            // SQL-side category breakdown
            var rawCategoryCounts = await context.Cases
                .AsNoTracking()
                .GroupBy(c => c.Category != null ? c.Category.CategoryName : null)
                .Select(g => new { Category = g.Key, Count = g.Count() })
                .ToListAsync();

            var categoryGroups = rawCategoryCounts
                .GroupBy(x => string.IsNullOrWhiteSpace(x.Category) ? "غير مصنف" : x.Category.Trim(), StringComparer.Ordinal)
                .Select(g => new { Category = g.Key, Count = g.Sum(x => x.Count) })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Category, StringComparer.Ordinal)
                .ToList();

            foreach (var group in categoryGroups)
            {
                statistics.CasesByCategory[group.Category] = group.Count;
            }

            if (categoryGroups.Count > 0)
            {
                statistics.MostCommonCategory = categoryGroups[0].Category;
            }

            // SQL-side yearly breakdown
            var yearGroups = await context.Cases
                .AsNoTracking()
                .Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1)
                .GroupBy(c => c.CreatedDate!.Value.Year)
                .Select(g => new { Year = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Year)
                .ToListAsync();

            foreach (var group in yearGroups)
            {
                statistics.CasesByYear[group.Year] = group.Count;
            }

            // SQL-side most active employee (by created cases)
            var rawEmployeeCounts = await context.Cases
                .AsNoTracking()
                .Where(c => c.CreatedBy != null && c.CreatedBy.Name != "")
                .GroupBy(c => c.CreatedBy.Name)
                .Select(g => new { Employee = g.Key, Count = g.Count() })
                .ToListAsync();

            var topEmployee = rawEmployeeCounts
                .Where(x => !string.IsNullOrWhiteSpace(x.Employee))
                .GroupBy(x => x.Employee.Trim(), StringComparer.Ordinal)
                .Select(g => new { Employee = g.Key, Count = g.Sum(x => x.Count) })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Employee, StringComparer.Ordinal)
                .FirstOrDefault();

            if (topEmployee != null)
            {
                statistics.MostActiveEmployee = topEmployee.Employee;
            }

            // Total attachments and correspondences
            statistics.TotalAttachments = await context.Attachments.AsNoTracking().CountAsync();
            statistics.TotalCorrespondences = await context.Correspondences.AsNoTracking().CountAsync();

            // Lightweight scalar projection for average resolution time (solved & closed-after-solved cases)
            var resolutionDatePairs = await context.Cases
                .AsNoTracking()
                .Where(c => (c.Status == SolvedStatus || c.Status == ClosedStatus)
                    && c.SolvedDate.HasValue && c.SolvedDate.Value.Year > 1
                    && c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1)
                .Select(c => new
                {
                    CreatedDate = c.CreatedDate!.Value,
                    SolvedDate = c.SolvedDate!.Value
                })
                .ToListAsync();

            if (resolutionDatePairs.Count > 0)
            {
                var totalDays = resolutionDatePairs.Sum(p => (p.SolvedDate - p.CreatedDate).TotalDays);
                statistics.AverageResolutionTime = totalDays / resolutionDatePairs.Count;
            }

            return statistics;
        }

        private async Task<Employee?> ResolveAuditActorAsync(AppDbContext context, int? preferredActorId)
        {
            if (preferredActorId.HasValue && preferredActorId.Value > 0)
            {
                var explicitActor = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == preferredActorId.Value);
                if (explicitActor != null)
                {
                    return explicitActor;
                }
            }

            var sessionUser = _currentUserSession?.CurrentUser;
            if (sessionUser != null)
            {
                if (sessionUser.Id > 0)
                {
                    var byId = await context.Employees
                        .AsNoTracking()
                        .FirstOrDefaultAsync(e => e.Id == sessionUser.Id);
                    if (byId != null)
                    {
                        return byId;
                    }
                }

                var trimmedPerf = sessionUser.PerformanceNumber?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmedPerf))
                {
                    var upperPerf = trimmedPerf.ToUpper();
                    var byPerf = await context.Employees
                        .AsNoTracking()
                        .FirstOrDefaultAsync(e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == upperPerf);
                    if (byPerf != null)
                    {
                        return byPerf;
                    }
                }
            }

            var activeAdmin = await context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper)
                .OrderBy(e => e.Id)
                .FirstOrDefaultAsync();
            if (activeAdmin != null)
            {
                return activeAdmin;
            }

            return await context.Employees
                .AsNoTracking()
                .OrderByDescending(e => e.IsActive)
                .ThenBy(e => e.Id)
                .FirstOrDefaultAsync();
        }

        private async Task TryLogExportAuditAsync(string exportType, int rowCount, string filePath, string scope)
        {
            try
            {
                var fileName = Path.GetFileName(filePath);
                await LogSystemAuditAsync(
                    actionType: "تصدير بيانات",
                    actionDescription: $"تم تصدير {rowCount} سجل بصيغة {exportType} ({scope})",
                    oldValues: null,
                    newValues: new
                    {
                        ExportType = exportType,
                        RowCount = rowCount,
                        Scope = scope,
                        FileName = fileName
                    });
            }
            catch
            {
                // Non-fatal: isolated tests without a seeded Employees table must not fail file exports
            }
        }

        public async Task LogSystemAuditAsync(
            string actionType,
            string actionDescription,
            object? oldValues = null,
            object? newValues = null,
            int? caseId = null,
            int? actorId = null)
        {
            if (string.IsNullOrWhiteSpace(actionType))
            {
                throw new ArgumentException("نوع الإجراء مطلوب.", nameof(actionType));
            }

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
            if (actor == null)
            {
                return;
            }

            string? serializedOld = oldValues == null
                ? null
                : (oldValues is string oldStr ? oldStr : JsonSerializer.Serialize(oldValues, ReadableAuditJsonOptions));

            string? serializedNew = newValues == null
                ? null
                : (newValues is string newStr ? newStr : JsonSerializer.Serialize(newValues, ReadableAuditJsonOptions));

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = caseId,
                ActionType = actionType.Trim(),
                ActionDescription = actionDescription?.Trim(),
                PerformedById = actor.Id,
                PerformedBy = null!,
                PerformedByName = actor.Name,
                Timestamp = DateTime.Now,
                OldValues = serializedOld,
                NewValues = serializedNew
            });

            await context.SaveChangesAsync();
        }

        public async Task<List<string>> GetDistinctAuditActionTypesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.AuditLogs
                .AsNoTracking()
                .Where(l => l.ActionType != null && l.ActionType != "")
                .Select(l => l.ActionType)
                .Distinct()
                .OrderBy(a => a)
                .ToListAsync();
        }

        public async Task<AuditLogQueryResult> GetAuditLogsAsync(AuditLogQuery? query = null)
        {
            var effectiveQuery = query ?? new AuditLogQuery();
            var maxRows = effectiveQuery.MaxRows > 0 ? effectiveQuery.MaxRows : AuditLogQuery.DefaultMaxRows;

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var dbQuery = context.AuditLogs
                .AsNoTracking()
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(effectiveQuery.ActionType))
            {
                var action = effectiveQuery.ActionType.Trim();
                dbQuery = dbQuery.Where(l => l.ActionType == action);
            }

            if (effectiveQuery.PerformedById.HasValue && effectiveQuery.PerformedById.Value > 0)
            {
                var performerId = effectiveQuery.PerformedById.Value;
                dbQuery = dbQuery.Where(l => l.PerformedById == performerId);
            }

            if (effectiveQuery.CaseId.HasValue && effectiveQuery.CaseId.Value > 0)
            {
                var targetCaseId = effectiveQuery.CaseId.Value;
                dbQuery = dbQuery.Where(l => l.CaseId == targetCaseId);
            }

            if (effectiveQuery.FromDate.HasValue)
            {
                var start = effectiveQuery.FromDate.Value.Date;
                dbQuery = dbQuery.Where(l => l.Timestamp >= start);
            }

            if (effectiveQuery.ToDate.HasValue)
            {
                var endExclusive = effectiveQuery.ToDate.Value.Date.AddDays(1);
                dbQuery = dbQuery.Where(l => l.Timestamp < endExclusive);
            }

            var normalizedSearch = ArabicTextNormalizer.Normalize(effectiveQuery.SearchText);
            if (string.IsNullOrEmpty(normalizedSearch))
            {
                var totalCount = await dbQuery.CountAsync();
                var logs = await dbQuery
                    .Include(l => l.PerformedBy)
                    .OrderByDescending(l => l.Timestamp)
                    .ThenByDescending(l => l.Id)
                    .Take(maxRows)
                    .ToListAsync();

                return new AuditLogQueryResult
                {
                    Logs = logs,
                    TotalMatchingCount = totalCount,
                    IsTruncated = totalCount > logs.Count
                };
            }

            // Text search with Arabic normalization over SQL-filtered lightweight projection first
            var candidates = await dbQuery
                .OrderByDescending(l => l.Timestamp)
                .ThenByDescending(l => l.Id)
                .Select(l => new
                {
                    l.Id,
                    l.CaseId,
                    l.ActionType,
                    l.ActionDescription,
                    l.PerformedByName,
                    PerformerName = l.PerformedBy != null ? l.PerformedBy.Name : null,
                    l.OldValues,
                    l.NewValues
                })
                .ToListAsync();

            var matchedIds = new List<int>();
            var rawSearch = effectiveQuery.SearchText!.Trim();
            foreach (var row in candidates)
            {
                if (ArabicTextNormalizer.ContainsPreNormalized(row.ActionType, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.ActionDescription, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.PerformedByName, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.PerformerName, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.OldValues, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.NewValues, normalizedSearch) ||
                    (row.CaseId.HasValue && row.CaseId.Value.ToString(CultureInfo.InvariantCulture).Contains(rawSearch, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedIds.Add(row.Id);
                }
            }

            var totalMatched = matchedIds.Count;
            var pageIds = matchedIds.Take(maxRows).ToList();
            var matchedLogs = new List<AuditLog>(pageIds.Count);

            foreach (var batch in pageIds.Chunk(IdQueryBatchSize))
            {
                var batchItems = await context.AuditLogs
                    .AsNoTracking()
                    .Include(l => l.PerformedBy)
                    .Where(l => batch.Contains(l.Id))
                    .ToListAsync();
                matchedLogs.AddRange(batchItems);
            }

            matchedLogs = matchedLogs
                .OrderByDescending(l => l.Timestamp)
                .ThenByDescending(l => l.Id)
                .ToList();

            return new AuditLogQueryResult
            {
                Logs = matchedLogs,
                TotalMatchingCount = totalMatched,
                IsTruncated = totalMatched > matchedLogs.Count
            };
        }

        public async Task<LinkedAttachmentsMigrationResult> MigrateLinkedAttachmentsAsync(
            int? actorId = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            _currentUserSession?.EnsureAdmin();

            var fileManager = GetFileManagerService();
            var result = new LinkedAttachmentsMigrationResult();

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var allAttachments = await context.Attachments
                .IgnoreQueryFilters()
                .OrderBy(a => a.CaseId)
                .ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);

            result.TotalScanned = allAttachments.Count;

            foreach (var attachment in allAttachments)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var currentStoredPath = attachment.FilePath?.Trim() ?? string.Empty;
                if (fileManager.IsManagedAttachmentPath(currentStoredPath))
                {
                    // Also normalize any legacy absolute managed path to portable relative format
                    var normalizedManaged = fileManager.ToStoredManagedPath(currentStoredPath);
                    if (!string.Equals(currentStoredPath, normalizedManaged, StringComparison.Ordinal))
                    {
                        attachment.FilePath = normalizedManaged;
                    }

                    result.AlreadyManagedCount++;
                    continue;
                }

                var label = !string.IsNullOrWhiteSpace(attachment.FileName)
                    ? attachment.FileName.Trim()
                    : currentStoredPath;

                var resolvedSource = fileManager.ResolveAttachmentPath(currentStoredPath);
                if (string.IsNullOrWhiteSpace(resolvedSource) || !File.Exists(resolvedSource))
                {
                    result.MissingOrFailedFiles.Add($"قضية #{attachment.CaseId} — {label}: الملف الأصلي غير موجود على الجهاز ({currentStoredPath})");
                    continue;
                }

                try
                {
                    var copiedPhysicalPath = await Task.Run(
                        () => fileManager.CopyFileToCaseFolder(resolvedSource, attachment.CaseId, attachment.Description ?? string.Empty),
                        cancellationToken);

                    if (string.IsNullOrWhiteSpace(copiedPhysicalPath) || !File.Exists(copiedPhysicalPath))
                    {
                        result.MissingOrFailedFiles.Add($"قضية #{attachment.CaseId} — {label}: فشل نسخ الملف لمجلد القضية.");
                        continue;
                    }

                    attachment.FilePath = fileManager.ToStoredManagedPath(copiedPhysicalPath);
                    attachment.FileName = Path.GetFileName(copiedPhysicalPath);
                    attachment.FileSize = new FileInfo(copiedPhysicalPath).Length;
                    result.MigratedCount++;
                }
                catch (Exception ex)
                {
                    result.MissingOrFailedFiles.Add($"قضية #{attachment.CaseId} — {label}: {ex.Message}");
                }
            }

            if (context.ChangeTracker.HasChanges())
            {
                var resolvedActor = await ResolveAuditActorAsync(
                    context,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (resolvedActor != null && result.MigratedCount > 0)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "ترحيل المرفقات المربوطة",
                        ActionDescription = $"تم ترحيل {result.MigratedCount} مرفق مربوط إلى مجلد مرفقات البرنامج (المتعذر/المفقود: {result.MissingOrFailedFiles.Count})",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = DateTime.Now,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            MigratedCount = result.MigratedCount,
                            AlreadyManagedCount = result.AlreadyManagedCount,
                            FailedCount = result.MissingOrFailedFiles.Count
                        }, ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
            }

            return result;
        }

        // ============================================================
        // Recycle Bin (Admin-only list, restore, permanent delete & empty)
        // ============================================================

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
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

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
                    ?? throw new KeyNotFoundException($"المشكلة رقم {caseId} غير موجودة.");

                if (!deletedCase.IsDeleted)
                {
                    throw new InvalidOperationException("هذه المشكلة ليست محذوفة ولا تحتاج إلى استرجاع.");
                }

                var now = DateTime.Now;
                var resolvedActor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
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
                        ActionDescription = $"تم استرجاع المشكلة رقم {CaseNumberHelper.GetDisplayNumber(deletedCase)} للعميل '{deletedCase.CustomerName}' من سلة المحذوفات بواسطة {resolvedActor.Name}",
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
                        }, ReadableAuditJsonOptions),
                        NewValues = JsonSerializer.Serialize(new
                        {
                            deletedCase.Id,
                            deletedCase.CaseNumber,
                            deletedCase.CustomerName,
                            IsDeleted = false,
                            RestoredAt = now,
                            RestoredById = resolvedActor.Id,
                            RestoredByName = resolvedActor.Name
                        }, ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public async Task RestoreCorrespondenceAsync(int correspondenceId, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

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

                var now = DateTime.Now;
                var resolvedActor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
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
                        }, ReadableAuditJsonOptions),
                        NewValues = JsonSerializer.Serialize(new
                        {
                            deletedCorr.Id,
                            deletedCorr.CaseId,
                            deletedCorr.YearlySequenceNumber,
                            IsDeleted = false,
                            RestoredAt = now,
                            RestoredById = resolvedActor.Id,
                            RestoredByName = resolvedActor.Name
                        }, ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public async Task<PermanentDeleteResult> PermanentDeleteCaseAsync(int caseId, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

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
                        ?? throw new KeyNotFoundException($"المشكلة رقم {caseId} غير موجودة.");

                    if (!caseEntity.IsDeleted)
                    {
                        throw new InvalidOperationException(
                            "يجب نقل المشكلة إلى سلة المحذوفات أولاً قبل تنفيذ الحذف النهائي.");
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

                    var oldValues = SerializeCaseAuditSnapshot(caseEntity);
                    var resolvedActor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);

                    if (resolvedActor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "حذف نهائي",
                            ActionDescription = $"تم الحذف النهائي للمشكلة رقم {CaseNumberHelper.GetDisplayNumber(caseEntity)} للعميل '{caseEntity.CustomerName}' من سلة المحذوفات بواسطة {resolvedActor.Name}",
                            PerformedById = resolvedActor.Id,
                            PerformedBy = null!,
                            PerformedByName = resolvedActor.Name,
                            Timestamp = DateTime.Now,
                            OldValues = oldValues,
                            NewValues = JsonSerializer.Serialize(new
                            {
                                DeletedCasesCount = 1,
                                DeletedCorrespondencesCount = deletedCorrespondencesCount,
                                DeletedAttachmentsCount = deletedAttachmentsCount
                            }, ReadableAuditJsonOptions)
                        });
                    }

                    context.Cases.Remove(caseEntity);
                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                }
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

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
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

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
                }, ReadableAuditJsonOptions);

                var resolvedActor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);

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
                        Timestamp = DateTime.Now,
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
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }

        public async Task<PermanentDeleteResult> EmptyRecycleBinAsync(int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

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

                    var resolvedActor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);

                    if (standaloneDeletedCorrs.Count > 0)
                    {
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
                            Timestamp = DateTime.Now,
                            OldValues = null,
                            NewValues = JsonSerializer.Serialize(new
                            {
                                DeletedCasesCount = deletedCasesCount,
                                DeletedCorrespondencesCount = deletedCorrespondencesCount,
                                DeletedAttachmentsCount = deletedAttachmentsCount
                            }, ReadableAuditJsonOptions)
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                }
                catch
                {
                    if (transaction != null)
                    {
                        try
                        {
                            await transaction.RollbackAsync();
                        }
                        catch
                        {
                            // Preserve original exception
                        }
                    }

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
}
