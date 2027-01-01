using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// أنواع القوائم المرجعية المُدارة بواسطة مدير النظام.
/// </summary>
public enum LookupEntityKind
{
    BusinessActivity = 1,
    MeterCode = 2,
    MeterFaultType = 3,
    TamperingType = 4
}

/// <summary>
/// واجهة مشتركة لعناصر القوائم المرجعية المُدارة بواسطة المدير.
/// </summary>
public interface ILookupEntity
{
    int Id { get; set; }
    string Name { get; set; }
    bool IsActive { get; set; }
    DateTime CreatedDate { get; set; }
    DateTime? ModifiedDate { get; set; }
}

/// <summary>
/// قائمة الأنشطة التجارية للمشتركين التجاريين (مُدارة بواسطة المدير).
/// </summary>
public class BusinessActivity : ILookupEntity
{
    public const int MaxNameLength = 150;

    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(MaxNameLength)]
    public required string Name { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public DateTime? ModifiedDate { get; set; }

    public virtual ICollection<Case> Cases { get; set; } = new List<Case>();
}

/// <summary>
/// قائمة أكواد العدادات (مُدارة بواسطة المدير).
/// </summary>
public class MeterCode : ILookupEntity
{
    public const int MaxNameLength = 150;

    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(MaxNameLength)]
    public required string Name { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public DateTime? ModifiedDate { get; set; }

    public virtual ICollection<Case> Cases { get; set; } = new List<Case>();
}

/// <summary>
/// قائمة أنواع أعطال العدادات (مُدارة بواسطة المدير).
/// </summary>
public class MeterFaultType : ILookupEntity
{
    public const int MaxNameLength = 150;

    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(MaxNameLength)]
    public required string Name { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public DateTime? ModifiedDate { get; set; }

    public virtual ICollection<CaseMeterFault> CaseMeterFaults { get; set; } = new List<CaseMeterFault>();
}

/// <summary>
/// قائمة أنواع العبث بالعدادات (مُدارة بواسطة المدير).
/// </summary>
public class TamperingType : ILookupEntity
{
    public const int MaxNameLength = 150;

    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(MaxNameLength)]
    public required string Name { get; set; }

    public bool IsActive { get; set; } = true;

    public DateTime CreatedDate { get; set; } = DateTime.Now;

    public DateTime? ModifiedDate { get; set; }

    public virtual ICollection<CaseMeterTampering> CaseMeterTamperings { get; set; } = new List<CaseMeterTampering>();
}

/// <summary>
/// ملخص عنصر قائمة مرجعية للعرض والإدارة في واجهة المستخدم والخدمات.
/// </summary>
public sealed class LookupItemSummary
{
    public int Id { get; set; }
    public LookupEntityKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public int UsageCount { get; set; }
    public DateTime CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }

    public string StatusDisplay => IsActive ? "نشط" : "غير نشط";
}

/// <summary>
/// تسميات عربية موحّدة (ADR-01) لأنواع القوائم المرجعية.
/// </summary>
public static class LookupEntityMetadata
{
    public const int MaxNameLength = 150;

    public static string GetPluralArabicTitle(LookupEntityKind kind) => kind switch
    {
        LookupEntityKind.BusinessActivity => "الأنشطة التجارية",
        LookupEntityKind.MeterCode => "أكواد العدادات",
        LookupEntityKind.MeterFaultType => "أنواع أعطال العدادات",
        LookupEntityKind.TamperingType => "أنواع العبث بالعدادات",
        _ => "القائمة المرجعية"
    };

    public static string GetSingularArabicTitle(LookupEntityKind kind) => kind switch
    {
        LookupEntityKind.BusinessActivity => "النشاط التجاري",
        LookupEntityKind.MeterCode => "كود العداد",
        LookupEntityKind.MeterFaultType => "نوع عطل العداد",
        LookupEntityKind.TamperingType => "نوع العبث بالعداد",
        _ => "العنصر"
    };

    public static string GetUsageColumnHeader(LookupEntityKind kind) => kind switch
    {
        LookupEntityKind.BusinessActivity => "عدد الشكاوى المرتبطة",
        LookupEntityKind.MeterCode => "عدد الشكاوى المرتبطة",
        LookupEntityKind.MeterFaultType => "عدد السجلات المرتبطة",
        LookupEntityKind.TamperingType => "عدد السجلات المرتبطة",
        _ => "عدد السجلات المرتبطة"
    };
}
