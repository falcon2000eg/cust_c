using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة قائمة العمل اليومي «المطلوب مني» (100% WPF-free، إسقاطات SQL خفيفة، وحتمية عبر TimeProvider).
/// </summary>
public sealed class MyWorkQueueService : IMyWorkQueueService
{
    public const int DueSoonCorrespondenceDays = 3;
    private const int MinValidDateYearBoundary = 1901;

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly TimeProvider _timeProvider;

    public MyWorkQueueService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<MyWorkQueueSummary> GetMyWorkQueueAsync(
        MyWorkScope scope = MyWorkScope.AssignedToMe,
        int? employeeId = null,
        CancellationToken cancellationToken = default)
    {
        int? resolvedEmployeeId = employeeId ?? _currentUserSession?.CurrentUserId;
        if (scope == MyWorkScope.AssignedToMe && (!resolvedEmployeeId.HasValue || resolvedEmployeeId.Value <= 0))
        {
            return new MyWorkQueueSummary
            {
                Scope = scope,
                FilteredEmployeeId = null
            };
        }

        var today = _timeProvider.GetLocalNow().Date;
        var minValidDate = new DateTime(MinValidDateYearBoundary, 1, 1);
        var correspondenceCutoffExclusive = today.AddDays(DueSoonCorrespondenceDays + 1);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        // Lightweight lookup dictionaries (categories + employees) to avoid multi-table joins
        var categories = await context.IssueCategories
            .AsNoTracking()
            .Select(c => new { c.Id, c.CategoryName, c.ColorCode, c.SlaTargetDays })
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        var employees = await context.Employees
            .AsNoTracking()
            .Select(e => new { e.Id, e.Name })
            .ToDictionaryAsync(e => e.Id, e => e.Name, cancellationToken);

        // 1 & 2. Active complaints (soft-deleted automatically excluded via Global Query Filter)
        var activeCasesQuery = context.Cases
            .AsNoTracking()
            .Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed);

        if (scope == MyWorkScope.AssignedToMe)
        {
            int targetEmpId = resolvedEmployeeId!.Value;
            activeCasesQuery = activeCasesQuery.Where(c => c.ResponsibleEmployeeId == targetEmpId);
        }

        var candidateCases = await activeCasesQuery
            .Select(c => new
            {
                c.Id,
                c.CaseNumber,
                c.CustomerName,
                c.Title,
                c.SubscriberNumber,
                c.CategoryId,
                c.Status,
                c.Priority,
                c.ReceivedDate,
                c.CreatedDate,
                c.ResponsibleEmployeeId
            })
            .ToListAsync(cancellationToken);

        var overdueSlaCases = new List<MyWorkCaseItem>();
        var urgentAndDueSoonCases = new List<MyWorkCaseItem>();
        var overdueCaseIds = new HashSet<int>();

