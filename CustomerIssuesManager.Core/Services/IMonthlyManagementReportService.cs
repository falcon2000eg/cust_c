using CustomerIssuesManager.Core.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة إعداد وتصدير التقارير الإدارية الشهرية للشكاوى (Word .docx وExcel .xlsx)
/// بمطابقة كاملة لمؤشرات لوحة التحكم.
/// </summary>
public interface IMonthlyManagementReportService
{
    Task<MonthlyManagementReportData> BuildReportDataAsync(
        MonthlyReportRequest request,
        CancellationToken cancellationToken = default);

    Task<string> ExportMonthlyReportToWordAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<string> ExportMonthlyReportToExcelAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    string GetDefaultWordFileName(int year, int month);
    string GetDefaultExcelFileName(int year, int month);
}
