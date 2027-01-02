using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using DocumentFormat.OpenXml.Wordprocessing;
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
/// خدمة إعداد وتصدير التقارير الإدارية الشهرية للشكاوى (Word .docx وExcel .xlsx).
/// خالية تماماً من WPF، تعتمد على إسقاطات SQL خفيفة (AsNoTracking)، وتطابق مؤشرات
/// <see cref="ICaseStatisticsService"/> بدقة 100% باستخدام نفس <see cref="TimeProvider"/>.
/// </summary>
public sealed partial class MonthlyManagementReportService : IMonthlyManagementReportService
{
    public const string ExecutiveSummarySheetName = "الملخص التنفيذي";
    public const string CategoriesSlaSheetName = "التصنيفات وSLA";
    public const string EmployeePerformanceSheetName = "أداء الموظفين";
    public const string MonthlyCasesSheetName = "شكاوى الشهر";

    public const int MaxExecutiveFocusCasesCount = 25;

    private const int MinValidDateYearBoundary = 1901;
    private const int ExportFileStreamBufferSize = 65536;
    private const double ExcelHeaderRowHeight = 26;
    private const double ExcelDataRowHeight = 22;
    private const double MinExcelColumnWidth = 12;
    private const double MaxExcelColumnWidth = 42;

    private static readonly string[] MonthlyCasesExcelHeaders =
    {
        "رقم الشكوى",
        "اسم العميل",
        "رقم المشترك",
        "رقم الهاتف",
        "تصنيف الشكوى",
        "حالة الشكوى",
        "الأولوية",
        "الموظف المسؤول",
        "تاريخ الاستلام",
        "تاريخ الإنشاء",
        "تاريخ الحل",
        "حالة SLA",
        "موضوع الشكوى",
        "عنوان السكن"
    };

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICaseStatisticsService _caseStatisticsService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public MonthlyManagementReportService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICaseStatisticsService caseStatisticsService,
        ICurrentUserSession? currentUserSession = null,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _caseStatisticsService = caseStatisticsService ?? throw new ArgumentNullException(nameof(caseStatisticsService));
        _currentUserSession = currentUserSession;
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public string GetDefaultWordFileName(int year, int month) =>
        string.Create(CultureInfo.InvariantCulture, $"التقرير_الإداري_الشهري_{year:D4}-{month:D2}.docx");

    public string GetDefaultExcelFileName(int year, int month) =>
        string.Create(CultureInfo.InvariantCulture, $"التقرير_الإداري_الشهري_{year:D4}-{month:D2}.xlsx");

    public async Task<MonthlyManagementReportData> BuildReportDataAsync(
        MonthlyReportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var generatedAt = _timeProvider.GetLocalNow().DateTime;
        var today = generatedAt.Date;
        var minValidDate = new DateTime(MinValidDateYearBoundary, 1, 1);

        var monthStart = new DateTime(request.Year, request.Month, 1);
        var nextMonthStart = monthStart.AddMonths(1);
        var prevMonthStart = monthStart.AddMonths(-1);

        // Reconcile current overall active snapshot directly with CaseStatisticsService (zero formula drift)
        var dashboardStats = await _caseStatisticsService.GetCaseStatisticsAsync();
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // 1. SQL-projected complaints belonging to the selected month (effective date = ReceivedDate ?? CreatedDate)
        var monthReceivedRows = await context.Cases
            .AsNoTracking()
            .Where(c =>
                (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                 c.ReceivedDate.Value >= monthStart && c.ReceivedDate.Value < nextMonthStart) ||
                ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                 c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                 c.CreatedDate.Value >= monthStart && c.CreatedDate.Value < nextMonthStart))
            .Select(c => new
            {
                c.Id,
                c.CaseNumber,
                c.CustomerName,
                c.SubscriberNumber,
                c.Phone,
                c.Title,
                c.Address,
                c.Status,
                c.Priority,
                c.CategoryId,
                CategoryName = c.Category != null ? c.Category.CategoryName : null,
                CategorySlaTargetDays = c.Category != null ? c.Category.SlaTargetDays : null,
                c.ResponsibleEmployeeId,
                ResponsibleEmployeeName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
                c.ReceivedDate,
                c.CreatedDate,
                c.SolvedDate,
                c.DebtAmount
            })
            .ToListAsync(cancellationToken);

