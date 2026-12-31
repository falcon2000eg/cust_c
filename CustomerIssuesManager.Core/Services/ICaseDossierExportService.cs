using CustomerIssuesManager.Core.Models;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة تصدير ملف الشكوى الشامل بضغطة واحدة (1-Click Complaint Dossier Export)
/// في حزمة ZIP ذرية تحتوي على بطاقة Word + سجل المراسلات Excel + المرفقات المرتبطة + ملخص التصدير.
/// </summary>
public interface ICaseDossierExportService
{
    Task<CaseDossierExportResult> ExportCaseDossierToZipAsync(
        int caseId,
        string outputZipPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);

    Task<CaseDossierExportResult> ExportCaseDossierToZipAsync(
        Case fullCase,
        string outputZipPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
}
