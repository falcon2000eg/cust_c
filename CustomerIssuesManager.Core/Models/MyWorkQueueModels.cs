using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomerIssuesManager.Core.Models;

public enum MyWorkScope
{
    AssignedToMe = 0,
    AllActive = 1
}

/// <summary>
/// عنصر شكوى داخل شاشة «المطلوب مني» (متأخرة عن SLA أو عاجلة وقريبة الانتهاء).
/// </summary>
public sealed class MyWorkCaseItem
{
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? SubscriberNumber { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string? CategoryColorCode { get; init; }
    public int? CategorySlaTargetDays { get; init; }
    public string Status { get; init; } = string.Empty;
    public string Priority { get; init; } = CasePriorities.Default;
    public int? ResponsibleEmployeeId { get; init; }
    public string ResponsibleEmployeeName { get; init; } = "غير محدد";
    public DateTime? EffectiveDate { get; init; }
    public DateTime? DueDate { get; init; }
    public CaseSlaStatus SlaStatus { get; init; }
    public int OverdueDays { get; init; }
    public int RemainingDays { get; init; }
    public string SlaBadgeText { get; init; } = string.Empty;
    public string ReasonLabel { get; init; } = string.Empty;

    public string SubjectDisplay => string.IsNullOrWhiteSpace(Title) ? "—" : Title;
    public string FormattedEffectiveDate => DateDisplayFormatter.FormatDate(EffectiveDate);
    public string FormattedDueDate => DateDisplayFormatter.FormatDate(DueDate);
}

/// <summary>
/// عنصر مراسلة مستحقة أو متأخرة داخل شاشة «المطلوب مني».
/// </summary>
public sealed class MyWorkCorrespondenceItem
{
    public int CorrespondenceId { get; init; }
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? SubscriberNumber { get; init; }
    public string YearlySequenceNumber { get; init; } = string.Empty;
    public string? Subject { get; init; }
    public string? Sender { get; init; }
    public string? Receiver { get; init; }
    public DateTime SentDate { get; init; }
    public DateTime ExpectedReplyDate { get; init; }
    public bool IsOverdue { get; init; }
    public int DaysOffset { get; init; }
    public string CaseStatus { get; init; } = string.Empty;
    public string CasePriority { get; init; } = CasePriorities.Default;
    public int? CaseResponsibleEmployeeId { get; init; }
    public string ResponsibleEmployeeName { get; init; } = "غير محدد";

    public string FormattedSentDate => DateDisplayFormatter.FormatDate(SentDate);
    public string FormattedExpectedReplyDate => DateDisplayFormatter.FormatDate(ExpectedReplyDate);

    public string DueStatusLabel
    {
        get
        {
            if (IsOverdue)
            {
                return DaysOffset switch
                {
                    1 => "متأخرة يوم واحد",
                    2 => "متأخرة يومان",
                    >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"متأخرة {DaysOffset} أيام"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"متأخرة {DaysOffset} يوم")
                };
            }

            if (DaysOffset == 0)
            {
                return "مستحقة اليوم";
            }

            int remaining = Math.Abs(DaysOffset);
            return remaining switch
            {
                1 => "مستحقة خلال يوم واحد",
                2 => "مستحقة خلال يومان",
                >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"مستحقة خلال {remaining} أيام"),
                _ => string.Create(CultureInfo.InvariantCulture, $"مستحقة خلال {remaining} يوم")
            };
        }
    }
}

/// <summary>
/// ملخص قائمة العمل اليومي «المطلوب مني».
/// </summary>
public sealed class MyWorkQueueSummary
{
    public MyWorkScope Scope { get; init; }
    public int? FilteredEmployeeId { get; init; }
    public List<MyWorkCaseItem> OverdueSlaCases { get; init; } = new();
    public List<MyWorkCaseItem> UrgentAndDueSoonCases { get; init; } = new();
    public List<MyWorkCorrespondenceItem> DueAndOverdueCorrespondences { get; init; } = new();

    public int OverdueSlaCount => OverdueSlaCases.Count;
    public int UrgentAndDueSoonCount => UrgentAndDueSoonCases.Count;
    public int DueAndOverdueCorrespondencesCount => DueAndOverdueCorrespondences.Count;
    public int TotalCount => OverdueSlaCount + UrgentAndDueSoonCount + DueAndOverdueCorrespondencesCount;
}