        // 2. SQL-projected complaints solved/closed during the selected month (by SolvedDate)
        var monthResolvedRows = await context.Cases
            .AsNoTracking()
            .Where(c =>
                (c.Status == CaseStatuses.Solved || c.Status == CaseStatuses.Closed) &&
                c.SolvedDate.HasValue &&
                c.SolvedDate.Value >= monthStart &&
                c.SolvedDate.Value < nextMonthStart)
            .Select(c => new
            {
                c.CategoryId,
                CategoryName = c.Category != null ? c.Category.CategoryName : null,
                CategorySlaTargetDays = c.Category != null ? c.Category.SlaTargetDays : null,
                c.ResponsibleEmployeeId,
                ResponsibleEmployeeName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
                c.ReceivedDate,
                c.CreatedDate,
                SolvedDate = c.SolvedDate!.Value
            })
            .ToListAsync(cancellationToken);

        // 3. Optional Previous-Month (MoM) counts
        MonthlyDeltaMetric? receivedMoM = null;
        MonthlyDeltaMetric? resolvedMoM = null;
        if (request.IncludePreviousMonthComparison)
        {
            var prevReceivedCount = await context.Cases
                .AsNoTracking()
                .CountAsync(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                     c.ReceivedDate.Value >= prevMonthStart && c.ReceivedDate.Value < monthStart) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                     c.CreatedDate.Value >= prevMonthStart && c.CreatedDate.Value < monthStart),
                    cancellationToken);

            var prevResolvedCount = await context.Cases
                .AsNoTracking()
                .CountAsync(c =>
                    (c.Status == CaseStatuses.Solved || c.Status == CaseStatuses.Closed) &&
                    c.SolvedDate.HasValue &&
                    c.SolvedDate.Value >= prevMonthStart &&
                    c.SolvedDate.Value < monthStart,
                    cancellationToken);

            receivedMoM = BuildDeltaMetric(monthReceivedRows.Count, prevReceivedCount);
            resolvedMoM = BuildDeltaMetric(monthResolvedRows.Count, prevResolvedCount);
        }

        // 4. SQL-projected active backlog for category SLA, employee workload, urgent count, and executive focus list
        var activeRows = await context.Cases
            .AsNoTracking()
            .Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed)
            .Select(c => new
            {
                c.Id,
                c.CaseNumber,
                c.CustomerName,
                c.SubscriberNumber,
                c.Title,
                c.Status,
                c.Priority,
                c.CategoryId,
                CategoryName = c.Category != null ? c.Category.CategoryName : null,
                CategorySlaTargetDays = c.Category != null ? c.Category.SlaTargetDays : null,
                c.ResponsibleEmployeeId,
                ResponsibleEmployeeName = c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null,
                c.ReceivedDate,
                c.CreatedDate
            })
            .ToListAsync(cancellationToken);

        // 5. SQL-projected correspondences sent during the selected month
        var monthCorrespondences = await context.Correspondences
            .AsNoTracking()
            .Where(co => co.SentDate >= monthStart && co.SentDate < nextMonthStart)
            .Select(co => new
            {
                co.RequiresReply,
                co.ResponseDate,
                co.ResponseContent,
                co.ExpectedReplyDate
            })
            .ToListAsync(cancellationToken);

        int monthCorrAwaitingReply = 0;
        int monthCorrOverdueReply = 0;
        foreach (var co in monthCorrespondences)
        {
            if (!co.RequiresReply || co.ResponseDate != null || !string.IsNullOrWhiteSpace(co.ResponseContent))
            {
                continue;
            }

            monthCorrAwaitingReply++;
            if (co.ExpectedReplyDate.HasValue &&
                co.ExpectedReplyDate.Value >= minValidDate &&
                co.ExpectedReplyDate.Value.Date < today)
            {
                monthCorrOverdueReply++;
            }
        }

        // 6. CaseActions logged during the selected month (respects Global Query Filter)
        var caseActionsInMonthCount = await context.CaseActions
            .AsNoTracking()
            .CountAsync(a => a.ActionDate >= monthStart && a.ActionDate < nextMonthStart, cancellationToken);

        // Compute monthly average resolution days (exact same formula as CaseStatisticsService)
        double monthlyResolutionTotalDays = 0.0;
        int monthlyResolutionValidCount = 0;
        foreach (var resolved in monthResolvedRows)
        {
            var start = CaseAgingHelper.GetEffectiveCaseDate(resolved.ReceivedDate, resolved.CreatedDate);
            if (!start.HasValue)
            {
                continue;
            }

            var durationDays = (resolved.SolvedDate - start.Value).TotalDays;
            if (durationDays < 0)
            {
                continue;
            }

            monthlyResolutionTotalDays += durationDays;
            monthlyResolutionValidCount++;
        }

        double monthlyAverageResolutionDays = monthlyResolutionValidCount > 0
            ? Math.Round(monthlyResolutionTotalDays / monthlyResolutionValidCount, 2)
            : 0.0;

        int receivedCount = monthReceivedRows.Count;
        int resolvedCount = monthResolvedRows.Count;
        double monthlyResolutionRate = receivedCount > 0
            ? Math.Round((double)resolvedCount / receivedCount * 100.0, 1)
            : 0.0;
        double overallResolutionRate = dashboardStats.TotalCases > 0
            ? Math.Round((double)(dashboardStats.SolvedCases + dashboardStats.ClosedCases) / dashboardStats.TotalCases * 100.0, 1)
            : 0.0;

        // Evaluate active backlog for Urgent count, SLA counts, Category & Employee aggregation, and Focus list
        int urgentActiveCount = 0;
        int onTrackSlaCount = 0;

        var categoryAcc = new Dictionary<string, CategoryAccumulator>(StringComparer.Ordinal);
        var employeeAcc = new Dictionary<string, EmployeeAccumulator>(StringComparer.Ordinal);

        CategoryAccumulator GetOrAddCategory(int? catId, string? catName, int? slaDays)
        {
            var key = NormalizeGroupLabel(catName, "غير مصنف");
            if (!categoryAcc.TryGetValue(key, out var acc))
            {
                acc = new CategoryAccumulator(catId, key, slaDays is > 0 ? slaDays : null);
                categoryAcc[key] = acc;
            }
            else if (!acc.SlaTargetDays.HasValue && slaDays is > 0)
            {
                acc.SlaTargetDays = slaDays;
            }

            return acc;
        }

        EmployeeAccumulator GetOrAddEmployee(int? empId, string? empName)
        {
            var key = NormalizeGroupLabel(empName, "غير محدد");
            if (!employeeAcc.TryGetValue(key, out var acc))
            {
                acc = new EmployeeAccumulator(empId, key);
                employeeAcc[key] = acc;
            }

            return acc;
        }

        foreach (var row in monthReceivedRows)
        {
            GetOrAddCategory(row.CategoryId, row.CategoryName, row.CategorySlaTargetDays).ReceivedInMonth++;
            GetOrAddEmployee(row.ResponsibleEmployeeId, row.ResponsibleEmployeeName).AssignedInMonth++;
        }

        foreach (var row in monthResolvedRows)
        {
            GetOrAddCategory(row.CategoryId, row.CategoryName, row.CategorySlaTargetDays).ResolvedInMonth++;
            GetOrAddEmployee(row.ResponsibleEmployeeId, row.ResponsibleEmployeeName).ResolvedInMonth++;
        }

        var focusCandidates = new List<MonthlyFocusCaseItem>();
        foreach (var row in activeRows)
        {
            var normalizedPriority = CasePriorities.Normalize(row.Priority);
            var isUrgent = string.Equals(normalizedPriority, CasePriorities.Urgent, StringComparison.Ordinal);
            if (isUrgent)
            {
                urgentActiveCount++;
            }

            var slaEval = CaseSlaHelper.Evaluate(
                row.Status,
                row.ReceivedDate,
                row.CreatedDate,
                row.CategorySlaTargetDays,
                today);

            if (slaEval.Status == CaseSlaStatus.OnTrack)
            {
                onTrackSlaCount++;
            }

            var cat = GetOrAddCategory(row.CategoryId, row.CategoryName, row.CategorySlaTargetDays);
            cat.ActiveBacklog++;
            if (slaEval.Status is CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon or CaseSlaStatus.OnTrack)
            {
                cat.ActiveSlaEvaluated++;
                if (slaEval.IsOverdue)
                {
                    cat.OverdueSla++;
                }
            }

            var emp = GetOrAddEmployee(row.ResponsibleEmployeeId, row.ResponsibleEmployeeName);
            emp.ActiveOpen++;
            if (slaEval.IsOverdue)
            {
                emp.OverdueSla++;
            }

            if (slaEval.IsOverdue || slaEval.IsDueSoon || isUrgent)
            {
                var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(row.ReceivedDate, row.CreatedDate);
                focusCandidates.Add(new MonthlyFocusCaseItem
                {
                    CaseId = row.Id,
                    CaseNumber = FormatCaseNumber(row.CaseNumber, row.Id),
                    CustomerName = row.CustomerName?.Trim() ?? string.Empty,
                    SubscriberNumber = row.SubscriberNumber,
                    Title = row.Title?.Trim() ?? string.Empty,
                    CategoryName = NormalizeGroupLabel(row.CategoryName, "غير مصنف"),
                    Status = row.Status?.Trim() ?? string.Empty,
                    Priority = normalizedPriority,
                    ResponsibleEmployeeName = NormalizeGroupLabel(row.ResponsibleEmployeeName, "غير محدد"),
                    EffectiveDate = effectiveDate,
                    SlaStatusLabel = string.IsNullOrWhiteSpace(slaEval.BadgeText) ? slaEval.DetailText : slaEval.BadgeText,
                    OverdueDays = slaEval.OverdueDays,
                    IsOverdueSla = slaEval.IsOverdue,
                    IsDueSoonSla = slaEval.IsDueSoon,
                    IsUrgent = isUrgent
                });
            }
        }

        var orderedFocusCases = focusCandidates
            .OrderByDescending(f => f.IsOverdueSla)
            .ThenByDescending(f => f.OverdueDays)
            .ThenByDescending(f => f.IsDueSoonSla)
            .ThenByDescending(f => f.IsUrgent)
            .ThenBy(f => f.EffectiveDate ?? DateTime.MaxValue)
            .ThenBy(f => f.CaseId)
            .Take(MaxExecutiveFocusCasesCount)
            .ToList();

        // Status breakdown (all 4 canonical statuses + any unexpected legacy status if present)
        var statusBreakdown = new List<MonthlyBreakdownRow>();
        var overallStatusLookup = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [CaseStatuses.New] = dashboardStats.NewCases,
            [CaseStatuses.InProgress] = dashboardStats.InProgressCases,
            [CaseStatuses.Solved] = dashboardStats.SolvedCases,
            [CaseStatuses.Closed] = dashboardStats.ClosedCases
        };

        var monthlyStatusCounts = monthReceivedRows
            .GroupBy(r => r.Status?.Trim() ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        int coveredMonthlyStatus = 0;
        foreach (var status in CaseStatuses.All)
        {
            int monthlyStatusCount = monthlyStatusCounts.GetValueOrDefault(status);
            coveredMonthlyStatus += monthlyStatusCount;
            statusBreakdown.Add(new MonthlyBreakdownRow
            {
                Label = status,
                MonthlyCount = monthlyStatusCount,
                MonthlyPercent = ComputePercent(monthlyStatusCount, receivedCount),
                OverallOrActiveCount = overallStatusLookup.GetValueOrDefault(status)
            });
        }

        if (coveredMonthlyStatus < receivedCount)
        {
            int otherCount = receivedCount - coveredMonthlyStatus;
            statusBreakdown.Add(new MonthlyBreakdownRow
            {
                Label = "أخرى",
                MonthlyCount = otherCount,
                MonthlyPercent = ComputePercent(otherCount, receivedCount),
                OverallOrActiveCount = Math.Max(0, dashboardStats.TotalCases - (dashboardStats.NewCases + dashboardStats.InProgressCases + dashboardStats.SolvedCases + dashboardStats.ClosedCases))
            });
        }

        // Priority breakdown (Urgent -> Medium -> Normal)
        var activePriorityCounts = activeRows
            .GroupBy(r => CasePriorities.Normalize(r.Priority), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var monthlyPriorityCounts = monthReceivedRows
            .GroupBy(r => CasePriorities.Normalize(r.Priority), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var priorityBreakdown = CasePriorities.All
            .OrderBy(CasePriorities.GetSortOrder)
            .Select(priority =>
            {
                int mCount = monthlyPriorityCounts.GetValueOrDefault(priority);
                return new MonthlyBreakdownRow
                {
                    Label = priority,
                    MonthlyCount = mCount,
                    MonthlyPercent = ComputePercent(mCount, receivedCount),
                    OverallOrActiveCount = activePriorityCounts.GetValueOrDefault(priority)
                };
            })
            .ToList();

        // Category SLA breakdown
        var categoryBreakdown = categoryAcc.Values
            .Select(c => new MonthlyCategorySlaRow
            {
                CategoryId = c.CategoryId,
                CategoryName = c.CategoryName,
                ReceivedInMonthCount = c.ReceivedInMonth,
                ResolvedInMonthCount = c.ResolvedInMonth,
                ActiveBacklogCount = c.ActiveBacklog,
                SlaTargetDays = c.SlaTargetDays,
                ActiveSlaEvaluatedCount = c.ActiveSlaEvaluated,
                OverdueSlaCount = c.OverdueSla,
                SlaCompliancePercent = c.ActiveSlaEvaluated > 0
                    ? Math.Round((double)(c.ActiveSlaEvaluated - c.OverdueSla) / c.ActiveSlaEvaluated * 100.0, 1)
                    : (double?)null
            })
            .OrderByDescending(c => c.ReceivedInMonthCount)
            .ThenByDescending(c => c.ActiveBacklogCount)
            .ThenBy(c => c.CategoryName, StringComparer.Ordinal)
            .ToList();

        // Employee performance breakdown
        var employeePerformance = employeeAcc.Values
            .Select(e => new MonthlyEmployeePerformanceRow
            {
                EmployeeId = e.EmployeeId,
                EmployeeName = e.EmployeeName,
                AssignedInMonthCount = e.AssignedInMonth,
                ResolvedInMonthCount = e.ResolvedInMonth,
                ActiveOpenCount = e.ActiveOpen,
                OverdueSlaCount = e.OverdueSla
            })
            .OrderByDescending(e => e.AssignedInMonthCount)
            .ThenByDescending(e => e.ActiveOpenCount)
            .ThenBy(e => e.EmployeeName, StringComparer.Ordinal)
            .ToList();

        // Chronological details list of complaints belonging to the selected month
        var monthlyCases = new List<MonthlyReportCaseItem>();
        if (request.IncludeCaseDetails)
        {
            monthlyCases = monthReceivedRows
                .Select(r =>
                {
                    var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(r.ReceivedDate, r.CreatedDate);
                    var slaEval = CaseSlaHelper.Evaluate(r.Status, r.ReceivedDate, r.CreatedDate, r.CategorySlaTargetDays, today);
                    var slaText = !string.IsNullOrWhiteSpace(slaEval.BadgeText)
                        ? slaEval.BadgeText
                        : slaEval.DetailText;

                    return new MonthlyReportCaseItem
                    {
                        CaseId = r.Id,
                        CaseNumber = FormatCaseNumber(r.CaseNumber, r.Id),
                        CustomerName = r.CustomerName ?? string.Empty,
                        SubscriberNumber = r.SubscriberNumber,
                        Phone = r.Phone,
                        Title = r.Title ?? string.Empty,
                        Address = r.Address,
                        CategoryName = NormalizeGroupLabel(r.CategoryName, "غير مصنف"),
                        Status = r.Status?.Trim() ?? string.Empty,
                        Priority = CasePriorities.Normalize(r.Priority),
                        ResponsibleEmployeeName = NormalizeGroupLabel(r.ResponsibleEmployeeName, "غير محدد"),
                        ReceivedDate = r.ReceivedDate,
                        CreatedDate = r.CreatedDate,
                        EffectiveDate = effectiveDate,
                        SolvedDate = r.SolvedDate,
                        SlaStatusLabel = slaText,
                        DebtAmount = r.DebtAmount
                    };
                })
                .OrderBy(c => c.EffectiveDate ?? DateTime.MaxValue)
                .ThenBy(c => c.CaseId)
                .ToList();
        }

        var preparedByName = !string.IsNullOrWhiteSpace(_currentUserSession?.CurrentUser?.Name)
            ? _currentUserSession.CurrentUser.Name.Trim()
            : "النظام";

        return new MonthlyManagementReportData
        {
            Year = request.Year,
            Month = request.Month,
            PeriodStart = monthStart,
            PeriodEndExclusive = nextMonthStart,
            GeneratedAt = generatedAt,
            PreparedByName = preparedByName,
            IncludeCaseDetails = request.IncludeCaseDetails,
            IncludePreviousMonthComparison = request.IncludePreviousMonthComparison,
            ExecutiveKpis = new MonthlyExecutiveKpis
            {
                ReceivedInMonthCount = receivedCount,
                ResolvedInMonthCount = resolvedCount,
                MonthlyResolutionRatePercent = monthlyResolutionRate,
                OverallResolutionRatePercent = overallResolutionRate,
                MonthlyAverageResolutionDays = monthlyAverageResolutionDays,
                CaseActionsInMonthCount = caseActionsInMonthCount,
                ReceivedMoM = receivedMoM,
                ResolvedMoM = resolvedMoM
            },
            DashboardSnapshot = new MonthlyDashboardSnapshot
            {
                TotalCases = dashboardStats.TotalCases,
                ActiveCases = dashboardStats.ActiveCases,
                NewCases = dashboardStats.NewCases,
                InProgressCases = dashboardStats.InProgressCases,
                SolvedCases = dashboardStats.SolvedCases,
                ClosedCases = dashboardStats.ClosedCases,
                UrgentActiveCases = urgentActiveCount,
                CasesThisMonth = dashboardStats.CasesThisMonth,
                CasesThisYear = dashboardStats.CasesThisYear,
                OverdueSlaCasesCount = dashboardStats.OverdueSlaCasesCount,
                DueSoonSlaCasesCount = dashboardStats.DueSoonSlaCasesCount,
                OnTrackSlaCasesCount = onTrackSlaCount,
                PendingReplyCorrespondencesCount = dashboardStats.PendingReplyCorrespondencesCount,
                OverdueExpectedReplyCorrespondencesCount = dashboardStats.OverdueExpectedReplyCorrespondencesCount,
                OverallAverageResolutionDays = dashboardStats.AverageResolutionTime,
                ActiveCasesUnderOneYear = dashboardStats.ActiveCasesUnderOneYear,
                ActiveCasesOneToThreeYears = dashboardStats.ActiveCasesOneToThreeYears,
                ActiveCasesThreeToFiveYears = dashboardStats.ActiveCasesThreeToFiveYears,
                ActiveCasesOverFiveYears = dashboardStats.ActiveCasesOverFiveYears,
                ActiveCasesUnknownAge = dashboardStats.ActiveCasesUnknownAge,
                TotalAttachments = dashboardStats.TotalAttachments,
                TotalCorrespondences = dashboardStats.TotalCorrespondences,
                TotalCustomers = dashboardStats.TotalCustomers,
                MostCommonCategory = dashboardStats.MostCommonCategory ?? string.Empty,
                MostActiveEmployee = dashboardStats.MostActiveEmployee ?? string.Empty,
                LastCaseDate = dashboardStats.LastCaseDate
            },
            StatusBreakdown = statusBreakdown,
            PriorityBreakdown = priorityBreakdown,
            CategoryBreakdown = categoryBreakdown,
            EmployeePerformance = employeePerformance,
            CorrespondencesSummary = new MonthlyCorrespondencesSummary
            {
                SentInMonthCount = monthCorrespondences.Count,
                AwaitingReplyInMonthCount = monthCorrAwaitingReply,
                OverdueReplyInMonthCount = monthCorrOverdueReply,
                OverallPendingReplyCount = dashboardStats.PendingReplyCorrespondencesCount,
                OverallOverdueReplyCount = dashboardStats.OverdueExpectedReplyCorrespondencesCount
            },
            UrgentAndOverdueFocusCases = orderedFocusCases,
            MonthlyCases = monthlyCases
        };
    }


    private async Task TryLogMonthlyReportAuditAsync(
        string exportType,
        string formatLabel,
        MonthlyManagementReportData data,
        string filePath)
    {
        try
        {
            await CaseAuditSerializer.LogSystemAuditAsync(
                _contextFactory,
                sharedContext: null,
                _currentUserSession,
                _timeProvider,
                actionType: "تصدير تقرير إداري شهري",
                actionDescription: $"تم تصدير التقرير الإداري الشهري لفترة {data.PeriodArabicLabel} بصيغة {formatLabel}",
                oldValues: null,
                newValues: new
                {
                    ExportType = exportType,
                    ReportYear = data.Year,
                    ReportMonth = data.Month,
                    ReportPeriod = data.PeriodIsoCode,
                    MonthlyCasesCount = data.ExecutiveKpis.ReceivedInMonthCount,
                    FileName = Path.GetFileName(filePath)
                });
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Non-fatal failure recording monthly report audit log: {ex.Message}");
        }
    }

    private static MonthlyDeltaMetric BuildDeltaMetric(int current, int previous)
    {
        int delta = current - previous;
        double? percentChange = previous > 0
            ? Math.Round((double)delta / previous * 100.0, 1)
            : (double?)null;
        return new MonthlyDeltaMetric(current, previous, delta, percentChange);
    }

    private static double ComputePercent(int part, int total) =>
        total > 0 ? Math.Round((double)part / total * 100.0, 1) : 0.0;

    private static string NormalizeGroupLabel(string? raw, string fallback) =>
        string.IsNullOrWhiteSpace(raw) ? fallback : raw.Trim();

    private static string FormatCaseNumber(string? caseNumber, int id) =>
        !string.IsNullOrWhiteSpace(caseNumber)
            ? caseNumber.Trim()
            : string.Create(CultureInfo.InvariantCulture, $"#{id}");

    private static string FormatInt(int value) =>
        value.ToString(CultureInfo.InvariantCulture);

    private static string FormatPercentValue(double value) =>
        string.Create(CultureInfo.InvariantCulture, $"{value:F1}%");

    private static string FormatDays(double value) =>
        value > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{value:F1} يوم")
            : "غير متوفر";

    private static string EnsureXlsxExtension(string filePath) =>
        string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : filePath + ".xlsx";

    private sealed class CategoryAccumulator
    {
        public CategoryAccumulator(int? categoryId, string categoryName, int? slaTargetDays)
        {
            CategoryId = categoryId;
            CategoryName = categoryName;
            SlaTargetDays = slaTargetDays;
        }

        public int? CategoryId { get; }
        public string CategoryName { get; }
        public int? SlaTargetDays { get; set; }
        public int ReceivedInMonth { get; set; }
        public int ResolvedInMonth { get; set; }
        public int ActiveBacklog { get; set; }
        public int ActiveSlaEvaluated { get; set; }
        public int OverdueSla { get; set; }
    }

    private sealed class EmployeeAccumulator
    {
        public EmployeeAccumulator(int? employeeId, string employeeName)
        {
            EmployeeId = employeeId;
            EmployeeName = employeeName;
        }

        public int? EmployeeId { get; }
        public string EmployeeName { get; }
        public int AssignedInMonth { get; set; }
        public int ResolvedInMonth { get; set; }
        public int ActiveOpen { get; set; }
        public int OverdueSla { get; set; }
    }
}
