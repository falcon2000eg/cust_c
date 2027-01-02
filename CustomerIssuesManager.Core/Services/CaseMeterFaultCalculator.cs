using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// فترة عطل مبسطة للتحقق من التداخل وحساب عدد الأيام.
/// </summary>
public readonly record struct MeterFaultInterval(
    int Id,
    DateTime FaultStartDate,
    DateTime? MeterReturnDate);

/// <summary>
/// نتيجة التحقق من صلاحية وتداخل فترة عطل العداد.
/// </summary>
public readonly struct MeterFaultValidationResult
{
    public bool IsValid { get; }
    public string? ErrorMessage { get; }

    private MeterFaultValidationResult(bool isValid, string? errorMessage)
    {
        IsValid = isValid;
        ErrorMessage = errorMessage;
    }

    public static MeterFaultValidationResult Valid() => new(true, null);
    public static MeterFaultValidationResult Invalid(string errorMessage) => new(false, errorMessage);
}

/// <summary>
/// حاسبة نقية (Pure Core) لفترات وأيام أعطال العدادات بدون أي تخزين ثابت للأيام
/// وبدون أي استخدام مباشر لـ DateTime.Today أو DateTime.Now.
/// </summary>
public static class CaseMeterFaultCalculator
{
    public const string OngoingDisplayLabel = CaseMeterFaultDto.OngoingDisplay;

    /// <summary>
    /// يحسب عدد أيام العطل ديناميكياً:
    /// - العطل المغلق [Start, Return): (Return.Date - Start.Date).Days (يوم البداية محسوب ويوم العودة غير محسوب؛ Return == Start يعطي 0).
    /// - العطل المستمر [Start, null): (today.Date - Start.Date).Days + 1 (اليوم الحالي محسوب؛ يتطلب Start.Date &lt;= today.Date).
    /// </summary>
    public static int ComputeFaultDays(DateTime faultStartDate, DateTime? meterReturnDate, DateTime today)
    {
        var start = faultStartDate.Date;
        var localToday = today.Date;

        if (meterReturnDate.HasValue)
        {
            var ret = meterReturnDate.Value.Date;
            if (ret < start)
            {
                throw new ArgumentException("تاريخ عودة العداد لا يمكن أن يكون قبل تاريخ بداية العطل.", nameof(meterReturnDate));
            }

            return (ret - start).Days;
        }

        if (start > localToday)
        {
            throw new ArgumentException("تاريخ بداية العطل لا يمكن أن يكون في المستقبل (بعد تاريخ اليوم).", nameof(faultStartDate));
        }

        return (localToday - start).Days + 1;
    }

    /// <summary>
    /// يحسب عدد أيام العطل بأمان مع حماية انحراف ساعة الجهاز (AUD-011):
    /// يعيد 0 بدلاً من رمي استثناء إذا كان تاريخ النهاية الفعلي أقدم من تاريخ البداية.
    /// </summary>
    public static int ComputeFaultDaysSafe(DateTime faultStartDate, DateTime? meterReturnDate, DateTime today)
    {
        var effectiveEndDate = meterReturnDate?.Date ?? today.Date;
        if (effectiveEndDate < faultStartDate.Date)
        {
            return 0;
        }

        return ComputeFaultDays(faultStartDate, meterReturnDate, today);
    }

    /// <summary>
    /// يحسب إجمالي أيام العطل لشكوى عبر جمع الفترات المغلقة والمستمرة ديناميكياً.
    /// </summary>
    public static int ComputeTotalFaultDays(IEnumerable<MeterFaultInterval> faults, DateTime today)
    {
        ArgumentNullException.ThrowIfNull(faults);

        int total = 0;
        foreach (var fault in faults)
        {
            total += ComputeFaultDays(fault.FaultStartDate, fault.MeterReturnDate, today);
        }

        return total;
    }

    /// <summary>
    /// يتحقق مما إذا كانت فترتا عطل متداخلتين.
    /// تُعامل الفترة المغلقة كفترة نصف مفتوحة [S, E) والفترة المستمرة كـ [S, +∞).
    /// التماس [S1, X) مع [X, E2) أو [X, +∞) صالح وغير متداخل.
    /// تُعالج فترة الصفر يوم [D, D) بدقة: تتداخل مع [S, E) فقط إذا كان S &lt;= D &lt; E (أو S &lt;= D للمستمر)، أو مع [D, D) أخرى في نفس اليوم.
    /// </summary>
    public static bool DoIntervalsOverlap(
        DateTime firstStart,
        DateTime? firstReturn,
        DateTime secondStart,
        DateTime? secondReturn)
    {
        var s1 = firstStart.Date;
        DateTime? e1 = firstReturn?.Date;
        var s2 = secondStart.Date;
        DateTime? e2 = secondReturn?.Date;

        bool firstIsZeroDay = e1.HasValue && s1 == e1.Value;
        bool secondIsZeroDay = e2.HasValue && s2 == e2.Value;

        if (firstIsZeroDay && secondIsZeroDay)
        {
            return s1 == s2;
        }

        if (firstIsZeroDay)
        {
            return s2 <= s1 && (!e2.HasValue || s1 < e2.Value);
        }

        if (secondIsZeroDay)
        {
            return s1 <= s2 && (!e1.HasValue || s2 < e1.Value);
        }

        bool s1BeforeE2 = !e2.HasValue || s1 < e2.Value;
        bool s2BeforeE1 = !e1.HasValue || s2 < e1.Value;
        return s1BeforeE2 && s2BeforeE1;
    }

