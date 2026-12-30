using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// عنصر عرض خفيف لقائمة المشتركين في شاشة سجل المشتركين.
/// </summary>
public sealed class CustomerListItem
{
    public int Id { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string SubscriberNumber { get; init; } = string.Empty;
    public string NormalizedSubscriberNumber { get; init; } = string.Empty;
    public string? Phone { get; init; }
    public string? Address { get; init; }
    public string? Notes { get; init; }
    public int TotalCasesCount { get; init; }
    public int OpenCasesCount { get; init; }
    public DateTime? LastCaseDate { get; init; }
    public DateTime CreatedDate { get; init; }
}

/// <summary>
/// عنصر سجل زمني خفيف لشكوى مرتبطة بملف مشترك.
/// </summary>
public sealed class SubscriberCaseTimelineItem
{
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? SubscriberNumber { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Priority { get; init; } = CasePriorities.Default;
    public DateTime? EffectiveDate { get; init; }
    public DateTime? SolvedDate { get; init; }
    public int AgeDays { get; init; }
    public string? AgingBucket { get; init; }
    public bool IsActive { get; init; }
    public bool IsOverdueActive { get; init; }
    public string? ResponsibleEmployeeName { get; init; }
    public int CorrespondencesCount { get; init; }
    public int AttachmentsCount { get; init; }

    public string AgeLabel
    {
        get
        {
            if (AgeDays <= 0)
            {
                return EffectiveDate.HasValue ? "اليوم" : "غير محدد";
            }

            if (AgeDays >= 365)
            {
                double years = AgeDays / 365.25;
                return string.Create(CultureInfo.InvariantCulture, $"{years:F1} سنة ({AgeDays} يوم)");
            }

            return AgeDays switch
            {
                1 => "يوم واحد",
                2 => "يومان",
                >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"{AgeDays} أيام"),
                _ => string.Create(CultureInfo.InvariantCulture, $"{AgeDays} يوم")
            };
        }
    }
}

/// <summary>
/// ملخص شامل لملف المشترك وتاريخ جميع شكاواه ومراسلاته ومرفقاته غير المحذوفة.
/// </summary>
public sealed class SubscriberProfileSummary
{
    public Customer? CustomerRecord { get; init; }
    public string DisplaySubscriberNumber { get; init; } = string.Empty;
    public string NormalizedSubscriberNumber { get; init; } = string.Empty;
    public bool IsCanonicalSubscriberNumber { get; init; }
    public string PrimaryCustomerName { get; init; } = string.Empty;
    public List<string> KnownCustomerNames { get; init; } = new();
    public string? Phone { get; init; }
    public string? Address { get; init; }
    public string? Notes { get; init; }
    public int TotalCases { get; init; }
    public int OpenCases { get; init; }
    public int NewCases { get; init; }
    public int InProgressCases { get; init; }
    public int SolvedCases { get; init; }
    public int ClosedCases { get; init; }
    public int OverdueCases { get; init; }
    public int TotalCorrespondences { get; init; }
    public int PendingReplyCorrespondences { get; init; }
    public int OverdueReplyCorrespondences { get; init; }
    public int TotalAttachments { get; init; }
    public DateTime? FirstCaseDate { get; init; }
    public DateTime? LastCaseDate { get; init; }
    public List<SubscriberCaseTimelineItem> Cases { get; init; } = new();
}
