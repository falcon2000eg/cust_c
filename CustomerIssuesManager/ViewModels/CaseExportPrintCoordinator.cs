using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.ViewModels;

public sealed record TabularExportTarget(
    string ResolvedFilePath,
    bool ExportAsCsv);

/// <summary>
/// Unit-testable coordinator encapsulating Excel/CSV exports, PDF report generation + audit logging,
/// and print preparation for MainWindow, directly injecting Sprint 29A's <see cref="ICaseExportService"/>
/// and <see cref="ICorrespondenceService"/>.
/// </summary>
public sealed class CaseExportPrintCoordinator
{
    private readonly ICaseService _caseService;
    private readonly ICaseExportService _caseExportService;
    private readonly ICorrespondenceService _correspondenceService;
    private readonly IPdfReportService _pdfReportService;
    private readonly IPrintService _printService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;

    public CaseExportPrintCoordinator(
        ICaseService caseService,
        ICaseExportService caseExportService,
        ICorrespondenceService correspondenceService,
        IPdfReportService pdfReportService,
        IPrintService printService,
        ICurrentUserSession currentUserSession,
        TimeProvider timeProvider)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _caseExportService = caseExportService ?? throw new ArgumentNullException(nameof(caseExportService));
        _correspondenceService = correspondenceService ?? throw new ArgumentNullException(nameof(correspondenceService));
        _pdfReportService = pdfReportService ?? throw new ArgumentNullException(nameof(pdfReportService));
        _printService = printService ?? throw new ArgumentNullException(nameof(printService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public IPrintService PrintService => _printService;

    public static string EnsurePdfExtension(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : filePath + ".pdf";
    }

    public static TabularExportTarget ResolveTabularExportTarget(string selectedFilePath, int filterIndex)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(selectedFilePath);
        var extension = Path.GetExtension(selectedFilePath);

        if (string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
        {
            return new TabularExportTarget(selectedFilePath, true);
        }

        if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return new TabularExportTarget(selectedFilePath, false);
        }

        bool exportAsCsv = filterIndex == 2;
        return new TabularExportTarget(selectedFilePath + (exportAsCsv ? ".csv" : ".xlsx"), exportAsCsv);
    }

    public string GetDefaultTabularExportFileName()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        return $"customer_issues_export_{now:yyyyMMdd_HHmmss}";
    }

    public string GetDefaultSingleCasePdfFileName(int caseId)
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        return $"تقرير_شكوى_{caseId}_{now:yyyyMMdd_HHmmss}";
    }

    public string GetDefaultFilteredCasesPdfFileName()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        return $"تقرير_ملخص_الشكاوى_{now:yyyyMMdd_HHmmss}";
    }

    public string GetDefaultCaseCorrespondencesPdfFileName(int caseId)
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        return $"تقرير_مراسلات_شكوى_{caseId}_{now:yyyyMMdd_HHmmss}";
    }

    public string GetDefaultAllCorrespondencesPdfFileName()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        return $"تقرير_المراسلات_{now:yyyyMMdd_HHmmss}";
    }

    public Task<string> ExportCasesTabularAsync(
        IReadOnlyList<Case> cases,
        string filePath,
        bool exportAsCsv,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        return exportAsCsv
            ? _caseExportService.ExportCasesToCsvAsync(cases, filePath, progress, cancellationToken)
            : _caseExportService.ExportCasesToExcelAsync(cases, filePath, progress, cancellationToken);
    }

    public async Task ExportSingleCasePdfAsync(Case fullCase, string filePath, int? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(fullCase);
        var resolvedPath = EnsurePdfExtension(filePath);
        await _pdfReportService.GenerateSingleCaseReportAsync(fullCase, resolvedPath);

        await _caseService.LogSystemAuditAsync(
            actionType: "تصدير بيانات",
            actionDescription: $"تم تصدير تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة PDF",
            newValues: new
            {
                ExportType = "PDF",
                RowCount = 1,
                Scope = $"شكوى واحدة ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                FileName = Path.GetFileName(resolvedPath)
            },
            caseId: fullCase.Id,
            actorId: ResolveActorId(actorId));
    }

    public async Task ExportFilteredCasesPdfAsync(
        IReadOnlyList<Case> filteredCases,
        string filePath,
        string? filterSummary,
        int? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(filteredCases);
        var resolvedPath = EnsurePdfExtension(filePath);

        await _pdfReportService.GenerateFilteredCasesSummaryReportAsync(
            filteredCases,
            resolvedPath,
            reportTitle: "تقرير ملخص الشكاوى المفلترة",
            filterSummary: filterSummary);

        await _caseService.LogSystemAuditAsync(
            actionType: "تصدير بيانات",
            actionDescription: $"تم تصدير ملخص الشكاوى المعروضة ({filteredCases.Count} شكوى) بصيغة PDF",
            newValues: new
            {
                ExportType = "PDF",
                RowCount = filteredCases.Count,
                Scope = string.IsNullOrWhiteSpace(filterSummary) ? "الشكاوى المعروضة" : filterSummary,
                FileName = Path.GetFileName(resolvedPath)
            },
            actorId: ResolveActorId(actorId));
    }

    public async Task ExportCaseCorrespondencesPdfAsync(
        Case fullCase,
        IReadOnlyList<Correspondence> correspondences,
        string filePath,
        int? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(fullCase);
        ArgumentNullException.ThrowIfNull(correspondences);
        var resolvedPath = EnsurePdfExtension(filePath);

        await _pdfReportService.GenerateCorrespondenceReportAsync(
            correspondences,
            resolvedPath,
            reportTitle: $"تقرير مراسلات الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)}",
            singleCaseContext: fullCase);

        await _caseService.LogSystemAuditAsync(
            actionType: "تصدير بيانات",
            actionDescription: $"تم تصدير مراسلات الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} ({correspondences.Count} مراسلة) بصيغة PDF",
            newValues: new
            {
                ExportType = "PDF",
                RowCount = correspondences.Count,
                Scope = $"مراسلات شكوى ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                FileName = Path.GetFileName(resolvedPath)
            },
            caseId: fullCase.Id,
            actorId: ResolveActorId(actorId));
    }

    public async Task ExportAllCorrespondencesPdfAsync(
        IReadOnlyList<Correspondence> correspondences,
        string filePath,
        int? actorId = null)
    {
        ArgumentNullException.ThrowIfNull(correspondences);
        var resolvedPath = EnsurePdfExtension(filePath);

        await _pdfReportService.GenerateCorrespondenceReportAsync(
            correspondences,
            resolvedPath,
            reportTitle: "تقرير جميع المراسلات");

        await _caseService.LogSystemAuditAsync(
            actionType: "تصدير بيانات",
            actionDescription: $"تم تصدير تقرير جميع المراسلات ({correspondences.Count} مراسلة) بصيغة PDF",
            newValues: new
            {
                ExportType = "PDF",
                RowCount = correspondences.Count,
                Scope = "جميع المراسلات",
                FileName = Path.GetFileName(resolvedPath)
            },
            actorId: ResolveActorId(actorId));
    }

    public async Task<List<Correspondence>> GetAllCorrespondencesAsync()
    {
        return (await _correspondenceService.GetAllCorrespondencesAsync()).ToList();
    }

    public async Task<Case> LoadFullCaseForPrintAsync(int caseId, Case fallbackCase)
    {
        return await _caseService.GetCaseByIdAsync(caseId) ?? fallbackCase;
    }

    private int? ResolveActorId(int? explicitActorId)
    {
        return explicitActorId ?? _currentUserSession.CurrentUser?.Id ?? App.CurrentUser?.Id;
    }
}
