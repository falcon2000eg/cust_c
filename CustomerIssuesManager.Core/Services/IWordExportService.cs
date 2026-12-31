using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة تصدير مستندات Word (.docx) العربية RTL القابلة للتعديل باستخدام DocumentFormat.OpenXml
/// (بطاقة الشكوى والملخص الإداري).
/// </summary>
public interface IWordExportService
{
    Task<string> ExportCaseCardToWordAsync(
        Case caseData,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<string> ExportManagementSummaryToWordAsync(
        IReadOnlyList<Case> cases,
        string filePath,
        string? reportTitle = null,
        string? filterSummary = null,
        CaseStatistics? statistics = null,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
}
