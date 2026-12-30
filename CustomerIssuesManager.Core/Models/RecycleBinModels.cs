using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// عنصر شكوى محذوفة داخل سلة المحذوفات (للمدير فقط).
/// </summary>
public sealed class DeletedCaseItem
{
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? SubscriberNumber { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public string Status { get; init; } = string.Empty;
    public DateTime? DeletedAt { get; init; }
    public int? DeletedById { get; init; }
    public string DeletedByName { get; init; } = "غير محدد";
    public int AttachmentsCount { get; init; }
    public int CorrespondencesCount { get; init; }
}

/// <summary>
/// عنصر مراسلة محذوفة داخل سلة المحذوفات (للمدير فقط).
/// </summary>
public sealed class DeletedCorrespondenceItem
{
    public int CorrespondenceId { get; init; }
    public int CaseId { get; init; }
    public string CaseNumber { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public bool IsParentCaseDeleted { get; init; }
    public int CaseSequenceNumber { get; init; }
    public string YearlySequenceNumber { get; init; } = string.Empty;
    public string? ManualReferenceNumber { get; init; }
    public string? Sender { get; init; }
    public string? Receiver { get; init; }
    public string? Subject { get; init; }
    public DateTime SentDate { get; init; }
    public DateTime? DeletedAt { get; init; }
    public int? DeletedById { get; init; }
    public string DeletedByName { get; init; } = "غير محدد";
}

/// <summary>
/// نتيجة الحذف النهائي لحالة من سلة المحذوفات شاملاً حذف الملفات المدارة من القرص.
/// </summary>
public sealed class PermanentDeleteResult
{
    public int DeletedCasesCount { get; init; }
    public int DeletedCorrespondencesCount { get; init; }
    public int DeletedAttachmentsCount { get; init; }
    public int DeletedPhysicalFilesCount { get; init; }
    public List<string> FileCleanupWarnings { get; init; } = new();
}
