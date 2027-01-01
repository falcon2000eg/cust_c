using CustomerIssuesManager.Core.Models;
using System;
using System.Globalization;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// نتيجة الحساب الديناميكي لخطأ القراءة (مدة الخطأ، الفرق الحسابي، واتجاه الفرق).
/// </summary>
public readonly record struct MeterReadingErrorCalculation(
    int TotalDays,
    int CalendarMonths,
    int RemainingDays,
    string DurationDisplayArabic,
    decimal AbsoluteDifference,
    MeterReadingErrorDirection Direction,
    string DirectionDisplayArabic);

/// <summary>
/// حاسبة نقية (Pure Core) لمدة وفرق واتجاه خطأ قراءة العداد بدون أي معادلات مالية أو فواتير.
/// </summary>
public static class MeterReadingErrorCalculator
{
    public const string InFavorOfSubscriberLabel = "لصالح المشترك (يُرد له)";
    public const string AgainstSubscriberLabel = "عليه";
    public const string NoDifferenceLabel = "لا يوجد فرق";

    public static MeterReadingErrorCalculation Calculate(
        decimal wrongReading,
        decimal correctReading,
        DateTime errorStartDate,
        DateTime correctReadingDate)
    {
        if (wrongReading < 0m)
        {
            throw new ArgumentException("القراءة الخاطئة لا يمكن أن تكون قيمة سالبة.", nameof(wrongReading));
        }

        if (correctReading < 0m)
        {
            throw new ArgumentException("القراءة الصحيحة لا يمكن أن تكون قيمة سالبة.", nameof(correctReading));
        }

        var start = errorStartDate.Date;
        var end = correctReadingDate.Date;
        if (end < start)
        {
            throw new ArgumentException("تاريخ ظهور القراءة الصحيحة لا يمكن أن يكون قبل تاريخ بداية الخطأ.", nameof(correctReadingDate));
        }

        int totalDays = (end - start).Days;
        var (months, remainingDays) = ComputeCalendarMonthsAndDays(start, end);
        string durationArabic = FormatDurationArabic(months, remainingDays, totalDays);

        decimal absDiff = Math.Abs(wrongReading - correctReading);
        var direction = DetermineDirection(wrongReading, correctReading);
        string directionArabic = GetDirectionArabicLabel(direction);

        return new MeterReadingErrorCalculation(
            totalDays,
            months,
            remainingDays,
            durationArabic,
            absDiff,
            direction,
            directionArabic);
    }

    public static (int Months, int RemainingDays) ComputeCalendarMonthsAndDays(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        if (end < start)
        {
            throw new ArgumentException("تاريخ النهاية لا يمكن أن يكون قبل تاريخ البداية.", nameof(endDate));
        }

        int months = 0;
        while (start.AddMonths(months + 1) <= end)
        {
            months++;
        }

        int remainingDays = (end - start.AddMonths(months)).Days;
        return (months, remainingDays);
    }

    public static MeterReadingErrorDirection DetermineDirection(decimal wrongReading, decimal correctReading)
    {
        if (wrongReading > correctReading)
        {
            return MeterReadingErrorDirection.InFavorOfSubscriber;
        }

        if (wrongReading < correctReading)
        {
            return MeterReadingErrorDirection.AgainstSubscriber;
        }

        return MeterReadingErrorDirection.NoDifference;
    }

    public static string GetDirectionArabicLabel(MeterReadingErrorDirection direction) => direction switch
    {
        MeterReadingErrorDirection.InFavorOfSubscriber => InFavorOfSubscriberLabel,
        MeterReadingErrorDirection.AgainstSubscriber => AgainstSubscriberLabel,
        _ => NoDifferenceLabel
    };

    public static string FormatDurationArabic(int months, int remainingDays, int totalDays)
    {
        if (months <= 0)
        {
            return FormatArabicDays(totalDays);
        }

        string monthsPart = FormatArabicMonths(months);
        string totalDaysPart = FormatArabicDays(totalDays);

        if (remainingDays <= 0)
        {
            return $"{monthsPart} ({totalDaysPart})";
        }

        string remainingPart = FormatArabicDays(remainingDays);
        return $"{monthsPart} و{remainingPart} ({totalDaysPart})";
    }

    public static string FormatArabicDays(int days)
    {
        var inv = days.ToString(CultureInfo.InvariantCulture);
        return days switch
        {
            0 => "0 أيام",
            1 => "يوم واحد",
            2 => "يومان",
            >= 3 and <= 10 => $"{inv} أيام",
            _ => $"{inv} يوماً"
        };
    }

    public static string FormatArabicMonths(int months)
    {
        var inv = months.ToString(CultureInfo.InvariantCulture);
        return months switch
        {
            0 => "0 أشهر",
            1 => "شهر واحد",
            2 => "شهران",
            >= 3 and <= 10 => $"{inv} أشهر",
            _ => $"{inv} شهراً"
        };
    }
}
