using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// بيانات وصفية لقالب خطاب Word (.docx) متاح داخل مجلد القوالب.
/// </summary>
public sealed class WordTemplateInfo
{
    public string Name { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public DateTime LastModifiedUtc { get; init; }
}

/// <summary>
/// تعريف موثّق لمتغير قالب قياسي (Placeholder) مدعوم في قوالب خطابات Word.
/// </summary>
public sealed record WordTemplatePlaceholderInfo(
    string Token,
    string ArabicLabel,
    string Description);

/// <summary>
/// خيارات توليد خطاب Word من قالب مع إمكانية التسجيل التلقائي في المراسلات والإرفاق بالشكوى.
/// </summary>
public sealed class WordLetterGenerationOptions
{
    public bool LogAsOutgoingCorrespondence { get; init; }
    public bool AttachToComplaint { get; init; }
    public string? Sender { get; init; }
    public string? Receiver { get; init; }
    public string? CorrespondenceSubject { get; init; }
    public bool RequiresReply { get; init; }
    public DateTime? ExpectedReplyDate { get; init; }
    public int? AuthorEmployeeId { get; init; }
    public int? ActorEmployeeId { get; init; }
}

/// <summary>
/// نتيجة توليد خطاب Word من قالب.
/// </summary>
public sealed class WordLetterGenerationResult
{
    public string OutputFilePath { get; init; } = string.Empty;
    public int ReplacedPlaceholderCount { get; init; }
    public List<string> UnresolvedPlaceholders { get; init; } = new();
    public Correspondence? LoggedCorrespondence { get; init; }
    public Attachment? AddedAttachment { get; init; }
    public List<string> Warnings { get; init; } = new();
}

/// <summary>
/// نتيجة تصدير ملف الشكوى الشامل (1-Click Complaint Dossier ZIP).
/// </summary>
public sealed class CaseDossierExportResult
{
    public string ZipFilePath { get; init; } = string.Empty;
    public string CaseNumber { get; init; } = string.Empty;
    public int ExportedAttachmentsCount { get; init; }
    public int TotalLinkedAttachmentsCount { get; init; }
    public int CorrespondencesCount { get; init; }
    public List<string> MissingOrUnreadableAttachments { get; init; } = new();
    public List<string> SkippedBlockedFiles { get; init; } = new();
    public List<string> IncludedEntries { get; init; } = new();

    public bool HasWarnings =>
        MissingOrUnreadableAttachments.Count > 0 || SkippedBlockedFiles.Count > 0;
}
