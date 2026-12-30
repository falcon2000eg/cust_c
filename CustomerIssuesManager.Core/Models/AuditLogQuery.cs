using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// معايير فلترة واستعلام سجل التدقيق العام مع حد أقصى آمن للصفوف.
/// </summary>
public sealed class AuditLogQuery
{
    public const int DefaultMaxRows = 1000;

    public string? SearchText { get; set; }
    public string? ActionType { get; set; }
    public int? PerformedById { get; set; }
    public int? CaseId { get; set; }
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public int MaxRows { get; set; } = DefaultMaxRows;
}

/// <summary>
/// نتيجة استعلام سجل التدقيق مع مؤشر الاقتصار عند تجاوز الحد الأقصى للصفوف.
/// </summary>
public sealed class AuditLogQueryResult
{
    public List<AuditLog> Logs { get; set; } = new();
    public int TotalMatchingCount { get; set; }
    public bool IsTruncated { get; set; }
}
