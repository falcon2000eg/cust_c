using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// عنصر عرض خفيف للمراسلات التي لم يُسجَّل لها رد بعد (بانتظار الرد).
/// </summary>
public sealed class PendingCorrespondenceItem
{
    public int CorrespondenceId { get; init; }
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? SubscriberNumber { get; init; }
    public string YearlySequenceNumber { get; init; } = string.Empty;
    public string? ManualReferenceNumber { get; init; }
    public string? Sender { get; init; }
    public string? Receiver { get; init; }
    public string? Subject { get; init; }
    public DateTime SentDate { get; init; }
    public int WaitingDays { get; init; }
    public string CaseStatus { get; init; } = string.Empty;
    public string CasePriority { get; init; } = CasePriorities.Default;

    public string WaitingSeverity => WaitingDays >= 14
        ? "Critical"
        : (WaitingDays >= 7 ? "Warning" : "Normal");

    public string WaitingDaysLabel => WaitingDays switch
    {
        <= 0 => "اليوم",
        1 => "يوم واحد",
        2 => "يومان",
        >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"{WaitingDays} أيام"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{WaitingDays} يوم")
    };

    public static int ComputeWaitingDays(DateTime sentDate, DateTime? referenceToday = null)
    {
        if (sentDate == default || sentDate.Year <= 1900)
        {
            return 0;
        }

        var today = (referenceToday ?? DateTime.Today).Date;
        var days = (int)(today - sentDate.Date).TotalDays;
        return days > 0 ? days : 0;
    }
}
