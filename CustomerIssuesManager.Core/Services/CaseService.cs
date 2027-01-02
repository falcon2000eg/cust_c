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
    public partial class CaseService : ICaseService
    {
        public const int MaxCaseTitleLength = 200;
        public const int MaxMeterNumberLength = 64;
        public const int MaxManualReferenceNumberLength = 100;
        public const int MaxAttachmentDescriptionLength = 500;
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
                .AsNoTrackingWithIdentityResolution()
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
                .Include(c => c.Correspondences)
                    .ThenInclude(co => co.Attachments)
                        .ThenInclude(a => a.UploadedBy)
                .Include(c => c.Attachments)
                    .ThenInclude(a => a.UploadedBy)
                .Include(c => c.Attachments)
                    .ThenInclude(a => a.Correspondence)
                .Include(c => c.AuditLogs)
                    .ThenInclude(l => l.PerformedBy)
                .Include(c => c.CaseActions)
                    .ThenInclude(a => a.PerformedBy)
                .Include(c => c.MeterFaults)
                    .ThenInclude(f => f.FaultType)
                .Include(c => c.MeterReadingError)
                .Include(c => c.MeterTampering)
                    .ThenInclude(t => t!.TamperingType)
                .Include(c => c.SubscriberTransfer)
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

    }
}
