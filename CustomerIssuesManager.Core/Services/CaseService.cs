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
    public class CaseService : ICaseService
    {
        public const int MaxCaseTitleLength = 200;
        public const int MaxMeterNumberLength = 64;
        public const int MaxManualReferenceNumberLength = 100;
        private const int MaxCustomerNameLength = 200;
        private const int MaxSubscriberNumberLength = 64;
        private const int MaxCustomerPhoneLength = 50;
        private const int MaxCustomerAddressLength = 500;
        private const int MaxCustomerNotesLength = 1000;
        private const int IdQueryBatchSize = CaseSequenceHelper.IdQueryBatchSize;
        public const string DefaultCategoryColorCode = "#1D4ED8";
        public const string LastActiveCategoryGuardMessage =
            "لا يمكن تعطيل أو حذف آخر تصنيف نشط في النظام. يجب أن يظل تصنيف واحد نشط على الأقل.";

        private readonly IDbContextFactory<AppDbContext>? _contextFactory;
        private readonly AppDbContext? _sharedContext;
        private IFileManagerService? _fileManagerService;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly ILoggingService? _loggingService;
        private readonly TimeProvider _timeProvider;

        private ICorrespondenceService? _correspondenceService;
        private ICaseExportService? _caseExportService;
        private ICaseStatisticsService? _caseStatisticsService;
        private IRecycleBinService? _recycleBinService;

        [ActivatorUtilitiesConstructor]
        public CaseService(
            IDbContextFactory<AppDbContext> contextFactory,
            IFileManagerService? fileManagerService = null,
            ICurrentUserSession? currentUserSession = null,
            ICorrespondenceService? correspondenceService = null,
            ICaseExportService? caseExportService = null,
            ICaseStatisticsService? caseStatisticsService = null,
            IRecycleBinService? recycleBinService = null,
            ILoggingService? loggingService = null,
            TimeProvider? timeProvider = null)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _fileManagerService = fileManagerService;
            _currentUserSession = currentUserSession;
            _correspondenceService = correspondenceService;
            _caseExportService = caseExportService;
            _caseStatisticsService = caseStatisticsService;
            _recycleBinService = recycleBinService;
            _loggingService = loggingService;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public CaseService(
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

        private IFileManagerService GetFileManagerService() =>
            _fileManagerService ??= new FileManagerService(timeProvider: _timeProvider);

        private ICorrespondenceService GetCorrespondenceService() =>
            _correspondenceService ??= _contextFactory != null
                ? new CorrespondenceService(_contextFactory, _currentUserSession, _loggingService, _timeProvider)
                : new CorrespondenceService(_sharedContext!, _currentUserSession, _loggingService, _timeProvider);

        private ICaseExportService GetCaseExportService() =>
            _caseExportService ??= _contextFactory != null
                ? new CaseExportService(_contextFactory, _currentUserSession, _timeProvider)
                : new CaseExportService(_sharedContext!, _currentUserSession, _timeProvider);

        private ICaseStatisticsService GetCaseStatisticsService() =>
            _caseStatisticsService ??= _contextFactory != null
                ? new CaseStatisticsService(_contextFactory, _timeProvider)
                : new CaseStatisticsService(_sharedContext!, _timeProvider);

        private IRecycleBinService GetRecycleBinService() =>
            _recycleBinService ??= _contextFactory != null
                ? new RecycleBinService(_contextFactory, GetFileManagerService(), _currentUserSession, _loggingService, _timeProvider)
                : new RecycleBinService(_sharedContext!, GetFileManagerService(), _currentUserSession, _loggingService, _timeProvider);

        private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default) =>
            DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);

        private static bool IsSolvedStatus(string? status) => CaseStatuses.IsSolved(status);
        private static bool IsClosedStatus(string? status) => CaseStatuses.IsClosed(status);
        private static bool IsValidDate(DateTime? value) => CaseAuditSerializer.IsValidDate(value);

        private static JsonSerializerOptions ReadableAuditJsonOptions => CaseAuditSerializer.ReadableAuditJsonOptions;

        private static string SerializeCaseAuditSnapshot(Case caseEntity) =>
            CaseAuditSerializer.SerializeCaseAuditSnapshot(caseEntity);

        private int ResolveAuthenticatedActorId(int requestedActorId) =>
            CaseAuditSerializer.ResolveAuthenticatedActorId(_currentUserSession, requestedActorId);

        private int? ResolveAuthenticatedOptionalActorId(int? requestedActorId) =>
            CaseAuditSerializer.ResolveAuthenticatedOptionalActorId(_currentUserSession, requestedActorId);

        private Task<Employee?> ResolveAuditActorAsync(AppDbContext context, int? preferredActorId) =>
            CaseAuditSerializer.ResolveAuditActorAsync(context, _currentUserSession, preferredActorId);

        private static string? NormalizeOptionalText(string? value) =>
            CaseAuditSerializer.NormalizeOptionalText(value);

        private static string? NormalizeOptionalTextWithMaxLength(string? value, int maxLength, string fieldLabel) =>
            CaseAuditSerializer.NormalizeOptionalTextWithMaxLength(value, maxLength, fieldLabel);

        private static DateTime? NormalizeOptionalDate(DateTime? value) =>
            CaseAuditSerializer.NormalizeOptionalDate(value);

        internal static string FormatExportDate(DateTime? date) =>
            CaseExportService.FormatExportDate(date);

        internal static bool StartsWithFormulaTrigger(string? value) =>
            CaseExportService.StartsWithFormulaTrigger(value);

        internal static string SanitizeXmlString(string? value) =>
            CaseExportService.SanitizeXmlString(value);

        public async Task<IEnumerable<Case>> GetAllCasesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await FetchCasesWithLookupDictionariesAsync(
                lease.Context,
                lease.Context.Cases.AsNoTracking().OrderByDescending(c => c.CreatedDate));
        }

        public async Task<IEnumerable<Case>> GetActiveCasesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await FetchCasesWithLookupDictionariesAsync(
                lease.Context,
                lease.Context.Cases
                    .AsNoTracking()
                    .Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed)
                    .OrderByDescending(c => c.CreatedDate));
        }

        public async Task<List<CaseListItem>> GetCaseListItemsAsync(
            bool includeSummaryDetails = false,
            CancellationToken cancellationToken = default)
        {
            await using var lease = await AcquireContextAsync(cancellationToken);
            return await ProjectCaseListItemsAsync(
                lease.Context,
                lease.Context.Cases.AsNoTracking().OrderByDescending(c => c.CreatedDate),
                includeSummaryDetails,
                cancellationToken);
        }

        public async Task<List<CaseListItem>> GetActiveCaseListItemsAsync(
            bool includeSummaryDetails = true,
            CancellationToken cancellationToken = default)
        {
            await using var lease = await AcquireContextAsync(cancellationToken);
            return await ProjectCaseListItemsAsync(
                lease.Context,
                lease.Context.Cases
                    .AsNoTracking()
                    .Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed)
                    .OrderByDescending(c => c.CreatedDate),
                includeSummaryDetails,
                cancellationToken);
        }

        public async Task<List<Case>> GetCasesByIdsForExportAsync(
            IReadOnlyCollection<int> caseIds,
            CancellationToken cancellationToken = default)
        {
            if (caseIds == null || caseIds.Count == 0)
            {
                return new List<Case>();
            }

            await using var lease = await AcquireContextAsync(cancellationToken);
            var fetched = await FetchCasesByIdsAsync(lease.Context, caseIds, cancellationToken);
            var byId = fetched.ToDictionary(c => c.Id);
            var ordered = new List<Case>(caseIds.Count);
            foreach (var id in caseIds)
            {
                if (byId.TryGetValue(id, out var found))
                {
                    ordered.Add(found);
                }
            }

            return ordered;
        }

        private static async Task<(Dictionary<int, IssueCategory> Categories, Dictionary<int, Employee> Employees)> LoadCaseLookupDictionariesAsync(
            AppDbContext context,
            CancellationToken cancellationToken = default)
        {
            var categories = await context.IssueCategories
                .AsNoTracking()
                .ToDictionaryAsync(c => c.Id, cancellationToken);

            var employees = await context.Employees
                .AsNoTracking()
                .ToDictionaryAsync(e => e.Id, cancellationToken);

            return (categories, employees);
        }

        private static async Task<List<Case>> FetchCasesWithLookupDictionariesAsync(
            AppDbContext context,
            IQueryable<Case> query,
            CancellationToken cancellationToken = default)
        {
            var (categories, employees) = await LoadCaseLookupDictionariesAsync(context, cancellationToken);
            var cases = await query.AsNoTracking().ToListAsync(cancellationToken);
            AttachLookupReferences(cases, categories, employees);
            return cases;
        }

        private static void AttachLookupReferences(
            List<Case> cases,
            Dictionary<int, IssueCategory> categories,
            Dictionary<int, Employee> employees)
        {
            foreach (var c in cases)
            {
                if (categories.TryGetValue(c.CategoryId, out var cat))
                {
                    c.Category = cat;
                }

                if (employees.TryGetValue(c.CreatedById, out var creator))
                {
                    c.CreatedBy = creator;
                }

                if (c.ModifiedById.HasValue && employees.TryGetValue(c.ModifiedById.Value, out var modifier))
                {
                    c.ModifiedBy = modifier;
                }

                if (c.SolvedById.HasValue && employees.TryGetValue(c.SolvedById.Value, out var solver))
                {
                    c.SolvedBy = solver;
                }

                if (c.ResponsibleEmployeeId.HasValue && employees.TryGetValue(c.ResponsibleEmployeeId.Value, out var responsible))
                {
                    c.ResponsibleEmployee = responsible;
                }
            }
        }

        private static async Task<List<CaseListItem>> ProjectCaseListItemsAsync(
            AppDbContext context,
            IQueryable<Case> query,
            bool includeSummaryDetails,
            CancellationToken cancellationToken)
        {
            var categories = await context.IssueCategories
                .AsNoTracking()
                .Select(c => new { c.Id, c.CategoryName, c.ColorCode, c.SlaTargetDays })
                .ToDictionaryAsync(c => c.Id, cancellationToken);

            var employees = await context.Employees
                .AsNoTracking()
                .Select(e => new { e.Id, e.Name })
                .ToDictionaryAsync(e => e.Id, e => e.Name, cancellationToken);

            List<CaseListItem> items;
            if (includeSummaryDetails)
            {
                var rawRows = await query
                    .Select(c => new
                    {
                        c.Id,
                        c.CaseNumber,
                        c.CustomerName,
                        c.Title,
                        c.SubscriberNumber,
                        c.CustomerId,
                        c.Phone,
                        c.MeterNumber,
                        c.CategoryId,
                        c.Status,
                        c.Priority,
                        c.ReceivedDate,
                        c.CreatedDate,
                        c.ModifiedDate,
                        c.ResponsibleEmployeeId,
                        c.CreatedById,
                        c.Address,
                        c.ProblemDescription,
                        c.NormalizedSearchText,
                        c.NormalizedSubscriberDigits
                    })
                    .ToListAsync(cancellationToken);

                items = new List<CaseListItem>(rawRows.Count);
                foreach (var r in rawRows)
                {
                    categories.TryGetValue(r.CategoryId, out var cat);
                    string? respName = r.ResponsibleEmployeeId.HasValue &&
                                       employees.TryGetValue(r.ResponsibleEmployeeId.Value, out var empName)
                        ? empName
                        : null;
                    employees.TryGetValue(r.CreatedById, out var creatorName);

                    items.Add(new CaseListItem
                    {
                        Id = r.Id,
                        CaseNumber = r.CaseNumber,
                        CustomerName = r.CustomerName,
                        Title = r.Title,
                        SubscriberNumber = r.SubscriberNumber,
                        CustomerId = r.CustomerId,
                        Phone = r.Phone,
                        MeterNumber = r.MeterNumber,
                        CategoryId = r.CategoryId,
                        CategoryName = cat?.CategoryName ?? string.Empty,
                        CategoryColorCode = cat?.ColorCode,
                        CategorySlaTargetDays = cat?.SlaTargetDays,
                        Status = r.Status,
                        Priority = CasePriorities.Normalize(r.Priority),
                        ReceivedDate = r.ReceivedDate,
                        CreatedDate = r.CreatedDate,
                        ModifiedDate = r.ModifiedDate,
                        ResponsibleEmployeeId = r.ResponsibleEmployeeId,
                        ResponsibleEmployeeName = respName,
                        CreatedByName = creatorName,
                        Address = r.Address,
                        ProblemDescription = r.ProblemDescription,
                        NormalizedSearchText = r.NormalizedSearchText,
                        NormalizedSubscriberDigits = r.NormalizedSubscriberDigits
                    });
                }
            }
            else
            {
                items = await query
                    .Select(c => new CaseListItem
                    {
                        Id = c.Id,
                        CaseNumber = c.CaseNumber,
                        CustomerName = c.CustomerName,
                        Title = c.Title,
                        SubscriberNumber = c.SubscriberNumber,
                        CustomerId = c.CustomerId,
                        Phone = c.Phone,
                        MeterNumber = c.MeterNumber,
                        CategoryId = c.CategoryId,
                        Status = c.Status,
                        Priority = c.Priority,
                        ReceivedDate = c.ReceivedDate,
                        CreatedDate = c.CreatedDate,
                        ModifiedDate = c.ModifiedDate,
                        ResponsibleEmployeeId = c.ResponsibleEmployeeId,
                        NormalizedSearchText = c.NormalizedSearchText,
                        NormalizedSubscriberDigits = c.NormalizedSubscriberDigits
                    })
                    .ToListAsync(cancellationToken);
            }

            List<int>? unbackfilledIds = null;
            foreach (var item in items)
            {
                if (!includeSummaryDetails)
                {
                    item.Priority = CasePriorities.Normalize(item.Priority);
                    if (categories.TryGetValue(item.CategoryId, out var cat))
                    {
                        item.CategoryName = cat.CategoryName;
                        item.CategoryColorCode = cat.ColorCode;
                        item.CategorySlaTargetDays = cat.SlaTargetDays;
                    }

                    if (item.ResponsibleEmployeeId.HasValue &&
                        employees.TryGetValue(item.ResponsibleEmployeeId.Value, out var empName))
                    {
                        item.ResponsibleEmployeeName = empName;
                    }
                }

                if (item.NormalizedSearchText == null)
                {
                    unbackfilledIds ??= new List<int>();
                    unbackfilledIds.Add(item.Id);
                }
            }

            // Guarantee 100% full-text search parity even if a legacy/unbackfilled row has NULL NormalizedSearchText
            if (unbackfilledIds != null && unbackfilledIds.Count > 0)
            {
                var itemById = items.ToDictionary(i => i.Id);
                foreach (var batch in unbackfilledIds.Chunk(IdQueryBatchSize))
                {
                    var fallbackRows = await context.Cases
                        .AsNoTracking()
                        .Where(c => batch.Contains(c.Id))
                        .Select(c => new
                        {
                            c.Id,
                            c.CaseNumber,
                            c.CustomerName,
                            c.Title,
                            c.SubscriberNumber,
                            c.Phone,
                            c.Address,
                            c.ProblemDescription,
                            c.ActionsTaken,
                            c.MeterNumber
                        })
                        .ToListAsync(cancellationToken);

                    foreach (var row in fallbackRows)
                    {
                        if (itemById.TryGetValue(row.Id, out var target))
                        {
                            target.NormalizedSearchText = SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                                row.CaseNumber,
                                row.CustomerName,
                                row.Title,
                                row.SubscriberNumber,
                                row.Phone,
                                row.Address,
                                row.ProblemDescription,
                                row.ActionsTaken,
                                row.MeterNumber);
                            target.NormalizedSubscriberDigits ??=
                                SearchNormalizationHelper.BuildNormalizedSubscriberDigits(row.SubscriberNumber);
                        }
                    }
                }
            }

            return items;
        }

        public async Task<Case> GetCaseByIdAsync(int caseId)
        {
            await using var lease = await AcquireContextAsync();
            return (await lease.Context.Cases
                .AsNoTracking()
                .AsSplitQuery()
                .Include(c => c.Category)
                .Include(c => c.BusinessActivity)
                .Include(c => c.MeterCode)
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

            if (string.IsNullOrWhiteSpace(newCase.CustomerName))
            {
                throw new ArgumentException("اسم العميل مطلوب ولا يمكن أن يكون فارغاً.", nameof(newCase));
            }

            if (newCase.DebtAmount.HasValue && newCase.DebtAmount.Value < 0)
            {
                throw new ArgumentException("مبلغ المديونية لا يمكن أن يكون قيمة سالبة.", nameof(newCase));
            }

            if (newCase.LastMeterReading.HasValue && newCase.LastMeterReading.Value < 0)
            {
                throw new ArgumentException("آخر قراءة للعداد لا يمكن أن تكون قيمة سالبة.", nameof(newCase));
            }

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

            var normalizedTitle = NormalizeOptionalTextWithMaxLength(newCase.Title, MaxCaseTitleLength, "موضوع الشكوى");
            var normalizedMeterNumber = NormalizeOptionalTextWithMaxLength(newCase.MeterNumber, MaxMeterNumberLength, "رقم العداد");
            if (!SubscriberTypes.IsValid(newCase.SubscriberType))
            {
                throw new ArgumentException("نوع المشترك غير صالح. القيم المعتمدة: غير محدد، منزلي، تجاري.", nameof(newCase));
            }

            int? normalizedBusinessActivityId = SubscriberTypes.IsCommercial(newCase.SubscriberType)
                ? newCase.BusinessActivityId
                : null;
            if (SubscriberTypes.IsCommercial(newCase.SubscriberType) &&
                (!normalizedBusinessActivityId.HasValue || normalizedBusinessActivityId.Value <= 0))
            {
                throw new ArgumentException("النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري».", nameof(newCase));
            }

            int? normalizedMeterCodeId = newCase.MeterCodeId;
            if (normalizedMeterCodeId.HasValue && normalizedMeterCodeId.Value <= 0)
            {
                throw new ArgumentException("كود العداد المحدد غير صالح.", nameof(newCase));
            }

            var normalizedPriority = CasePriorities.Normalize(newCase.Priority);
            var suppliedSolvedDate = newCase.SolvedDate;
            var suppliedSolvedById = newCase.SolvedById;

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CaseNumberSequenceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                for (int attempt = 1; attempt <= CaseSequenceHelper.MaxCaseNumberRetries; attempt++)
                {
                    await using var lease = await AcquireContextAsync();
                    var context = lease.Context;

                    var creator = await context.Employees.FindAsync(creatorId);
                    if (creator == null)
                        throw new ArgumentException($"لم يتم العثور على الموظف رقم {creatorId}.", nameof(creatorId));

                    var category = await context.IssueCategories.FindAsync(newCase.CategoryId);
                    if (category == null)
                        throw new ArgumentException($"لم يتم العثور على التصنيف رقم {newCase.CategoryId}.", nameof(newCase));
                    if (!category.IsActive)
                        throw new InvalidOperationException("تصنيف الشكوى المحدد غير نشط حالياً. يرجى اختيار تصنيف نشط.");

                    BusinessActivity? businessActivity = null;
                    if (normalizedBusinessActivityId.HasValue)
                    {
                        businessActivity = await context.BusinessActivities.FindAsync(normalizedBusinessActivityId.Value);
                        if (businessActivity == null)
                            throw new ArgumentException("النشاط التجاري المحدد غير موجود.", nameof(newCase));
                        if (!businessActivity.IsActive)
                            throw new InvalidOperationException("النشاط التجاري المحدد غير نشط حالياً. يرجى اختيار نشاط تجاري نشط.");
                    }

                    MeterCode? meterCode = null;
                    if (normalizedMeterCodeId.HasValue)
                    {
                        meterCode = await context.MeterCodes.FindAsync(normalizedMeterCodeId.Value);
                        if (meterCode == null)
                            throw new ArgumentException("كود العداد المحدد غير موجود.", nameof(newCase));
                        if (!meterCode.IsActive)
                            throw new InvalidOperationException("كود العداد المحدد غير نشط حالياً. يرجى اختيار كود عداد نشط.");
                    }

                    Employee? responsibleEmployee = null;
                    if (newCase.ResponsibleEmployeeId.HasValue)
                    {
                        responsibleEmployee = await context.Employees.FindAsync(newCase.ResponsibleEmployeeId.Value);
                        if (responsibleEmployee == null)
                            throw new ArgumentException($"لم يتم العثور على الموظف رقم {newCase.ResponsibleEmployeeId.Value}.", nameof(newCase));
                        if (!responsibleEmployee.IsActive)
                            throw new InvalidOperationException("الموظف المسؤول المحدد غير نشط حالياً. يرجى اختيار موظف نشط.");
                    }

                    var startedTransaction = context.Database.CurrentTransaction == null;
                    await using var transaction = startedTransaction
                        ? await context.Database.BeginTransactionAsync()
                        : null;

                    AuditLog? auditLog = null;
                    SequenceCounter? allocatedCounter = null;
                    Customer? createdCustomer = null;
                    try
                    {
                        var now = _timeProvider.GetLocalNow().DateTime;
                        if (!newCase.CreatedDate.HasValue)
                        {
                            newCase.CreatedDate = now;
                        }

                        var (resolvedCustomerId, newlyAddedCustomer) = await ResolveOrCreateCustomerForCaseAsync(
                            context,
                            newCase.SubscriberNumber,
                            newCase.CustomerName,
                            newCase.Phone,
                            newCase.Address,
                            creatorId,
                            now);
                        createdCustomer = newlyAddedCustomer;
                        newCase.CustomerId = resolvedCustomerId;
                        newCase.Customer = null;

                        var (caseYear, caseMonth) = CaseNumberHelper.ResolveYearMonth(newCase.CreatedDate, now);
                        var (allocatedCaseNumber, counter) = await CaseSequenceHelper.AllocateNextCaseNumberAsync(context, caseYear, caseMonth, now);
                        allocatedCounter = counter;
                        newCase.CaseNumber = allocatedCaseNumber;
                        newCase.RowVersion = 1;
                        newCase.IsDeleted = false;
                        newCase.DeletedAt = null;
                        newCase.DeletedById = null;
                        newCase.DeletedBy = null;
                        newCase.Title = normalizedTitle;
                        newCase.BusinessActivityId = normalizedBusinessActivityId;
                        newCase.BusinessActivity = businessActivity;
                        newCase.MeterNumber = normalizedMeterNumber;
                        newCase.MeterCodeId = normalizedMeterCodeId;
                        newCase.MeterCode = meterCode;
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
                            ActionDescription = $"تم إنشاء شكوى جديدة رقم {newCase.CaseNumber} للعميل: {newCase.CustomerName}",
                            PerformedById = creatorId,
                            PerformedBy = creator,
                            PerformedByName = creator.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                    catch (Exception ex) when (attempt < CaseSequenceHelper.MaxCaseNumberRetries &&
                                               CaseSequenceHelper.IsTransientSqliteConcurrencyException(ex))
                    {
                        await TransactionRollbackHelper.RollbackSafelyAsync(
                            transaction,
                            ex,
                            nameof(CreateCaseAsync),
                            _loggingService);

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
                            if (createdCustomer != null)
                            {
                                context.Entry(createdCustomer).State = EntityState.Detached;
                            }
                        }

                        newCase.Id = 0;
                        newCase.CaseNumber = null;
                        await Task.Delay(attempt * CaseSequenceHelper.TransientRetryDelayStepMs);
                    }
                    catch (Exception ex)
                    {
                        await TransactionRollbackHelper.RollbackSafelyAsync(
                            transaction,
                            ex,
                            nameof(CreateCaseAsync),
                            _loggingService);
                        throw;
                    }
                }

                throw new InvalidOperationException("تعذر حفظ الشكوى وتوليد رقم شكوى فريد بعد عدة محاولات.");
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

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            Case originalCase;
            Case existing;
            Employee modifier;
            string? normalizedTitle;
            string normalizedNewPriority;
            DateTime now;
            DateTime? resolvedSolvedDate;
            int? resolvedSolvedById;
            Employee? resolvedSolvedBy = null;
            BusinessActivity? newBusinessActivity = null;
            MeterCode? newMeterCode = null;
            Employee? newResponsibleEmployee = null;
            int expectedRowVersion = caseToUpdate.RowVersion;

            try
            {
                originalCase = await context.Cases
                    .AsNoTracking()
                    .Include(c => c.ResponsibleEmployee)
                    .FirstOrDefaultAsync(c => c.Id == caseToUpdate.Id)
                    ?? throw new ArgumentException($"لم يتم العثور على الشكوى رقم {caseToUpdate.Id}.", nameof(caseToUpdate));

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

                modifier = await context.Employees.FindAsync(modifierId)
                    ?? throw new ArgumentException($"لم يتم العثور على الموظف رقم {modifierId}.", nameof(modifierId));

                if (string.IsNullOrWhiteSpace(caseToUpdate.CustomerName))
                {
                    throw new ArgumentException("اسم العميل مطلوب ولا يمكن أن يكون فارغاً.", nameof(caseToUpdate));
                }

                if (caseToUpdate.DebtAmount.HasValue &&
                    caseToUpdate.DebtAmount.Value < 0 &&
                    caseToUpdate.DebtAmount != originalCase.DebtAmount)
                {
                    throw new ArgumentException("مبلغ المديونية لا يمكن أن يكون قيمة سالبة.", nameof(caseToUpdate));
                }

                if (caseToUpdate.LastMeterReading.HasValue &&
                    caseToUpdate.LastMeterReading.Value < 0 &&
                    caseToUpdate.LastMeterReading != originalCase.LastMeterReading)
                {
                    throw new ArgumentException("آخر قراءة للعداد لا يمكن أن تكون قيمة سالبة.", nameof(caseToUpdate));
                }

                var category = await context.IssueCategories.FindAsync(caseToUpdate.CategoryId)
                    ?? throw new ArgumentException($"لم يتم العثور على التصنيف رقم {caseToUpdate.CategoryId}.", nameof(caseToUpdate));
                if (caseToUpdate.CategoryId != originalCase.CategoryId && !category.IsActive)
                {
                    throw new InvalidOperationException("تصنيف الشكوى المحدد غير نشط حالياً. يرجى اختيار تصنيف نشط.");
                }

                if (!SubscriberTypes.IsValid(caseToUpdate.SubscriberType))
                {
                    throw new ArgumentException("نوع المشترك غير صالح. القيم المعتمدة: غير محدد، منزلي، تجاري.", nameof(caseToUpdate));
                }

                var normalizedMeterNumber = NormalizeOptionalTextWithMaxLength(caseToUpdate.MeterNumber, MaxMeterNumberLength, "رقم العداد");

                int? normalizedBusinessActivityId = SubscriberTypes.IsCommercial(caseToUpdate.SubscriberType)
                    ? caseToUpdate.BusinessActivityId
                    : null;
                if (SubscriberTypes.IsCommercial(caseToUpdate.SubscriberType) &&
                    (!normalizedBusinessActivityId.HasValue || normalizedBusinessActivityId.Value <= 0))
                {
                    throw new ArgumentException("النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري».", nameof(caseToUpdate));
                }

                if (normalizedBusinessActivityId.HasValue)
                {
                    newBusinessActivity = await context.BusinessActivities.FindAsync(normalizedBusinessActivityId.Value);
                    if (newBusinessActivity == null)
                        throw new ArgumentException("النشاط التجاري المحدد غير موجود.", nameof(caseToUpdate));

                    bool isChangedBusinessActivity = normalizedBusinessActivityId != originalCase.BusinessActivityId;
                    if (isChangedBusinessActivity && !newBusinessActivity.IsActive)
                    {
                        throw new InvalidOperationException("النشاط التجاري المحدد غير نشط حالياً. يرجى اختيار نشاط تجاري نشط.");
                    }
                }

                int? normalizedMeterCodeId = caseToUpdate.MeterCodeId;
                if (normalizedMeterCodeId.HasValue && normalizedMeterCodeId.Value <= 0)
                {
                    throw new ArgumentException("كود العداد المحدد غير صالح.", nameof(caseToUpdate));
                }

                if (normalizedMeterCodeId.HasValue)
                {
                    newMeterCode = await context.MeterCodes.FindAsync(normalizedMeterCodeId.Value);
                    if (newMeterCode == null)
                        throw new ArgumentException("كود العداد المحدد غير موجود.", nameof(caseToUpdate));

                    bool isChangedMeterCode = normalizedMeterCodeId != originalCase.MeterCodeId;
                    if (isChangedMeterCode && !newMeterCode.IsActive)
                    {
                        throw new InvalidOperationException("كود العداد المحدد غير نشط حالياً. يرجى اختيار كود عداد نشط.");
                    }
                }

                if (caseToUpdate.ResponsibleEmployeeId.HasValue)
                {
                    newResponsibleEmployee = await context.Employees.FindAsync(caseToUpdate.ResponsibleEmployeeId.Value);
                    if (newResponsibleEmployee == null)
                        throw new ArgumentException($"لم يتم العثور على الموظف رقم {caseToUpdate.ResponsibleEmployeeId.Value}.", nameof(caseToUpdate));

                    bool isChangedResponsible = caseToUpdate.ResponsibleEmployeeId != originalCase.ResponsibleEmployeeId;
                    if (isChangedResponsible && !newResponsibleEmployee.IsActive)
                    {
                        throw new InvalidOperationException("الموظف المسؤول المحدد غير نشط حالياً. يرجى اختيار موظف نشط.");
                    }
                }

                existing = await context.Cases.FirstAsync(c => c.Id == caseToUpdate.Id);

                if (expectedRowVersion != existing.RowVersion)
                {
                    throw new CaseConcurrencyConflictException(
                        caseToUpdate.Id,
                        expectedRowVersion,
                        existing.RowVersion);
                }

                normalizedTitle = NormalizeOptionalTextWithMaxLength(caseToUpdate.Title, MaxCaseTitleLength, "موضوع الشكوى");
                var originalPriority = CasePriorities.Normalize(originalCase.Priority);
                normalizedNewPriority = CasePriorities.Normalize(caseToUpdate.Priority);
                now = _timeProvider.GetLocalNow().DateTime;
                var wasSolved = IsSolvedStatus(originalCase.Status);
                var isNowSolved = IsSolvedStatus(caseToUpdate.Status);
                var isNowClosed = IsClosedStatus(caseToUpdate.Status);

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

                // Resolve or create Customer inside the transaction BEFORE mutating tracked Case fields
                // so SaveChangesAsync inside ResolveOrCreateCustomerForCaseAsync never flushes partial Case edits.
                var (resolvedUpdatedCustomerId, _) = await ResolveOrCreateCustomerForCaseAsync(
                    context,
                    caseToUpdate.SubscriberNumber,
                    caseToUpdate.CustomerName,
                    caseToUpdate.Phone,
                    caseToUpdate.Address,
                    modifierId,
                    now);

                // Explicitly copy only editable fields onto the loaded entity
                existing.CustomerName = caseToUpdate.CustomerName;
                existing.Title = normalizedTitle;
                existing.SubscriberNumber = caseToUpdate.SubscriberNumber;
                existing.CustomerId = resolvedUpdatedCustomerId;
                existing.Phone = caseToUpdate.Phone;
                existing.Address = caseToUpdate.Address;
                existing.SubscriberType = caseToUpdate.SubscriberType;
                existing.BusinessActivityId = normalizedBusinessActivityId;
                existing.BusinessActivity = newBusinessActivity;
                existing.MeterNumber = normalizedMeterNumber;
                existing.MeterCodeId = normalizedMeterCodeId;
                existing.MeterCode = newMeterCode;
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
                    ActionDescription = $"تم تعديل الشكوى الخاصة بالعميل: {existing.CustomerName}",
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
                        ActionDescription = $"تم تغيير أولوية الشكوى من '{originalPriority}' إلى '{normalizedNewPriority}'",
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

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (DbUpdateConcurrencyException ex)
            {
                if (transaction != null)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(UpdateCaseAsync),
                        _loggingService);
                }

                throw new CaseConcurrencyConflictException(
                    caseToUpdate.Id,
                    expectedRowVersion,
                    actualRowVersion: null,
                    innerException: ex);
            }
            catch (Exception ex)
            {
                if (transaction != null)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(UpdateCaseAsync),
                        _loggingService);
                }

                throw;
            }

            // Sync caller reference ONLY after database commit succeeds
            caseToUpdate.CaseNumber = originalCase.CaseNumber;
            caseToUpdate.CustomerId = existing.CustomerId;
            caseToUpdate.Title = normalizedTitle;
            caseToUpdate.SubscriberType = existing.SubscriberType;
            caseToUpdate.BusinessActivityId = existing.BusinessActivityId;
            caseToUpdate.BusinessActivity = newBusinessActivity;
            caseToUpdate.MeterNumber = existing.MeterNumber;
            caseToUpdate.MeterCodeId = existing.MeterCodeId;
            caseToUpdate.MeterCode = newMeterCode;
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
                    throw new ArgumentException($"لم يتم العثور على الشكوى رقم {caseId}.", nameof(caseId));

                var deleter = await context.Employees.FindAsync(deleterId);
                if (deleter == null)
                    throw new ArgumentException($"لم يتم العثور على الموظف رقم {deleterId}.", nameof(deleterId));

                var oldValues = SerializeCaseAuditSnapshot(caseToDelete);
                var now = _timeProvider.GetLocalNow().DateTime;

                // Soft-delete: keep DB row and managed attachment files intact until Admin permanently deletes from Recycle Bin
                caseToDelete.IsDeleted = true;
                caseToDelete.DeletedAt = now;
                caseToDelete.DeletedById = deleterId;
                caseToDelete.RowVersion += 1;

                var auditLog = new AuditLog
                {
                    CaseId = caseToDelete.Id,
                    ActionType = "نقل إلى سلة المحذوفات",
                    ActionDescription = $"تم نقل الشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseToDelete)} للعميل '{caseToDelete.CustomerName}' إلى سلة المحذوفات",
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
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(DeleteCaseAsync),
                    _loggingService);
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
                    throw new ArgumentException($"الشكوى رقم {attachment.CaseId} غير موجودة أو موجودة حالياً في سلة المحذوفات.", nameof(attachment));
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
                        ActionDescription = $"تمت إضافة المرفق '{attachment.FileName}' ({(isManagedCopy ? "نسخ لمجلد الشكوى" : "ربط بالملف الأصلي")})",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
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
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(AddAttachmentAsync),
                    _loggingService);
                throw;
            }
        }

        public async Task<Attachment> MoveAttachmentToCaseAsync(int attachmentId, int targetCaseId, int modifierId)
        {
            modifierId = ResolveAuthenticatedActorId(modifierId);

            if (attachmentId <= 0)
                throw new ArgumentException("رقم المرفق غير صالح.", nameof(attachmentId));

            if (targetCaseId <= 0)
                throw new ArgumentException("رقم الشكوى المستهدفة غير صالح.", nameof(targetCaseId));

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var attachment = await context.Attachments
                .FirstOrDefaultAsync(a => a.Id == attachmentId);
            if (attachment == null)
                throw new ArgumentException($"المرفق رقم {attachmentId} غير موجود في قاعدة البيانات.", nameof(attachmentId));

            int sourceCaseId = attachment.CaseId;
            if (sourceCaseId == targetCaseId)
                throw new InvalidOperationException("لا يمكن نقل المرفق إلى نفس الشكوى الحالية.");

            var sourceCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == sourceCaseId);

            var targetCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == targetCaseId);
            if (targetCase == null)
                throw new ArgumentException($"الشكوى المستهدفة رقم {targetCaseId} غير موجودة.", nameof(targetCaseId));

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
                    $"تعذر نقل المرفق '{originalFileName}' لأن الملف الأصلي غير موجود حالياً داخل مجلد مرفقات الشكوى.",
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

                var now = _timeProvider.GetLocalNow().DateTime;
                string sourceCustomerName = !string.IsNullOrWhiteSpace(sourceCase?.CustomerName)
                    ? sourceCase.CustomerName
                    : $"شكوى #{sourceCaseId}";
                string targetCustomerName = !string.IsNullOrWhiteSpace(targetCase.CustomerName)
                    ? targetCase.CustomerName
                    : $"شكوى #{targetCaseId}";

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
                    ActionDescription = $"تم نقل المرفق '{originalFileName}' إلى الشكوى رقم {targetCaseId} ({targetCustomerName})",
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
                    ActionDescription = $"تم نقل المرفق '{finalFileName}' من الشكوى رقم {sourceCaseId} ({sourceCustomerName})",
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
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(MoveAttachmentToCaseAsync),
                    _loggingService);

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
                SlaTargetDays = cat.SlaTargetDays,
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
                category.IsActive,
                category.SlaTargetDays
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
            int? actorId = null,
            int? slaTargetDays = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var (slaValid, slaError) = CaseSlaHelper.ValidateSlaTargetDays(slaTargetDays);
            if (!slaValid)
            {
                throw new ArgumentException(slaError, nameof(slaTargetDays));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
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
                        IsActive = true,
                        SlaTargetDays = slaTargetDays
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
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(CreateCategoryAsync),
                        _loggingService);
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
            int? actorId = null,
            int? slaTargetDays = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var (slaValid, slaError) = CaseSlaHelper.ValidateSlaTargetDays(slaTargetDays);
            if (!slaValid)
            {
                throw new ArgumentException(slaError, nameof(slaTargetDays));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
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
                        !string.Equals(existing.ColorCode, normalizedColor, StringComparison.OrdinalIgnoreCase) ||
                        existing.SlaTargetDays != slaTargetDays;

                    existing.CategoryName = trimmedName;
                    existing.Description = normalizedDescription;
                    existing.ColorCode = normalizedColor;
                    existing.IsActive = isActive;
                    existing.SlaTargetDays = slaTargetDays;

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
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(UpdateCategoryAsync),
                        _loggingService);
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
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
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
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(ToggleCategoryActiveAsync),
                        _loggingService);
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
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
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
                                $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {deletedLinkedCount} شكوى موجودة حالياً في سلة المحذوفات. يُنصح بتعطيله (أرشفته) أو تفريغ سلة المحذوفات أولاً.");
                        }

                        var recycleNote = deletedLinkedCount > 0
                            ? $" (منها {deletedLinkedCount} في سلة المحذوفات)"
                            : string.Empty;

                        throw new InvalidOperationException(
                            $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {totalLinkedCount} شكوى حالياً{recycleNote}. يُنصح بتعطيله (أرشفته) بدلاً من الحذف للحفاظ على الشكاوى القديمة.");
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
                        nameof(DeleteCategoryAsync),
                        _loggingService);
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
            var normalized = SubscriberNumberFormatter.StripSlashes(subscriberNumber).Replace("-", "");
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
                        .Replace("/", "").Replace("-", "").Replace(" ", "")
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

        public async Task<List<RelatedCaseItem>> GetRelatedCasesAsync(
            int currentCaseId,
            string? subscriberNumber,
            string? phone,
            CancellationToken cancellationToken = default)
        {
            var normalizedSubLookup = SubscriberNumberFormatter.NormalizeForLookup(subscriberNumber);
            var strippedSubUpper = SubscriberNumberFormatter.StripSlashes(subscriberNumber)
                .Replace("-", "")
                .ToUpperInvariant();
            var normalizedPhone = PhoneNumberNormalizer.Normalize(phone);

            bool hasSub = !string.IsNullOrWhiteSpace(normalizedSubLookup) || !string.IsNullOrWhiteSpace(strippedSubUpper);
            bool hasPhone = !string.IsNullOrWhiteSpace(normalizedPhone);

            if (!hasSub && !hasPhone)
            {
                return new List<RelatedCaseItem>();
            }

            await using var lease = await AcquireContextAsync();
            var baseQuery = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Where(c => !c.IsDeleted && c.Id != currentCaseId);

            IQueryable<Case> filteredQuery;
            if (hasSub && hasPhone)
            {
                filteredQuery = baseQuery.Where(c =>
                    (c.SubscriberNumber != null && (
                        c.SubscriberNumber
                            .Replace("/", "").Replace("-", "").Replace(" ", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == strippedSubUpper ||
                        c.SubscriberNumber.Trim().ToUpper() == normalizedSubLookup))
                    ||
                    (c.Phone != null &&
                        c.Phone
                            .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").Replace(".", "").Replace("/", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == normalizedPhone));
            }
            else if (hasSub)
            {
                filteredQuery = baseQuery.Where(c =>
                    c.SubscriberNumber != null && (
                        c.SubscriberNumber
                            .Replace("/", "").Replace("-", "").Replace(" ", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == strippedSubUpper ||
                        c.SubscriberNumber.Trim().ToUpper() == normalizedSubLookup));
            }
            else
            {
                filteredQuery = baseQuery.Where(c =>
                    c.Phone != null &&
                    c.Phone
                        .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").Replace(".", "").Replace("/", "")
                        .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                        .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                        .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                        .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                        .ToUpper() == normalizedPhone);
            }

            var candidates = await filteredQuery.ToListAsync(cancellationToken);
            var results = new List<RelatedCaseItem>(candidates.Count);

            foreach (var c in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool subMatches = false;
                if (hasSub && !string.IsNullOrWhiteSpace(c.SubscriberNumber))
                {
                    var candidateLookup = SubscriberNumberFormatter.NormalizeForLookup(c.SubscriberNumber);
                    var candidateStripped = SubscriberNumberFormatter.StripSlashes(c.SubscriberNumber)
                        .Replace("-", "")
                        .ToUpperInvariant();

                    subMatches =
                        (!string.IsNullOrEmpty(normalizedSubLookup) &&
                         string.Equals(candidateLookup, normalizedSubLookup, StringComparison.OrdinalIgnoreCase))
                        ||
                        (!string.IsNullOrEmpty(strippedSubUpper) &&
                         string.Equals(candidateStripped, strippedSubUpper, StringComparison.OrdinalIgnoreCase));
                }

                bool phoneMatches = false;
                if (hasPhone && !string.IsNullOrWhiteSpace(c.Phone))
                {
                    var candidatePhone = PhoneNumberNormalizer.Normalize(c.Phone);
                    phoneMatches = !string.IsNullOrEmpty(candidatePhone) &&
                                   string.Equals(candidatePhone, normalizedPhone, StringComparison.OrdinalIgnoreCase);
                }

                if (!subMatches && !phoneMatches)
                {
                    continue;
                }

                var reason = (subMatches, phoneMatches) switch
                {
                    (true, true) => RelatedCaseMatchReason.Both,
                    (true, false) => RelatedCaseMatchReason.SubscriberNumber,
                    _ => RelatedCaseMatchReason.Phone
                };

                results.Add(new RelatedCaseItem
                {
                    CaseId = c.Id,
                    CaseNumber = c.CaseNumber,
                    DisplayNumber = CaseNumberHelper.GetDisplayNumber(c),
                    CustomerName = c.CustomerName,
                    SubscriberNumber = c.SubscriberNumber,
                    Phone = c.Phone,
                    Title = c.Title,
                    CategoryName = c.Category?.CategoryName ?? string.Empty,
                    Status = c.Status,
                    Priority = CasePriorities.Normalize(c.Priority),
                    DisplayDate = c.ReceivedDate ?? c.CreatedDate,
                    MatchReason = reason
                });
            }

            return results
                .OrderByDescending(r => r.DisplayDate ?? DateTime.MinValue)
                .ThenByDescending(r => r.CaseId)
                .ToList();
        }

        private static IQueryable<Case> ApplySubscriberNumberSqlFilter(IQueryable<Case> query, string subscriberNumber)
        {
            var trimmedSubUpper = subscriberNumber.Trim().ToUpper();
            var normalizedSubUpper = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber);
            var hasNormalizedSub = !string.IsNullOrEmpty(normalizedSubUpper);
            return query.Where(c =>
                c.SubscriberNumber != null && (
                    c.SubscriberNumber.ToUpper().Contains(trimmedSubUpper) ||
                    (hasNormalizedSub && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubUpper)) ||
                    (hasNormalizedSub && c.NormalizedSubscriberDigits == null &&
                     c.SubscriberNumber
                         .Replace("/", "").Replace("-", "").Replace(" ", "")
                         .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                         .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                         .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                         .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                         .ToUpper()
                         .Contains(normalizedSubUpper))));
        }

        private static IQueryable<Case> ApplyAgingBucketSqlFilter(
            IQueryable<Case> query,
            string agingBucket,
            DateTime referenceToday)
        {
            var minValidDate = new DateTime(1901, 1, 1);
            var (cutoff1, cutoff3, cutoff5) = CaseAgingHelper.GetBucketCutoffs(referenceToday);
            var cutoff1Exclusive = cutoff1.AddDays(1);
            var cutoff3Exclusive = cutoff3.AddDays(1);
            var cutoff5Exclusive = cutoff5.AddDays(1);

            query = query.Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed);

            return agingBucket switch
            {
                CaseAgingHelper.UnderOneYear => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value >= cutoff1Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value >= cutoff1Exclusive)),

                CaseAgingHelper.OneToThreeYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                     c.ReceivedDate.Value < cutoff1Exclusive && c.ReceivedDate.Value >= cutoff3Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                     c.CreatedDate.Value < cutoff1Exclusive && c.CreatedDate.Value >= cutoff3Exclusive)),

                CaseAgingHelper.ThreeToFiveYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                     c.ReceivedDate.Value < cutoff3Exclusive && c.ReceivedDate.Value >= cutoff5Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                     c.CreatedDate.Value < cutoff3Exclusive && c.CreatedDate.Value >= cutoff5Exclusive)),

                CaseAgingHelper.OverFiveYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value < cutoff5Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value < cutoff5Exclusive)),

                _ => query
            };
        }

        private static async Task<List<Case>> FetchCasesByIdsAsync(
            AppDbContext context,
            IReadOnlyCollection<int> ids,
            CancellationToken cancellationToken = default)
        {
            if (ids.Count == 0)
            {
                return new List<Case>();
            }

            var (categories, employees) = await LoadCaseLookupDictionariesAsync(context, cancellationToken);

            if (ids.Count <= IdQueryBatchSize)
            {
                var list = await context.Cases
                    .AsNoTracking()
                    .Where(c => ids.Contains(c.Id))
                    .ToListAsync(cancellationToken);
                AttachLookupReferences(list, categories, employees);
                return list;
            }

            var results = new List<Case>(ids.Count);
            foreach (var batch in ids.Chunk(IdQueryBatchSize))
            {
                var batchList = await context.Cases
                    .AsNoTracking()
                    .Where(c => batch.Contains(c.Id))
                    .ToListAsync(cancellationToken);
                results.AddRange(batchList);
            }

            AttachLookupReferences(results, categories, employees);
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

            var (categories, employees) = await LoadCaseLookupDictionariesAsync(context);

            var matchedCategoryIds = categories.Values
                .Where(cat => ArabicTextNormalizer.ContainsPreNormalized(cat.CategoryName, normalizedQuery))
                .Select(cat => cat.Id)
                .ToList();

            var matchedResponsibleIds = employees.Values
                .Where(emp => ArabicTextNormalizer.ContainsPreNormalized(emp.Name, normalizedQuery))
                .Select(emp => emp.Id)
                .ToList();

            var distinctStatuses = await context.Cases
                .AsNoTracking()
                .Select(c => c.Status)
                .Distinct()
                .ToListAsync();
            var matchedStatuses = distinctStatuses
                .Where(s => ArabicTextNormalizer.ContainsPreNormalized(s, normalizedQuery))
                .ToList();

            var normalizedPhone = CaseFilterHelper.NormalizePhoneForSearch(searchTerm);
            var normalizedSubDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(searchTerm);
            var normalizedMeterToken = SearchNormalizationHelper.BuildNormalizedMeterToken(searchTerm);
            var caseNumberPatterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(searchTerm);
            string? cnPattern0 = caseNumberPatterns.Count > 0 ? caseNumberPatterns[0] : null;
            string? cnPattern1 = caseNumberPatterns.Count > 1 ? caseNumberPatterns[1] : null;
            string? cnPattern2 = caseNumberPatterns.Count > 2 ? caseNumberPatterns[2] : null;

            bool hasCatMatch = matchedCategoryIds.Count > 0;
            bool hasRespMatch = matchedResponsibleIds.Count > 0;
            bool hasStatusMatch = matchedStatuses.Count > 0;
            bool hasPhone = !string.IsNullOrEmpty(normalizedPhone);
            bool hasSubDigits = !string.IsNullOrEmpty(normalizedSubDigits);
            bool hasMeterToken = !string.IsNullOrEmpty(normalizedMeterToken);

            // Stage 1: Native SQLite pre-filter using NormalizedSearchText + NormalizedSubscriberDigits + lookup IDs
            // (includes NormalizedSearchText == null fallback for any legacy/unbackfilled rows)
            var sqlCandidates = await context.Cases
                .AsNoTracking()
                .Where(c =>
                    c.NormalizedSearchText == null ||
                    c.NormalizedSearchText.Contains(normalizedQuery) ||
                    (hasSubDigits && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubDigits)) ||
                    (hasPhone && c.NormalizedSearchText.Contains(normalizedPhone)) ||
                    (hasMeterToken && c.NormalizedSearchText.Contains(normalizedMeterToken)) ||
                    (cnPattern0 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern0)) ||
                    (cnPattern1 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern1)) ||
                    (cnPattern2 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern2)) ||
                    (hasCatMatch && matchedCategoryIds.Contains(c.CategoryId)) ||
                    (hasStatusMatch && matchedStatuses.Contains(c.Status)) ||
                    (hasRespMatch && c.ResponsibleEmployeeId.HasValue && matchedResponsibleIds.Contains(c.ResponsibleEmployeeId.Value)))
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();

            AttachLookupReferences(sqlCandidates, categories, employees);

            // Stage 2: Exact C# parity verification (fast-path when NormalizedSearchText already proved the match)
            var exactMatches = new List<Case>(sqlCandidates.Count);
            foreach (var c in sqlCandidates)
            {
                if ((!string.IsNullOrEmpty(c.NormalizedSearchText) &&
                     c.NormalizedSearchText.Contains(normalizedQuery, StringComparison.Ordinal)) ||
                    CaseNumberHelper.MatchesSearch(c.CaseNumber, searchTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Title, normalizedQuery) ||
                    SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, searchTerm) ||
                    CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normalizedPhone) ||
                    SearchNormalizationHelper.MatchesMeterNumberPreNormalized(c.MeterNumber, normalizedQuery, normalizedMeterToken) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Address, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Category?.CategoryName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Status, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleEmployee?.Name, normalizedQuery))
                {
                    exactMatches.Add(c);
                }
            }

            return exactMatches;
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
                return await FetchCasesWithLookupDictionariesAsync(
                    context,
                    query.OrderByDescending(c => c.CreatedDate));
            }

            // Stage 2: Push normalized Arabic & SQL EXISTS semi-join filters into SQLite
            if (!string.IsNullOrEmpty(trimmedCaseNumber))
            {
                var patterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(trimmedCaseNumber);
                string? p0 = patterns.Count > 0 ? patterns[0] : null;
                string? p1 = patterns.Count > 1 ? patterns[1] : null;
                string? p2 = patterns.Count > 2 ? patterns[2] : null;
                query = query.Where(c =>
                    c.CaseNumber != null &&
                    ((p0 != null && c.CaseNumber.Contains(p0)) ||
                     (p1 != null && c.CaseNumber.Contains(p1)) ||
                     (p2 != null && c.CaseNumber.Contains(p2))));
            }

            if (!string.IsNullOrEmpty(normCustomer))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normCustomer));
            if (!string.IsNullOrEmpty(normTitle))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normTitle));
            if (!string.IsNullOrEmpty(normAddress))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normAddress));
            if (!string.IsNullOrEmpty(normCorrespondence))
            {
                query = query.Where(c => context.Correspondences.Any(co =>
                    co.CaseId == c.Id &&
                    (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normCorrespondence))));
            }
            if (!string.IsNullOrEmpty(normAttachment))
            {
                query = query.Where(c => context.Attachments.Any(a =>
                    a.CaseId == c.Id &&
                    (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normAttachment))));
            }

            var sqlMatchedCases = await FetchCasesWithLookupDictionariesAsync(
                context,
                query.OrderByDescending(c => c.CreatedDate));

            // Stage 3: Exact field-level verification on the compact SQL result set (guarantees 100% parity)
            var filteredCases = new List<Case>(sqlMatchedCases.Count);
            foreach (var c in sqlMatchedCases)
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

                filteredCases.Add(c);
            }

            // If any correspondence/attachment rows had NULL NormalizedSearchText, verify exact match for those IDs
            if (filteredCases.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var ids = filteredCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledCorr = await context.Correspondences
                    .AsNoTracking()
                    .AnyAsync(co => ids.Contains(co.CaseId) && co.NormalizedSearchText == null);
                if (hasUnbackfilledCorr)
                {
                    var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, ids, normCorrespondence);
                    filteredCases = filteredCases.Where(c => corrMatched.Contains(c.Id)).ToList();
                }
            }

            if (filteredCases.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var ids = filteredCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledAtt = await context.Attachments
                    .AsNoTracking()
                    .AnyAsync(a => ids.Contains(a.CaseId) && a.NormalizedSearchText == null);
                if (hasUnbackfilledAtt)
                {
                    var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, ids, normAttachment);
                    filteredCases = filteredCases.Where(c => attMatched.Contains(c.Id)).ToList();
                }
            }

            return filteredCases;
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
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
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
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(DeleteAttachmentAsync),
                    _loggingService);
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

            if (CaseAgingHelper.IsSpecificAgingFilter(criteria.AgingBucket))
            {
                query = ApplyAgingBucketSqlFilter(query, criteria.AgingBucket!.Trim(), _timeProvider.GetLocalNow().Date);
            }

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
                    return await FetchCasesWithLookupDictionariesAsync(
                        context,
                        query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));
                }

                var (categories, employees) = await LoadCaseLookupDictionariesAsync(context);
                var matchedCategoryIds = categories.Values
                    .Where(cat => ArabicTextNormalizer.ContainsPreNormalized(cat.CategoryName, normSearch))
                    .Select(cat => cat.Id)
                    .ToList();
                var matchedResponsibleIds = employees.Values
                    .Where(emp => ArabicTextNormalizer.ContainsPreNormalized(emp.Name, normSearch))
                    .Select(emp => emp.Id)
                    .ToList();
                var distinctStatuses = await context.Cases
                    .AsNoTracking()
                    .Select(c => c.Status)
                    .Distinct()
                    .ToListAsync();
                var matchedStatuses = distinctStatuses
                    .Where(s => ArabicTextNormalizer.ContainsPreNormalized(s, normSearch))
                    .ToList();

                var normalizedPhone = CaseFilterHelper.NormalizePhoneForSearch(rawSearchValue);
                var normalizedSubDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(rawSearchValue);
                var normalizedMeterToken = SearchNormalizationHelper.BuildNormalizedMeterToken(rawSearchValue);
                var caseNumberPatterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(rawSearchValue);
                string? cn0 = caseNumberPatterns.Count > 0 ? caseNumberPatterns[0] : null;
                string? cn1 = caseNumberPatterns.Count > 1 ? caseNumberPatterns[1] : null;
                string? cn2 = caseNumberPatterns.Count > 2 ? caseNumberPatterns[2] : null;

                bool hasCat = matchedCategoryIds.Count > 0;
                bool hasStatus = matchedStatuses.Count > 0;
                bool hasResp = matchedResponsibleIds.Count > 0;
                bool hasPhone = !string.IsNullOrEmpty(normalizedPhone);
                bool hasSub = !string.IsNullOrEmpty(normalizedSubDigits);
                bool hasMeter = !string.IsNullOrEmpty(normalizedMeterToken);

                // Single native SQLite query: Cases normalized search OR Correspondences EXISTS semi-join OR Attachments EXISTS semi-join
                var sqlMatches = await query
                    .Where(c =>
                        c.NormalizedSearchText == null ||
                        c.NormalizedSearchText.Contains(normSearch) ||
                        (hasSub && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubDigits)) ||
                        (hasPhone && c.NormalizedSearchText.Contains(normalizedPhone)) ||
                        (hasMeter && c.NormalizedSearchText.Contains(normalizedMeterToken)) ||
                        (cn0 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn0)) ||
                        (cn1 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn1)) ||
                        (cn2 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn2)) ||
                        (hasCat && matchedCategoryIds.Contains(c.CategoryId)) ||
                        (hasStatus && matchedStatuses.Contains(c.Status)) ||
                        (hasResp && c.ResponsibleEmployeeId.HasValue && matchedResponsibleIds.Contains(c.ResponsibleEmployeeId.Value)) ||
                        context.Correspondences.Any(co =>
                            co.CaseId == c.Id &&
                            (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normSearch))) ||
                        context.Attachments.Any(a =>
                            a.CaseId == c.Id &&
                            (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normSearch))))
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToListAsync();

                AttachLookupReferences(sqlMatches, categories, employees);

                // Fast verification only for any candidate that didn't directly match a Case field
                var verified = new List<Case>(sqlMatches.Count);
                var needsChildVerifyIds = new List<int>();
                var byId = new Dictionary<int, Case>(sqlMatches.Count);

                foreach (var c in sqlMatches)
                {
                    byId[c.Id] = c;
                    if (CaseNumberHelper.MatchesSearch(c.CaseNumber, rawSearchValue) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Title, normSearch) ||
                        SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, rawSearchValue) ||
                        CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normalizedPhone) ||
                        SearchNormalizationHelper.MatchesMeterNumberPreNormalized(c.MeterNumber, normSearch, normalizedMeterToken) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Address, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Category?.CategoryName, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Status, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleEmployee?.Name, normSearch))
                    {
                        verified.Add(c);
                    }
                    else
                    {
                        needsChildVerifyIds.Add(c.Id);
                    }
                }

                if (needsChildVerifyIds.Count > 0)
                {
                    // Check if any unbackfilled null child rows exist among these few IDs; if all are backfilled, SQL already proved the match!
                    bool anyNullChild =
                        await context.Correspondences.AsNoTracking().AnyAsync(co => needsChildVerifyIds.Contains(co.CaseId) && co.NormalizedSearchText == null) ||
                        await context.Attachments.AsNoTracking().AnyAsync(a => needsChildVerifyIds.Contains(a.CaseId) && a.NormalizedSearchText == null);

                    if (!anyNullChild)
                    {
                        foreach (var id in needsChildVerifyIds)
                        {
                            verified.Add(byId[id]);
                        }
                    }
                    else
                    {
                        var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, needsChildVerifyIds, normSearch);
                        var stillRemaining = needsChildVerifyIds.Where(id => !corrMatched.Contains(id)).ToList();
                        var attMatched = stillRemaining.Count > 0
                            ? await FindCaseIdsMatchingAttachmentTextAsync(context, stillRemaining, normSearch)
                            : new HashSet<int>();

                        foreach (var id in needsChildVerifyIds)
                        {
                            if (corrMatched.Contains(id) || attMatched.Contains(id))
                            {
                                verified.Add(byId[id]);
                            }
                        }
                    }
                }

                return verified
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList();
            }

            var trimmedCaseNumber = criteria.CaseNumber?.Trim();
            var trimmedPhone = criteria.Phone?.Trim();
            var normPhone = CaseFilterHelper.NormalizePhoneForSearch(trimmedPhone);
            var normCustomer = ArabicTextNormalizer.Normalize(criteria.CustomerName);
            var normTitle = ArabicTextNormalizer.Normalize(criteria.Title);
            var normAddress = ArabicTextNormalizer.Normalize(criteria.Address);
            var normProblem = ArabicTextNormalizer.Normalize(criteria.ProblemDescription);
            var normActions = ArabicTextNormalizer.Normalize(criteria.ActionsTaken);
            var normCorrespondence = ArabicTextNormalizer.Normalize(criteria.CorrespondenceText);
            var normAttachment = ArabicTextNormalizer.Normalize(criteria.AttachmentText);

            bool hasTextFilters =
                !string.IsNullOrEmpty(trimmedCaseNumber) ||
                !string.IsNullOrEmpty(trimmedPhone) ||
                !string.IsNullOrEmpty(normCustomer) ||
                !string.IsNullOrEmpty(normTitle) ||
                !string.IsNullOrEmpty(normAddress) ||
                !string.IsNullOrEmpty(normProblem) ||
                !string.IsNullOrEmpty(normActions) ||
                !string.IsNullOrEmpty(normCorrespondence) ||
                !string.IsNullOrEmpty(normAttachment);

            if (!hasTextFilters)
            {
                return await FetchCasesWithLookupDictionariesAsync(
                    context,
                    query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));
            }

            // Push all text predicates + Correspondence/Attachment EXISTS semi-joins directly into SQLite
            if (!string.IsNullOrEmpty(trimmedCaseNumber))
            {
                var patterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(trimmedCaseNumber);
                string? p0 = patterns.Count > 0 ? patterns[0] : null;
                string? p1 = patterns.Count > 1 ? patterns[1] : null;
                string? p2 = patterns.Count > 2 ? patterns[2] : null;
                query = query.Where(c =>
                    c.CaseNumber != null &&
                    ((p0 != null && c.CaseNumber.Contains(p0)) ||
                     (p1 != null && c.CaseNumber.Contains(p1)) ||
                     (p2 != null && c.CaseNumber.Contains(p2))));
            }

            if (!string.IsNullOrEmpty(normPhone))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normPhone));
            if (!string.IsNullOrEmpty(normCustomer))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normCustomer));
            if (!string.IsNullOrEmpty(normTitle))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normTitle));
            if (!string.IsNullOrEmpty(normAddress))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normAddress));
            if (!string.IsNullOrEmpty(normProblem))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normProblem));
            if (!string.IsNullOrEmpty(normActions))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normActions));
            if (!string.IsNullOrEmpty(normCorrespondence))
            {
                query = query.Where(c => context.Correspondences.Any(co =>
                    co.CaseId == c.Id &&
                    (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normCorrespondence))));
            }
            if (!string.IsNullOrEmpty(normAttachment))
            {
                query = query.Where(c => context.Attachments.Any(a =>
                    a.CaseId == c.Id &&
                    (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normAttachment))));
            }

            var sqlSpecificCases = await FetchCasesWithLookupDictionariesAsync(
                context,
                query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));

            var finalCases = new List<Case>(sqlSpecificCases.Count);
            foreach (var c in sqlSpecificCases)
            {
                if (!string.IsNullOrEmpty(trimmedCaseNumber) &&
                    !CaseNumberHelper.MatchesSearch(c.CaseNumber, trimmedCaseNumber))
                    continue;
                if (!string.IsNullOrEmpty(trimmedPhone) &&
                    !CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normPhone))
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

                finalCases.Add(c);
            }

            if (finalCases.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var ids = finalCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledCorr = await context.Correspondences
                    .AsNoTracking()
                    .AnyAsync(co => ids.Contains(co.CaseId) && co.NormalizedSearchText == null);
                if (hasUnbackfilledCorr)
                {
                    var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, ids, normCorrespondence);
                    finalCases = finalCases.Where(c => corrMatched.Contains(c.Id)).ToList();
                }
            }

            if (finalCases.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var ids = finalCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledAtt = await context.Attachments
                    .AsNoTracking()
                    .AnyAsync(a => ids.Contains(a.CaseId) && a.NormalizedSearchText == null);
                if (hasUnbackfilledAtt)
                {
                    var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, ids, normAttachment);
                    finalCases = finalCases.Where(c => attMatched.Contains(c.Id)).ToList();
                }
            }

            return finalCases;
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

        public Task LogSystemAuditAsync(
            string actionType,
            string actionDescription,
            object? oldValues = null,
            object? newValues = null,
            int? caseId = null,
            int? actorId = null) =>
            CaseAuditSerializer.LogSystemAuditAsync(
                _contextFactory,
                _sharedContext,
                _currentUserSession,
                _timeProvider,
                actionType,
                actionDescription,
                oldValues,
                newValues,
                caseId,
                actorId);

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
                    result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: الملف الأصلي غير موجود على الجهاز ({currentStoredPath})");
                    continue;
                }

                string? copiedPhysicalPath = null;
                try
                {
                    copiedPhysicalPath = await Task.Run(
                        () => fileManager.CopyFileToCaseFolder(resolvedSource, attachment.CaseId, attachment.Description ?? string.Empty),
                        cancellationToken);

                    if (string.IsNullOrWhiteSpace(copiedPhysicalPath) || !File.Exists(copiedPhysicalPath))
                    {
                        result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: فشل نسخ الملف لمجلد الشكوى.");
                        continue;
                    }

                    var originalFilePath = attachment.FilePath;
                    var originalFileName = attachment.FileName;
                    var originalFileSize = attachment.FileSize;

                    attachment.FilePath = fileManager.ToStoredManagedPath(copiedPhysicalPath);
                    attachment.FileName = Path.GetFileName(copiedPhysicalPath);
                    attachment.FileSize = new FileInfo(copiedPhysicalPath).Length;

                    try
                    {
                        await context.SaveChangesAsync(cancellationToken);
                        result.MigratedCount++;
                    }
                    catch
                    {
                        // Roll back entity fields and delete orphaned copied file on DB error or cancellation
                        attachment.FilePath = originalFilePath ?? string.Empty;
                        attachment.FileName = originalFileName ?? string.Empty;
                        attachment.FileSize = originalFileSize;
                        try
                        {
                            fileManager.DeleteManagedFile(copiedPhysicalPath);
                        }
                        catch
                        {
                            // Best-effort cleanup of orphaned copy
                        }

                        throw;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: {ex.Message}");
                }
            }

            if (result.MigratedCount > 0 || context.ChangeTracker.HasChanges())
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
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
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
