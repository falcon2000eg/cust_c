using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// سجل عطل عداد مرتبط بشكوى (علاقة 1:N)؛ تُحسب الأيام ديناميكياً ولا تُخزّن كعمود ثابت.
/// </summary>
public class CaseMeterFault
{
    public const int MaxNotesLength = 1000;

    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    [Required]
    public int FaultTypeId { get; set; }
    [ForeignKey("FaultTypeId")]
    public virtual MeterFaultType? FaultType { get; set; }

    [Required]
    public DateTime FaultStartDate { get; set; }

    /// <summary>
    /// تاريخ عودة العداد للعمل؛ null يعني أن العطل «مستمر».
    /// </summary>
    public DateTime? MeterReturnDate { get; set; }

    /// <summary>
    /// بداية فترة المحاسبة المرتبطة بالعطل (اختياري).
    /// </summary>
    public DateTime? BillingPeriodFrom { get; set; }

    /// <summary>
    /// نهاية فترة المحاسبة المرتبطة بالعطل (اختياري).
    /// </summary>
    public DateTime? BillingPeriodTo { get; set; }

    [MaxLength(MaxNotesLength)]
    public string? Notes { get; set; }

    [Required]
    public DateTime CreatedDate { get; set; }

    public DateTime? ModifiedDate { get; set; }

    public bool IsDeleted { get; set; } = false;
}

/// <summary>
/// نموذج إدخال لإضافة أو تعديل سجل عطل عداد.
/// </summary>
public sealed class SaveCaseMeterFaultRequest
{
    public int FaultTypeId { get; init; }
    public DateTime FaultStartDate { get; init; }
    public DateTime? MeterReturnDate { get; init; }
    public DateTime? BillingPeriodFrom { get; init; }
    public DateTime? BillingPeriodTo { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// كائن عرض لعطل عداد واحد مع الأيام المحسوبة ديناميكياً.
/// </summary>
public sealed class CaseMeterFaultDto
{
    public const string OngoingDisplay = "مستمر";

    public int Id { get; init; }
    public int CaseId { get; init; }
    public int FaultTypeId { get; init; }
    public string FaultTypeName { get; init; } = string.Empty;
    public bool IsFaultTypeActive { get; init; } = true;
    public DateTime FaultStartDate { get; init; }
    public DateTime? MeterReturnDate { get; init; }
    public DateTime? BillingPeriodFrom { get; init; }
    public DateTime? BillingPeriodTo { get; init; }
    public string? Notes { get; init; }
    public DateTime CreatedDate { get; init; }
    public DateTime? ModifiedDate { get; init; }
    public bool IsOngoing { get; init; }
    public int FaultDays { get; init; }
    public string ReturnDateDisplay { get; init; } = OngoingDisplay;
    public string BillingPeriodDisplay { get; init; } = "—";
}

/// <summary>
/// ملخص أعطال العداد لشكوى معينة مع الإجمالي المحسوب ديناميكياً.
/// </summary>
public sealed class CaseMeterFaultsOverviewDto
{
    public int CaseId { get; init; }
    public IReadOnlyList<CaseMeterFaultDto> Faults { get; init; } = Array.Empty<CaseMeterFaultDto>();
    public int TotalFaultDays { get; init; }
    public bool HasOngoingFault { get; init; }
}
