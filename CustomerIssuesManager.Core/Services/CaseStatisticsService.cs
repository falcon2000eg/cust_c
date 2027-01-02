using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class CaseStatisticsService : ICaseStatisticsService
{
    private const int RecentMonthsWindowCount = 6;
    private const int RecentMonthsStartOffset = -(RecentMonthsWindowCount - 1);
    private const int MinValidDateYearBoundary = 1901;

    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private readonly TimeProvider _timeProvider;

    [ActivatorUtilitiesConstructor]
    public CaseStatisticsService(
        IDbContextFactory<AppDbContext> contextFactory,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public CaseStatisticsService(
        AppDbContext context,
        TimeProvider? timeProvider = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default) =>
        DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);

    public async Task<QuickFilterChipCountsSummary> GetQuickFilterChipCountsAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = await AcquireContextAsync(cancellationToken);
        var context = lease.Context;

        var now = _timeProvider.GetLocalNow().DateTime;
        var minValidDate = new DateTime(MinValidDateYearBoundary, 1, 1);
        var monthStart = new DateTime(now.Year, now.Month, 1);
        var nextMonthStart = monthStart.AddMonths(1);

        var counts = await context.Cases
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalCount = g.Count(),
                ActiveCount = g.Count(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed),
                UrgentCount = g.Count(c => c.Priority != null && c.Priority.Trim() == CasePriorities.Urgent),
                CurrentMonthCount = g.Count(c =>
                    c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate
                        ? (c.ReceivedDate.Value >= monthStart && c.ReceivedDate.Value < nextMonthStart)
                        : (c.CreatedDate.HasValue &&
                           c.CreatedDate.Value >= monthStart &&
                           c.CreatedDate.Value < nextMonthStart))
            })
            .FirstOrDefaultAsync(cancellationToken);

        return counts == null
            ? new QuickFilterChipCountsSummary(0, 0, 0, 0)
            : new QuickFilterChipCountsSummary(
                counts.TotalCount,
                counts.ActiveCount,
                counts.UrgentCount,
                counts.CurrentMonthCount);
    }

    public async Task<CaseStatistics> GetCaseStatisticsAsync()
    {
        await using var lease = await AcquireContextAsync();
        var context = lease.Context;

        var currentDate = _timeProvider.GetLocalNow().DateTime;
        var today = currentDate.Date;
        var currentMonth = currentDate.Month;
        var currentYear = currentDate.Year;
        var minValidDate = new DateTime(MinValidDateYearBoundary, 1, 1);
        var yearStart = new DateTime(currentYear, 1, 1);
        var nextYearStart = yearStart.AddYears(1);
        var monthStart = new DateTime(currentYear, currentMonth, 1);
        var nextMonthStart = monthStart.AddMonths(1);

        // Exact calendar-year cutoffs matching CaseAgingHelper.ClassifyEffectiveDate:
        // effectiveDate.Date > cutoff  <==>  effectiveDate >= cutoff.AddDays(1)
        var (cutoff1, cutoff3, cutoff5) = CaseAgingHelper.GetBucketCutoffs(today);
        var cutoff1Exclusive = cutoff1.AddDays(1);
        var cutoff3Exclusive = cutoff3.AddDays(1);
        var cutoff5Exclusive = cutoff5.AddDays(1);

        // SQL-side status breakdown
        var statusCounts = await context.Cases
            .AsNoTracking()
            .GroupBy(c => c.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync();

        var totalCases = statusCounts.Sum(x => x.Count);
        var newCases = statusCounts.Where(x => x.Status == CaseStatuses.New).Sum(x => x.Count);
        var inProgressCases = statusCounts.Where(x => x.Status == CaseStatuses.InProgress).Sum(x => x.Count);
        var solvedCasesCount = statusCounts.Where(x => x.Status == CaseStatuses.Solved).Sum(x => x.Count);
        var closedCasesCount = statusCounts.Where(x => x.Status == CaseStatuses.Closed).Sum(x => x.Count);
        var activeCasesCount = statusCounts.Where(x => x.Status != CaseStatuses.Solved && x.Status != CaseStatuses.Closed).Sum(x => x.Count);

        // SQL-side date aggregates using effective date = ReceivedDate ?? CreatedDate
        var casesThisYear = await context.Cases
            .AsNoTracking()
            .CountAsync(c =>
                (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                 c.ReceivedDate.Value >= yearStart && c.ReceivedDate.Value < nextYearStart) ||
                ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                 c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                 c.CreatedDate.Value >= yearStart && c.CreatedDate.Value < nextYearStart));

        var casesThisMonth = await context.Cases
            .AsNoTracking()
            .CountAsync(c =>
                (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                 c.ReceivedDate.Value >= monthStart && c.ReceivedDate.Value < nextMonthStart) ||
                ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                 c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                 c.CreatedDate.Value >= monthStart && c.CreatedDate.Value < nextMonthStart));

        var maxReceivedDate = await context.Cases
            .AsNoTracking()
            .Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate)
            .MaxAsync(c => c.ReceivedDate);

        var maxFallbackCreatedDate = await context.Cases
            .AsNoTracking()
            .Where(c => (!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                        c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate)
            .MaxAsync(c => c.CreatedDate);

        DateTime lastCaseDate = DateTime.MinValue;
        if (maxReceivedDate.HasValue && maxReceivedDate.Value > lastCaseDate)
            lastCaseDate = maxReceivedDate.Value;
        if (maxFallbackCreatedDate.HasValue && maxFallbackCreatedDate.Value > lastCaseDate)
            lastCaseDate = maxFallbackCreatedDate.Value;

        // SQL-side active case aging distribution
        var activeCasesQuery = context.Cases
            .AsNoTracking()
            .Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed);

        var underOneYear = await activeCasesQuery.CountAsync(c =>
            (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value >= cutoff1Exclusive) ||
            ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
             c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value >= cutoff1Exclusive));

        var oneToThreeYears = await activeCasesQuery.CountAsync(c =>
            (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
             c.ReceivedDate.Value < cutoff1Exclusive && c.ReceivedDate.Value >= cutoff3Exclusive) ||
            ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
             c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
             c.CreatedDate.Value < cutoff1Exclusive && c.CreatedDate.Value >= cutoff3Exclusive));

        var threeToFiveYears = await activeCasesQuery.CountAsync(c =>
            (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
             c.ReceivedDate.Value < cutoff3Exclusive && c.ReceivedDate.Value >= cutoff5Exclusive) ||
            ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
             c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
             c.CreatedDate.Value < cutoff3Exclusive && c.CreatedDate.Value >= cutoff5Exclusive));

        var overFiveYears = await activeCasesQuery.CountAsync(c =>
            (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value < cutoff5Exclusive) ||
            ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
             c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value < cutoff5Exclusive));

        var unknownAge = Math.Max(0, activeCasesCount - (underOneYear + oneToThreeYears + threeToFiveYears + overFiveYears));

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
            LastCaseDate = lastCaseDate,
            ActiveCasesUnderOneYear = underOneYear,
            ActiveCasesOneToThreeYears = oneToThreeYears,
            ActiveCasesThreeToFiveYears = threeToFiveYears,
            ActiveCasesOverFiveYears = overFiveYears,
            ActiveCasesUnknownAge = unknownAge,
            ActiveCasesByAgingBucket = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [CaseAgingHelper.UnderOneYear] = underOneYear,
                [CaseAgingHelper.OneToThreeYears] = oneToThreeYears,
                [CaseAgingHelper.ThreeToFiveYears] = threeToFiveYears,
                [CaseAgingHelper.OverFiveYears] = overFiveYears
            }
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

        // SQL-side priority breakdown
        var rawPriorityCounts = await context.Cases
            .AsNoTracking()
            .GroupBy(c => c.Priority)
            .Select(g => new { Priority = g.Key, Count = g.Count() })
            .ToListAsync();

        foreach (var group in rawPriorityCounts
            .GroupBy(x => CasePriorities.Normalize(x.Priority), StringComparer.Ordinal)
            .OrderBy(g => CasePriorities.GetSortOrder(g.Key)))
        {
            statistics.CasesByPriority[group.Key] = group.Sum(x => x.Count);
        }

        // SQL-side active workload by responsible employee
        var rawResponsibleCounts = await activeCasesQuery
            .GroupBy(c => c.ResponsibleEmployee != null ? c.ResponsibleEmployee.Name : null)
            .Select(g => new { Employee = g.Key, Count = g.Count() })
            .ToListAsync();

        foreach (var group in rawResponsibleCounts
            .GroupBy(x => string.IsNullOrWhiteSpace(x.Employee) ? "غير محدد" : x.Employee.Trim(), StringComparer.Ordinal)
            .Select(g => new { Employee = g.Key, Count = g.Sum(x => x.Count) })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.Employee, StringComparer.Ordinal))
        {
            statistics.ActiveCasesByResponsibleEmployee[group.Employee] = group.Count;
        }

        // SQL-side yearly breakdown using ReceivedDate ?? CreatedDate
        var yearCountsByReceived = await context.Cases
            .AsNoTracking()
            .Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate)
            .GroupBy(c => c.ReceivedDate!.Value.Year)
            .Select(g => new { Year = g.Key, Count = g.Count() })
            .ToListAsync();

        var yearCountsByCreatedFallback = await context.Cases
            .AsNoTracking()
            .Where(c => (!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                        c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate)
            .GroupBy(c => c.CreatedDate!.Value.Year)
            .Select(g => new { Year = g.Key, Count = g.Count() })
            .ToListAsync();

        var mergedYears = new Dictionary<int, int>();
        foreach (var item in yearCountsByReceived)
        {
            mergedYears[item.Year] = mergedYears.GetValueOrDefault(item.Year) + item.Count;
        }
        foreach (var item in yearCountsByCreatedFallback)
        {
            mergedYears[item.Year] = mergedYears.GetValueOrDefault(item.Year) + item.Count;
        }

        foreach (var kvp in mergedYears.OrderByDescending(x => x.Key))
        {
            statistics.CasesByYear[kvp.Key] = kvp.Value;
        }

        // SQL-side recent 6 months breakdown (YYYY-MM -> Count)
        var sixMonthsStart = new DateTime(currentYear, currentMonth, 1).AddMonths(RecentMonthsStartOffset);
        var recentByReceived = await context.Cases
            .AsNoTracking()
            .Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value >= sixMonthsStart && c.ReceivedDate.Value < nextMonthStart)
            .GroupBy(c => new { c.ReceivedDate!.Value.Year, c.ReceivedDate!.Value.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
            .ToListAsync();

        var recentByCreatedFallback = await context.Cases
            .AsNoTracking()
            .Where(c => (!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                        c.CreatedDate.HasValue && c.CreatedDate.Value >= sixMonthsStart && c.CreatedDate.Value < nextMonthStart)
            .GroupBy(c => new { c.CreatedDate!.Value.Year, c.CreatedDate!.Value.Month })
            .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
            .ToListAsync();

        var mergedMonths = new Dictionary<(int Year, int Month), int>();
        foreach (var item in recentByReceived)
        {
            mergedMonths[(item.Year, item.Month)] = mergedMonths.GetValueOrDefault((item.Year, item.Month)) + item.Count;
        }
        foreach (var item in recentByCreatedFallback)
        {
            mergedMonths[(item.Year, item.Month)] = mergedMonths.GetValueOrDefault((item.Year, item.Month)) + item.Count;
        }

        for (int offset = 0; offset < RecentMonthsWindowCount; offset++)
        {
            var targetMonthDate = sixMonthsStart.AddMonths(offset);
            var key = string.Create(CultureInfo.InvariantCulture, $"{targetMonthDate.Year:D4}-{targetMonthDate.Month:D2}");
            statistics.CasesByRecentMonths[key] = mergedMonths.GetValueOrDefault((targetMonthDate.Year, targetMonthDate.Month));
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

        // Total attachments, correspondences, customers, and pending/overdue replies (respecting Global Query Filters)
        statistics.TotalAttachments = await context.Attachments.AsNoTracking().CountAsync();
        statistics.TotalCorrespondences = await context.Correspondences.AsNoTracking().CountAsync();
        statistics.TotalCustomers = await context.Customers.AsNoTracking().CountAsync();

        var pendingCandidates = await context.Correspondences
            .AsNoTracking()
            .Where(co => co.RequiresReply && co.ResponseDate == null)
            .Select(co => new
            {
                co.ResponseContent,
                co.ExpectedReplyDate
            })
            .ToListAsync();

        int pendingRepliesCount = 0;
        int overdueRepliesCount = 0;
        foreach (var candidate in pendingCandidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate.ResponseContent))
            {
                continue;
            }

            pendingRepliesCount++;
            if (candidate.ExpectedReplyDate.HasValue &&
                candidate.ExpectedReplyDate.Value >= minValidDate &&
                candidate.ExpectedReplyDate.Value.Date < today)
            {
                overdueRepliesCount++;
            }
        }

        statistics.PendingReplyCorrespondencesCount = pendingRepliesCount;
        statistics.OverdueExpectedReplyCorrespondencesCount = overdueRepliesCount;

        // Lightweight scalar SQL projection for active complaint SLA counts (only categories with SlaTargetDays configured)
        var slaCandidates = await activeCasesQuery
            .Where(c => c.Category != null && c.Category.SlaTargetDays.HasValue && c.Category.SlaTargetDays.Value > 0)
            .Select(c => new
            {
                c.Status,
                c.ReceivedDate,
                c.CreatedDate,
                SlaTargetDays = c.Category!.SlaTargetDays!.Value
            })
            .ToListAsync();

        int overdueSlaCount = 0;
        int dueSoonSlaCount = 0;
        foreach (var row in slaCandidates)
        {
            var eval = CaseSlaHelper.Evaluate(row.Status, row.ReceivedDate, row.CreatedDate, row.SlaTargetDays, today);
            if (eval.Status == CaseSlaStatus.Overdue)
            {
                overdueSlaCount++;
            }
            else if (eval.Status == CaseSlaStatus.DueSoon)
            {
                dueSoonSlaCount++;
            }
        }

        statistics.OverdueSlaCasesCount = overdueSlaCount;
        statistics.DueSoonSlaCasesCount = dueSoonSlaCount;

        // Lightweight scalar projection for average resolution time using ReceivedDate ?? CreatedDate
        var resolutionDatePairs = await context.Cases
            .AsNoTracking()
            .Where(c => (c.Status == CaseStatuses.Solved || c.Status == CaseStatuses.Closed) &&
                        c.SolvedDate.HasValue && c.SolvedDate.Value >= minValidDate &&
                        ((c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate) ||
                         (c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate)))
            .Select(c => new
            {
                c.ReceivedDate,
                c.CreatedDate,
                SolvedDate = c.SolvedDate!.Value
            })
            .ToListAsync();

        double totalResolutionDays = 0.0;
        int validResolutionCount = 0;
        foreach (var pair in resolutionDatePairs)
        {
            var start = CaseAgingHelper.GetEffectiveCaseDate(pair.ReceivedDate, pair.CreatedDate);
            if (!start.HasValue)
            {
                continue;
            }

            var durationDays = (pair.SolvedDate - start.Value).TotalDays;
            if (durationDays < 0)
            {
                continue;
            }

            totalResolutionDays += durationDays;
            validResolutionCount++;
        }

        statistics.AverageResolutionTime = validResolutionCount > 0
            ? totalResolutionDays / validResolutionCount
            : 0.0;

        return statistics;
    }
}
