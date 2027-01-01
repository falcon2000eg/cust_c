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
public sealed class MonthlyManagementReportService : IMonthlyManagementReportService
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

    public async Task<string> ExportMonthlyReportToWordAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = WordRtlDocumentBuilder.EnsureDocxExtension(outputPath);
        int totalSteps = 5 + (data.IncludeCaseDetails ? Math.Max(1, data.MonthlyCases.Count) : 0);

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز التقرير الإداري الشهري بصيغة Word...",
                IsIndeterminate = false
            });

            var reportTitle = $"التقرير الإداري الشهري للشكاوى — {data.PeriodArabicLabel}";
            var periodEndInclusive = data.PeriodEndExclusive.AddDays(-1);
            var subtitle =
                $"الفترة: {DateDisplayFormatter.FormatDate(data.PeriodStart)} إلى {DateDisplayFormatter.FormatDate(periodEndInclusive)}   |   " +
                $"تاريخ الإصدار: {DateDisplayFormatter.FormatDate(data.GeneratedAt)}   |   " +
                $"أُعدّ بواسطة: {WordRtlDocumentBuilder.SafeText(data.PreparedByName, "النظام")}";

            WordRtlDocumentBuilder.WriteAtomicDocx(resolvedPath, doc =>
            {
                var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(
                    doc,
                    headerTitle: reportTitle,
                    generatedAt: data.GeneratedAt,
                    landscape: true);

                // Top Executive Banner
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBannerParagraph(
                    title: reportTitle,
                    subtitle: subtitle));

                // Section 1: Executive KPI Summary (Selected Month + MoM)
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"أولاً: الملخص التنفيذي ومؤشرات شهر {data.PeriodArabicLabel}"));

                var execTable = WordRtlDocumentBuilder.CreateRtlTable();
                bool showMoM = data.IncludePreviousMonthComparison &&
                               data.ExecutiveKpis.ReceivedMoM != null &&
                               data.ExecutiveKpis.ResolvedMoM != null;

                if (showMoM)
                {
                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("المؤشر التنفيذي", widthPct: 40, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الشهر المحدد", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الشهر السابق", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الفرق العددي", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة التغير", widthPct: 15, isHeader: true)));

                    var recMom = data.ExecutiveKpis.ReceivedMoM!;
                    var resMom = data.ExecutiveKpis.ResolvedMoM!;

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الشكاوى الواردة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(recMom.CurrentCount), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(recMom.PreviousCount), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(recMom.FormattedDelta, widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(recMom.FormattedPercentChange, widthPct: 15, isLtr: true, centered: true)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الشكاوى المحلولة / المغلقة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(resMom.CurrentCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(resMom.PreviousCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(resMom.FormattedDelta, widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(resMom.FormattedPercentChange, widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الإنجاز إلى الوارد خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatPercentValue(data.ExecutiveKpis.MonthlyResolutionRatePercent), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell("متوسط زمن الحل (الشهر)", widthPct: 15, isLabel: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatDays(data.ExecutiveKpis.MonthlyAverageResolutionDays), widthPct: 30, isLtr: false, centered: true, gridSpan: 2)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الإجراءات الزمنية المسجلة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(data.ExecutiveKpis.CaseActionsInMonthCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الإنجاز الإجمالية", widthPct: 15, isLabel: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatPercentValue(data.ExecutiveKpis.OverallResolutionRatePercent), widthPct: 30, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg, gridSpan: 2)));
                }
                else
                {
                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("المؤشر التنفيذي", widthPct: 65, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("القيمة", widthPct: 35, isHeader: true)));

                    AppendTwoColRow(execTable, "الشكاوى الواردة خلال الشهر", FormatInt(data.ExecutiveKpis.ReceivedInMonthCount), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "الشكاوى المحلولة / المغلقة خلال الشهر", FormatInt(data.ExecutiveKpis.ResolvedInMonthCount), isLtrValue: true, zebra: true);
                    AppendTwoColRow(execTable, "نسبة الإنجاز إلى الوارد خلال الشهر", FormatPercentValue(data.ExecutiveKpis.MonthlyResolutionRatePercent), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "متوسط زمن الحل للشكاوى المحلولة خلال الشهر", FormatDays(data.ExecutiveKpis.MonthlyAverageResolutionDays), isLtrValue: false, zebra: true);
                    AppendTwoColRow(execTable, "الإجراءات الزمنية المسجلة خلال الشهر", FormatInt(data.ExecutiveKpis.CaseActionsInMonthCount), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "نسبة الإنجاز الإجمالية في النظام", FormatPercentValue(data.ExecutiveKpis.OverallResolutionRatePercent), isLtrValue: true, zebra: true);
                }

                WordRtlDocumentBuilder.AppendToBody(body, execTable);

                // Overall Active Snapshot (Dashboard Reconciliation)
                var snap = data.DashboardSnapshot;
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "ثانياً: الرصيد العام النشط ومؤشرات المطابقة مع لوحة التحكم"));

                var snapTable = WordRtlDocumentBuilder.CreateRtlTable();
                snapTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("إجمالي الشكاوى", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("عاجلة نشطة", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("متأخرة عن SLA", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("قريبة انتهاء SLA", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("مراسلات منتظرة", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("ردود متأخرة", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("متوسط الحل العام", widthPct: 13, isHeader: true)));

                snapTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.TotalCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.ActiveCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.UrgentActiveCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.OverdueSlaCasesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.DueSoonSlaCasesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.PendingReplyCorrespondencesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.OverdueExpectedReplyCorrespondencesCount), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDays(snap.OverallAverageResolutionDays), widthPct: 13, isLtr: false, centered: true, halfPoints: 19)));

                WordRtlDocumentBuilder.AppendToBody(body, snapTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جداول الحالة والأولوية...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 3: Status & Priority Breakdown
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "ثالثاً: توزيع شكاوى الشهر حسب الحالة والأولوية"));

                var statusPriorityTable = WordRtlDocumentBuilder.CreateRtlTable();
                statusPriorityTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("حالة الشكوى", widthPct: 20, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("وارد الشهر", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("الإجمالي العام", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 20, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("وارد الشهر", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 10, isHeader: true)));

                int maxSpRows = Math.Max(data.StatusBreakdown.Count, data.PriorityBreakdown.Count);
                for (int i = 0; i < maxSpRows; i++)
                {
                    var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                    var hasSt = i < data.StatusBreakdown.Count;
                    var hasPr = i < data.PriorityBreakdown.Count;

                    statusPriorityTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? data.StatusBreakdown[i].Label : string.Empty, widthPct: 20, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatInt(data.StatusBreakdown[i].MonthlyCount) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatPercentValue(data.StatusBreakdown[i].MonthlyPercent) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatInt(data.StatusBreakdown[i].OverallOrActiveCount) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? data.PriorityBreakdown[i].Label : string.Empty, widthPct: 20, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatInt(data.PriorityBreakdown[i].MonthlyCount) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatPercentValue(data.PriorityBreakdown[i].MonthlyPercent) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatInt(data.PriorityBreakdown[i].OverallOrActiveCount) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, statusPriorityTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جدول التصنيفات ومؤشرات SLA...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 4: Category & SLA Compliance
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "رابعاً: توزيع الشكاوى والالتزام بمهلة الاستجابة (SLA) حسب التصنيف"));

                if (data.CategoryBreakdown.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد بيانات تصنيفات نشطة أو مسجلة خلال هذه الفترة.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var catTable = WordRtlDocumentBuilder.CreateRtlTable();
                    catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("تصنيف الشكوى", widthPct: 28, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الوارد خلال الشهر", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المحلولة خلال الشهر", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("مهلة SLA (أيام)", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المتأخرة عن SLA", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الالتزام", widthPct: 12, isHeader: true)));

                    for (int i = 0; i < data.CategoryBreakdown.Count; i++)
                    {
                        var row = data.CategoryBreakdown[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(row.CategoryName, widthPct: 28, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ReceivedInMonthCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ResolvedInMonthCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ActiveBacklogCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(row.SlaTargetDays.HasValue ? FormatInt(row.SlaTargetDays.Value) : "—", widthPct: 12, isLtr: row.SlaTargetDays.HasValue, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.OverdueSlaCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(row.SlaCompliancePercent.HasValue ? FormatPercentValue(row.SlaCompliancePercent.Value) : "—", widthPct: 12, isLtr: row.SlaCompliancePercent.HasValue, centered: true, backgroundHex: bg)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, catTable);
                }

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 3,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جدول أداء الموظفين والمراسلات...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 5: Employee Performance
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "خامساً: أداء الموظفين المسؤولين عن الشكاوى"));

                if (data.EmployeePerformance.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد شكاوى مسندة خلال هذه الفترة أو ضمن الرصيد النشط.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var empTable = WordRtlDocumentBuilder.CreateRtlTable();
                    empTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("الموظف المسؤول", widthPct: 36, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المسندة خلال الشهر", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المحلولة خلال الشهر", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المتأخرة عن SLA", widthPct: 16, isHeader: true)));

                    for (int i = 0; i < data.EmployeePerformance.Count; i++)
                    {
                        var emp = data.EmployeePerformance[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        empTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(emp.EmployeeName, widthPct: 36, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.AssignedInMonthCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.ResolvedInMonthCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.ActiveOpenCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.OverdueSlaCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, empTable);
                }

                // Section 6: Correspondences & Active Aging Summary
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "سادساً: ملخص المراسلات وشرائح عمر الشكاوى النشطة"));

                var corrAgeTable = WordRtlDocumentBuilder.CreateRtlTable();
                corrAgeTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("مؤشر المراسلات", widthPct: 34, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("العدد", widthPct: 16, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("شريحة عمر الشكاوى النشطة", widthPct: 34, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("العدد", widthPct: 16, isHeader: true)));

                var corrMetrics = new (string Label, int Count)[]
                {
                    ("المراسلات الصادرة/المسجلة خلال الشهر", data.CorrespondencesSummary.SentInMonthCount),
                    ("مراسلات الشهر بانتظار الرد", data.CorrespondencesSummary.AwaitingReplyInMonthCount),
                    ("مراسلات الشهر المتأخرة عن الموعد", data.CorrespondencesSummary.OverdueReplyInMonthCount),
                    ("إجمالي المراسلات بانتظار الرد (النظام)", data.CorrespondencesSummary.OverallPendingReplyCount),
                    ("إجمالي المراسلات المتأخرة عن الموعد (النظام)", data.CorrespondencesSummary.OverallOverdueReplyCount)
                };

                var agingMetrics = new (string Label, int Count)[]
                {
                    (CaseAgingHelper.UnderOneYear, snap.ActiveCasesUnderOneYear),
                    (CaseAgingHelper.OneToThreeYears, snap.ActiveCasesOneToThreeYears),
                    (CaseAgingHelper.ThreeToFiveYears, snap.ActiveCasesThreeToFiveYears),
                    (CaseAgingHelper.OverFiveYears, snap.ActiveCasesOverFiveYears),
                    ("إجمالي الشكاوى النشطة", snap.ActiveCases)
                };

                for (int i = 0; i < corrMetrics.Length; i++)
                {
                    var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                    corrAgeTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell(corrMetrics[i].Label, widthPct: 34, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(corrMetrics[i].Count), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(agingMetrics[i].Label, widthPct: 34, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(agingMetrics[i].Count), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, corrAgeTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 4,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة قائمة الشكاوى العاجلة والمتأخرة عن SLA...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 7: Active Urgent / Overdue SLA Executive Focus List
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"سابعاً: الشكاوى النشطة ذات الأولوية والمتأخرة عن SLA ({data.UrgentAndOverdueFocusCases.Count.ToString(CultureInfo.InvariantCulture)})"));

                if (data.UrgentAndOverdueFocusCases.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد شكاوى نشطة عاجلة أو متأخرة عن مهلة الاستجابة (SLA) حالياً.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var focusTable = WordRtlDocumentBuilder.CreateRtlTable();
                    focusTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 19, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("التصنيف", widthPct: 10, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 8, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المسؤول", widthPct: 10, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("حالة SLA", widthPct: 10, isHeader: true)));

                    for (int i = 0; i < data.UrgentAndOverdueFocusCases.Count; i++)
                    {
                        var item = data.UrgentAndOverdueFocusCases[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                        var subDisplay = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                        var hasSub = !string.IsNullOrWhiteSpace(subDisplay);

                        focusTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(item.CaseNumber, widthPct: 12, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.CustomerName), widthPct: 15, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(hasSub ? subDisplay : "—", widthPct: 16, isLtr: hasSub, centered: true, backgroundHex: bg, halfPoints: 17, fontName: hasSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Title), widthPct: 19, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.CategoryName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.Priority, widthPct: 8, centered: true, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.ResponsibleEmployeeName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.SlaStatusLabel), widthPct: 10, centered: true, backgroundHex: bg, halfPoints: 17)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, focusTable);
                }

                // Section 8: Optional Monthly Complaints Appendix
                if (data.IncludeCaseDetails)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                        $"ثامناً: ملحق شكاوى شهر {data.PeriodArabicLabel} ({data.MonthlyCases.Count.ToString(CultureInfo.InvariantCulture)})"));

                    if (data.MonthlyCases.Count == 0)
                    {
                        WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                            $"لا توجد شكاوى مسجلة خلال شهر {data.PeriodArabicLabel}.",
                            colorHex: WordRtlDocumentBuilder.ColorMuted,
                            centered: true));
                    }
                    else
                    {
                        var casesTable = WordRtlDocumentBuilder.CreateRtlTable();
                        casesTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: true,
                            WordRtlDocumentBuilder.CreateTableCell("#", widthPct: 4, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 11, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 14, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 15, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 18, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("التصنيف", widthPct: 10, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("حالة الشكوى", widthPct: 9, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 8, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("التاريخ", widthPct: 11, isHeader: true)));

                        for (int i = 0; i < data.MonthlyCases.Count; i++)
                        {
                            if ((i % 50) == 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                progress?.Report(new ExportProgressInfo
                                {
                                    ProcessedRows = 5 + i,
                                    TotalRows = totalSteps,
                                    StageMessage = "جاري كتابة ملحق شكاوى الشهر في Word...",
                                    IsIndeterminate = false
                                });
                            }

                            var item = data.MonthlyCases[i];
                            var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                            var subDisplay = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                            var hasSub = !string.IsNullOrWhiteSpace(subDisplay);

                            casesTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                                isHeader: false,
                                WordRtlDocumentBuilder.CreateTableCell((i + 1).ToString(CultureInfo.InvariantCulture), widthPct: 4, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.CaseNumber, widthPct: 11, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                                WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.CustomerName), widthPct: 14, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(hasSub ? subDisplay : "—", widthPct: 15, isLtr: hasSub, centered: true, backgroundHex: bg, halfPoints: 17, fontName: hasSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                                WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Title), widthPct: 18, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.CategoryName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.Status, widthPct: 9, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.Priority, widthPct: 8, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(DateDisplayFormatter.FormatDate(item.EffectiveDate, "—"), widthPct: 11, isLtr: item.EffectiveDate.HasValue, centered: true, backgroundHex: bg, halfPoints: 17)));
                        }

                        WordRtlDocumentBuilder.AppendToBody(body, casesTable);
                    }
                }
            }, cancellationToken);

            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = totalSteps,
                TotalRows = totalSteps,
                StageMessage = "اكتمل تصدير التقرير الإداري الشهري (Word) بنجاح",
                IsIndeterminate = false
            });
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogMonthlyReportAuditAsync("MonthlyReportWord", "Word", data, resolvedPath);
        return resolvedPath;
    }

    public async Task<string> ExportMonthlyReportToExcelAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = EnsureXlsxExtension(outputPath);
        int totalSteps = 4 + Math.Max(1, data.MonthlyCases.Count);

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز مصنف التقرير الإداري الشهري (Excel)...",
                IsIndeterminate = false
            });

            var targetFullPath = Path.GetFullPath(resolvedPath);
            var tempPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(targetFullPath);
            bool movedToTarget = false;

            try
            {
                using var workbook = new XLWorkbook();

                // Create all 4 RTL sheets in canonical executive tab order
                var summarySheet = workbook.Worksheets.Add(ExecutiveSummarySheetName);
                var categorySheet = workbook.Worksheets.Add(CategoriesSlaSheetName);
                var employeeSheet = workbook.Worksheets.Add(EmployeePerformanceSheetName);
                var casesSheet = workbook.Worksheets.Add(MonthlyCasesSheetName);

                // Write detail & breakdown sheets first so summary formulas can validate exact row ranges
                int categoryLastDataRow = WriteCategoriesSlaWorksheet(categorySheet, data, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة أداء الموظفين...",
                    IsIndeterminate = false
                });

                int employeeLastDataRow = WriteEmployeePerformanceWorksheet(employeeSheet, data, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة شكاوى الشهر...",
                    IsIndeterminate = false
                });

                int casesLastDataRow = WriteMonthlyCasesWorksheet(casesSheet, data, progress, totalSteps, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 3 + data.MonthlyCases.Count,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة الملخص التنفيذي والمعادلات...",
                    IsIndeterminate = false
                });

                WriteExecutiveSummaryWorksheet(
                    summarySheet,
                    data,
                    categoryLastDataRow,
                    employeeLastDataRow,
                    casesLastDataRow);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps,
                    TotalRows = totalSteps,
                    StageMessage = "جاري حفظ وضغط ملف Excel...",
                    IsIndeterminate = true
                });

                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps,
                    TotalRows = totalSteps,
                    StageMessage = "اكتمل تصدير التقرير الإداري الشهري (Excel) بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    WordRtlDocumentBuilder.TryDeleteFileQuietly(tempPath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogMonthlyReportAuditAsync("MonthlyReportExcel", "Excel", data, resolvedPath);
        return resolvedPath;
    }

    private static int WriteCategoriesSlaWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        string[] headers =
        {
            "تصنيف الشكوى",
            "الوارد خلال الشهر",
            "المحلولة خلال الشهر",
            "النشطة حالياً",
            "مهلة SLA (أيام)",
            "المتأخرة عن SLA",
            "نسبة الالتزام بـ SLA"
        };

        WriteWorksheetHeaderRow(sheet, headers);

        int count = data.CategoryBreakdown.Count;
        int lastDataRow;
        if (count == 0)
        {
            int r = 2;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "لا توجد تصنيفات بها نشاط خلال هذه الفترة");
            sheet.Cell(r, 2).Value = 0;
            sheet.Cell(r, 3).Value = 0;
            sheet.Cell(r, 4).Value = 0;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
            sheet.Cell(r, 6).Value = 0;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), "—");
            StyleBreakdownRow(sheet, r, 7, isZebra: false, numericCols: new[] { 2, 3, 4, 6 });
            lastDataRow = 2;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = data.CategoryBreakdown[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.CategoryName);
                sheet.Cell(r, 2).Value = item.ReceivedInMonthCount;
                sheet.Cell(r, 3).Value = item.ResolvedInMonthCount;
                sheet.Cell(r, 4).Value = item.ActiveBacklogCount;
                if (item.SlaTargetDays.HasValue)
                {
                    sheet.Cell(r, 5).Value = item.SlaTargetDays.Value;
                    sheet.Cell(r, 5).Style.NumberFormat.Format = "#,##0";
                }
                else
                {
                    CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
                }

                sheet.Cell(r, 6).Value = item.OverdueSlaCount;
                if (item.SlaCompliancePercent.HasValue)
                {
                    sheet.Cell(r, 7).Value = item.SlaCompliancePercent.Value / 100.0;
                    sheet.Cell(r, 7).Style.NumberFormat.Format = "0.0%";
                }
                else
                {
                    CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), "—");
                }

                StyleBreakdownRow(sheet, r, 7, isZebra: i % 2 == 1, numericCols: new[] { 2, 3, 4, 6 });
            }

            lastDataRow = count + 1;
        }

        // Totals Row with canonical English SUM formulas
        int totalRow = lastDataRow + 1;
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 1), "الإجمالي");
        sheet.Cell(totalRow, 2).FormulaA1 = $"SUM(B2:B{lastDataRow})";
        sheet.Cell(totalRow, 3).FormulaA1 = $"SUM(C2:C{lastDataRow})";
        sheet.Cell(totalRow, 4).FormulaA1 = $"SUM(D2:D{lastDataRow})";
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 5), "—");
        sheet.Cell(totalRow, 6).FormulaA1 = $"SUM(F2:F{lastDataRow})";
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 7), "—");
        StyleTotalsRow(sheet, totalRow, 7, numericCols: new[] { 2, 3, 4, 6 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 30;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 18;
        sheet.Column(4).Width = 16;
        sheet.Column(5).Width = 16;
        sheet.Column(6).Width = 18;
        sheet.Column(7).Width = 18;

        return count > 0 ? lastDataRow : 0;
    }

    private static int WriteEmployeePerformanceWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        string[] headers =
        {
            "الموظف المسؤول",
            "المسندة خلال الشهر",
            "المحلولة خلال الشهر",
            "النشطة حالياً",
            "المتأخرة عن SLA"
        };

        WriteWorksheetHeaderRow(sheet, headers);

        int count = data.EmployeePerformance.Count;
        int lastDataRow;
        if (count == 0)
        {
            int r = 2;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "لا توجد بيانات موظفين خلال هذه الفترة");
            sheet.Cell(r, 2).Value = 0;
            sheet.Cell(r, 3).Value = 0;
            sheet.Cell(r, 4).Value = 0;
            sheet.Cell(r, 5).Value = 0;
            StyleBreakdownRow(sheet, r, 5, isZebra: false, numericCols: new[] { 2, 3, 4, 5 });
            lastDataRow = 2;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = data.EmployeePerformance[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.EmployeeName);
                sheet.Cell(r, 2).Value = item.AssignedInMonthCount;
                sheet.Cell(r, 3).Value = item.ResolvedInMonthCount;
                sheet.Cell(r, 4).Value = item.ActiveOpenCount;
                sheet.Cell(r, 5).Value = item.OverdueSlaCount;
                StyleBreakdownRow(sheet, r, 5, isZebra: i % 2 == 1, numericCols: new[] { 2, 3, 4, 5 });
            }

            lastDataRow = count + 1;
        }

        int totalRow = lastDataRow + 1;
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 1), "الإجمالي");
        sheet.Cell(totalRow, 2).FormulaA1 = $"SUM(B2:B{lastDataRow})";
        sheet.Cell(totalRow, 3).FormulaA1 = $"SUM(C2:C{lastDataRow})";
        sheet.Cell(totalRow, 4).FormulaA1 = $"SUM(D2:D{lastDataRow})";
        sheet.Cell(totalRow, 5).FormulaA1 = $"SUM(E2:E{lastDataRow})";
        StyleTotalsRow(sheet, totalRow, 5, numericCols: new[] { 2, 3, 4, 5 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 32;
        sheet.Column(2).Width = 20;
        sheet.Column(3).Width = 20;
        sheet.Column(4).Width = 18;
        sheet.Column(5).Width = 18;

        return count > 0 ? lastDataRow : 0;
    }

    private static int WriteMonthlyCasesWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        IProgress<ExportProgressInfo>? progress,
        int totalSteps,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        WriteWorksheetHeaderRow(sheet, MonthlyCasesExcelHeaders);

        int colCount = MonthlyCasesExcelHeaders.Length;
        int totalRows = data.MonthlyCases.Count;

        if (totalRows > 0)
        {
            var dataRange = sheet.Range(2, 1, totalRows + 1, colCount);
            dataRange.Style.NumberFormat.Format = "@";
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");

            int[] centeredCols = { 1, 3, 4, 6, 7, 9, 10, 11, 12 };
            foreach (int c in centeredCols)
            {
                sheet.Range(2, c, totalRows + 1, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            // WrapText for Complaint Subject & Residential Address
            sheet.Range(2, 13, totalRows + 1, 14).Style.Alignment.WrapText = true;

            for (int i = 0; i < totalRows; i++)
            {
                if ((i % 100) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = 2 + i,
                        TotalRows = totalSteps,
                        StageMessage = "جاري كتابة صفوف ورقة شكاوى الشهر...",
                        IsIndeterminate = false
                    });
                }

                var item = data.MonthlyCases[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.CaseNumber);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 2), item.CustomerName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), item.Phone ?? string.Empty);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), item.CategoryName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 6), item.Status);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), item.Priority);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 8), item.ResponsibleEmployeeName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 9), DateDisplayFormatter.FormatDate(item.ReceivedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 10), DateDisplayFormatter.FormatDate(item.CreatedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 11), DateDisplayFormatter.FormatDate(item.SolvedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 12), item.SlaStatusLabel);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 13), item.Title);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 14), item.Address ?? string.Empty);

                sheet.Row(r).Height = ExcelDataRowHeight;
                if (i % 2 == 1)
                {
                    sheet.Range(r, 1, r, colCount).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
                }
            }
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, Math.Max(1, totalRows + 1), colCount).SetAutoFilter();

        double[] boundedWidths = { 16, 24, 24, 16, 20, 14, 12, 22, 14, 14, 14, 18, 34, 30 };
        for (int c = 1; c <= colCount; c++)
        {
            sheet.Column(c).Width = Math.Clamp(boundedWidths[c - 1], MinExcelColumnWidth, MaxExcelColumnWidth);
        }

        return totalRows > 0 ? totalRows + 1 : 0;
    }

    private static void WriteExecutiveSummaryWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        int categoryLastDataRow,
        int employeeLastDataRow,
        int casesLastDataRow)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        var catRef = $"'{CategoriesSlaSheetName}'";
        var empRef = $"'{EmployeePerformanceSheetName}'";
        var casesRef = $"'{MonthlyCasesSheetName}'";

        // Banner (Row 1)
        sheet.Range(1, 1, 1, 5).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(1, 1), $"التقرير الإداري الشهري للشكاوى — {data.PeriodArabicLabel}");
        var banner = sheet.Range(1, 1, 1, 5);
        banner.Style.Font.Bold = true;
        banner.Style.Font.FontSize = 14;
        banner.Style.Font.FontColor = XLColor.White;
        banner.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F294A");
        banner.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        banner.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Row(1).Height = 32;

        // Metadata (Rows 2-3)
        var periodEndInclusive = data.PeriodEndExclusive.AddDays(-1);
        sheet.Cell(2, 1).Value = "فترة التقرير";
        sheet.Cell(2, 1).Style.Font.Bold = true;
        sheet.Range(2, 2, 2, 3).Merge();
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(2, 2),
            $"{DateDisplayFormatter.FormatDate(data.PeriodStart)} - {DateDisplayFormatter.FormatDate(periodEndInclusive)}");
        sheet.Cell(2, 4).Value = "تاريخ التوليد";
        sheet.Cell(2, 4).Style.Font.Bold = true;
        CaseExportService.WriteSafeTextCell(sheet.Cell(2, 5), DateDisplayFormatter.FormatDate(data.GeneratedAt));

        sheet.Cell(3, 1).Value = "أُعدّ بواسطة";
        sheet.Cell(3, 1).Style.Font.Bold = true;
        sheet.Range(3, 2, 3, 3).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(3, 2), data.PreparedByName);
        sheet.Cell(3, 4).Value = "التصنيف الأكثر شيوعاً";
        sheet.Cell(3, 4).Style.Font.Bold = true;
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(3, 5),
            string.IsNullOrWhiteSpace(data.DashboardSnapshot.MostCommonCategory) ? "غير متوفر" : data.DashboardSnapshot.MostCommonCategory);

        var metaRange = sheet.Range(2, 1, 3, 5);
        metaRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        metaRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        metaRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        sheet.Row(2).Height = 22;
        sheet.Row(3).Height = 22;

        // Section 1: Executive KPIs & MoM Comparison (Starts Row 5)
        int r = 5;
        bool showMoM = data.IncludePreviousMonthComparison &&
                       data.ExecutiveKpis.ReceivedMoM != null &&
                       data.ExecutiveKpis.ResolvedMoM != null;

        WriteSummarySectionTitle(sheet, ref r, "أولاً: المؤشرات التنفيذية ومقارنة الشهر السابق", 5);
        WriteSummaryTableHeaders(
            sheet,
            ref r,
            "المؤشر التنفيذي",
            "الشهر المحدد",
            showMoM ? "الشهر السابق" : "مرجع",
            showMoM ? "الفرق العددي" : "ملاحظة",
            showMoM ? "نسبة التغير" : "النسبة");

        // Row: Received in month (formula linked to Monthly Cases / Category Breakdown when populated)
        int receivedRow = r;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الشكاوى الواردة خلال الشهر");
        if (casesLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"COUNTA({casesRef}!$A$2:$A${casesLastDataRow})";
        }
        else if (categoryLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"SUM({catRef}!$B$2:$B${categoryLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 2).Value = 0;
        }

        if (showMoM)
        {
            sheet.Cell(r, 3).Value = data.ExecutiveKpis.ReceivedMoM!.PreviousCount;
            sheet.Cell(r, 4).FormulaA1 = $"B{r}-C{r}";
            sheet.Cell(r, 5).FormulaA1 = $"IF(C{r}>0,(B{r}-C{r})/C{r},\"—\")";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "+0.0%;-0.0%;0.0%";
        }
        else
        {
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "المقارنة غير مفعلة");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
        }
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: showMoM ? new[] { 2, 3, 4 } : new[] { 2 });
        r++;

        // Row: Resolved in month
        int resolvedRow = r;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الشكاوى المحلولة / المغلقة خلال الشهر");
        if (categoryLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"SUM({catRef}!$C$2:$C${categoryLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 2).Value = 0;
        }

        if (showMoM)
        {
            sheet.Cell(r, 3).Value = data.ExecutiveKpis.ResolvedMoM!.PreviousCount;
            sheet.Cell(r, 4).FormulaA1 = $"B{r}-C{r}";
            sheet.Cell(r, 5).FormulaA1 = $"IF(C{r}>0,(B{r}-C{r})/C{r},\"—\")";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "+0.0%;-0.0%;0.0%";
        }
        else
        {
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "المقارنة غير مفعلة");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
        }
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: showMoM ? new[] { 2, 3, 4 } : new[] { 2 });
        r++;

        // Row: Monthly Resolution Rate (live IF formula)
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "نسبة الإنجاز إلى الوارد خلال الشهر");
        sheet.Cell(r, 2).FormulaA1 = $"IF(B{receivedRow}>0,B{resolvedRow}/B{receivedRow},0)";
        sheet.Cell(r, 2).Style.NumberFormat.Format = "0.0%";
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "متوسط زمن الحل (أيام)");
        sheet.Cell(r, 5).Value = data.ExecutiveKpis.MonthlyAverageResolutionDays;
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0";
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: Array.Empty<int>());
        r++;

        // Row: Timeline CaseActions logged in month + Total Active Backlog cross-check
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الإجراءات الزمنية المسجلة خلال الشهر");
        sheet.Cell(r, 2).Value = data.ExecutiveKpis.CaseActionsInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "إجمالي النشطة (ورقة الموظفين)");
        if (employeeLastDataRow >= 2)
        {
            sheet.Cell(r, 5).FormulaA1 = $"SUM({empRef}!$D$2:$D${employeeLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 5).Value = data.DashboardSnapshot.ActiveCases;
        }
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: new[] { 2, 5 });
        r += 2;

        // Section 2: Monthly Status Breakdown (with COUNTIF formulas referencing 'شكاوى الشهر' when populated)
        WriteSummarySectionTitle(sheet, ref r, "ثانياً: توزيع الشكاوى حسب الحالة", 5);
        WriteSummaryTableHeaders(sheet, ref r, "حالة الشكوى", "وارد الشهر", "النسبة من الشهر", "الإجمالي العام", "النسبة من الإجمالي");

        int statusFirstRow = r;
        int statusTotalRow = statusFirstRow + data.StatusBreakdown.Count;
        for (int i = 0; i < data.StatusBreakdown.Count; i++)
        {
            var item = data.StatusBreakdown[i];
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.Label);
            if (casesLastDataRow >= 2 && !string.Equals(item.Label, "أخرى", StringComparison.Ordinal))
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({casesRef}!$F$2:$F${casesLastDataRow},A{r})";
            }
            else
            {
                sheet.Cell(r, 2).Value = item.MonthlyCount;
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{statusTotalRow}>0,B{r}/B{statusTotalRow},0)";
            sheet.Cell(r, 3).Style.NumberFormat.Format = "0.0%";
            sheet.Cell(r, 4).Value = item.OverallOrActiveCount;
            sheet.Cell(r, 5).FormulaA1 = $"IF(D{statusTotalRow}>0,D{r}/D{statusTotalRow},0)";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
            StyleSummaryMetricRow(sheet, r, isZebra: i % 2 == 1, numericCols: new[] { 2, 4 });
            r++;
        }

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الإجمالي");
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{statusFirstRow}:B{statusTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        sheet.Cell(r, 3).Style.NumberFormat.Format = "0.0%";
        sheet.Cell(r, 4).FormulaA1 = $"SUM(D{statusFirstRow}:D{statusTotalRow - 1})";
        sheet.Cell(r, 5).FormulaA1 = $"IF(D{r}>0,1,0)";
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
        StyleTotalsRow(sheet, r, 5, numericCols: new[] { 2, 4 });
        r += 2;

        // Section 3: Active Snapshot, Aging & Correspondences Reconciliation (Dashboard 1:1)
        var snap = data.DashboardSnapshot;
        WriteSummarySectionTitle(sheet, ref r, "ثالثاً: الرصيد النشط وشرائح العمر والمراسلات (مطابقة لوحة التحكم)", 5);
        WriteSummaryTableHeaders(sheet, ref r, "المؤشر التشغيلي", "القيمة", "شريحة عمر الشكاوى النشطة", "عدد النشطة", "النسبة من النشطة");

        int agingFirstRow = r;
        int agingTotalRow = agingFirstRow + 4;
        var leftKpis = new (string Label, double Value, bool IsDecimal)[]
        {
            ("الشكاوى النشطة الإجمالية", snap.ActiveCases, false),
            ("الشكاوى العاجلة النشطة", snap.UrgentActiveCases, false),
            ("الشكاوى المتأخرة عن SLA", snap.OverdueSlaCasesCount, false),
            ("الشكاوى القريبة من انتهاء SLA", snap.DueSoonSlaCasesCount, false),
            ("متوسط زمن الحل العام (أيام)", snap.OverallAverageResolutionDays, true)
        };

        var rightAging = new (string Label, int Count)[]
        {
            (CaseAgingHelper.UnderOneYear, snap.ActiveCasesUnderOneYear),
            (CaseAgingHelper.OneToThreeYears, snap.ActiveCasesOneToThreeYears),
            (CaseAgingHelper.ThreeToFiveYears, snap.ActiveCasesThreeToFiveYears),
            (CaseAgingHelper.OverFiveYears, snap.ActiveCasesOverFiveYears)
        };

        for (int i = 0; i < 4; i++)
        {
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), leftKpis[i].Label);
            sheet.Cell(r, 2).Value = (int)leftKpis[i].Value;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), rightAging[i].Label);
            sheet.Cell(r, 4).Value = rightAging[i].Count;
            sheet.Cell(r, 5).FormulaA1 = $"IF(D{agingTotalRow}>0,D{r}/D{agingTotalRow},0)";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
            StyleSummaryMetricRow(sheet, r, isZebra: i % 2 == 1, numericCols: new[] { 2, 4 });
            r++;
        }

        // Row 5 of Section 3: Avg resolution days + Aging SUM total
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), leftKpis[4].Label);
        sheet.Cell(r, 2).Value = leftKpis[4].Value;
        sheet.Cell(r, 2).Style.NumberFormat.Format = "0.0";
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المصنفة عمرياً");
        sheet.Cell(r, 4).FormulaA1 = $"SUM(D{agingFirstRow}:D{agingTotalRow - 1})";
        sheet.Cell(r, 5).FormulaA1 = $"IF(D{r}>0,1,0)";
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
        StyleTotalsRow(sheet, r, 5, numericCols: new[] { 4 });
        r += 2;

        // Section 4: Correspondences Summary
        WriteSummarySectionTitle(sheet, ref r, "رابعاً: ملخص المراسلات", 5);
        WriteSummaryTableHeaders(sheet, ref r, "المراسلات خلال الشهر", "العدد", "المراسلات العامة (النظام)", "العدد", "ملاحظة");

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الصادرة / المسجلة خلال الشهر");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.SentInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المراسلات بانتظار الرد");
        sheet.Cell(r, 4).Value = data.CorrespondencesSummary.OverallPendingReplyCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "مطابق للوحة التحكم");
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: new[] { 2, 4 });
        r++;

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "مراسلات الشهر بانتظار الرد");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.AwaitingReplyInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المراسلات المتأخرة عن الموعد");
        sheet.Cell(r, 4).Value = data.CorrespondencesSummary.OverallOverdueReplyCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "تجاوزت موعد الرد المتوقع");
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: new[] { 2, 4 });
        r++;

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "مراسلات الشهر المتأخرة عن الموعد");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.OverdueReplyInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "الموظف الأكثر نشاطاً");
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(r, 4),
            string.IsNullOrWhiteSpace(snap.MostActiveEmployee) ? "غير متوفر" : snap.MostActiveEmployee);
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "على مستوى النظام");
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: new[] { 2 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 34;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 30;
        sheet.Column(4).Width = 22;
        sheet.Column(5).Width = 22;
    }

    private static void WriteWorksheetHeaderRow(IXLWorksheet sheet, IReadOnlyList<string> headers)
    {
        for (int col = 0; col < headers.Count; col++)
        {
            var cell = sheet.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.NumberFormat.Format = "@";
        }

        var range = sheet.Range(1, 1, 1, headers.Count);
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.Row(1).Height = ExcelHeaderRowHeight;
    }

    private static void WriteSummarySectionTitle(IXLWorksheet sheet, ref int row, string title, int colSpan)
    {
        sheet.Range(row, 1, row, colSpan).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(row, 1), title);
        var range = sheet.Range(row, 1, row, colSpan);
        range.Style.Font.Bold = true;
        range.Style.Font.FontSize = 11.5;
        range.Style.Font.FontColor = XLColor.FromHtml("#0F294A");
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#DBEAFE");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#93C5FD");
        sheet.Row(row).Height = 24;
        row++;
    }

    private static void WriteSummaryTableHeaders(IXLWorksheet sheet, ref int row, params string[] headers)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            sheet.Cell(row, i + 1).Value = headers[i];
        }

        var range = sheet.Range(row, 1, row, headers.Length);
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.Row(row).Height = ExcelHeaderRowHeight;
        row++;
    }

    private static void StyleSummaryMetricRow(IXLWorksheet sheet, int row, bool isZebra, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, 5);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        if (isZebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }

        sheet.Row(row).Height = ExcelDataRowHeight;
    }

    private static void StyleBreakdownRow(IXLWorksheet sheet, int row, int colCount, bool isZebra, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, colCount);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        for (int c = 2; c <= colCount; c++)
        {
            sheet.Cell(row, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        if (isZebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }

        sheet.Row(row).Height = ExcelDataRowHeight;
    }

    private static void StyleTotalsRow(IXLWorksheet sheet, int row, int colCount, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, colCount);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        for (int c = 2; c <= colCount; c++)
        {
            sheet.Cell(row, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        sheet.Row(row).Height = 24;
    }

    private static void AppendTwoColRow(Table table, string label, string value, bool isLtrValue, bool zebra)
    {
        var bg = zebra ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
        table.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
            isHeader: false,
            WordRtlDocumentBuilder.CreateTableCell(label, widthPct: 65, isLabel: true),
            WordRtlDocumentBuilder.CreateTableCell(value, widthPct: 35, isLtr: isLtrValue, centered: true, backgroundHex: bg)));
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
