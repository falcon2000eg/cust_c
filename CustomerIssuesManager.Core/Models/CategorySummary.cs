using CustomerIssuesManager.Core.Services;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// ملخص تصنيف الشكاوى شاملاً عدد الشكاوى المرتبطة به ومدة الاستجابة المستهدفة لشاشة إدارة التصنيفات.
/// </summary>
public sealed class CategorySummary
{
    public int Id { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? ColorCode { get; set; }
    public bool IsActive { get; set; } = true;
    public int? SlaTargetDays { get; set; }
    public int CaseCount { get; set; }

    public string StatusDisplay => IsActive ? "نشط" : "غير نشط";
    public string SlaDisplay => CaseSlaHelper.FormatSlaDaysLabel(SlaTargetDays);
}