        foreach (var row in candidateCases)
        {
            categories.TryGetValue(row.CategoryId, out var cat);
            int? slaTargetDays = cat?.SlaTargetDays;
            var evaluation = CaseSlaHelper.Evaluate(
                row.Status,
                row.ReceivedDate,
                row.CreatedDate,
                slaTargetDays,
                today);

            var normalizedPriority = CasePriorities.Normalize(row.Priority);
            bool isUrgent = string.Equals(normalizedPriority, CasePriorities.Urgent, StringComparison.Ordinal);

            if (evaluation.Status != CaseSlaStatus.Overdue &&
                evaluation.Status != CaseSlaStatus.DueSoon &&
                !isUrgent)
            {
                continue;
            }

            string responsibleName = row.ResponsibleEmployeeId.HasValue &&
                                     employees.TryGetValue(row.ResponsibleEmployeeId.Value, out var empName) &&
                                     !string.IsNullOrWhiteSpace(empName)
                ? empName.Trim()
                : "غير محدد";

            string displayCaseNumber = !string.IsNullOrWhiteSpace(row.CaseNumber)
                ? row.CaseNumber.Trim()
                : string.Create(CultureInfo.InvariantCulture, $"#{row.Id}");

            if (evaluation.Status == CaseSlaStatus.Overdue)
            {
                overdueCaseIds.Add(row.Id);
                overdueSlaCases.Add(new MyWorkCaseItem
                {
                    CaseId = row.Id,
                    CaseNumber = displayCaseNumber,
                    CustomerName = row.CustomerName ?? string.Empty,
                    Title = row.Title,
                    SubscriberNumber = row.SubscriberNumber,
                    CategoryName = cat?.CategoryName ?? "غير مصنف",
                    CategoryColorCode = cat?.ColorCode,
                    CategorySlaTargetDays = slaTargetDays,
                    Status = row.Status ?? string.Empty,
                    Priority = normalizedPriority,
                    ResponsibleEmployeeId = row.ResponsibleEmployeeId,
                    ResponsibleEmployeeName = responsibleName,
                    EffectiveDate = evaluation.EffectiveStartDate,
                    DueDate = evaluation.DueDate,
                    SlaStatus = evaluation.Status,
                    OverdueDays = evaluation.OverdueDays,
                    RemainingDays = 0,
                    SlaBadgeText = evaluation.BadgeText,
                    ReasonLabel = isUrgent ? "متأخرة عن SLA + عاجلة" : "متأخرة عن SLA"
                });
            }
            else if (!overdueCaseIds.Contains(row.Id))
            {
                string reasonLabel = (isUrgent, evaluation.Status == CaseSlaStatus.DueSoon) switch
                {
                    (true, true) => "عاجلة وقريبة الانتهاء",
                    (true, false) => "أولوية عاجلة",
                    _ => "قريبة الانتهاء (SLA)"
                };

                urgentAndDueSoonCases.Add(new MyWorkCaseItem
                {
                    CaseId = row.Id,
                    CaseNumber = displayCaseNumber,
                    CustomerName = row.CustomerName ?? string.Empty,
                    Title = row.Title,
                    SubscriberNumber = row.SubscriberNumber,
                    CategoryName = cat?.CategoryName ?? "غير مصنف",
                    CategoryColorCode = cat?.ColorCode,
                    CategorySlaTargetDays = slaTargetDays,
                    Status = row.Status ?? string.Empty,
                    Priority = normalizedPriority,
                    ResponsibleEmployeeId = row.ResponsibleEmployeeId,
                    ResponsibleEmployeeName = responsibleName,
                    EffectiveDate = evaluation.EffectiveStartDate ?? CaseAgingHelper.GetEffectiveCaseDate(row.ReceivedDate, row.CreatedDate)?.Date,
                    DueDate = evaluation.DueDate,
                    SlaStatus = evaluation.Status,
                    OverdueDays = 0,
                    RemainingDays = evaluation.RemainingDays,
                    SlaBadgeText = evaluation.Status == CaseSlaStatus.DueSoon ? evaluation.BadgeText : "عاجلة",
                    ReasonLabel = reasonLabel
                });
            }
        }

        overdueSlaCases = overdueSlaCases
            .OrderByDescending(x => x.OverdueDays)
            .ThenBy(x => CasePriorities.GetSortOrder(x.Priority))
            .ThenBy(x => x.EffectiveDate ?? DateTime.MaxValue)
            .ThenBy(x => x.CaseId)
            .ToList();

        urgentAndDueSoonCases = urgentAndDueSoonCases
            .OrderByDescending(x => x.SlaStatus == CaseSlaStatus.DueSoon && string.Equals(x.Priority, CasePriorities.Urgent, StringComparison.Ordinal))
            .ThenByDescending(x => x.SlaStatus == CaseSlaStatus.DueSoon)
            .ThenBy(x => x.SlaStatus == CaseSlaStatus.DueSoon ? x.RemainingDays : int.MaxValue)
            .ThenBy(x => x.EffectiveDate ?? DateTime.MaxValue)
            .ThenBy(x => x.CaseId)
            .ToList();