    /// <summary>
    /// يتحقق من صلاحية تواريخ العطل (بما يشمل عدم التداخل مع فترات أخرى على نفس الشكوى وعدم وجود أكثر من عطل مستمر واحد).
    /// لا يرفض تاريخ نهاية فترة محاسبة مستقبلي (BillingPeriodTo)، ويكتفي بالتحقق من BillingPeriodTo &gt;= BillingPeriodFrom عند إدخال كليهما.
    /// </summary>
    public static MeterFaultValidationResult ValidateFault(
        DateTime faultStartDate,
        DateTime? meterReturnDate,
        DateTime? billingPeriodFrom,
        DateTime? billingPeriodTo,
        DateTime today,
        IEnumerable<MeterFaultInterval> existingActiveFaults,
        int? excludeFaultId = null,
        DateTime? originalFaultStartDate = null,
        DateTime? originalMeterReturnDate = null)
    {
        ArgumentNullException.ThrowIfNull(existingActiveFaults);

        var localToday = today.Date;
        var start = faultStartDate.Date;

        if (start == DateTime.MinValue || start.Year <= CaseAuditSerializer.MinEffectiveYear)
        {
            return MeterFaultValidationResult.Invalid("يرجى تحديد تاريخ بداية عطل صالح.");
        }

        var startFutureCheck = CaseDateValidator.ValidateNotFutureDate(
            start,
            "تاريخ بداية العطل",
            originalStoredValue: originalFaultStartDate,
            today: localToday);
        if (!startFutureCheck.IsValid)
        {
            return MeterFaultValidationResult.Invalid(startFutureCheck.ErrorMessage!);
        }

        DateTime? ret = null;
        if (meterReturnDate.HasValue)
        {
            ret = meterReturnDate.Value.Date;
            if (ret.Value == DateTime.MinValue || ret.Value.Year <= CaseAuditSerializer.MinEffectiveYear)
            {
                return MeterFaultValidationResult.Invalid("تاريخ عودة العداد غير صالح.");
            }

            var returnFutureCheck = CaseDateValidator.ValidateNotFutureDate(
                ret,
                "تاريخ عودة العداد",
                originalStoredValue: originalMeterReturnDate,
                today: localToday);
            if (!returnFutureCheck.IsValid)
            {
                return MeterFaultValidationResult.Invalid(returnFutureCheck.ErrorMessage!);
            }

            if (ret.Value < start)
            {
                return MeterFaultValidationResult.Invalid("تاريخ عودة العداد لا يمكن أن يكون قبل تاريخ بداية العطل.");
            }
        }

        if (billingPeriodFrom.HasValue && billingPeriodTo.HasValue)
        {
            if (billingPeriodTo.Value.Date < billingPeriodFrom.Value.Date)
            {
                return MeterFaultValidationResult.Invalid("نهاية فترة المحاسبة لا يمكن أن تكون قبل بدايتها.");
            }
        }

        foreach (var existing in existingActiveFaults)
        {
            if (excludeFaultId.HasValue && existing.Id == excludeFaultId.Value)
            {
                continue;
            }

            if (!ret.HasValue && !existing.MeterReturnDate.HasValue)
            {
                return MeterFaultValidationResult.Invalid(
                    "يوجد بالفعل عطل مستمر مسجّل لهذه الشكوى. لا يمكن إضافة أكثر من عطل مستمر واحد في نفس الوقت.");
            }

            if (DoIntervalsOverlap(start, ret, existing.FaultStartDate, existing.MeterReturnDate))
            {
                var existingRange = existing.MeterReturnDate.HasValue
                    ? $"{DateDisplayFormatter.FormatDate(existing.FaultStartDate)} إلى {DateDisplayFormatter.FormatDate(existing.MeterReturnDate)}"
                    : $"{DateDisplayFormatter.FormatDate(existing.FaultStartDate)} ({OngoingDisplayLabel})";

                return MeterFaultValidationResult.Invalid(
                    $"فترة العطل تتداخل مع فترة عطل أخرى مسجّلة على نفس الشكوى ({existingRange}).");
            }
        }

        return MeterFaultValidationResult.Valid();
    }

    public static string FormatBillingPeriod(DateTime? from, DateTime? to)
    {
        if (!from.HasValue && !to.HasValue)
        {
            return "—";
        }

        if (from.HasValue && to.HasValue)
        {
            return $"{DateDisplayFormatter.FormatDate(from)} ← {DateDisplayFormatter.FormatDate(to)}";
        }

        if (from.HasValue)
        {
            return $"من {DateDisplayFormatter.FormatDate(from)}";
        }

        return $"حتى {DateDisplayFormatter.FormatDate(to)}";
    }
}
