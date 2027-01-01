using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// القيم المعتمدة لأولوية المشكلة
/// </summary>
public static class CasePriorities
{
    public const string Normal = "عادية";
    public const string Medium = "متوسطة";
    public const string Urgent = "عاجلة";
    public const string Default = Medium;

    public static IReadOnlyList<string> All { get; } = new[]
    {
        Normal,
        Medium,
        Urgent
    };

    public static string Normalize(string? value)
    {
        var trimmed = value?.Trim();
        return trimmed switch
        {
            Normal => Normal,
            Medium => Medium,
            Urgent => Urgent,
            _ => Default
        };
    }

    public static int GetSortOrder(string? value)
    {
        return Normalize(value) switch
        {
            Urgent => 0,
            Medium => 1,
            Normal => 2,
            _ => 1
        };
    }
}

/// <summary>
    /// يمثل جدول المشاكل الرئيسي
/// </summary>
public class Case
{
    [Key]
    public int Id { get; set; }

    [MaxLength(20)]
    public string? CaseNumber { get; set; }

    [Required]
    public required string CustomerName { get; set; }

    [MaxLength(200)]
    public string? Title { get; set; }

    public string? SubscriberNumber { get; set; }
    public int? CustomerId { get; set; }
    [ForeignKey("CustomerId")]
    public virtual Customer? Customer { get; set; }
    public string? Phone { get; set; }
    public string? Address { get; set; }

    /// <summary>
    /// نوع المشترك (1 = منزلي، 2 = تجاري، null = غير محدد).
    /// </summary>
    public int? SubscriberType { get; set; }

    /// <summary>
    /// معرّف النشاط التجاري (مطلوب فقط عندما يكون نوع المشترك «تجاري»).
    /// </summary>
    public int? BusinessActivityId { get; set; }
    [ForeignKey("BusinessActivityId")]
    public virtual BusinessActivity? BusinessActivity { get; set; }

    /// <summary>
    /// رقم العداد (اختياري، حتى 64 حرفاً).
    /// </summary>
    [MaxLength(64)]
    public string? MeterNumber { get; set; }

    /// <summary>
    /// معرّف كود العداد من القائمة المرجعية (اختياري).
    /// </summary>
    public int? MeterCodeId { get; set; }
    [ForeignKey("MeterCodeId")]
    public virtual MeterCode? MeterCode { get; set; }

    [Required]
    public int CategoryId { get; set; }
    [ForeignKey("CategoryId")]
    public required virtual IssueCategory Category { get; set; }

    [Required]
    public required string Status { get; set; }

    [Required]
    public string Priority { get; set; } = CasePriorities.Default;

    public string? ProblemDescription { get; set; }
    public string? ActionsTaken { get; set; }
    public decimal? LastMeterReading { get; set; }
    public DateTime? LastReadingDate { get; set; }
    public decimal? DebtAmount { get; set; }
    public DateTime? ReceivedDate { get; set; }
    public DateTime? CreatedDate { get; set; } = DateTime.Now;

    [Required]
    public int CreatedById { get; set; }
    [ForeignKey("CreatedById")]
    public required virtual Employee CreatedBy { get; set; }

    public DateTime? ModifiedDate { get; set; }
    public int? ModifiedById { get; set; }
    [ForeignKey("ModifiedById")]
    public virtual Employee? ModifiedBy { get; set; }

    public DateTime? SolvedDate { get; set; }
    public int? SolvedById { get; set; }
    [ForeignKey("SolvedById")]
    public virtual Employee? SolvedBy { get; set; }

    public int? ResponsibleEmployeeId { get; set; }
    [ForeignKey("ResponsibleEmployeeId")]
    public virtual Employee? ResponsibleEmployee { get; set; }

    /// <summary>
    /// رمز التزامن التفاؤلي (Optimistic Concurrency Token) يزداد بمقدار 1 مع كل تعديل ناجح للحالة
    /// </summary>
    public int RowVersion { get; set; } = 1;

    /// <summary>
    /// علامة الحذف المؤقت (النقل إلى سلة المحذوفات)
    /// </summary>
    public bool IsDeleted { get; set; } = false;

    public DateTime? DeletedAt { get; set; }

    public int? DeletedById { get; set; }
    [ForeignKey("DeletedById")]
    public virtual Employee? DeletedBy { get; set; }

    /// <summary>
    /// Pre-normalized Arabic + digits search key maintained automatically for fast SQLite search.
    /// </summary>
    public string? NormalizedSearchText { get; set; }

    /// <summary>
    /// Indexed normalized subscriber digits/alphanumerics (slashes/dashes/spaces removed, Arabic digits normalized).
    /// </summary>
    [MaxLength(64)]
    public string? NormalizedSubscriberDigits { get; set; }

    // Navigation Properties
    public virtual ICollection<Correspondence> Correspondences { get; set; } = new List<Correspondence>();
    public virtual ICollection<Attachment> Attachments { get; set; } = new List<Attachment>();
    public virtual ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
    public virtual ICollection<CaseAction> CaseActions { get; set; } = new List<CaseAction>();
    public virtual ICollection<CaseMeterFault> MeterFaults { get; set; } = new List<CaseMeterFault>();
    public virtual CaseMeterReadingError? MeterReadingError { get; set; }
    public virtual CaseMeterTampering? MeterTampering { get; set; }
    public virtual CaseSubscriberTransfer? SubscriberTransfer { get; set; }
}
