using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// سجل نقل رقم المشترك المرتبط بشكوى (علاقة 1:0..1 لكل شكوى وسجل تاريخي زمني عبر الشكاوى دون تعديل بيانات العملاء التاريخية).
/// </summary>
public class CaseSubscriberTransfer
{
    public const int MaxSubscriberNumberLength = 64;
    public const int MaxCustomerNameLength = 200;
    public const int MaxNotesLength = 1000;

    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    [Required]
    [MaxLength(MaxSubscriberNumberLength)]
    public string SubscriberNumber { get; set; } = string.Empty;

    [Required]
    [MaxLength(MaxSubscriberNumberLength)]
    public string NormalizedSubscriberDigits { get; set; } = string.Empty;

    [Required]
    [MaxLength(MaxCustomerNameLength)]
    public string PreviousCustomerName { get; set; } = string.Empty;

    public DateTime? PreviousContractDate { get; set; }

    [Required]
    [MaxLength(MaxCustomerNameLength)]
    public string NewCustomerName { get; set; } = string.Empty;

    public DateTime? NewContractDate { get; set; }

    [Required]
    public DateTime TransferDate { get; set; }

    public DateTime? ActualGasConsumptionStartDate { get; set; }

    [MaxLength(MaxNotesLength)]
    public string? Notes { get; set; }

    [Required]
    public DateTime CreatedDate { get; set; }

    public DateTime? ModifiedDate { get; set; }
}

/// <summary>
/// طلب حفظ أو تحديث سجل نقل رقم المشترك لشكوى (1:0..1).
/// </summary>
public sealed class SaveCaseSubscriberTransferRequest
{
    public int CaseId { get; init; }
    public string SubscriberNumber { get; init; } = string.Empty;
    public string PreviousCustomerName { get; init; } = string.Empty;
    public DateTime? PreviousContractDate { get; init; }
    public string NewCustomerName { get; init; } = string.Empty;
    public DateTime? NewContractDate { get; init; }
    public DateTime TransferDate { get; init; }
    public DateTime? ActualGasConsumptionStartDate { get; init; }
    public string? Notes { get; init; }
}

/// <summary>
/// كائن عرض سجل نقل رقم المشترك المرتبط بشكوى واحدة (1:0..1).
/// </summary>
public sealed class CaseSubscriberTransferDto
{
    public int Id { get; init; }
    public int CaseId { get; init; }
    public string SubscriberNumber { get; init; } = string.Empty;
    public string NormalizedSubscriberDigits { get; init; } = string.Empty;
    public string PreviousCustomerName { get; init; } = string.Empty;
    public DateTime? PreviousContractDate { get; init; }
    public string NewCustomerName { get; init; } = string.Empty;
    public DateTime? NewContractDate { get; init; }
    public DateTime TransferDate { get; init; }
    public DateTime? ActualGasConsumptionStartDate { get; init; }
    public string? Notes { get; init; }
    public DateTime CreatedDate { get; init; }
    public DateTime? ModifiedDate { get; init; }
}

/// <summary>
/// عنصر السجل التاريخي الزمني لنقل رقم المشترك عبر الشكاوى غير المحذوفة.
/// </summary>
public sealed class SubscriberTransferHistoryItemDto
{
    public int Id { get; init; }
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string SubscriberNumber { get; init; } = string.Empty;
    public string PreviousCustomerName { get; init; } = string.Empty;
    public DateTime? PreviousContractDate { get; init; }
    public string NewCustomerName { get; init; } = string.Empty;
    public DateTime? NewContractDate { get; init; }
    public DateTime TransferDate { get; init; }
    public DateTime? ActualGasConsumptionStartDate { get; init; }
    public string? Notes { get; init; }
}
