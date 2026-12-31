using CustomerIssuesManager.Core.Services;
using System;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// سبب ارتباط شكوى أخرى بالشكوى الحالية.
/// </summary>
public enum RelatedCaseMatchReason
{
    SubscriberNumber = 1,
    Phone = 2,
    Both = 3
}

/// <summary>
/// عنصر مختصر لعرض الشكاوى المرتبطة بنفس رقم المشترك أو رقم الهاتف.
/// </summary>
public sealed class RelatedCaseItem
{
    public int CaseId { get; init; }
    public string? CaseNumber { get; init; }
    public string DisplayNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? SubscriberNumber { get; init; }
    public string? Phone { get; init; }
    public string? Title { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public string Priority { get; init; } = string.Empty;
    public DateTime? DisplayDate { get; init; }
    public RelatedCaseMatchReason MatchReason { get; init; }

    public string SubjectDisplay =>
        !string.IsNullOrWhiteSpace(Title)
            ? Title.Trim()
            : (!string.IsNullOrWhiteSpace(CategoryName) ? CategoryName : CustomerName);

    public string FormattedDate =>
        DateDisplayFormatter.IsValidDisplayDate(DisplayDate)
            ? DateDisplayFormatter.FormatDate(DisplayDate)
            : "—";

    public string MatchReasonArabic => MatchReason switch
    {
        RelatedCaseMatchReason.Both => "المشترك والهاتف",
        RelatedCaseMatchReason.SubscriberNumber => "نفس رقم المشترك",
        RelatedCaseMatchReason.Phone => "نفس رقم الهاتف",
        _ => "مرتبطة"
    };
}
