using CustomerIssuesManager.Core.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface IExcelCaseImportService
{
    Task<string> GenerateImportTemplateAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<ExcelImportPreviewResult> PreviewImportAsync(
        string filePath,
        CancellationToken cancellationToken = default);

    Task<ExcelImportExecutionResult> ExecuteImportAsync(
        string filePath,
        ExcelImportExecutionOptions? options = null,
        IProgress<ExcelImportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
}