        // 3. Due & Overdue Pending Correspondences on Active Complaints
        // SQL-translatable range check (no .Value.Date in SQLite WHERE clause)
        var corrQuery = context.Correspondences
            .AsNoTracking()
            .Where(co =>
                co.RequiresReply &&
                co.ResponseDate == null &&
                co.ExpectedReplyDate != null &&
                co.ExpectedReplyDate >= minValidDate &&
                co.ExpectedReplyDate < correspondenceCutoffExclusive &&
                co.Case != null &&
                co.Case.Status != CaseStatuses.Solved &&
                co.Case.Status != CaseStatuses.Closed);

        if (scope == MyWorkScope.AssignedToMe)
        {
            int targetEmpId = resolvedEmployeeId!.Value;
            corrQuery = corrQuery.Where(co =>
                co.Case!.ResponsibleEmployeeId == targetEmpId ||
                co.CreatedById == targetEmpId);
        }

        var candidateCorrs = await corrQuery
            .OrderBy(co => co.ExpectedReplyDate)
            .ThenBy(co => co.Id)
            .Select(co => new
            {
                co.Id,
                co.CaseId,
                CaseNumber = co.Case != null ? co.Case.CaseNumber : null,
                CustomerName = co.Case != null ? co.Case.CustomerName : string.Empty,
                SubscriberNumber = co.Case != null ? co.Case.SubscriberNumber : null,
                co.YearlySequenceNumber,
                co.Subject,
                co.Sender,
                co.Receiver,
                co.SentDate,
                ExpectedReplyDate = co.ExpectedReplyDate!.Value,
                co.ResponseContent,
                CaseStatus = co.Case != null ? co.Case.Status : string.Empty,
                CasePriority = co.Case != null ? co.Case.Priority : null,
                CaseResponsibleEmployeeId = co.Case != null ? co.Case.ResponsibleEmployeeId : null
            })
            .ToListAsync(cancellationToken);

        var dueCorrespondences = new List<MyWorkCorrespondenceItem>(candidateCorrs.Count);
        foreach (var row in candidateCorrs)
        {
            if (!string.IsNullOrWhiteSpace(row.ResponseContent))
            {
                continue;
            }

            var (isOverdue, daysOffset) =
                PendingCorrespondenceItem.ComputeExpectedReplyStatus(row.ExpectedReplyDate, today);

            if (!isOverdue && Math.Abs(daysOffset) > DueSoonCorrespondenceDays)
            {
                continue;
            }

            string responsibleName = row.CaseResponsibleEmployeeId.HasValue &&
                                     employees.TryGetValue(row.CaseResponsibleEmployeeId.Value, out var empName) &&
                                     !string.IsNullOrWhiteSpace(empName)
                ? empName.Trim()
                : "غير محدد";

            string displayCaseNumber = !string.IsNullOrWhiteSpace(row.CaseNumber)
                ? row.CaseNumber.Trim()
                : string.Create(CultureInfo.InvariantCulture, $"#{row.CaseId}");

            dueCorrespondences.Add(new MyWorkCorrespondenceItem
            {
                CorrespondenceId = row.Id,
                CaseId = row.CaseId,
                CaseNumber = displayCaseNumber,
                CustomerName = row.CustomerName ?? string.Empty,
                SubscriberNumber = row.SubscriberNumber,
                YearlySequenceNumber = row.YearlySequenceNumber ?? string.Empty,
                Subject = row.Subject,
                Sender = row.Sender,
                Receiver = row.Receiver,
                SentDate = row.SentDate,
                ExpectedReplyDate = row.ExpectedReplyDate,
                IsOverdue = isOverdue,
                DaysOffset = daysOffset,
                CaseStatus = row.CaseStatus ?? string.Empty,
                CasePriority = CasePriorities.Normalize(row.CasePriority),
                CaseResponsibleEmployeeId = row.CaseResponsibleEmployeeId,
                ResponsibleEmployeeName = responsibleName
            });
        }

        return new MyWorkQueueSummary
        {
            Scope = scope,
            FilteredEmployeeId = scope == MyWorkScope.AssignedToMe ? resolvedEmployeeId : null,
            OverdueSlaCases = overdueSlaCases,
            UrgentAndDueSoonCases = urgentAndDueSoonCases,
            DueAndOverdueCorrespondences = dueCorrespondences
        };
    }
}
