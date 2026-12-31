using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Text.Json.Serialization;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// يمثل جدول الموظفين
/// </summary>
public class Employee
{
    [Key]
    public int Id { get; set; }

    [Required]
    public required string Name { get; set; }

    public string? Position { get; set; }

    [Required]
    public required string PerformanceNumber { get; set; }

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public bool IsActive { get; set; } = true;

    [MaxLength(256)]
    [JsonIgnore]
    public string? PasswordHash { get; set; }

    [Required]
    [MaxLength(32)]
    public string Role { get; set; } = EmployeeRoles.Default;

    public bool MustChangePassword { get; set; } = false;

    public int FailedLoginAttempts { get; set; } = 0;

    public DateTime? LockoutEndUtc { get; set; }

    [NotMapped]
    public bool IsCurrentlyLockedOut =>
        LockoutEndUtc.HasValue &&
        DateTime.SpecifyKind(LockoutEndUtc.Value, DateTimeKind.Utc) > DateTime.UtcNow;

    [NotMapped]
    public bool HasLockoutState => FailedLoginAttempts > 0 || LockoutEndUtc.HasValue;

    [NotMapped]
    public string RoleDisplayName => EmployeeRoles.GetArabicDisplayName(Role);

    [NotMapped]
    public bool HasPassword => !string.IsNullOrWhiteSpace(PasswordHash);

    [NotMapped]
    public string PasswordStatusDisplay => !HasPassword
        ? "لم تُعيّن بعد"
        : (MustChangePassword ? "مطلوب تغييرها" : "مُعيّنة");

    // Navigation Properties
    public virtual ICollection<Case> CreatedCases { get; set; } = new List<Case>();
    public virtual ICollection<Case> ModifiedCases { get; set; } = new List<Case>();
    public virtual ICollection<Case> SolvedCases { get; set; } = new List<Case>();
    public virtual ICollection<Case> ResponsibleCases { get; set; } = new List<Case>();
    public virtual ICollection<Correspondence> Correspondences { get; set; } = new List<Correspondence>();
    public virtual ICollection<Attachment> Attachments { get; set; } = new List<Attachment>();
    public virtual ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
}
