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
    public bool RequiresReply { get; init; } = true;
    public DateTime? ExpectedReplyDate { get; init; }
    public bool IsOverdueExpectedReply { get; init; }
    public int DaysPastExpectedReply { get; init; }
    public int WaitingDays { get; init; }
    public string CaseStatus { get; init; } = string.Empty;
    public string CasePriority { get; init; } = CasePriorities.Default;
    public int AttachmentsCount { get; init; }

    public bool HasAttachments => AttachmentsCount > 0;

    public string WaitingSeverity => IsOverdueExpectedReply || WaitingDays >= 14
        ? "Critical"
        : (WaitingDays >= 7 ? "Warning" : "Normal");

    public string ExpectedReplyStatusLabel
    {
        get
        {
            if (!ExpectedReplyDate.HasValue || ExpectedReplyDate.Value == DateTime.MinValue || ExpectedReplyDate.Value.Year <= 1900)
            {
                return "—";
            }

            if (IsOverdueExpectedReply)
            {
                return DaysPastExpectedReply switch
                {
                    1 => "متأخر يوم واحد",
                    2 => "متأخر يومان",
                    >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"متأخر {DaysPastExpectedReply} أيام"),
                    _ => string.Create(CultureInfo.InvariantCulture, $"متأخر {DaysPastExpectedReply} يوم")
                };
            }

            if (DaysPastExpectedReply == 0)
            {
                return "مستحق اليوم";
            }

            int remaining = Math.Abs(DaysPastExpectedReply);
            return remaining switch
            {
                1 => "متبقي يوم واحد",
                2 => "متبقي يومان",
                >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"متبقي {remaining} أيام"),
                _ => string.Create(CultureInfo.InvariantCulture, $"متبقي {remaining} يوم")
            };
        }
    }

    public static (bool IsOverdue, int DaysPast) ComputeExpectedReplyStatus(
        DateTime? expectedReplyDate,
        DateTime? referenceToday = null)
    {
        if (!expectedReplyDate.HasValue || expectedReplyDate.Value == DateTime.MinValue || expectedReplyDate.Value.Year <= 1900)
        {
            return (false, 0);
        }

        var today = (referenceToday ?? DateTime.Today).Date;
        int diffDays = (int)(today - expectedReplyDate.Value.Date).TotalDays;
        return (diffDays > 0, diffDays);
    }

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
