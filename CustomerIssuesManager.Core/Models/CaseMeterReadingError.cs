using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// اتجاه فرق القراءة بين القراءة الخاطئة والصحيحة (حسابي فقط دون أي معادلات مالية).
/// </summary>
public enum MeterReadingErrorDirection
{
    NoDifference = 0,
    InFavorOfSubscriber = 1,
    AgainstSubscriber = 2
}

/// <summary>
/// سجل خطأ قراءة عداد مرتبط بشكوى (علاقة 1:0..1)؛ تُحسب المدة والفرق والاتجاه ديناميكياً.
/// </summary>
public class CaseMeterReadingError
{
    public const int MaxCausedByLength = 200;
    public const int MaxHandlingLength = 1000;

    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    [Required]
    public decimal WrongReading { get; set; }

    [Required]
    public decimal CorrectReading { get; set; }

    [MaxLength(MaxCausedByLength)]
    public string? CausedBy { get; set; }

    [Required]
    public DateTime ErrorStartDate { get; set; }

    [Required]
    public DateTime CorrectReadingDate { get; set; }

    [MaxLength(MaxHandlingLength)]
    public string? ConsumptionDifferenceHandling { get; set; }

    [Required]
    public DateTime CreatedDate { get; set; }

    public DateTime? ModifiedDate { get; set; }
}

/// <summary>
/// نموذج إدخال لحفظ أو تحديث سجل خطأ القراءة (1:0..1) لشكوى.
/// </summary>
public sealed class SaveMeterReadingErrorRequest
{
    public decimal WrongReading { get; init; }
    public decimal CorrectReading { get; init; }
    public string? CausedBy { get; init; }
    public DateTime ErrorStartDate { get; init; }
    public DateTime CorrectReadingDate { get; init; }
    public string? ConsumptionDifferenceHandling { get; init; }
}

/// <summary>
/// كائن عرض لسجل خطأ قراءة العداد مع القيم المحسوبة ديناميكياً (الأيام، الأشهر، الفرق، الاتجاه).
/// </summary>
public sealed class CaseMeterReadingErrorDto
{
    public int Id { get; init; }
    public int CaseId { get; init; }
    public decimal WrongReading { get; init; }
    public decimal CorrectReading { get; init; }
    public string? CausedBy { get; init; }
    public DateTime ErrorStartDate { get; init; }
    public DateTime CorrectReadingDate { get; init; }
    public string? ConsumptionDifferenceHandling { get; init; }
    public DateTime CreatedDate { get; init; }
    public DateTime? ModifiedDate { get; init; }
    public int TotalDays { get; init; }
    public int CalendarMonths { get; init; }
    public int RemainingDays { get; init; }
    public string DurationDisplayArabic { get; init; } = string.Empty;
    public decimal AbsoluteDifference { get; init; }
    public MeterReadingErrorDirection Direction { get; init; }
    public string DirectionDisplayArabic { get; init; } = string.Empty;
}
