using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// التنفيذ الرسمي لخدمة منشئ تقارير Excel المرنة (WPF-free، صفر SQL خام، صفر Cartesian explosion).
/// </summary>
public sealed class FlexibleExcelReportService : IFlexibleExcelReportService
{
    public const int DefaultPreviewRowLimit = 200;
    public const int MaxPreviewRowLimit = 1000;

    private const int ExportProgressBatchSize = 250;
    private const int ExportFileStreamBufferSize = 65536;
    private const int MaxZebraStripingRows = 5000;
    private const int MaxAutoAdjustContentRows = 2000;
    private const double MinExcelColumnWidth = 12D;
    private const double MaxExcelColumnWidth = 45D;
    private const double ExcelHeaderRowHeight = 26D;
    private const double ExcelDataRowHeight = 22D;

    private static readonly IReadOnlyList<FlexibleReportColumnInfo> MeterFaultsSheetColumns = new[]
    {
        new FlexibleReportColumnInfo("CaseNumber", "رقم الشكوى", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("CustomerName", "اسم العميل", 24D, IsCentered: false, WrapText: false),
        new FlexibleReportColumnInfo("SubscriberNumber", "رقم المشترك", 22D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("MeterNumber", "رقم العداد", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("FaultTypeName", "نوع العطل", 22D, IsCentered: false, WrapText: false),
        new FlexibleReportColumnInfo("FaultStartDate", "تاريخ بداية العطل", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("MeterReturnDate", "تاريخ عودة العداد", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("BillingPeriodFrom", "فترة المحاسبة من", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("BillingPeriodTo", "فترة المحاسبة إلى", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("FaultDays", "مدة العطل بالأيام", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("Notes", "ملاحظات", 34D, IsCentered: false, WrapText: true)
    };

    private static readonly IReadOnlyList<FlexibleReportColumnInfo> CaseActionsSheetColumns = new[]
    {
        new FlexibleReportColumnInfo("CaseNumber", "رقم الشكوى", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("ActionDate", "تاريخ الإجراء", 18D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("ActionType", "نوع الإجراء", 20D, IsCentered: true, WrapText: false),
        new FlexibleReportColumnInfo("Notes", "الوصف", 40D, IsCentered: false, WrapText: true),
        new FlexibleReportColumnInfo("PerformedByName", "الموظف", 22D, IsCentered: false, WrapText: false)
    };

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggingService? _loggingService;

    /// <summary>
    /// Internal testing seam allowing unit tests to verify both ClosedXML and SAX streaming paths
    /// without seeding 10,000+ database rows. Defaults to <see cref="CaseExportService.StreamingExportThresholdRows"/> (10,000).
    /// </summary>
    internal int StreamingRowThreshold { get; set; } = CaseExportService.StreamingExportThresholdRows;

    /// <summary>
    /// Single unambiguous public constructor for DI.
    /// </summary>
    public FlexibleExcelReportService(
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

    public IReadOnlyList<FlexibleReportFieldDefinition> GetAvailableFields() =>
        FlexibleReportFieldCatalog.GetAvailableFields(_currentUserSession.IsAdmin);

    public async Task<FlexibleReportPreviewResult> PreviewReportAsync(
        FlexibleExcelReportRequest request,
        int maxPreviewRows = DefaultPreviewRowLimit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        EnsureAuthenticated();
        cancellationToken.ThrowIfCancellationRequested();

        int effectiveLimit = Math.Clamp(maxPreviewRows, 1, MaxPreviewRowLimit);
        var resolvedFields = FlexibleReportFieldCatalog.ValidateAndResolveFields(
            request.SelectedFieldKeys,
            _currentUserSession.IsAdmin);
        var filters = request.Filters ?? new FlexibleReportFilterCriteria();
        ValidateFilters(filters);

        var columns = ToColumnInfos(resolvedFields);
        var today = _timeProvider.GetLocalNow().DateTime.Date;
        bool needsFaultSummary = RequiresMeterFaultSummary(resolvedFields);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var baseQuery = BuildFilteredCasesQuery(context, filters);
        var orderedQuery = ApplyCanonicalOrder(baseQuery);

        int totalMatchingCases;
        List<ProjectedCaseRow> previewCaseRows;
        int matchingFaultRowsCount = 0;
        int matchingActionRowsCount = 0;

        if (filters.ReadingErrorDirection.HasValue)
        {
            // Risk #3: SQLite stores decimal as TEXT; push all SQL-native filters + MeterReadingError != null to SQLite first,
            // then evaluate numeric comparison cleanly in C# via MeterReadingErrorCalculator.
            var candidates = await orderedQuery
                .Select(c => new ReadingDirectionCandidate
                {
                    CaseId = c.Id,
                    WrongReading = c.MeterReadingError!.WrongReading,
                    CorrectReading = c.MeterReadingError.CorrectReading
                })
                .ToListAsync(cancellationToken);

            var targetDirection = filters.ReadingErrorDirection.Value;
            var matchingIds = new List<int>(candidates.Count);
            foreach (var candidate in candidates)
            {
                if (MeterReadingErrorCalculator.DetermineDirection(candidate.WrongReading, candidate.CorrectReading) == targetDirection)
                {
                    matchingIds.Add(candidate.CaseId);
                }
            }

            totalMatchingCases = matchingIds.Count;
            if (totalMatchingCases == 0)
            {
                return new FlexibleReportPreviewResult
                {
                    Columns = columns,
                    Rows = Array.Empty<string[]>(),
                    TotalMatchingCases = 0,
                    PreviewRowLimit = effectiveLimit,
                    MatchingMeterFaultRowsCount = 0,
                    MatchingCaseActionRowsCount = 0
                };
            }

            var previewIds = matchingIds.Take(effectiveLimit).ToList();
            var previewRowsById = await LoadProjectedCasesByIdsAsync(context, previewIds, cancellationToken);
            previewCaseRows = new List<ProjectedCaseRow>(previewIds.Count);
            foreach (int id in previewIds)
            {
                if (previewRowsById.TryGetValue(id, out var row))
                {
                    previewCaseRows.Add(row);
                }
            }

            if (request.IncludeMeterFaultsSheet)
            {
                matchingFaultRowsCount = await CountMeterFaultsForCaseIdsAsync(context, matchingIds, cancellationToken);
            }

            if (request.IncludeCaseActionsSheet)
            {
                matchingActionRowsCount = await CountCaseActionsForCaseIdsAsync(context, matchingIds, cancellationToken);
            }
        }
        else
        {
            totalMatchingCases = await baseQuery.CountAsync(cancellationToken);
            if (totalMatchingCases == 0)
            {
                return new FlexibleReportPreviewResult
                {
                    Columns = columns,
                    Rows = Array.Empty<string[]>(),
                    TotalMatchingCases = 0,
                    PreviewRowLimit = effectiveLimit,
                    MatchingMeterFaultRowsCount = 0,
                    MatchingCaseActionRowsCount = 0
                };
            }

            previewCaseRows = await ProjectCasesQuery(orderedQuery.Take(effectiveLimit))
                .ToListAsync(cancellationToken);

            if (request.IncludeMeterFaultsSheet)
            {
                var matchingIdSubquery = baseQuery.Select(c => c.Id);
                matchingFaultRowsCount = await context.CaseMeterFaults
                    .AsNoTracking()
                    .Where(f => matchingIdSubquery.Contains(f.CaseId))
                    .CountAsync(cancellationToken);
            }

            if (request.IncludeCaseActionsSheet)
            {
                var matchingIdSubquery = baseQuery.Select(c => c.Id);
                matchingActionRowsCount = await context.CaseActions
                    .AsNoTracking()
                    .Where(a => matchingIdSubquery.Contains(a.CaseId))
                    .CountAsync(cancellationToken);
            }
        }

        Dictionary<int, MeterFaultSummaryAggregate>? faultSummaries = null;
        if (needsFaultSummary && previewCaseRows.Count > 0)
        {
            var previewCaseIds = previewCaseRows.Select(r => r.CaseId).ToList();
            var faultsForPreview = await LoadMeterFaultsByCaseIdsAsync(context, previewCaseIds, cancellationToken);
            faultSummaries = AggregateMeterFaultSummaries(faultsForPreview, today);
        }

        var formattedRows = FormatMainSheetRows(previewCaseRows, resolvedFields, faultSummaries, today, cancellationToken);

        return new FlexibleReportPreviewResult
        {
            Columns = columns,
            Rows = formattedRows,
            TotalMatchingCases = totalMatchingCases,
            PreviewRowLimit = effectiveLimit,
            MatchingMeterFaultRowsCount = matchingFaultRowsCount,
            MatchingCaseActionRowsCount = matchingActionRowsCount
        };
    }

    public async Task<FlexibleReportExportResult> ExportReportToExcelAsync(
        FlexibleExcelReportRequest request,
        string outputFilePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFilePath);
        EnsureAuthenticated();
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedFields = FlexibleReportFieldCatalog.ValidateAndResolveFields(
            request.SelectedFieldKeys,
            _currentUserSession.IsAdmin);
        var filters = request.Filters ?? new FlexibleReportFilterCriteria();
        ValidateFilters(filters);

        var mainColumns = ToColumnInfos(resolvedFields);
        var today = _timeProvider.GetLocalNow().DateTime.Date;
        bool needsFaultSummary = RequiresMeterFaultSummary(resolvedFields);
        bool needsFaultRows = needsFaultSummary || request.IncludeMeterFaultsSheet;

        progress?.Report(new ExportProgressInfo
        {
            ProcessedRows = 0,
            TotalRows = 0,
            StageMessage = "جاري تحميل بيانات التقرير المرن من قاعدة البيانات...",
            IsIndeterminate = true
        });

        List<ProjectedCaseRow> matchedCases;
        List<ProjectedMeterFaultRow> matchedFaults = new();
        List<ProjectedCaseActionRow> matchedActions = new();

        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            var baseQuery = BuildFilteredCasesQuery(context, filters);
            var orderedQuery = ApplyCanonicalOrder(baseQuery);

            matchedCases = await ProjectCasesQuery(orderedQuery)
                .ToListAsync(cancellationToken);

            if (filters.ReadingErrorDirection.HasValue)
            {
                var targetDirection = filters.ReadingErrorDirection.Value;
                matchedCases = matchedCases
                    .Where(r => r.HasReadingError &&
                                MeterReadingErrorCalculator.DetermineDirection(
                                    r.ReadingErrorWrongReading!.Value,
                                    r.ReadingErrorCorrectReading!.Value) == targetDirection)
                    .ToList();
            }

            if (matchedCases.Count > 0)
            {
                var matchedCaseIds = matchedCases.Select(r => r.CaseId).ToList();

                if (needsFaultRows)
                {
                    matchedFaults = await LoadMeterFaultsByCaseIdsAsync(context, matchedCaseIds, cancellationToken);
                }

                if (request.IncludeCaseActionsSheet)
                {
                    matchedActions = await LoadCaseActionsByCaseIdsAsync(context, matchedCaseIds, cancellationToken);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<int, MeterFaultSummaryAggregate>? faultSummaries = null;
        if (needsFaultSummary && matchedFaults.Count > 0)
        {
            faultSummaries = AggregateMeterFaultSummaries(matchedFaults, today);
        }

        var mainRows = FormatMainSheetRows(matchedCases, resolvedFields, faultSummaries, today, cancellationToken);

        var caseLookupById = new Dictionary<int, ProjectedCaseRow>(matchedCases.Count);
        var caseOrderById = new Dictionary<int, int>(matchedCases.Count);
        for (int i = 0; i < matchedCases.Count; i++)
        {
            var row = matchedCases[i];
            caseLookupById[row.CaseId] = row;
            caseOrderById[row.CaseId] = i;
        }

        var worksheets = new List<StreamingExcelExporter.FlexibleWorksheetStreamSpec>(3)
        {
            new()
            {
                SheetName = SanitizeWorksheetName(FlexibleReportFieldCatalog.MainSheetName),
                Columns = mainColumns,
                Rows = mainRows
            }
        };

        List<string[]>? faultSheetRows = null;
        if (request.IncludeMeterFaultsSheet)
        {
            faultSheetRows = FormatMeterFaultsSheetRows(matchedFaults, caseLookupById, caseOrderById, today, cancellationToken);
            worksheets.Add(new StreamingExcelExporter.FlexibleWorksheetStreamSpec
            {
                SheetName = SanitizeWorksheetName(FlexibleReportFieldCatalog.MeterFaultsSheetName),
                Columns = MeterFaultsSheetColumns,
                Rows = faultSheetRows
            });
        }

        List<string[]>? actionSheetRows = null;
        if (request.IncludeCaseActionsSheet)
        {
            actionSheetRows = FormatCaseActionsSheetRows(matchedActions, caseLookupById, caseOrderById, cancellationToken);
            worksheets.Add(new StreamingExcelExporter.FlexibleWorksheetStreamSpec
            {
                SheetName = SanitizeWorksheetName(FlexibleReportFieldCatalog.CaseActionsSheetName),
                Columns = CaseActionsSheetColumns,
                Rows = actionSheetRows
            });
        }

        int totalRowsAcrossSheets = mainRows.Count + (faultSheetRows?.Count ?? 0) + (actionSheetRows?.Count ?? 0);
        int effectiveThreshold = Math.Max(0, StreamingRowThreshold);
        bool useStreaming = mainRows.Count > effectiveThreshold || totalRowsAcrossSheets > effectiveThreshold;

        var targetFullPath = Path.GetFullPath(outputFilePath);
        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                if (useStreaming)
                {
                    using (var fs = new FileStream(
                        tempFilePath,
                        FileMode.Create,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        ExportFileStreamBufferSize))
                    {
                        StreamingExcelExporter.WriteFlexibleWorkbook(fs, worksheets, progress, cancellationToken);
                        fs.Flush(flushToDisk: true);
                    }
                }
                else
                {
                    WriteWorkbookWithClosedXml(tempFilePath, worksheets, totalRowsAcrossSheets, progress, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRowsAcrossSheets,
                    TotalRows = totalRowsAcrossSheets,
                    StageMessage = "اكتمل تصدير تقرير Excel المرن بنجاح.",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        await TryLogFlexibleExportAuditAsync(
            mainRows.Count,
            mainColumns.Count,
            request.IncludeMeterFaultsSheet,
            request.IncludeCaseActionsSheet,
            faultSheetRows?.Count ?? 0,
            actionSheetRows?.Count ?? 0,
            useStreaming,
            targetFullPath);

        return new FlexibleReportExportResult
        {
            FilePath = targetFullPath,
            ExportedCasesCount = mainRows.Count,
            ExportedColumnsCount = mainColumns.Count,
            ExportedMeterFaultRowsCount = faultSheetRows?.Count ?? 0,
            ExportedCaseActionRowsCount = actionSheetRows?.Count ?? 0,
            UsedStreamingExport = useStreaming
        };
    }

    internal static string FormatCaseNumberForReport(string? caseNumber, int caseId)
    {
        if (!string.IsNullOrWhiteSpace(caseNumber))
        {
            return caseNumber.Trim();
        }

        return $"#{caseId.ToString(CultureInfo.InvariantCulture)}";
    }

    internal static string SanitizeWorksheetName(string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return "تقرير";
        }

        Span<char> illegal = stackalloc char[] { '\\', '/', '?', '*', '[', ']', ':' };
        var cleaned = rawName.Trim();
        foreach (char bad in illegal)
        {
            cleaned = cleaned.Replace(bad, '_');
        }

        cleaned = cleaned.Trim('\'');
        if (cleaned.Length == 0)
        {
            return "تقرير";
        }

        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private void EnsureAuthenticated()
    {
        if (!_currentUserSession.IsAuthenticated)
        {
            throw new UnauthorizedAccessException("يجب تسجيل الدخول أولاً لعرض أو تصدير تقارير Excel المرنة.");
        }
    }

    private static void ValidateFilters(FlexibleReportFilterCriteria filters)
    {
        if (filters.FromDate.HasValue &&
            filters.ToDate.HasValue &&
            filters.FromDate.Value.Date > filters.ToDate.Value.Date)
        {
            throw new ArgumentException("تاريخ البداية لا يمكن أن يكون بعد تاريخ النهاية في نطاق التصفية.");
        }

        if (filters.SubscriberType.HasValue && !SubscriberTypes.IsValid(filters.SubscriberType))
        {
            throw new ArgumentException("قيمة نوع المشترك في التصفية غير صالحة.");
        }
    }

    private static IQueryable<Case> BuildFilteredCasesQuery(AppDbContext context, FlexibleReportFilterCriteria filters)
    {
        IQueryable<Case> query = context.Cases.AsNoTracking();
        var minValidDate = new DateTime(1901, 1, 1);

        if (filters.FromDate.HasValue)
        {
            var fromInclusive = filters.FromDate.Value.Date;
            query = filters.DateField == FlexibleReportDateField.CreatedDate
                ? query.Where(c => c.CreatedDate != null && c.CreatedDate >= fromInclusive)
                : query.Where(c =>
                    c.ReceivedDate != null && c.ReceivedDate >= minValidDate
                        ? c.ReceivedDate >= fromInclusive
                        : (c.CreatedDate != null && c.CreatedDate >= fromInclusive));
        }

        if (filters.ToDate.HasValue)
        {
            var toExclusive = filters.ToDate.Value.Date.AddDays(1);
            query = filters.DateField == FlexibleReportDateField.CreatedDate
                ? query.Where(c => c.CreatedDate != null && c.CreatedDate < toExclusive)
                : query.Where(c =>
                    c.ReceivedDate != null && c.ReceivedDate >= minValidDate
                        ? c.ReceivedDate < toExclusive
                        : (c.CreatedDate != null && c.CreatedDate < toExclusive));
        }

        if (!string.IsNullOrWhiteSpace(filters.Status))
        {
            var status = filters.Status.Trim();
            if (!string.Equals(status, CaseFilterHelper.AllSentinel, StringComparison.Ordinal))
            {
                query = query.Where(c => c.Status == status);
            }
        }

        if (!string.IsNullOrWhiteSpace(filters.Priority))
        {
            var priority = filters.Priority.Trim();
            if (!string.Equals(priority, CaseFilterHelper.AllSentinel, StringComparison.Ordinal))
            {
                var normalizedPriority = CasePriorities.Normalize(priority);
                query = query.Where(c => c.Priority == normalizedPriority);
            }
        }

        if (filters.CategoryId.HasValue && filters.CategoryId.Value > 0)
        {
            int categoryId = filters.CategoryId.Value;
            query = query.Where(c => c.CategoryId == categoryId);
        }

        if (filters.ResponsibleEmployeeId.HasValue)
        {
            int empId = filters.ResponsibleEmployeeId.Value;
            query = empId > 0
                ? query.Where(c => c.ResponsibleEmployeeId == empId)
                : query.Where(c => c.ResponsibleEmployeeId == null);
        }

        if (filters.SubscriberType.HasValue)
        {
            int subType = filters.SubscriberType.Value;
            query = query.Where(c => c.SubscriberType == subType);
        }

        if (filters.BusinessActivityId.HasValue && filters.BusinessActivityId.Value > 0)
        {
            int activityId = filters.BusinessActivityId.Value;
            query = query.Where(c => c.BusinessActivityId == activityId);
        }

        if (filters.MeterCodeId.HasValue && filters.MeterCodeId.Value > 0)
        {
            int meterCodeId = filters.MeterCodeId.Value;
            query = query.Where(c => c.MeterCodeId == meterCodeId);
        }

        if (filters.HasMeterFault.HasValue)
        {
            bool hasFault = filters.HasMeterFault.Value;
            query = hasFault
                ? query.Where(c => c.MeterFaults.Any())
                : query.Where(c => !c.MeterFaults.Any());
        }

        if (filters.HasOngoingMeterFault.HasValue)
        {
            bool hasOngoing = filters.HasOngoingMeterFault.Value;
            query = hasOngoing
                ? query.Where(c => c.MeterFaults.Any(f => f.MeterReturnDate == null))
                : query.Where(c => !c.MeterFaults.Any(f => f.MeterReturnDate == null));
        }

        if (filters.HasReadingError.HasValue)
        {
            bool hasReadingError = filters.HasReadingError.Value;
            query = hasReadingError
                ? query.Where(c => c.MeterReadingError != null)
                : query.Where(c => c.MeterReadingError == null);
        }

        if (filters.ReadingErrorDirection.HasValue)
        {
            query = query.Where(c => c.MeterReadingError != null);
        }

        if (filters.HasTampering.HasValue)
        {
            bool hasTampering = filters.HasTampering.Value;
            query = hasTampering
                ? query.Where(c => c.MeterTampering != null)
                : query.Where(c => c.MeterTampering == null);
        }

        if (filters.HasTransfer.HasValue)
        {
            bool hasTransfer = filters.HasTransfer.Value;
            query = hasTransfer
                ? query.Where(c => c.SubscriberTransfer != null)
                : query.Where(c => c.SubscriberTransfer == null);
        }

        if (!string.IsNullOrWhiteSpace(filters.SearchText))
        {
            var rawSearch = filters.SearchText.Trim();
            var normalizedText = ArabicTextNormalizer.Normalize(rawSearch);
            var strippedSubUpper = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(rawSearch);
            var strippedSubLower = strippedSubUpper.ToLowerInvariant();
            var meterToken = SearchNormalizationHelper.BuildNormalizedMeterToken(rawSearch);
            var caseNumPatterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(rawSearch);

            string p0 = caseNumPatterns.Count > 0 ? caseNumPatterns[0] : string.Empty;
            string p1 = caseNumPatterns.Count > 1 ? caseNumPatterns[1] : string.Empty;
            string p2 = caseNumPatterns.Count > 2 ? caseNumPatterns[2] : string.Empty;

            bool hasNormText = !string.IsNullOrEmpty(normalizedText);
            bool hasSubLower = !string.IsNullOrEmpty(strippedSubLower);
            bool hasSubUpper = !string.IsNullOrEmpty(strippedSubUpper);
            bool hasMeterToken = !string.IsNullOrEmpty(meterToken);
            bool hasP0 = !string.IsNullOrEmpty(p0);
            bool hasP1 = !string.IsNullOrEmpty(p1);
            bool hasP2 = !string.IsNullOrEmpty(p2);

            if (hasNormText || hasSubLower || hasSubUpper || hasMeterToken || hasP0)
            {
                query = query.Where(c =>
                    (c.NormalizedSearchText != null &&
                     ((hasNormText && c.NormalizedSearchText.Contains(normalizedText)) ||
                      (hasSubLower && c.NormalizedSearchText.Contains(strippedSubLower)) ||
                      (hasMeterToken && c.NormalizedSearchText.Contains(meterToken)))) ||
                    (c.NormalizedSearchText == null &&
                     (c.CustomerName.Contains(rawSearch) ||
                      (c.Title != null && c.Title.Contains(rawSearch)) ||
                      (c.SubscriberNumber != null && c.SubscriberNumber.Contains(rawSearch)) ||
                      (c.MeterNumber != null && c.MeterNumber.Contains(rawSearch)) ||
                      (c.Phone != null && c.Phone.Contains(rawSearch)))) ||
                    (hasSubUpper && c.NormalizedSubscriberDigits != null &&
                     c.NormalizedSubscriberDigits.Contains(strippedSubUpper)) ||
                    (hasP0 && c.CaseNumber != null && c.CaseNumber.Contains(p0)) ||
                    (hasP1 && c.CaseNumber != null && c.CaseNumber.Contains(p1)) ||
                    (hasP2 && c.CaseNumber != null && c.CaseNumber.Contains(p2)) ||
                    (c.SubscriberTransfer != null &&
                     ((c.SubscriberTransfer.PreviousCustomerName != null &&
                       c.SubscriberTransfer.PreviousCustomerName.Contains(rawSearch)) ||
                      (c.SubscriberTransfer.NewCustomerName != null &&
                       c.SubscriberTransfer.NewCustomerName.Contains(rawSearch)) ||
                      (hasSubUpper && c.SubscriberTransfer.NormalizedSubscriberDigits != null &&
                       c.SubscriberTransfer.NormalizedSubscriberDigits.Contains(strippedSubUpper)))));
            }
        }

        return query;
    }

    private static IOrderedQueryable<Case> ApplyCanonicalOrder(IQueryable<Case> query) =>
        query
            .OrderByDescending(c => c.ReceivedDate ?? c.CreatedDate)
            .ThenByDescending(c => c.Id);

    private static IQueryable<ProjectedCaseRow> ProjectCasesQuery(IQueryable<Case> query) =>
        query.Select(c => new ProjectedCaseRow
        {
            CaseId = c.Id,
            CaseNumber = c.CaseNumber,
            Title = c.Title,
            CategoryName = c.Category != null ? c.Category.CategoryName : null,
            Status = c.Status,
            Priority = c.Priority,
            ResponsibleEmployeeName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
            ReceivedDate = c.ReceivedDate,
            CreatedDate = c.CreatedDate,
            SolvedDate = c.SolvedDate,
            ProblemDescription = c.ProblemDescription,
            ActionsTaken = c.ActionsTaken,

            CustomerName = c.CustomerName,
            SubscriberNumber = c.SubscriberNumber,
            Phone = c.Phone,
            Address = c.Address,
            SubscriberType = c.SubscriberType,
            BusinessActivityName = c.BusinessActivity != null ? c.BusinessActivity.Name : null,
            MeterNumber = c.MeterNumber,
            MeterCodeName = c.MeterCode != null ? c.MeterCode.Name : null,
            LastMeterReading = c.LastMeterReading,
            LastReadingDate = c.LastReadingDate,
            DebtAmount = c.DebtAmount,

            HasReadingError = c.MeterReadingError != null,
            ReadingErrorWrongReading = c.MeterReadingError != null ? (decimal?)c.MeterReadingError.WrongReading : null,
            ReadingErrorCorrectReading = c.MeterReadingError != null ? (decimal?)c.MeterReadingError.CorrectReading : null,
            ReadingErrorCausedBy = c.MeterReadingError != null ? c.MeterReadingError.CausedBy : null,
            ReadingErrorStartDate = c.MeterReadingError != null ? (DateTime?)c.MeterReadingError.ErrorStartDate : null,
            ReadingErrorCorrectDate = c.MeterReadingError != null ? (DateTime?)c.MeterReadingError.CorrectReadingDate : null,
            ReadingErrorHandling = c.MeterReadingError != null ? c.MeterReadingError.ConsumptionDifferenceHandling : null,

            HasTampering = c.MeterTampering != null,
            TamperingTypeName = c.MeterTampering != null && c.MeterTampering.TamperingType != null
                ? c.MeterTampering.TamperingType.Name
                : null,
            TamperingDetectedDate = c.MeterTampering != null ? (DateTime?)c.MeterTampering.DetectedDate : null,
            TamperingDetails = c.MeterTampering != null ? c.MeterTampering.Details : null,

            HasTransfer = c.SubscriberTransfer != null,
            TransferSubscriberNumber = c.SubscriberTransfer != null ? c.SubscriberTransfer.SubscriberNumber : null,
            TransferPreviousCustomerName = c.SubscriberTransfer != null ? c.SubscriberTransfer.PreviousCustomerName : null,
            TransferPreviousContractDate = c.SubscriberTransfer != null ? c.SubscriberTransfer.PreviousContractDate : null,
            TransferNewCustomerName = c.SubscriberTransfer != null ? c.SubscriberTransfer.NewCustomerName : null,
            TransferNewContractDate = c.SubscriberTransfer != null ? c.SubscriberTransfer.NewContractDate : null,
            TransferDate = c.SubscriberTransfer != null ? (DateTime?)c.SubscriberTransfer.TransferDate : null,
            TransferActualConsumptionStartDate = c.SubscriberTransfer != null ? c.SubscriberTransfer.ActualGasConsumptionStartDate : null,
            TransferNotes = c.SubscriberTransfer != null ? c.SubscriberTransfer.Notes : null,

            CreatedByName = c.CreatedBy != null ? c.CreatedBy.Name : null,
            ModifiedDate = c.ModifiedDate,
            ModifiedByName = c.ModifiedBy != null ? c.ModifiedBy.Name : null,
            SolvedByName = c.SolvedBy != null ? c.SolvedBy.Name : null
        });

    private static async Task<Dictionary<int, ProjectedCaseRow>> LoadProjectedCasesByIdsAsync(
        AppDbContext context,
        IReadOnlyList<int> caseIds,
        CancellationToken cancellationToken)
    {
        var map = new Dictionary<int, ProjectedCaseRow>(caseIds.Count);
        foreach (var batch in BatchIds(caseIds))
        {
            var rows = await ProjectCasesQuery(
                    context.Cases.AsNoTracking().Where(c => batch.Contains(c.Id)))
                .ToListAsync(cancellationToken);

            foreach (var row in rows)
            {
                map[row.CaseId] = row;
            }
        }

        return map;
    }

    private static async Task<int> CountMeterFaultsForCaseIdsAsync(
        AppDbContext context,
        IReadOnlyList<int> caseIds,
        CancellationToken cancellationToken)
    {
        int total = 0;
        foreach (var batch in BatchIds(caseIds))
        {
            total += await context.CaseMeterFaults
                .AsNoTracking()
                .Where(f => batch.Contains(f.CaseId))
                .CountAsync(cancellationToken);
        }

        return total;
    }

    private static async Task<int> CountCaseActionsForCaseIdsAsync(
        AppDbContext context,
        IReadOnlyList<int> caseIds,
        CancellationToken cancellationToken)
    {
        int total = 0;
        foreach (var batch in BatchIds(caseIds))
        {
            total += await context.CaseActions
                .AsNoTracking()
                .Where(a => batch.Contains(a.CaseId))
                .CountAsync(cancellationToken);
        }

        return total;
    }

    private static async Task<List<ProjectedMeterFaultRow>> LoadMeterFaultsByCaseIdsAsync(
        AppDbContext context,
        IReadOnlyList<int> caseIds,
        CancellationToken cancellationToken)
    {
        var results = new List<ProjectedMeterFaultRow>();
        foreach (var batch in BatchIds(caseIds))
        {
            var rows = await context.CaseMeterFaults
                .AsNoTracking()
                .Where(f => batch.Contains(f.CaseId))
                .OrderBy(f => f.FaultStartDate)
                .ThenBy(f => f.Id)
                .Select(f => new ProjectedMeterFaultRow
                {
                    Id = f.Id,
                    CaseId = f.CaseId,
                    FaultTypeName = f.FaultType != null ? f.FaultType.Name : null,
                    FaultStartDate = f.FaultStartDate,
                    MeterReturnDate = f.MeterReturnDate,
                    BillingPeriodFrom = f.BillingPeriodFrom,
                    BillingPeriodTo = f.BillingPeriodTo,
                    Notes = f.Notes
                })
                .ToListAsync(cancellationToken);

            results.AddRange(rows);
        }

        return results;
    }

    private static async Task<List<ProjectedCaseActionRow>> LoadCaseActionsByCaseIdsAsync(
        AppDbContext context,
        IReadOnlyList<int> caseIds,
        CancellationToken cancellationToken)
    {
        var results = new List<ProjectedCaseActionRow>();
        foreach (var batch in BatchIds(caseIds))
        {
            var rows = await context.CaseActions
                .AsNoTracking()
                .Where(a => batch.Contains(a.CaseId))
                .OrderBy(a => a.ActionDate)
                .ThenBy(a => a.Id)
                .Select(a => new ProjectedCaseActionRow
                {
                    Id = a.Id,
                    CaseId = a.CaseId,
                    ActionDate = a.ActionDate,
                    ActionType = a.ActionType,
                    Notes = a.Notes,
                    PerformedByName = a.PerformedBy != null ? a.PerformedBy.Name : null
                })
                .ToListAsync(cancellationToken);

            results.AddRange(rows);
        }

        return results;
    }

    private static IEnumerable<int[]> BatchIds(IReadOnlyList<int> ids)
    {
        if (ids.Count == 0)
        {
            yield break;
        }

        int batchSize = CaseSequenceHelper.IdQueryBatchSize;
        for (int offset = 0; offset < ids.Count; offset += batchSize)
        {
            int count = Math.Min(batchSize, ids.Count - offset);
            var batch = new int[count];
            for (int i = 0; i < count; i++)
            {
                batch[i] = ids[offset + i];
            }
            yield return batch;
        }
    }

    private static Dictionary<int, MeterFaultSummaryAggregate> AggregateMeterFaultSummaries(
        IReadOnlyList<ProjectedMeterFaultRow> faults,
        DateTime today)
    {
        var map = new Dictionary<int, MeterFaultSummaryAggregate>();
        foreach (var fault in faults)
        {
            int days = ComputeSafeFaultDays(fault.FaultStartDate, fault.MeterReturnDate, today);
            bool ongoing = !fault.MeterReturnDate.HasValue;

            if (!map.TryGetValue(fault.CaseId, out var agg))
            {
                agg = new MeterFaultSummaryAggregate();
                map[fault.CaseId] = agg;
            }

            agg.Count++;
            agg.TotalDays += days;
            if (ongoing)
            {
                agg.HasOngoing = true;
            }
        }

        return map;
    }

    private static int ComputeSafeFaultDays(DateTime faultStartDate, DateTime? meterReturnDate, DateTime today)
    {
        try
        {
            return CaseMeterFaultCalculator.ComputeFaultDays(faultStartDate, meterReturnDate, today);
        }
        catch (ArgumentException)
        {
            return 0;
        }
    }

    private static List<string[]> FormatMainSheetRows(
        IReadOnlyList<ProjectedCaseRow> cases,
        IReadOnlyList<FlexibleReportFieldDefinition> fields,
        Dictionary<int, MeterFaultSummaryAggregate>? faultSummaries,
        DateTime today,
        CancellationToken cancellationToken)
    {
        int colCount = fields.Count;
        var rows = new List<string[]>(cases.Count);
        bool needsReadingErrorCalc = fields.Any(f =>
            f.Key is FlexibleReportFieldCatalog.Keys.ReadingErrorDifference
                or FlexibleReportFieldCatalog.Keys.ReadingErrorDirection
                or FlexibleReportFieldCatalog.Keys.ReadingErrorDuration);

        for (int i = 0; i < cases.Count; i++)
        {
            if ((i & 0xFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var row = cases[i];
            MeterFaultSummaryAggregate? faultSummary = null;
            faultSummaries?.TryGetValue(row.CaseId, out faultSummary);

            MeterReadingErrorCalculation? readingCalc = null;
            if (needsReadingErrorCalc &&
                row.HasReadingError &&
                row.ReadingErrorWrongReading.HasValue &&
                row.ReadingErrorCorrectReading.HasValue &&
                row.ReadingErrorStartDate.HasValue &&
                row.ReadingErrorCorrectDate.HasValue)
            {
                try
                {
                    readingCalc = MeterReadingErrorCalculator.Calculate(
                        row.ReadingErrorWrongReading.Value,
                        row.ReadingErrorCorrectReading.Value,
                        row.ReadingErrorStartDate.Value,
                        row.ReadingErrorCorrectDate.Value);
                }
                catch (ArgumentException)
                {
                    readingCalc = null;
                }
            }

            var values = new string[colCount];
            for (int col = 0; col < colCount; col++)
            {
                values[col] = ResolveFieldValue(fields[col].Key, row, faultSummary, readingCalc);
            }

            rows.Add(values);
        }

        _ = today;
        return rows;
    }

    private static string ResolveFieldValue(
        string fieldKey,
        ProjectedCaseRow row,
        MeterFaultSummaryAggregate? faultSummary,
        MeterReadingErrorCalculation? readingCalc) =>
        fieldKey switch
        {
            // 1. بيانات الشكوى الأساسية
            FlexibleReportFieldCatalog.Keys.CaseNumber => FormatCaseNumberForReport(row.CaseNumber, row.CaseId),
            FlexibleReportFieldCatalog.Keys.Title => row.Title?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.CategoryName => row.CategoryName?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.Status => row.Status?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.Priority => CasePriorities.Normalize(row.Priority),
            FlexibleReportFieldCatalog.Keys.ResponsibleEmployeeName =>
                string.IsNullOrWhiteSpace(row.ResponsibleEmployeeName) ? "غير محدد" : row.ResponsibleEmployeeName.Trim(),
            FlexibleReportFieldCatalog.Keys.ReceivedDate => DateDisplayFormatter.FormatDate(row.ReceivedDate, string.Empty),
            FlexibleReportFieldCatalog.Keys.CreatedDate => DateDisplayFormatter.FormatDate(row.CreatedDate, string.Empty),
            FlexibleReportFieldCatalog.Keys.ClosedDate => DateDisplayFormatter.FormatDate(row.SolvedDate, string.Empty),
            FlexibleReportFieldCatalog.Keys.Description => row.ProblemDescription?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.ActionsTaken => row.ActionsTaken?.Trim() ?? string.Empty,

            // 2. بيانات المشترك والعداد
            FlexibleReportFieldCatalog.Keys.CustomerName => row.CustomerName?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.SubscriberNumber => SubscriberNumberFormatter.FormatForDisplay(row.SubscriberNumber),
            FlexibleReportFieldCatalog.Keys.Phone => row.Phone?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.Address => row.Address?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.SubscriberType => SubscriberTypes.GetArabicDisplayName(row.SubscriberType),
            FlexibleReportFieldCatalog.Keys.BusinessActivityName =>
                string.IsNullOrWhiteSpace(row.BusinessActivityName) ? "غير محدد" : row.BusinessActivityName.Trim(),
            FlexibleReportFieldCatalog.Keys.MeterNumber => row.MeterNumber?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.MeterCodeName =>
                string.IsNullOrWhiteSpace(row.MeterCodeName) ? "غير محدد" : row.MeterCodeName.Trim(),
            FlexibleReportFieldCatalog.Keys.LastMeterReading => FormatDecimal(row.LastMeterReading),
            FlexibleReportFieldCatalog.Keys.LastReadingDate => DateDisplayFormatter.FormatDate(row.LastReadingDate, string.Empty),
            FlexibleReportFieldCatalog.Keys.DebtAmount => FormatDecimal(row.DebtAmount),

            // 3. ملخص أعطال العداد
            FlexibleReportFieldCatalog.Keys.MeterFaultsCount =>
                (faultSummary?.Count ?? 0).ToString(CultureInfo.InvariantCulture),
            FlexibleReportFieldCatalog.Keys.TotalMeterFaultDays =>
                (faultSummary?.TotalDays ?? 0).ToString(CultureInfo.InvariantCulture),
            FlexibleReportFieldCatalog.Keys.HasOngoingMeterFault =>
                faultSummary?.HasOngoing == true ? "نعم" : "لا",

            // 4. بيانات خطأ القراءة (1:0..1)
            FlexibleReportFieldCatalog.Keys.ReadingErrorWrongReading =>
                row.HasReadingError ? FormatDecimal(row.ReadingErrorWrongReading) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorCorrectReading =>
                row.HasReadingError ? FormatDecimal(row.ReadingErrorCorrectReading) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorDifference =>
                readingCalc.HasValue ? FormatDecimal(readingCalc.Value.AbsoluteDifference) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorDirection =>
                readingCalc.HasValue ? readingCalc.Value.DirectionDisplayArabic : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorCausedBy =>
                row.HasReadingError ? (row.ReadingErrorCausedBy?.Trim() ?? string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorStartDate =>
                row.HasReadingError ? DateDisplayFormatter.FormatDate(row.ReadingErrorStartDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorCorrectDate =>
                row.HasReadingError ? DateDisplayFormatter.FormatDate(row.ReadingErrorCorrectDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorDuration =>
                readingCalc.HasValue ? readingCalc.Value.DurationDisplayArabic : string.Empty,
            FlexibleReportFieldCatalog.Keys.ReadingErrorHandling =>
                row.HasReadingError ? (row.ReadingErrorHandling?.Trim() ?? string.Empty) : string.Empty,

            // 5. بيانات العبث بالعداد (1:0..1)
            FlexibleReportFieldCatalog.Keys.TamperingTypeName =>
                row.HasTampering ? (row.TamperingTypeName?.Trim() ?? string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TamperingDetectedDate =>
                row.HasTampering ? DateDisplayFormatter.FormatDate(row.TamperingDetectedDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TamperingDetails =>
                row.HasTampering ? (row.TamperingDetails?.Trim() ?? string.Empty) : string.Empty,

            // 6. بيانات نقل رقم المشترك (1:0..1)
            FlexibleReportFieldCatalog.Keys.TransferSubscriberNumber =>
                row.HasTransfer ? SubscriberNumberFormatter.FormatForDisplay(row.TransferSubscriberNumber) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferPreviousCustomerName =>
                row.HasTransfer ? (row.TransferPreviousCustomerName?.Trim() ?? string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferPreviousContractDate =>
                row.HasTransfer ? DateDisplayFormatter.FormatDate(row.TransferPreviousContractDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferNewCustomerName =>
                row.HasTransfer ? (row.TransferNewCustomerName?.Trim() ?? string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferNewContractDate =>
                row.HasTransfer ? DateDisplayFormatter.FormatDate(row.TransferNewContractDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferDate =>
                row.HasTransfer ? DateDisplayFormatter.FormatDate(row.TransferDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferActualConsumptionStartDate =>
                row.HasTransfer ? DateDisplayFormatter.FormatDate(row.TransferActualConsumptionStartDate, string.Empty) : string.Empty,
            FlexibleReportFieldCatalog.Keys.TransferNotes =>
                row.HasTransfer ? (row.TransferNotes?.Trim() ?? string.Empty) : string.Empty,

            // 7. حقول إدارية (AdminOnly)
            FlexibleReportFieldCatalog.Keys.CaseId => row.CaseId.ToString(CultureInfo.InvariantCulture),
            FlexibleReportFieldCatalog.Keys.CreatedByName => row.CreatedByName?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.LastModifiedDate => DateDisplayFormatter.FormatDate(row.ModifiedDate, string.Empty),
            FlexibleReportFieldCatalog.Keys.ModifiedByName => row.ModifiedByName?.Trim() ?? string.Empty,
            FlexibleReportFieldCatalog.Keys.SolvedByName => row.SolvedByName?.Trim() ?? string.Empty,

            _ => string.Empty
        };

    private static List<string[]> FormatMeterFaultsSheetRows(
        IReadOnlyList<ProjectedMeterFaultRow> faults,
        Dictionary<int, ProjectedCaseRow> caseLookup,
        Dictionary<int, int> caseOrder,
        DateTime today,
        CancellationToken cancellationToken)
    {
        var ordered = faults
            .OrderBy(f => caseOrder.TryGetValue(f.CaseId, out int idx) ? idx : int.MaxValue)
            .ThenBy(f => f.FaultStartDate)
            .ThenBy(f => f.Id)
            .ToList();

        var rows = new List<string[]>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            if ((i & 0xFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var fault = ordered[i];
            caseLookup.TryGetValue(fault.CaseId, out var parentCase);
            int days = ComputeSafeFaultDays(fault.FaultStartDate, fault.MeterReturnDate, today);

            rows.Add(new[]
            {
                FormatCaseNumberForReport(parentCase?.CaseNumber, fault.CaseId),
                parentCase?.CustomerName?.Trim() ?? string.Empty,
                SubscriberNumberFormatter.FormatForDisplay(parentCase?.SubscriberNumber),
                parentCase?.MeterNumber?.Trim() ?? string.Empty,
                fault.FaultTypeName?.Trim() ?? string.Empty,
                DateDisplayFormatter.FormatDate(fault.FaultStartDate, string.Empty),
                fault.MeterReturnDate.HasValue
                    ? DateDisplayFormatter.FormatDate(fault.MeterReturnDate, string.Empty)
                    : CaseMeterFaultDto.OngoingDisplay,
                DateDisplayFormatter.FormatDate(fault.BillingPeriodFrom, string.Empty),
                DateDisplayFormatter.FormatDate(fault.BillingPeriodTo, string.Empty),
                days.ToString(CultureInfo.InvariantCulture),
                fault.Notes?.Trim() ?? string.Empty
            });
        }

        return rows;
    }

    private static List<string[]> FormatCaseActionsSheetRows(
        IReadOnlyList<ProjectedCaseActionRow> actions,
        Dictionary<int, ProjectedCaseRow> caseLookup,
        Dictionary<int, int> caseOrder,
        CancellationToken cancellationToken)
    {
        var ordered = actions
            .OrderBy(a => caseOrder.TryGetValue(a.CaseId, out int idx) ? idx : int.MaxValue)
            .ThenBy(a => a.ActionDate)
            .ThenBy(a => a.Id)
            .ToList();

        var rows = new List<string[]>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++)
        {
            if ((i & 0xFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var action = ordered[i];
            caseLookup.TryGetValue(action.CaseId, out var parentCase);

            rows.Add(new[]
            {
                FormatCaseNumberForReport(parentCase?.CaseNumber, action.CaseId),
                DateDisplayFormatter.FormatDate(action.ActionDate, string.Empty),
                action.ActionType?.Trim() ?? string.Empty,
                action.Notes?.Trim() ?? string.Empty,
                string.IsNullOrWhiteSpace(action.PerformedByName) ? "غير محدد" : action.PerformedByName.Trim()
            });
        }

        return rows;
    }

    private static void WriteWorkbookWithClosedXml(
        string tempFilePath,
        IReadOnlyList<StreamingExcelExporter.FlexibleWorksheetStreamSpec> worksheets,
        int totalRowsAcrossSheets,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        int processedRowsAcrossSheets = 0;

        using var workbook = new XLWorkbook();
        foreach (var spec in worksheets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ws = workbook.Worksheets.Add(spec.SheetName);
            WriteClosedXmlWorksheet(
                ws,
                spec,
                ref processedRowsAcrossSheets,
                totalRowsAcrossSheets,
                progress,
                cancellationToken);
        }

        cancellationToken.ThrowIfCancellationRequested();
        using var fs = new FileStream(
            tempFilePath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            ExportFileStreamBufferSize);
        workbook.SaveAs(fs);
        fs.Flush(flushToDisk: true);
    }

    private static void WriteClosedXmlWorksheet(
        IXLWorksheet worksheet,
        StreamingExcelExporter.FlexibleWorksheetStreamSpec spec,
        ref int processedRowsAcrossSheets,
        int totalRowsAcrossSheets,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        var columns = spec.Columns;
        var rows = spec.Rows;
        int colCount = columns.Count;
        int rowCount = rows.Count;

        worksheet.RightToLeft = true;
        worksheet.Style.Font.FontName = "Segoe UI";
        worksheet.Style.Font.FontSize = 11;

        for (int col = 0; col < colCount; col++)
        {
            var headerCell = worksheet.Cell(1, col + 1);
            var safeHeader = CaseExportService.SanitizeXmlString(columns[col].ArabicHeader);
            headerCell.Value = safeHeader;
            headerCell.Style.NumberFormat.Format = "@";
        }

        var headerRange = worksheet.Range(1, 1, 1, colCount);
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
        worksheet.Row(1).Height = ExcelHeaderRowHeight;
        worksheet.SheetView.FreezeRows(1);

        if (rowCount > 0)
        {
            var dataRange = worksheet.Range(2, 1, rowCount + 1, colCount);
            dataRange.Style.NumberFormat.Format = "@";
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");

            for (int col = 0; col < colCount; col++)
            {
                if (columns[col].IsCentered)
                {
                    worksheet.Range(2, col + 1, rowCount + 1, col + 1)
                        .Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }
                else if (columns[col].WrapText)
                {
                    worksheet.Range(2, col + 1, rowCount + 1, col + 1)
                        .Style.Alignment.WrapText = true;
                }
            }

            bool applyZebraStriping = rowCount <= MaxZebraStripingRows;

            for (int rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                if ((rowIndex % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = processedRowsAcrossSheets,
                        TotalRows = totalRowsAcrossSheets,
                        StageMessage = $"جاري كتابة ورقة «{spec.SheetName}»...",
                        IsIndeterminate = totalRowsAcrossSheets == 0
                    });
                }

                int excelRow = rowIndex + 2;
                var rowValues = rows[rowIndex];

                for (int col = 0; col < colCount; col++)
                {
                    var cell = worksheet.Cell(excelRow, col + 1);
                    var rawText = col < rowValues.Length ? (rowValues[col] ?? string.Empty) : string.Empty;
                    var sanitized = CaseExportService.SanitizeXmlString(rawText);

                    cell.Value = sanitized;
                    if (CaseExportService.StartsWithFormulaTrigger(sanitized) ||
                        CaseExportService.StartsWithFormulaTrigger(rawText))
                    {
                        cell.Style.IncludeQuotePrefix = true;
                    }
                }

                if (applyZebraStriping)
                {
                    worksheet.Row(excelRow).Height = ExcelDataRowHeight;
                    if (rowIndex % 2 == 1)
                    {
                        worksheet.Range(excelRow, 1, excelRow, colCount).Style.Fill.BackgroundColor =
                            XLColor.FromHtml("#F7F9FC");
                    }
                }

                processedRowsAcrossSheets++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        worksheet.Range(1, 1, Math.Max(1, rowCount + 1), colCount).SetAutoFilter();

        if (rowCount > 0 && rowCount <= MaxAutoAdjustContentRows)
        {
            try
            {
                worksheet.Columns(1, colCount).AdjustToContents(MinExcelColumnWidth, MaxExcelColumnWidth);
                for (int col = 1; col <= colCount; col++)
                {
                    var column = worksheet.Column(col);
                    column.Width = Math.Clamp(column.Width + 3, MinExcelColumnWidth, MaxExcelColumnWidth);
                }
            }
            catch
            {
                ApplyBoundedFallbackColumnWidths(worksheet, columns, rows, cancellationToken);
            }
        }
        else
        {
            ApplyBoundedFallbackColumnWidths(worksheet, columns, rows, cancellationToken);
        }
    }

    private static void ApplyBoundedFallbackColumnWidths(
        IXLWorksheet worksheet,
        IReadOnlyList<FlexibleReportColumnInfo> columns,
        IReadOnlyList<string[]> rows,
        CancellationToken cancellationToken)
    {
        for (int col = 0; col < columns.Count; col++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int maxLen = Math.Max(columns[col].ArabicHeader.Length, (int)Math.Round(columns[col].DefaultColumnWidth));
            for (int r = 0; r < rows.Count; r++)
            {
                if ((r & 0xFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (col < rows[r].Length)
                {
                    int len = rows[r][col]?.Length ?? 0;
                    if (len > maxLen)
                    {
                        maxLen = len;
                    }
                }
            }

            worksheet.Column(col + 1).Width = Math.Clamp(maxLen + 4, MinExcelColumnWidth, MaxExcelColumnWidth);
        }
    }

    private async Task TryLogFlexibleExportAuditAsync(
        int casesCount,
        int columnCount,
        bool includeFaultsSheet,
        bool includeActionsSheet,
        int faultRowsCount,
        int actionRowsCount,
        bool usedStreaming,
        string filePath)
    {
        try
        {
            var sheetsSummary = new List<string>(3) { FlexibleReportFieldCatalog.MainSheetName };
            if (includeFaultsSheet)
            {
                sheetsSummary.Add(FlexibleReportFieldCatalog.MeterFaultsSheetName);
            }

            if (includeActionsSheet)
            {
                sheetsSummary.Add(FlexibleReportFieldCatalog.CaseActionsSheetName);
            }

            await CaseAuditSerializer.LogSystemAuditAsync(
                _contextFactory,
                sharedContext: null,
                _currentUserSession,
                _timeProvider,
                actionType: FlexibleReportFieldCatalog.AuditActionTypeFlexibleExport,
                actionDescription: $"تم تصدير تقرير Excel مرن ({casesCount} شكوى، {columnCount} عمود، الأوراق: {string.Join(" + ", sheetsSummary)})",
                oldValues: null,
                newValues: new
                {
                    ExportType = "Excel المرن",
                    RowCount = casesCount,
                    ColumnCount = columnCount,
                    IncludeMeterFaultsSheet = includeFaultsSheet,
                    IncludeCaseActionsSheet = includeActionsSheet,
                    MeterFaultRowsCount = faultRowsCount,
                    CaseActionRowsCount = actionRowsCount,
                    UsedStreamingExport = usedStreaming,
                    FileName = Path.GetFileName(filePath)
                });
        }
        catch (Exception ex)
        {
            _loggingService?.LogError("Non-fatal failure while logging flexible Excel report export audit", ex);
        }
    }

    private static IReadOnlyList<FlexibleReportColumnInfo> ToColumnInfos(
        IReadOnlyList<FlexibleReportFieldDefinition> fields)
    {
        var list = new List<FlexibleReportColumnInfo>(fields.Count);
        for (int i = 0; i < fields.Count; i++)
        {
            var f = fields[i];
            list.Add(new FlexibleReportColumnInfo(
                f.Key,
                f.ArabicHeader,
                f.DefaultColumnWidth,
                f.IsCentered,
                f.WrapText));
        }

        return list;
    }

    private static bool RequiresMeterFaultSummary(IReadOnlyList<FlexibleReportFieldDefinition> fields)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            if (fields[i].Group == FlexibleReportFieldGroup.MeterFaultSummary)
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatDecimal(decimal? value) =>
        value.HasValue
            ? value.Value.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

    private static void TryDeleteTempFile(string? tempPath)
    {
        if (string.IsNullOrWhiteSpace(tempPath))
        {
            return;
        }

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp export file
        }
    }

    private sealed class ReadingDirectionCandidate
    {
        public int CaseId { get; init; }
        public decimal WrongReading { get; init; }
        public decimal CorrectReading { get; init; }
    }

    private sealed class MeterFaultSummaryAggregate
    {
        public int Count { get; set; }
        public int TotalDays { get; set; }
        public bool HasOngoing { get; set; }
    }

    private sealed class ProjectedCaseRow
    {
        public int CaseId { get; init; }
        public string? CaseNumber { get; init; }
        public string? Title { get; init; }
        public string? CategoryName { get; init; }
        public string? Status { get; init; }
        public string? Priority { get; init; }
        public string? ResponsibleEmployeeName { get; init; }
        public DateTime? ReceivedDate { get; init; }
        public DateTime? CreatedDate { get; init; }
        public DateTime? SolvedDate { get; init; }
        public string? ProblemDescription { get; init; }
        public string? ActionsTaken { get; init; }

        public string? CustomerName { get; init; }
        public string? SubscriberNumber { get; init; }
        public string? Phone { get; init; }
        public string? Address { get; init; }
        public int? SubscriberType { get; init; }
        public string? BusinessActivityName { get; init; }
        public string? MeterNumber { get; init; }
        public string? MeterCodeName { get; init; }
        public decimal? LastMeterReading { get; init; }
        public DateTime? LastReadingDate { get; init; }
        public decimal? DebtAmount { get; init; }

        public bool HasReadingError { get; init; }
        public decimal? ReadingErrorWrongReading { get; init; }
        public decimal? ReadingErrorCorrectReading { get; init; }
        public string? ReadingErrorCausedBy { get; init; }
        public DateTime? ReadingErrorStartDate { get; init; }
        public DateTime? ReadingErrorCorrectDate { get; init; }
        public string? ReadingErrorHandling { get; init; }

        public bool HasTampering { get; init; }
        public string? TamperingTypeName { get; init; }
        public DateTime? TamperingDetectedDate { get; init; }
        public string? TamperingDetails { get; init; }

        public bool HasTransfer { get; init; }
        public string? TransferSubscriberNumber { get; init; }
        public string? TransferPreviousCustomerName { get; init; }
        public DateTime? TransferPreviousContractDate { get; init; }
        public string? TransferNewCustomerName { get; init; }
        public DateTime? TransferNewContractDate { get; init; }
        public DateTime? TransferDate { get; init; }
        public DateTime? TransferActualConsumptionStartDate { get; init; }
        public string? TransferNotes { get; init; }

        public string? CreatedByName { get; init; }
        public DateTime? ModifiedDate { get; init; }
        public string? ModifiedByName { get; init; }
        public string? SolvedByName { get; init; }
    }

    private sealed class ProjectedMeterFaultRow
    {
        public int Id { get; init; }
        public int CaseId { get; init; }
        public string? FaultTypeName { get; init; }
        public DateTime FaultStartDate { get; init; }
        public DateTime? MeterReturnDate { get; init; }
        public DateTime? BillingPeriodFrom { get; init; }
        public DateTime? BillingPeriodTo { get; init; }
        public string? Notes { get; init; }
    }

    private sealed class ProjectedCaseActionRow
    {
        public int Id { get; init; }
        public int CaseId { get; init; }
        public DateTime ActionDate { get; init; }
        public string? ActionType { get; init; }
        public string? Notes { get; init; }
        public string? PerformedByName { get; init; }
    }
}
