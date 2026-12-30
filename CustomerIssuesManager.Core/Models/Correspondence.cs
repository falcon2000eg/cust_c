using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// يمثل جدول المراسلات
/// </summary>
public class Correspondence
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    [Required]
    public int CaseSequenceNumber { get; set; }

    [Required]
    public string YearlySequenceNumber { get; set; } = string.Empty;

    [MaxLength(100)]
    public string? ManualReferenceNumber { get; set; }

    public string? Sender { get; set; }

    public string? Receiver { get; set; }

    public string? Subject { get; set; }

    [Required]
    public string MessageContent { get; set; } = string.Empty;

    public DateTime SentDate { get; set; } = DateTime.Now;

    public DateTime? DateReceived { get; set; }

    public string? ResponseContent { get; set; }

    public DateTime? ResponseDate { get; set; }

    [Required]
    public int CreatedById { get; set; }
    [ForeignKey("CreatedById")]
    public virtual Employee? CreatedBy { get; set; }

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    /// <summary>
    /// علامة الحذف المؤقت (النقل إلى سلة المحذوفات)
    /// </summary>
    public bool IsDeleted { get; set; } = false;

    public DateTime? DeletedAt { get; set; }

    public int? DeletedById { get; set; }
    [ForeignKey("DeletedById")]
    public virtual Employee? DeletedBy { get; set; }
}
