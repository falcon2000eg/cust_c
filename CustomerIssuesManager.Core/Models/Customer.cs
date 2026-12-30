using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// سجل المشترك المستقل (يرتبط بالشكاوى عبر CustomerId ورقم المشترك الموحّد).
/// </summary>
public class Customer
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(200)]
    public string CustomerName { get; set; } = string.Empty;

    [Required]
    [MaxLength(64)]
    public string SubscriberNumber { get; set; } = string.Empty;

    [Required]
    [MaxLength(64)]
    public string NormalizedSubscriberNumber { get; set; } = string.Empty;

    [MaxLength(50)]
    public string? Phone { get; set; }

    [MaxLength(500)]
    public string? Address { get; set; }

    [MaxLength(1000)]
    public string? Notes { get; set; }

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public DateTime? ModifiedDate { get; set; }

    public int? CreatedById { get; set; }
    [ForeignKey("CreatedById")]
    public virtual Employee? CreatedBy { get; set; }

    public int? ModifiedById { get; set; }
    [ForeignKey("ModifiedById")]
    public virtual Employee? ModifiedBy { get; set; }

    public virtual ICollection<Case> Cases { get; set; } = new List<Case>();
}
