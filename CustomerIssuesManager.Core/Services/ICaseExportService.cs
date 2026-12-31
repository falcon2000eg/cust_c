using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface ICaseExportService
{
    Task<string> GenerateCaseReportAsync(int caseId);
    Task<string> ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath);
    Task<string> ExportCasesToCsvAsync(
        IEnumerable<Case> cases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
    Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath);
    Task<string> ExportCasesToExcelAsync(
        IEnumerable<Case> cases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
    Task<string> ExportCasesWorkbookWithKpiAsync(
        IEnumerable<Case> cases,
        string filePath,
        string? reportTitle = null,
        string? filterSummary = null,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
    Task<string> ExportAgingReportToExcelAsync(
        CaseStatistics statistics,
        IEnumerable<Case> activeCases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
    Task<IEnumerable<Case>> GetCasesForExportAsync();
}
