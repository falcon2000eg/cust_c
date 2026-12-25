using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Documents;
using CustomerIssuesManager.Core.Models;

namespace CustomerIssuesManager.Core.Services
{
    public enum PrintStatus
    {
        Success,
        Cancelled,
        NoPrinter,
        Failed
    }

    public sealed class PrintResult
    {
        public PrintStatus Status { get; }
        public string Message { get; }

        public bool IsSuccess => Status == PrintStatus.Success;
        public bool IsCancelled => Status == PrintStatus.Cancelled;

        public PrintResult(PrintStatus status, string message)
        {
            Status = status;
            Message = message;
        }

        public static PrintResult Success(string? message = null) =>
            new(PrintStatus.Success, message ?? "تم إرسال المستند إلى الطابعة بنجاح.");

        public static PrintResult Cancelled(string? message = null) =>
            new(PrintStatus.Cancelled, message ?? "تم إلغاء عملية الطباعة.");

        public static PrintResult NoPrinter(string? message = null) =>
            new(PrintStatus.NoPrinter, message ?? "لا توجد طابعة متاحة على الجهاز حالياً. يرجى تثبيت طابعة أو تفعيلها ثم المحاولة مرة أخرى.");

        public static PrintResult Failed(string message) =>
            new(PrintStatus.Failed, message);
    }

    public interface IPrintService
    {
        Task<PrintResult> PrintCaseReportAsync(int caseId);
        Task<PrintResult> PrintCaseAsync(Case caseData);
        Task<PrintResult> PrintCasesListAsync();
        Task<PrintResult> PrintCasesAsync(IEnumerable<Case> cases, string? reportTitle = null);
        Task<PrintResult> PrintCases(List<Case> cases);
        Task<PrintResult> PrintStatisticsAsync(CaseStatistics statistics, DateTime? generatedAt = null, string? reportTitle = null);

        FlowDocument BuildCaseReportDocument(Case caseData);
        Task<FlowDocument> BuildCaseReportDocumentAsync(int caseId);
        FlowDocument BuildCasesListDocument(IEnumerable<Case> cases, string? reportTitle = null);
        FlowDocument BuildStatisticsReportDocument(CaseStatistics statistics, DateTime? generatedAt = null, string? reportTitle = null);

        Task<string> GeneratePrintPreviewAsync(int caseId);
        string GeneratePrintPreview(List<Case> cases);
        Task<string> GenerateCaseReportAsync(int caseId);
        Task<string> GenerateAllCasesReportAsync(IEnumerable<Case> cases);
    }
}
