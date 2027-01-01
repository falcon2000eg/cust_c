using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// سجل واقعة العبث بالعداد المرتبط بشكوى (علاقة 1:0..1) — بدون أي حسابات مالية أو غرامات.
/// </summary>
public class CaseMeterTampering
{
    public const int MaxDetailsLength = 2000;

    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    [Required]
    public int TamperingTypeId { get; set; }
    [ForeignKey("TamperingTypeId")]
    public virtual TamperingType? TamperingType { get; set; }

    /// <summary>
    /// تاريخ ضبط العبث (تاريخ فقط).
    /// </summary>
    [Required]
    public DateTime DetectedDate { get; set; }

    [MaxLength(MaxDetailsLength)]
    public string? Details { get; set; }

    [Required]
    public DateTime CreatedDate { get; set; }

    public DateTime? ModifiedDate { get; set; }
}

/// <summary>
/// طلب حفظ أو تحديث سجل العبث بالعداد لشكوى (1:0..1).
/// </summary>
public sealed class SaveCaseMeterTamperingRequest
{
    public int CaseId { get; init; }
    public int TamperingTypeId { get; init; }
    public DateTime DetectedDate { get; init; }
    public string? Details { get; init; }
}

/// <summary>
/// كائن عرض سجل العبث بالعداد للواجهة والتقارير.
/// </summary>
public sealed class CaseMeterTamperingDto
{
    public int Id { get; init; }
    public int CaseId { get; init; }
    public int TamperingTypeId { get; init; }
    public string TamperingTypeName { get; init; } = string.Empty;
    public bool TamperingTypeIsActive { get; init; } = true;
    public DateTime DetectedDate { get; init; }
    public string? Details { get; init; }
    public DateTime CreatedDate { get; init; }
    public DateTime? ModifiedDate { get; init; }
}
