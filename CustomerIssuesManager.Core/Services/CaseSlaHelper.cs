using CustomerIssuesManager.Core.Models;
using System;
using System.Globalization;

namespace CustomerIssuesManager.Core.Services;

public enum CaseSlaStatus
{
    NotConfigured = 0,
    Completed = 1,
    OnTrack = 2,
    DueSoon = 3,
    Overdue = 4
}

public sealed record CaseSlaEvaluation(
    CaseSlaStatus Status,
    int? SlaTargetDays,
    DateTime? EffectiveStartDate,
    DateTime? DueDate,
    int RemainingDays,
    int OverdueDays,
    string BadgeText,
    string DetailText)
{
    public bool IsAlert => Status is CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon;
    public bool IsOverdue => Status == CaseSlaStatus.Overdue;
    public bool IsDueSoon => Status == CaseSlaStatus.DueSoon;
    public bool HasDisplayBadge => Status is CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon;
}

/// <summary>
/// محرك حساب مهلة الاستجابة المستهدفة (SLA) للشكاوى بناءً على التصنيف والتاريخ الفعلي (ReceivedDate ?? CreatedDate)
/// بشكل حتمي عبر TimeProvider دون المساس بحسابات شرائح العمر في CaseAgingHelper.
/// </summary>
public static class CaseSlaHelper
{
    public const int MinSlaTargetDays = 1;
    public const int MaxSlaTargetDays = 365;
    public const int SlaDueSoonWarningDays = 2;

    public static (bool IsValid, string? ErrorMessage) ValidateSlaTargetDays(int? slaTargetDays)
    {
        if (!slaTargetDays.HasValue)
        {
            return (true, null);
        }

        if (slaTargetDays.Value < MinSlaTargetDays || slaTargetDays.Value > MaxSlaTargetDays)
        {
            return (false, $"مدة الاستجابة المستهدفة (SLA) يجب أن تكون بين {MinSlaTargetDays} و {MaxSlaTargetDays} يوماً، أو تُترك فارغة.");
        }

        return (true, null);
    }

    public static string FormatSlaDaysLabel(int? slaTargetDays)
    {
        if (!slaTargetDays.HasValue || slaTargetDays.Value <= 0)
        {
            return "غير محدد";
        }

        return FormatArabicDays(slaTargetDays.Value);
    }

    public static string FormatArabicDays(int days)
    {
        if (days <= 0)
        {
            return "اليوم";
        }

        return days switch
        {
            1 => "يوم واحد",
            2 => "يومان",
            >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"{days} أيام"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{days} يوم")
        };
    }

    public static CaseSlaEvaluation Evaluate(Case? caseEntity, TimeProvider? timeProvider = null)
    {
        if (caseEntity == null)
        {
            return NotConfigured(null);
        }

        var today = (timeProvider ?? TimeProvider.System).GetLocalNow().Date;
        return Evaluate(
            caseEntity.Status,
            caseEntity.ReceivedDate,
            caseEntity.CreatedDate,
            caseEntity.Category?.SlaTargetDays,
            today);
    }

    public static CaseSlaEvaluation Evaluate(CaseListItem? item, TimeProvider? timeProvider = null)
    {
        if (item == null)
        {
            return NotConfigured(null);
        }

        var today = (timeProvider ?? TimeProvider.System).GetLocalNow().Date;
        return Evaluate(
            item.Status,
            item.ReceivedDate,
            item.CreatedDate,
            item.CategorySlaTargetDays,
            today);
    }

    public static CaseSlaEvaluation Evaluate(
        string? status,
        DateTime? receivedDate,
        DateTime? createdDate,
        int? slaTargetDays,
        TimeProvider? timeProvider)
    {
        var today = (timeProvider ?? TimeProvider.System).GetLocalNow().Date;
        return Evaluate(status, receivedDate, createdDate, slaTargetDays, today);
    }

