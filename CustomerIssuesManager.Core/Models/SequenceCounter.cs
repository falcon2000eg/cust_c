using System;
using System.ComponentModel.DataAnnotations;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// جدول عدادات التسلسل التراكمي لضمان عدم تكرار أرقام الشكاوى والمراسلات بعد الحذف المؤقت أو النهائي.
/// </summary>
public class SequenceCounter
{
    [Key]
    [MaxLength(64)]
    public required string SequenceKey { get; set; }

    public int Year { get; set; }

    public int LastValue { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}
