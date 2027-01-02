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

namespace CustomerIssuesManager.Core.Services
{
    public partial class CaseService
    {
        // Delegated to ICorrespondenceService (zero duplicated logic; never acquires locks here)
        public Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence) =>
            GetCorrespondenceService().AddCorrespondenceAsync(correspondence);

        public Task<Correspondence> AddCorrespondenceAsync(
            Correspondence correspondence,
            int modifierId,
            int? authorEmployeeId = null) =>
            GetCorrespondenceService().AddCorrespondenceAsync(correspondence, modifierId, authorEmployeeId);

        public Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId) =>
            GetCorrespondenceService().UpdateCorrespondenceAsync(correspondenceToUpdate, modifierId);

        public Task<Correspondence> UpdateCorrespondenceAsync(
            Correspondence correspondenceToUpdate,
            int modifierId,
            int authorEmployeeId) =>
            GetCorrespondenceService().UpdateCorrespondenceAsync(correspondenceToUpdate, modifierId, authorEmployeeId);

        public Task DeleteCorrespondenceAsync(int correspondenceId) =>
            GetCorrespondenceService().DeleteCorrespondenceAsync(correspondenceId);

        public Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterId) =>
            GetCorrespondenceService().DeleteCorrespondenceAsync(correspondenceId, deleterId);

        public Task<string> GetNextYearlySequenceNumberAsync(int year) =>
            GetCorrespondenceService().GetNextYearlySequenceNumberAsync(year);

        public Task<IEnumerable<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber) =>
            GetCorrespondenceService().SearchCorrespondencesByYearlyNumberAsync(yearlyNumber);

        public Task<IEnumerable<Correspondence>> GetAllCorrespondencesAsync() =>
            GetCorrespondenceService().GetAllCorrespondencesAsync();

        public Task<List<PendingCorrespondenceItem>> GetPendingReplyCorrespondencesAsync() =>
            GetCorrespondenceService().GetPendingReplyCorrespondencesAsync();

        public Task<Correspondence?> GetCorrespondenceByIdAsync(int correspondenceId) =>
            GetCorrespondenceService().GetCorrespondenceByIdAsync(correspondenceId);

        public Task<List<Attachment>> GetCorrespondenceAttachmentsAsync(int correspondenceId) =>
            GetCorrespondenceService().GetCorrespondenceAttachmentsAsync(correspondenceId);


        // Delegated to ICaseExportService & ICaseStatisticsService (zero duplicated logic)
        public Task<string> GenerateCaseReportAsync(int caseId) =>
            GetCaseExportService().GenerateCaseReportAsync(caseId);

        public Task<string> ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath) =>
            GetCaseExportService().ExportCasesToCsvAsync(cases, filePath);

        public Task<string> ExportCasesToCsvAsync(
            IEnumerable<Case> cases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default) =>
            GetCaseExportService().ExportCasesToCsvAsync(cases, filePath, progress, cancellationToken);

        public Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath) =>
            GetCaseExportService().ExportCasesToExcelAsync(cases, filePath);

        public Task<string> ExportCasesToExcelAsync(
            IEnumerable<Case> cases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default) =>
            GetCaseExportService().ExportCasesToExcelAsync(cases, filePath, progress, cancellationToken);

        public Task<string> ExportCasesWorkbookWithKpiAsync(
            IEnumerable<Case> cases,
            string filePath,
            string? reportTitle = null,
            string? filterSummary = null,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default) =>
            GetCaseExportService().ExportCasesWorkbookWithKpiAsync(cases, filePath, reportTitle, filterSummary, progress, cancellationToken);

        public Task<string> ExportAgingReportToExcelAsync(
            CaseStatistics statistics,
            IEnumerable<Case> activeCases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default) =>
            GetCaseExportService().ExportAgingReportToExcelAsync(statistics, activeCases, filePath, progress, cancellationToken);

        public Task<IEnumerable<Case>> GetCasesForExportAsync() =>
            GetCaseExportService().GetCasesForExportAsync();

        public Task<CaseStatistics> GetCaseStatisticsAsync() =>
            GetCaseStatisticsService().GetCaseStatisticsAsync();

        public Task<QuickFilterChipCountsSummary> GetQuickFilterChipCountsAsync(CancellationToken cancellationToken = default) =>
            GetCaseStatisticsService().GetQuickFilterChipCountsAsync(cancellationToken);


        // ============================================================
        // Recycle Bin — Delegated to IRecycleBinService (zero duplicated logic)
        // ============================================================

        public Task<List<DeletedCaseItem>> GetDeletedCasesAsync() =>
            GetRecycleBinService().GetDeletedCasesAsync();

        public Task<List<DeletedCorrespondenceItem>> GetDeletedCorrespondencesAsync() =>
            GetRecycleBinService().GetDeletedCorrespondencesAsync();

        public Task RestoreCaseAsync(int caseId, int? actorId = null) =>
            GetRecycleBinService().RestoreCaseAsync(caseId, actorId);

        public Task RestoreCorrespondenceAsync(int correspondenceId, int? actorId = null) =>
            GetRecycleBinService().RestoreCorrespondenceAsync(correspondenceId, actorId);

        public Task<PermanentDeleteResult> PermanentDeleteCaseAsync(int caseId, int? actorId = null) =>
            GetRecycleBinService().PermanentDeleteCaseAsync(caseId, actorId);

        public Task PermanentDeleteCorrespondenceAsync(int correspondenceId, int? actorId = null) =>
            GetRecycleBinService().PermanentDeleteCorrespondenceAsync(correspondenceId, actorId);

        public Task<PermanentDeleteResult> EmptyRecycleBinAsync(int? actorId = null) =>
            GetRecycleBinService().EmptyRecycleBinAsync(actorId);

        // =========================================================================
        // Standalone Subscriber Registry & Profile (Customers — Sprint 26 / Spec #14)
        // =========================================================================

        private static string SerializeCustomerAuditSnapshot(Customer customer)
        {
            var snapshot = new
            {
                customer.Id,
                customer.CustomerName,
                customer.SubscriberNumber,
                customer.NormalizedSubscriberNumber,
                customer.Phone,
                customer.Address,
                customer.Notes,
                customer.CreatedDate,
                customer.ModifiedDate,
                customer.CreatedById,
                customer.ModifiedById
            };

            return JsonSerializer.Serialize(snapshot, ReadableAuditJsonOptions);
        }

        private static async Task<(int? CustomerId, Customer? NewlyAddedCustomer)> ResolveOrCreateCustomerForCaseAsync(
            AppDbContext context,
            string? subscriberNumber,
            string customerName,
            string? phone,
            string? address,
            int actorId,
            DateTime now)
        {
            var normalized = SubscriberNumberFormatter.NormalizeForLookup(subscriberNumber);
            if (string.IsNullOrEmpty(normalized))
            {
                return (null, null);
            }

            var existingId = await context.Customers
                .AsNoTracking()
                .Where(cu => cu.NormalizedSubscriberNumber == normalized)
                .Select(cu => (int?)cu.Id)
                .FirstOrDefaultAsync();

            if (existingId.HasValue)
            {
                return (existingId.Value, null);
            }

            var displaySub = SubscriberNumberFormatter.IsValidCanonical(normalized)
                ? normalized
                : subscriberNumber!.Trim();

            var newCustomer = new Customer
            {
                CustomerName = string.IsNullOrWhiteSpace(customerName) ? "مشترك غير مسمى" : customerName.Trim(),
                SubscriberNumber = displaySub,
                NormalizedSubscriberNumber = normalized,
                Phone = NormalizeOptionalText(phone),
                Address = NormalizeOptionalText(address),
                Notes = null,
                CreatedDate = now,
                CreatedById = actorId > 0 ? actorId : null
            };

            context.Customers.Add(newCustomer);
            await context.SaveChangesAsync();
            return (newCustomer.Id, newCustomer);
        }

        public async Task<List<CustomerListItem>> GetCustomersAsync(string? searchTerm = null)
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var minValidDate = new DateTime(1901, 1, 1);

            var rows = await context.Customers
                .AsNoTracking()
                .OrderBy(cu => cu.CustomerName)
                .ThenBy(cu => cu.SubscriberNumber)
                .Select(cu => new CustomerListItem
                {
                    Id = cu.Id,
                    CustomerName = cu.CustomerName,
                    SubscriberNumber = cu.SubscriberNumber,
                    NormalizedSubscriberNumber = cu.NormalizedSubscriberNumber,
                    Phone = cu.Phone,
                    Address = cu.Address,
                    Notes = cu.Notes,
                    TotalCasesCount = cu.Cases.Count(),
                    OpenCasesCount = cu.Cases.Count(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed),
                    LastCaseDate = cu.Cases
                        .Select(c =>
                            (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate)
                                ? c.ReceivedDate
                                : ((c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate) ? c.CreatedDate : null))
                        .Max(),
                    CreatedDate = cu.CreatedDate
                })
                .ToListAsync();

            var trimmed = searchTerm?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return rows;
            }

            var normQuery = ArabicTextNormalizer.Normalize(trimmed);
            return rows.Where(r =>
                ArabicTextNormalizer.ContainsPreNormalized(r.CustomerName, normQuery) ||
                SubscriberNumberFormatter.MatchesSearch(r.SubscriberNumber, trimmed) ||
                SubscriberNumberFormatter.MatchesSearch(r.NormalizedSubscriberNumber, trimmed) ||
                CaseFilterHelper.MatchesPhone(r.Phone, trimmed) ||
                ArabicTextNormalizer.ContainsPreNormalized(r.Address, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(r.Notes, normQuery))
                .ToList();
        }

        public async Task<Customer?> GetCustomerByIdAsync(int customerId)
        {
            if (customerId <= 0)
            {
                return null;
            }

            await using var lease = await AcquireContextAsync();
            return await lease.Context.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(cu => cu.Id == customerId);
        }

        public async Task<Customer?> GetCustomerBySubscriberNumberAsync(string subscriberNumber)
        {
            var normalized = SubscriberNumberFormatter.NormalizeForLookup(subscriberNumber);
            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            await using var lease = await AcquireContextAsync();
            return await lease.Context.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(cu => cu.NormalizedSubscriberNumber == normalized);
        }

        public async Task<Customer> CreateCustomerAsync(Customer customer, int actorId)
        {
            ArgumentNullException.ThrowIfNull(customer);
            actorId = ResolveAuthenticatedActorId(actorId);

            var trimmedName = customer.CustomerName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("اسم المشترك مطلوب ولا يمكن أن يكون فارغاً.", nameof(customer));
            }

            if (trimmedName.Length > MaxCustomerNameLength)
            {
                throw new ArgumentException($"اسم المشترك يجب ألا يتجاوز {MaxCustomerNameLength} حرف.", nameof(customer));
            }

            var normalizedSub = SubscriberNumberFormatter.NormalizeForLookup(customer.SubscriberNumber);
            if (string.IsNullOrEmpty(normalizedSub))
            {
                throw new ArgumentException("رقم المشترك مطلوب ولا يمكن أن يكون فارغاً.", nameof(customer));
            }

            var displaySub = SubscriberNumberFormatter.IsValidCanonical(normalizedSub)
                ? normalizedSub
                : customer.SubscriberNumber.Trim();

            if (displaySub.Length > MaxSubscriberNumberLength || normalizedSub.Length > MaxSubscriberNumberLength)
            {
                throw new ArgumentException($"رقم المشترك طويل جداً (الحد الأقصى {MaxSubscriberNumberLength} حرفاً).", nameof(customer));
            }

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CustomerOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var exists = await context.Customers
                    .AsNoTracking()
                    .AnyAsync(cu => cu.NormalizedSubscriberNumber == normalizedSub);
                if (exists)
                {
                    throw new InvalidOperationException($"يوجد بالفعل مشترك مسجّل بنفس رقم المشترك ({displaySub}).");
                }

                var actor = await ResolveAuditActorAsync(context, actorId);
                var now = _timeProvider.GetLocalNow().DateTime;

                var entity = new Customer
                {
                    CustomerName = trimmedName,
                    SubscriberNumber = displaySub,
                    NormalizedSubscriberNumber = normalizedSub,
                    Phone = NormalizeOptionalTextWithMaxLength(customer.Phone, MaxCustomerPhoneLength, "رقم الهاتف"),
                    Address = NormalizeOptionalTextWithMaxLength(customer.Address, MaxCustomerAddressLength, "العنوان"),
                    Notes = NormalizeOptionalTextWithMaxLength(customer.Notes, MaxCustomerNotesLength, "الملاحظات"),
                    CreatedDate = now,
                    CreatedById = actor?.Id
                };

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    context.Customers.Add(entity);
                    await context.SaveChangesAsync();

                    // Auto-link any existing unlinked cases matching this normalized subscriber number
                    var candidateUnlinkedCases = await ApplySubscriberNumberSqlFilter(
                            context.Cases.Where(c => c.CustomerId == null),
                            displaySub)
                        .ToListAsync();

                    foreach (var c in candidateUnlinkedCases)
                    {
                        if (string.Equals(
                            SubscriberNumberFormatter.NormalizeForLookup(c.SubscriberNumber),
                            normalizedSub,
                            StringComparison.Ordinal))
                        {
                            c.CustomerId = entity.Id;
                            c.RowVersion += 1;
                        }
                    }

                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "إضافة مشترك",
                            ActionDescription = $"تمت إضافة المشترك '{entity.CustomerName}' برقم ({entity.SubscriberNumber}) بواسطة {actor.Name}",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = now,
                            OldValues = null,
                            NewValues = SerializeCustomerAuditSnapshot(entity)
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return entity;
                }
                catch (DbUpdateException dbEx) when (IsSqliteUniqueConstraintViolation(dbEx))
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        dbEx,
                        nameof(CreateCustomerAsync),
                        _loggingService);
                    throw new InvalidOperationException($"يوجد بالفعل مشترك مسجّل بنفس رقم المشترك ({displaySub}).", dbEx);
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(CreateCustomerAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<Customer> UpdateCustomerAsync(Customer customer, int actorId)
        {
            ArgumentNullException.ThrowIfNull(customer);
            actorId = ResolveAuthenticatedActorId(actorId);

            var trimmedName = customer.CustomerName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("اسم المشترك مطلوب ولا يمكن أن يكون فارغاً.", nameof(customer));
            }

            if (trimmedName.Length > MaxCustomerNameLength)
            {
                throw new ArgumentException($"اسم المشترك يجب ألا يتجاوز {MaxCustomerNameLength} حرف.", nameof(customer));
            }

            var normalizedSub = SubscriberNumberFormatter.NormalizeForLookup(customer.SubscriberNumber);
            if (string.IsNullOrEmpty(normalizedSub))
            {
                throw new ArgumentException("رقم المشترك مطلوب ولا يمكن أن يكون فارغاً.", nameof(customer));
            }

            var displaySub = SubscriberNumberFormatter.IsValidCanonical(normalizedSub)
                ? normalizedSub
                : customer.SubscriberNumber.Trim();

            if (displaySub.Length > MaxSubscriberNumberLength || normalizedSub.Length > MaxSubscriberNumberLength)
            {
                throw new ArgumentException($"رقم المشترك طويل جداً (الحد الأقصى {MaxSubscriberNumberLength} حرفاً).", nameof(customer));
            }

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CustomerOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var existing = await context.Customers.FirstOrDefaultAsync(cu => cu.Id == customer.Id)
                    ?? throw new KeyNotFoundException($"المشترك رقم {customer.Id} غير موجود.");

                var duplicateExists = await context.Customers
                    .AsNoTracking()
                    .AnyAsync(cu => cu.Id != customer.Id && cu.NormalizedSubscriberNumber == normalizedSub);
                if (duplicateExists)
                {
                    throw new InvalidOperationException($"يوجد بالفعل مشترك آخر مسجّل بنفس رقم المشترك ({displaySub}).");
                }

                var actor = await ResolveAuditActorAsync(context, actorId);
                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshotJson = SerializeCustomerAuditSnapshot(existing);

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    existing.CustomerName = trimmedName;
                    existing.SubscriberNumber = displaySub;
                    existing.NormalizedSubscriberNumber = normalizedSub;
                    existing.Phone = NormalizeOptionalTextWithMaxLength(customer.Phone, MaxCustomerPhoneLength, "رقم الهاتف");
                    existing.Address = NormalizeOptionalTextWithMaxLength(customer.Address, MaxCustomerAddressLength, "العنوان");
                    existing.Notes = NormalizeOptionalTextWithMaxLength(customer.Notes, MaxCustomerNotesLength, "الملاحظات");
                    existing.ModifiedDate = now;
                    existing.ModifiedById = actor?.Id;

                    // Auto-link any existing unlinked cases matching the updated normalized subscriber number
                    var candidateUnlinkedCases = await ApplySubscriberNumberSqlFilter(
                            context.Cases.Where(c => c.CustomerId == null),
                            displaySub)
                        .ToListAsync();

                    foreach (var c in candidateUnlinkedCases)
                    {
                        if (string.Equals(
                            SubscriberNumberFormatter.NormalizeForLookup(c.SubscriberNumber),
                            normalizedSub,
                            StringComparison.Ordinal))
                        {
                            c.CustomerId = existing.Id;
                            c.RowVersion += 1;
                        }
                    }

                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "تعديل مشترك",
                            ActionDescription = $"تم تعديل بيانات المشترك '{existing.CustomerName}' ({existing.SubscriberNumber}) بواسطة {actor.Name}",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = now,
                            OldValues = oldSnapshotJson,
                            NewValues = SerializeCustomerAuditSnapshot(existing)
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return existing;
                }
                catch (DbUpdateException dbEx) when (IsSqliteUniqueConstraintViolation(dbEx))
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        dbEx,
                        nameof(UpdateCustomerAsync),
                        _loggingService);
                    throw new InvalidOperationException($"يوجد بالفعل مشترك آخر مسجّل بنفس رقم المشترك ({displaySub}).", dbEx);
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(UpdateCustomerAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task DeleteCustomerAsync(int customerId, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var existing = await context.Customers.FirstOrDefaultAsync(cu => cu.Id == customerId)
                ?? throw new KeyNotFoundException($"المشترك رقم {customerId} غير موجود.");

            var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
            var now = _timeProvider.GetLocalNow().DateTime;
            var oldSnapshotJson = SerializeCustomerAuditSnapshot(existing);

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                // Detach ALL linked cases (including soft-deleted ones) so historical cases remain completely intact
                var linkedCases = await context.Cases
                    .IgnoreQueryFilters()
                    .Where(c => c.CustomerId == customerId)
                    .ToListAsync();

                foreach (var c in linkedCases)
                {
                    c.CustomerId = null;
                    c.RowVersion += 1;
                }

                context.Customers.Remove(existing);

                if (actor != null)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "حذف مشترك",
                        ActionDescription = $"تم حذف ملف المشترك '{existing.CustomerName}' ({existing.SubscriberNumber}) بواسطة {actor.Name} مع الإبقاء على جميع شكاواه",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshotJson,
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
                    nameof(DeleteCustomerAsync),
                    _loggingService);
                throw;
            }
        }

        private static bool IsSqliteUniqueConstraintViolation(DbUpdateException ex)
        {
            return ex.InnerException is Microsoft.Data.Sqlite.SqliteException sqliteEx &&
                   (sqliteEx.SqliteErrorCode == 19 || sqliteEx.SqliteExtendedErrorCode == 2067);
        }

        public async Task<SubscriberProfileSummary?> GetSubscriberProfileByCustomerIdAsync(int customerId)
        {
            if (customerId <= 0)
            {
                return null;
            }

            await using var lease = await AcquireContextAsync();
            var customer = await lease.Context.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(cu => cu.Id == customerId);

            if (customer == null)
            {
                return null;
            }

            return await BuildSubscriberProfileAsync(lease.Context, customer, customer.SubscriberNumber);
        }

        public async Task<SubscriberProfileSummary?> GetSubscriberProfileAsync(string subscriberNumber)
        {
            var normalized = SubscriberNumberFormatter.NormalizeForLookup(subscriberNumber);
            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            await using var lease = await AcquireContextAsync();
            var customer = await lease.Context.Customers
                .AsNoTracking()
                .FirstOrDefaultAsync(cu => cu.NormalizedSubscriberNumber == normalized);

            return await BuildSubscriberProfileAsync(lease.Context, customer, subscriberNumber);
        }

        private sealed record ProfileCaseRow(
            int Id,
            string? CaseNumber,
            string CustomerName,
            string? Title,
            string? SubscriberNumber,
            string? Phone,
            string? Address,
            string CategoryName,
            string Status,
            string Priority,
            DateTime? ReceivedDate,
            DateTime? CreatedDate,
            DateTime? SolvedDate,
            string? ResponsibleName,
            int CorrespondencesCount,
            int AttachmentsCount);

        private async Task<SubscriberProfileSummary?> BuildSubscriberProfileAsync(
            AppDbContext context,
            Customer? customer,
            string rawSubscriberNumber)
        {
            var normalized = customer != null && !string.IsNullOrWhiteSpace(customer.NormalizedSubscriberNumber)
                ? customer.NormalizedSubscriberNumber
                : SubscriberNumberFormatter.NormalizeForLookup(rawSubscriberNumber);

            if (string.IsNullOrEmpty(normalized))
            {
                return null;
            }

            var displaySub = customer != null && !string.IsNullOrWhiteSpace(customer.SubscriberNumber)
                ? SubscriberNumberFormatter.FormatForDisplay(customer.SubscriberNumber)
                : SubscriberNumberFormatter.FormatForDisplay(rawSubscriberNumber);

            bool isCanonical = SubscriberNumberFormatter.IsValidCanonical(normalized);

            // Query non-deleted cases via Global Query Filters (matches linked CustomerId OR normalized SubscriberNumber)
            var matchedCaseIds = new HashSet<int>();
            var candidateCases = new List<ProfileCaseRow>();

            if (customer != null)
            {
                var byCustomerId = await context.Cases
                    .AsNoTracking()
                    .Where(c => c.CustomerId == customer.Id)
                    .Select(c => new ProfileCaseRow(
                        c.Id,
                        c.CaseNumber,
                        c.CustomerName,
                        c.Title,
                        c.SubscriberNumber,
                        c.Phone,
                        c.Address,
                        c.Category != null ? c.Category.CategoryName : "غير مصنف",
                        c.Status,
                        c.Priority,
                        c.ReceivedDate,
                        c.CreatedDate,
                        c.SolvedDate,
                        c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
                        c.Correspondences.Count(),
                        c.Attachments.Count()))
                    .ToListAsync();

                foreach (var row in byCustomerId)
                {
                    if (matchedCaseIds.Add(row.Id))
                    {
                        candidateCases.Add(row);
                    }
                }
            }

            var bySubscriberCandidates = await ApplySubscriberNumberSqlFilter(context.Cases.AsNoTracking(), displaySub)
                .Select(c => new ProfileCaseRow(
                    c.Id,
                    c.CaseNumber,
                    c.CustomerName,
                    c.Title,
                    c.SubscriberNumber,
                    c.Phone,
                    c.Address,
                    c.Category != null ? c.Category.CategoryName : "غير مصنف",
                    c.Status,
                    c.Priority,
                    c.ReceivedDate,
                    c.CreatedDate,
                    c.SolvedDate,
                    c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
                    c.Correspondences.Count(),
                    c.Attachments.Count()))
                .ToListAsync();

            foreach (var row in bySubscriberCandidates)
            {
                if (!string.Equals(
                    SubscriberNumberFormatter.NormalizeForLookup(row.SubscriberNumber),
                    normalized,
                    StringComparison.Ordinal))
                {
                    continue;
                }

                if (matchedCaseIds.Add(row.Id))
                {
                    candidateCases.Add(row);
                }
            }

            if (customer == null && candidateCases.Count == 0)
            {
                return null;
            }

            if (customer == null && !isCanonical)
            {
                var storedLegacyDisplay = candidateCases
                    .OrderByDescending(x => x.Id)
                    .Select(x => x.SubscriberNumber?.Trim())
                    .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
                if (!string.IsNullOrWhiteSpace(storedLegacyDisplay))
                {
                    displaySub = storedLegacyDisplay;
                }
            }

            var today = _timeProvider.GetLocalNow().Date;
            var timeline = new List<SubscriberCaseTimelineItem>(candidateCases.Count);
            var knownNames = new List<string>();
            var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (customer != null && !string.IsNullOrWhiteSpace(customer.CustomerName))
            {
                var trimmedName = customer.CustomerName.Trim();
                if (seenNames.Add(trimmedName))
                {
                    knownNames.Add(trimmedName);
                }
            }

            int openCases = 0;
            int newCases = 0;
            int inProgressCases = 0;
            int solvedCases = 0;
            int closedCases = 0;
            int overdueCases = 0;
            int totalCorrespondences = 0;
            int totalAttachments = 0;
            DateTime? firstDate = null;
            DateTime? lastDate = null;
            string? fallbackPhone = null;
            string? fallbackAddress = null;

            foreach (var c in candidateCases
                .OrderByDescending(x => CaseAgingHelper.GetEffectiveCaseDate(x.ReceivedDate, x.CreatedDate) ?? DateTime.MinValue)
                .ThenByDescending(x => x.Id))
            {
                if (!string.IsNullOrWhiteSpace(c.CustomerName))
                {
                    var nameTrimmed = c.CustomerName.Trim();
                    if (seenNames.Add(nameTrimmed))
                    {
                        knownNames.Add(nameTrimmed);
                    }
                }

                fallbackPhone ??= NormalizeOptionalText(c.Phone);
                fallbackAddress ??= NormalizeOptionalText(c.Address);

                var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(c.ReceivedDate, c.CreatedDate);
                if (effectiveDate.HasValue)
                {
                    if (!firstDate.HasValue || effectiveDate.Value < firstDate.Value)
                        firstDate = effectiveDate.Value;
                    if (!lastDate.HasValue || effectiveDate.Value > lastDate.Value)
                        lastDate = effectiveDate.Value;
                }

                bool isActive = CaseAgingHelper.IsActiveStatus(c.Status);
                var agingBucket = CaseAgingHelper.GetActiveCaseAgingBucket(c.Status, c.ReceivedDate, c.CreatedDate, today);
                bool isOverdueActive = isActive &&
                                       agingBucket != null &&
                                       !string.Equals(agingBucket, CaseAgingHelper.UnderOneYear, StringComparison.Ordinal);

                if (isActive) openCases++;
                if (CaseStatuses.IsNew(c.Status)) newCases++;
                else if (CaseStatuses.IsInProgress(c.Status)) inProgressCases++;
                else if (IsSolvedStatus(c.Status)) solvedCases++;
                else if (IsClosedStatus(c.Status)) closedCases++;
                if (isOverdueActive) overdueCases++;

                totalCorrespondences += c.CorrespondencesCount;
                totalAttachments += c.AttachmentsCount;

                timeline.Add(new SubscriberCaseTimelineItem
                {
                    CaseId = c.Id,
                    CaseNumber = !string.IsNullOrWhiteSpace(c.CaseNumber)
                        ? c.CaseNumber.Trim()
                        : string.Create(CultureInfo.InvariantCulture, $"#{c.Id}"),
                    CustomerName = c.CustomerName ?? string.Empty,
                    Title = c.Title,
                    SubscriberNumber = c.SubscriberNumber,
                    CategoryName = c.CategoryName,
                    Status = c.Status ?? string.Empty,
                    Priority = CasePriorities.Normalize(c.Priority),
                    EffectiveDate = effectiveDate,
                    SolvedDate = CaseAgingHelper.IsValidCaseDate(c.SolvedDate) ? c.SolvedDate : null,
                    AgeDays = CaseAgingHelper.ComputeCaseAgeDays(c.Status, c.ReceivedDate, c.CreatedDate, c.SolvedDate, today),
                    AgingBucket = agingBucket,
                    IsActive = isActive,
                    IsOverdueActive = isOverdueActive,
                    ResponsibleEmployeeName = c.ResponsibleName,
                    CorrespondencesCount = c.CorrespondencesCount,
                    AttachmentsCount = c.AttachmentsCount
                });
            }

            int pendingReplyCorrs = 0;
            int overdueReplyCorrs = 0;
            if (matchedCaseIds.Count > 0)
            {
                var minValidDate = new DateTime(1901, 1, 1);
                foreach (var batch in matchedCaseIds.Chunk(IdQueryBatchSize))
                {
                    var pendingRows = await context.Correspondences
                        .AsNoTracking()
                        .Where(co => batch.Contains(co.CaseId) && co.RequiresReply && co.ResponseDate == null)
                        .Select(co => new { co.ResponseContent, co.ExpectedReplyDate })
                        .ToListAsync();

                    foreach (var pr in pendingRows)
                    {
                        if (!string.IsNullOrWhiteSpace(pr.ResponseContent))
                        {
                            continue;
                        }

                        pendingReplyCorrs++;
                        if (pr.ExpectedReplyDate.HasValue &&
                            pr.ExpectedReplyDate.Value >= minValidDate &&
                            pr.ExpectedReplyDate.Value.Date < today)
                        {
                            overdueReplyCorrs++;
                        }
                    }
                }
            }

            return new SubscriberProfileSummary
            {
                CustomerRecord = customer,
                DisplaySubscriberNumber = displaySub,
                NormalizedSubscriberNumber = normalized,
                IsCanonicalSubscriberNumber = isCanonical,
                PrimaryCustomerName = customer?.CustomerName ?? knownNames.FirstOrDefault() ?? "مشترك غير مسمى",
                KnownCustomerNames = knownNames,
                Phone = customer?.Phone ?? fallbackPhone,
                Address = customer?.Address ?? fallbackAddress,
                Notes = customer?.Notes,
                TotalCases = timeline.Count,
                OpenCases = openCases,
                NewCases = newCases,
                InProgressCases = inProgressCases,
                SolvedCases = solvedCases,
                ClosedCases = closedCases,
                OverdueCases = overdueCases,
                TotalCorrespondences = totalCorrespondences,
                PendingReplyCorrespondences = pendingReplyCorrs,
                OverdueReplyCorrespondences = overdueReplyCorrs,
                TotalAttachments = totalAttachments,
                FirstCaseDate = firstDate,
                LastCaseDate = lastDate,
                Cases = timeline
            };
        }
    }
}