    public static CaseSlaEvaluation Evaluate(
        string? status,
        DateTime? receivedDate,
        DateTime? createdDate,
        int? slaTargetDays,
        DateTime? referenceToday = null)
    {
        if (!CaseStatuses.IsActive(status))
        {
            return new CaseSlaEvaluation(
                Status: CaseSlaStatus.Completed,
                SlaTargetDays: slaTargetDays is > 0 ? slaTargetDays : null,
                EffectiveStartDate: CaseAgingHelper.GetEffectiveCaseDate(receivedDate, createdDate)?.Date,
                DueDate: null,
                RemainingDays: 0,
                OverdueDays: 0,
                BadgeText: string.Empty,
                DetailText: "مكتملة");
        }

        if (!slaTargetDays.HasValue || slaTargetDays.Value <= 0)
        {
            return NotConfigured(null);
        }

        var effectiveStart = CaseAgingHelper.GetEffectiveCaseDate(receivedDate, createdDate);
        if (!effectiveStart.HasValue)
        {
            return NotConfigured(slaTargetDays);
        }

        var startDate = effectiveStart.Value.Date;
        var dueDate = startDate.AddDays(slaTargetDays.Value);
        var today = (referenceToday ?? DateTime.Today).Date;
        var remainingDays = (int)(dueDate - today).TotalDays;

        if (remainingDays < 0)
        {
            int overdueDays = -remainingDays;
            var badge = overdueDays switch
            {
                1 => "متأخرة يوم واحد",
                2 => "متأخرة يومان",
                >= 3 and <= 10 => string.Create(CultureInfo.InvariantCulture, $"متأخرة {overdueDays} أيام"),
                _ => string.Create(CultureInfo.InvariantCulture, $"متأخرة {overdueDays} يوم")
            };

            return new CaseSlaEvaluation(
                Status: CaseSlaStatus.Overdue,
                SlaTargetDays: slaTargetDays.Value,
                EffectiveStartDate: startDate,
                DueDate: dueDate,
                RemainingDays: 0,
                OverdueDays: overdueDays,
                BadgeText: badge,
                DetailText: $"{badge} (الاستحقاق: {DateDisplayFormatter.FormatDate(dueDate)})");
        }

        if (remainingDays <= SlaDueSoonWarningDays)
        {
            var badge = remainingDays == 0
                ? "تنتهي اليوم"
                : string.Create(CultureInfo.InvariantCulture, $"تنتهي خلال {FormatArabicDays(remainingDays)}");

            return new CaseSlaEvaluation(
                Status: CaseSlaStatus.DueSoon,
                SlaTargetDays: slaTargetDays.Value,
                EffectiveStartDate: startDate,
                DueDate: dueDate,
                RemainingDays: remainingDays,
                OverdueDays: 0,
                BadgeText: badge,
                DetailText: $"{badge} (الاستحقاق: {DateDisplayFormatter.FormatDate(dueDate)})");
        }

        var onTrackBadge = string.Create(CultureInfo.InvariantCulture, $"ضمن المهلة ({FormatArabicDays(remainingDays)})");
        return new CaseSlaEvaluation(
            Status: CaseSlaStatus.OnTrack,
            SlaTargetDays: slaTargetDays.Value,
            EffectiveStartDate: startDate,
            DueDate: dueDate,
            RemainingDays: remainingDays,
            OverdueDays: 0,
            BadgeText: onTrackBadge,
            DetailText: $"متبقي {FormatArabicDays(remainingDays)} حتى {DateDisplayFormatter.FormatDate(dueDate)}");
    }

    private static CaseSlaEvaluation NotConfigured(int? slaTargetDays) =>
        new(
            Status: CaseSlaStatus.NotConfigured,
            SlaTargetDays: slaTargetDays,
            EffectiveStartDate: null,
            DueDate: null,
            RemainingDays: 0,
            OverdueDays: 0,
            BadgeText: string.Empty,
            DetailText: "غير محدد");
}
