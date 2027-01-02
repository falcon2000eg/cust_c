using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public partial class CaseExportService
{
    public Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath) =>
        ExportCasesToExcelAsync(cases, filePath, progress: null, cancellationToken: default);

    public async Task<string> ExportCasesToExcelAsync(
        IEnumerable<Case> cases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshotCases = cases as IReadOnlyList<Case> ?? cases.ToList();
        int totalRows = snapshotCases.Count;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز البيانات للتصدير...",
                IsIndeterminate = totalRows == 0
            });

            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                if (totalRows > StreamingExportThresholdRows)
                {
                    using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, ExportFileStreamBufferSize))
                    {
                        StreamingExcelExporter.WriteStandardCasesWorkbook(
                            fs,
                            snapshotCases,
                            ExportHeaders,
                            progress,
                            cancellationToken);
                        fs.Flush(flushToDisk: true);
                    }
                }
                else
                {
                    var rows = new List<string[]>(totalRows);
                    for (int i = 0; i < totalRows; i++)
                    {
                        if ((i % ExportProgressBatchSize) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        rows.Add(MapCaseToExportRow(snapshotCases[i]));
                    }

                    using var workbook = new XLWorkbook();
                    var worksheet = workbook.Worksheets.Add("الشكاوى");
                    WriteCasesWorksheet(
                        worksheet,
                        ExportHeaders,
                        rows,
                        centeredColumns: new[] { 0, 2, 4, 5, 6, 7, 11, 12, 13, 18, 19, 20, 21, 23 },
                        progress,
                        cancellationToken);

                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = totalRows,
                        TotalRows = totalRows,
                        StageMessage = "جاري حفظ وضغط ملف Excel...",
                        IsIndeterminate = true
                    });

                    using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                    {
                        workbook.SaveAs(fs);
                        fs.Flush(flushToDisk: true);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل التصدير بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("Excel", totalRows, filePath, scope: "قائمة الشكاوى");
        return filePath;
    }

    public async Task<string> ExportCasesWorkbookWithKpiAsync(
        IEnumerable<Case> cases,
        string filePath,
        string? reportTitle = null,
        string? filterSummary = null,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedFilePath = string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : filePath + ".xlsx";

        var snapshotCases = cases as IReadOnlyList<Case> ?? cases.ToList();
        int totalRows = snapshotCases.Count;
        var generatedAt = _timeProvider.GetLocalNow().DateTime;
        var referenceToday = generatedAt.Date;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز مصنف Excel (ملخص المؤشرات والتفاصيل)...",
                IsIndeterminate = totalRows == 0
            });

            var targetFullPath = Path.GetFullPath(resolvedFilePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                if (totalRows > StreamingExportThresholdRows)
                {
                    using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, ExportFileStreamBufferSize))
                    {
                        StreamingExcelExporter.WriteKpiCasesWorkbook(
                            fs,
                            snapshotCases,
                            KpiDetailsHeaders,
                            reportTitle,
                            filterSummary,
                            generatedAt,
                            referenceToday,
                            progress,
                            cancellationToken);
                        fs.Flush(flushToDisk: true);
                    }
                }
                else
                {
                    var rows = new List<string[]>(totalRows);
                    for (int i = 0; i < totalRows; i++)
                    {
                        if ((i % ExportProgressBatchSize) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                        }

                        rows.Add(MapCaseToKpiExportRow(snapshotCases[i]));
                    }

                    using var workbook = new XLWorkbook();

                    // Sheet 1: Executive KPI Summary (RTL + Live Excel Formulas)
                    var kpiSheet = workbook.Worksheets.Add(KpiSummarySheetName);

                    // Sheet 2: Formatted 25-Column Details Sheet (RTL + AutoFilter + Frozen Header + WrapText + Formula Injection Protection)
                    var detailsSheet = workbook.Worksheets.Add(KpiDetailsSheetName);
                    WriteCasesWorksheet(
                        detailsSheet,
                        KpiDetailsHeaders,
                        rows,
                        centeredColumns: new[] { 0, 2, 4, 5, 6, 7, 11, 12, 13, 18, 19, 20, 21, 23 },
                        progress,
                        cancellationToken,
                        wrappedColumns: new[] { 14, 15, 16, 17 });

                    WriteKpiSummaryWorksheet(
                        kpiSheet,
                        snapshotCases,
                        totalRows,
                        reportTitle,
                        filterSummary,
                        generatedAt,
                        referenceToday);

                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = totalRows,
                        TotalRows = totalRows,
                        StageMessage = "جاري حفظ وضغط مصنف Excel...",
                        IsIndeterminate = true
                    });

                    using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                    {
                        workbook.SaveAs(fs);
                        fs.Flush(flushToDisk: true);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل تصدير مصنف Excel بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("Excel", totalRows, resolvedFilePath, scope: "ملخص المؤشرات وتفاصيل الشكاوى");
        return resolvedFilePath;
    }

    public async Task<string> ExportAgingReportToExcelAsync(
        CaseStatistics statistics,
        IEnumerable<Case> activeCases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(activeCases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshotActiveCases = activeCases as IReadOnlyList<Case> ?? activeCases.ToList();
        int totalRows = snapshotActiveCases.Count;
        var referenceToday = _timeProvider.GetLocalNow().Date;

        string[] agingHeaders =
        {
            "رقم الشكوى",
            "اسم العميل",
            "رقم المشترك",
            "رقم الهاتف",
            "التصنيف",
            "الحالة",
            "الأولوية",
            "تاريخ الاستلام / الإنشاء",
            "عمر الشكوى (يوم)",
            "الشريحة العمرية",
            "الموظف المسؤول",
            "موضوع الشكوى"
        };

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز تقرير عمر الشكاوى...",
                IsIndeterminate = totalRows == 0
            });

            var rows = new List<string[]>(totalRows);
            for (int i = 0; i < totalRows; i++)
            {
                if ((i % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var c = snapshotActiveCases[i];
                var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(c);
                var ageDays = CaseAgingHelper.ComputeCaseAgeDays(c, referenceToday);
                var bucket = CaseAgingHelper.GetActiveCaseAgingBucket(c, referenceToday) ?? "غير محدد";

                rows.Add(new[]
                {
                    c.CaseNumber?.Trim() ?? string.Empty,
                    c.CustomerName ?? string.Empty,
                    SubscriberNumberFormatter.FormatForDisplay(c.SubscriberNumber),
                    c.Phone ?? string.Empty,
                    c.Category?.CategoryName ?? string.Empty,
                    c.Status ?? string.Empty,
                    CasePriorities.Normalize(c.Priority),
                    FormatExportDate(effectiveDate),
                    ageDays.ToString(CultureInfo.InvariantCulture),
                    bucket,
                    c.ResponsibleEmployee?.Name ?? "غير محدد",
                    c.Title?.Trim() ?? string.Empty
                });
            }

            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                using var workbook = new XLWorkbook();

                // Sheet 1: Aging Summary
                var summarySheet = workbook.Worksheets.Add("ملخص عمر الشكاوى");
                summarySheet.RightToLeft = true;
                summarySheet.Style.Font.FontName = "Segoe UI";
                summarySheet.Style.Font.FontSize = 11;

                summarySheet.Cell(1, 1).Value = "الشريحة العمرية للشكاوى النشطة";
                summarySheet.Cell(1, 2).Value = "عدد الشكاوى";
                summarySheet.Cell(1, 3).Value = "النسبة من النشطة";
                var sumHeader = summarySheet.Range(1, 1, 1, 3);
                sumHeader.Style.Font.Bold = true;
                sumHeader.Style.Font.FontColor = XLColor.White;
                sumHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
                sumHeader.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                sumHeader.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                summarySheet.Row(1).Height = ExcelHeaderRowHeight;

                int underOneYear = 0;
                int oneToThreeYears = 0;
                int threeToFiveYears = 0;
                int overFiveYears = 0;
                int unknownAge = 0;

                foreach (var c in snapshotActiveCases)
                {
                    var bucket = CaseAgingHelper.GetActiveCaseAgingBucket(c, referenceToday);
                    if (string.Equals(bucket, CaseAgingHelper.UnderOneYear, StringComparison.Ordinal))
                        underOneYear++;
                    else if (string.Equals(bucket, CaseAgingHelper.OneToThreeYears, StringComparison.Ordinal))
                        oneToThreeYears++;
                    else if (string.Equals(bucket, CaseAgingHelper.ThreeToFiveYears, StringComparison.Ordinal))
                        threeToFiveYears++;
                    else if (string.Equals(bucket, CaseAgingHelper.OverFiveYears, StringComparison.Ordinal))
                        overFiveYears++;
                    else
                        unknownAge++;
                }

                var bucketRows = new List<(string Label, int Count)>
                {
                    (CaseAgingHelper.UnderOneYear, underOneYear),
                    (CaseAgingHelper.OneToThreeYears, oneToThreeYears),
                    (CaseAgingHelper.ThreeToFiveYears, threeToFiveYears),
                    (CaseAgingHelper.OverFiveYears, overFiveYears)
                };

                if (unknownAge > 0)
                {
                    bucketRows.Add(("غير محدد التاريخ", unknownAge));
                }

                int activeTotal = snapshotActiveCases.Count;
                for (int idx = 0; idx < bucketRows.Count; idx++)
                {
                    int r = idx + 2;
                    double pct = activeTotal > 0 ? (double)bucketRows[idx].Count / activeTotal * 100.0 : 0.0;
                    summarySheet.Cell(r, 1).Value = bucketRows[idx].Label;
                    summarySheet.Cell(r, 2).Value = bucketRows[idx].Count.ToString(CultureInfo.InvariantCulture);
                    summarySheet.Cell(r, 3).Value = string.Create(CultureInfo.InvariantCulture, $"{pct:F1}%");
                    summarySheet.Range(r, 1, r, 3).Style.NumberFormat.Format = "@";
                    summarySheet.Range(r, 1, r, 3).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    summarySheet.Range(r, 1, r, 3).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                    summarySheet.Row(r).Height = ExcelDataRowHeight;
                }

                int totalRowIdx = bucketRows.Count + 2;
                summarySheet.Cell(totalRowIdx, 1).Value = "إجمالي الشكاوى النشطة";
                summarySheet.Cell(totalRowIdx, 2).Value = activeTotal.ToString(CultureInfo.InvariantCulture);
                summarySheet.Cell(totalRowIdx, 3).Value = activeTotal > 0 ? "100.0%" : "0.0%";
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.Font.Bold = true;
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF2F7");
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.NumberFormat.Format = "@";
                summarySheet.Column(1).Width = 30;
                summarySheet.Column(2).Width = 18;
                summarySheet.Column(3).Width = 20;

                // Sheet 2: Detailed Active Cases
                var detailsSheet = workbook.Worksheets.Add("تفاصيل الشكاوى النشطة");
                WriteCasesWorksheet(
                    detailsSheet,
                    agingHeaders,
                    rows,
                    centeredColumns: new[] { 0, 2, 3, 5, 6, 7, 8, 9 },
                    progress,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "جاري حفظ ملف تقرير عمر الشكاوى...",
                    IsIndeterminate = true
                });

                using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل التصدير بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("Excel", totalRows, filePath, scope: "تقرير عمر الشكاوى النشطة");
        return filePath;
    }


    private static string[] MapCaseToKpiExportRow(Case caseItem) =>
        new[]
        {
            caseItem.CaseNumber?.Trim() ?? string.Empty,
            caseItem.CustomerName ?? string.Empty,
            SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber),
            caseItem.Category?.CategoryName?.Trim() ?? string.Empty,
            caseItem.Status?.Trim() ?? string.Empty,
            CasePriorities.Normalize(caseItem.Priority),
            DateDisplayFormatter.FormatDate(caseItem.CreatedDate),
            DateDisplayFormatter.FormatDate(caseItem.ModifiedDate),
            caseItem.CreatedBy?.Name?.Trim() ?? string.Empty,
            caseItem.ModifiedBy?.Name?.Trim() ?? string.Empty,
            caseItem.ResponsibleEmployee?.Name?.Trim() ?? string.Empty,
            caseItem.Phone?.Trim() ?? string.Empty,
            DateDisplayFormatter.FormatDate(caseItem.ReceivedDate),
            DateDisplayFormatter.FormatDate(caseItem.SolvedDate),
            caseItem.Title?.Trim() ?? string.Empty,
            caseItem.Address?.Trim() ?? string.Empty,
            caseItem.ProblemDescription?.Trim() ?? string.Empty,
            caseItem.ActionsTaken?.Trim() ?? string.Empty,
            FormatExportDecimal(caseItem.LastMeterReading),
            DateDisplayFormatter.FormatDate(caseItem.LastReadingDate),
            FormatExportDecimal(caseItem.DebtAmount),
            CaseV2ExportFormatter.FormatSubscriberType(caseItem.SubscriberType, string.Empty),
            CaseV2ExportFormatter.FormatBusinessActivity(caseItem, string.Empty),
            CaseV2ExportFormatter.FormatMeterNumber(caseItem.MeterNumber, string.Empty),
            CaseV2ExportFormatter.FormatMeterCode(caseItem, string.Empty)
        };

    private static void WriteKpiSummaryWorksheet(
        IXLWorksheet sheet,
        IReadOnlyList<Case> cases,
        int totalRows,
        string? reportTitle,
        string? filterSummary,
        DateTime generatedAt,
        DateTime referenceToday)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        var titleText = string.IsNullOrWhiteSpace(reportTitle)
            ? "ملخص مؤشرات الشكاوى"
            : reportTitle.Trim();
        var scopeText = string.IsNullOrWhiteSpace(filterSummary)
            ? "جميع الشكاوى المصدّرة"
            : filterSummary.Trim();

        // Title Banner
        sheet.Range(1, 1, 1, 3).Merge();
        WriteSafeTextCell(sheet.Cell(1, 1), titleText);
        var banner = sheet.Range(1, 1, 1, 3);
        banner.Style.Font.Bold = true;
        banner.Style.Font.FontSize = 14;
        banner.Style.Font.FontColor = XLColor.White;
        banner.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F294A");
        banner.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        banner.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Row(1).Height = 30;

        // Metadata Rows
        sheet.Cell(2, 1).Value = "تاريخ التصدير";
        sheet.Cell(2, 1).Style.Font.Bold = true;
        sheet.Range(2, 2, 2, 3).Merge();
        WriteSafeTextCell(sheet.Cell(2, 2), DateDisplayFormatter.FormatDateTime(generatedAt));

        sheet.Cell(3, 1).Value = "نطاق التصفية";
        sheet.Cell(3, 1).Style.Font.Bold = true;
        sheet.Range(3, 2, 3, 3).Merge();
        WriteSafeTextCell(sheet.Cell(3, 2), scopeText);

        var metaRange = sheet.Range(2, 1, 3, 3);
        metaRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        metaRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        metaRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        sheet.Row(2).Height = 22;
        sheet.Row(3).Height = 22;

        bool hasData = totalRows > 0;
        int lastDataRow = totalRows + 1;
        string detailsRef = $"'{KpiDetailsSheetName}'";

        // Section 1: Status Breakdown (starts row 5)
        int r = 5;
        WriteKpiSectionHeader(sheet, ref r, "توزيع الشكاوى حسب الحالة", "حالة الشكوى", "عدد الشكاوى", "النسبة");
        int statusFirstRow = r;
        int statusTotalRow = statusFirstRow + CaseStatuses.All.Count;

        for (int i = 0; i < CaseStatuses.All.Count; i++)
        {
            var status = CaseStatuses.All[i];
            WriteSafeTextCell(sheet.Cell(r, 1), status);
            if (hasData)
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({detailsRef}!$E$2:$E${lastDataRow},A{r})";
            }
            else
            {
                sheet.Cell(r, 2).Value = 0;
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{statusTotalRow}>0,B{r}/B{statusTotalRow},0)";
            StyleKpiDataRow(sheet, r, isZebra: i % 2 == 1);
            r++;
        }

        // Total row for Status
        sheet.Cell(r, 1).Value = "إجمالي الشكاوى";
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{statusFirstRow}:B{statusTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        StyleKpiTotalRow(sheet, r);
        int grandTotalCellRow = r;
        r++;

        // Active vs Terminal executive highlight rows
        sheet.Cell(r, 1).Value = "الشكاوى النشطة (جديدة + قيد التنفيذ)";
        sheet.Cell(r, 2).FormulaA1 = $"B{statusFirstRow}+B{statusFirstRow + 1}";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{grandTotalCellRow}>0,B{r}/B{grandTotalCellRow},0)";
        StyleKpiHighlightRow(sheet, r, "#FEF3C7");
        r++;

        sheet.Cell(r, 1).Value = "الشكاوى المنجزة (تم حلها + مغلقة)";
        sheet.Cell(r, 2).FormulaA1 = $"B{statusFirstRow + 2}+B{statusFirstRow + 3}";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{grandTotalCellRow}>0,B{r}/B{grandTotalCellRow},0)";
        StyleKpiHighlightRow(sheet, r, "#DCFCE7");
        r += 2;

        // Section 2: Priority Breakdown
        var priorities = CasePriorities.All.OrderBy(CasePriorities.GetSortOrder).ToList();
        WriteKpiSectionHeader(sheet, ref r, "توزيع الشكاوى حسب الأولوية", "الأولوية", "عدد الشكاوى", "النسبة");
        int priorityFirstRow = r;
        int priorityTotalRow = priorityFirstRow + priorities.Count;

        for (int i = 0; i < priorities.Count; i++)
        {
            WriteSafeTextCell(sheet.Cell(r, 1), priorities[i]);
            if (hasData)
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({detailsRef}!$F$2:$F${lastDataRow},A{r})";
            }
            else
            {
                sheet.Cell(r, 2).Value = 0;
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{priorityTotalRow}>0,B{r}/B{priorityTotalRow},0)";
            StyleKpiDataRow(sheet, r, isZebra: i % 2 == 1);
            r++;
        }

        sheet.Cell(r, 1).Value = "الإجمالي";
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{priorityFirstRow}:B{priorityTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        StyleKpiTotalRow(sheet, r);
        r += 2;

        // Section 3: Category Breakdown (strict formula-injection protection on user-defined category names!)
        var categories = cases
            .Select(c => string.IsNullOrWhiteSpace(c.Category?.CategoryName) ? "غير مصنف" : c.Category!.CategoryName.Trim())
            .GroupBy(name => name, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .ToList();

        if (categories.Count == 0)
        {
            categories.Add("غير مصنف");
        }

        WriteKpiSectionHeader(sheet, ref r, "توزيع الشكاوى حسب التصنيف", "تصنيف الشكوى", "عدد الشكاوى", "النسبة");
        int categoryFirstRow = r;
        int categoryTotalRow = categoryFirstRow + categories.Count;

        for (int i = 0; i < categories.Count; i++)
        {
            var catLabel = categories[i];
            WriteSafeTextCell(sheet.Cell(r, 1), catLabel);
            if (!hasData)
            {
                sheet.Cell(r, 2).Value = 0;
            }
            else if (string.Equals(catLabel, "غير مصنف", StringComparison.Ordinal))
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTBLANK({detailsRef}!$D$2:$D${lastDataRow})";
            }
            else if (NeedsExactCountFormula(catLabel))
            {
                // Criteria with wildcards (*, ?, ~) or comparison/formula operators (=, +, -, @, <, >) must use exact literal match via SUMPRODUCT
                sheet.Cell(r, 2).FormulaA1 = $"SUMPRODUCT(--({detailsRef}!$D$2:$D${lastDataRow}=A{r}))";
            }
            else
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({detailsRef}!$D$2:$D${lastDataRow},A{r})";
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{categoryTotalRow}>0,B{r}/B{categoryTotalRow},0)";
            StyleKpiDataRow(sheet, r, isZebra: i % 2 == 1);
            r++;
        }

        sheet.Cell(r, 1).Value = "الإجمالي";
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{categoryFirstRow}:B{categoryTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        StyleKpiTotalRow(sheet, r);
        r += 2;

        // Section 4: Responsible Employee Breakdown (strict formula-injection protection on user-defined employee names!)
        var employees = cases
            .Select(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? "غير محدد" : c.ResponsibleEmployee!.Name.Trim())
            .GroupBy(name => name, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .ToList();

        if (employees.Count == 0)
        {
            employees.Add("غير محدد");
        }

        WriteKpiSectionHeader(sheet, ref r, "توزيع الشكاوى حسب الموظف المسؤول", "الموظف المسؤول", "عدد الشكاوى", "النسبة");
        int empFirstRow = r;
        int empTotalRow = empFirstRow + employees.Count;

        for (int i = 0; i < employees.Count; i++)
        {
            var empLabel = employees[i];
            WriteSafeTextCell(sheet.Cell(r, 1), empLabel);
            if (!hasData)
            {
                sheet.Cell(r, 2).Value = 0;
            }
            else if (string.Equals(empLabel, "غير محدد", StringComparison.Ordinal))
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTBLANK({detailsRef}!$K$2:$K${lastDataRow})";
            }
            else if (NeedsExactCountFormula(empLabel))
            {
                sheet.Cell(r, 2).FormulaA1 = $"SUMPRODUCT(--({detailsRef}!$K$2:$K${lastDataRow}=A{r}))";
            }
            else
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({detailsRef}!$K$2:$K${lastDataRow},A{r})";
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{empTotalRow}>0,B{r}/B{empTotalRow},0)";
            StyleKpiDataRow(sheet, r, isZebra: i % 2 == 1);
            r++;
        }

        sheet.Cell(r, 1).Value = "الإجمالي";
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{empFirstRow}:B{empTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        StyleKpiTotalRow(sheet, r);
        r += 2;

        // Section 5: Active Complaint Aging Breakdown
        WriteKpiSectionHeader(sheet, ref r, "توزيع الشكاوى النشطة حسب الشريحة العمرية", "الشريحة العمرية", "عدد الشكاوى النشطة", "النسبة");
        var agingRowsData = new List<(string Label, int Count)>();
        foreach (var bucket in CaseAgingHelper.AllBuckets)
        {
            int count = cases.Count(c => string.Equals(CaseAgingHelper.GetActiveCaseAgingBucket(c, referenceToday), bucket, StringComparison.Ordinal));
            agingRowsData.Add((bucket, count));
        }

        int unknownAgeCount = cases.Count(c =>
            CaseStatuses.IsActive(c.Status) &&
            CaseAgingHelper.GetActiveCaseAgingBucket(c, referenceToday) == null);
        if (unknownAgeCount > 0)
        {
            agingRowsData.Add(("غير محدد التاريخ", unknownAgeCount));
        }

        int agingFirstRow = r;
        int agingTotalRow = agingFirstRow + agingRowsData.Count;

        for (int i = 0; i < agingRowsData.Count; i++)
        {
            WriteSafeTextCell(sheet.Cell(r, 1), agingRowsData[i].Label);
            sheet.Cell(r, 2).Value = agingRowsData[i].Count;
            sheet.Cell(r, 3).FormulaA1 = $"IF(B{agingTotalRow}>0,B{r}/B{agingTotalRow},0)";
            StyleKpiDataRow(sheet, r, isZebra: i % 2 == 1);
            r++;
        }

        sheet.Cell(r, 1).Value = "إجمالي الشكاوى النشطة المصنفة عمرياً";
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{agingFirstRow}:B{agingTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        StyleKpiTotalRow(sheet, r);

        sheet.Column(1).Width = 38;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 16;
        sheet.SheetView.FreezeRows(1);
    }

    private static void WriteKpiSectionHeader(IXLWorksheet sheet, ref int row, string sectionTitle, string col1, string col2, string col3)
    {
        sheet.Range(row, 1, row, 3).Merge();
        sheet.Cell(row, 1).Value = sectionTitle;
        var sec = sheet.Range(row, 1, row, 3);
        sec.Style.Font.Bold = true;
        sec.Style.Font.FontSize = 11.5;
        sec.Style.Font.FontColor = XLColor.FromHtml("#0F294A");
        sec.Style.Fill.BackgroundColor = XLColor.FromHtml("#DBEAFE");
        sec.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sec.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sec.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        sec.Style.Border.OutsideBorderColor = XLColor.FromHtml("#93C5FD");
        sheet.Row(row).Height = 24;
        row++;

        sheet.Cell(row, 1).Value = col1;
        sheet.Cell(row, 2).Value = col2;
        sheet.Cell(row, 3).Value = col3;
        var hdr = sheet.Range(row, 1, row, 3);
        hdr.Style.Font.Bold = true;
        hdr.Style.Font.FontColor = XLColor.White;
        hdr.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        hdr.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        hdr.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        hdr.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        hdr.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.Row(row).Height = ExcelHeaderRowHeight;
        row++;
    }

    private static void StyleKpiDataRow(IXLWorksheet sheet, int row, bool isZebra)
    {
        var range = sheet.Range(row, 1, row, 3);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 2).Style.NumberFormat.Format = "#,##0";
        sheet.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 3).Style.NumberFormat.Format = "0.0%";
        if (isZebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }
        sheet.Row(row).Height = ExcelDataRowHeight;
    }

    private static void StyleKpiTotalRow(IXLWorksheet sheet, int row)
    {
        var range = sheet.Range(row, 1, row, 3);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 2).Style.NumberFormat.Format = "#,##0";
        sheet.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 3).Style.NumberFormat.Format = "0.0%";
        sheet.Row(row).Height = 24;
    }

    private static void StyleKpiHighlightRow(IXLWorksheet sheet, int row, string bgHex)
    {
        var range = sheet.Range(row, 1, row, 3);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml(bgHex);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 2).Style.NumberFormat.Format = "#,##0";
        sheet.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 3).Style.NumberFormat.Format = "0.0%";
        sheet.Row(row).Height = 23;
    }


    private static void ApplyFallbackColumnWidths(
        IXLWorksheet worksheet,
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows,
        double minWidth,
        double maxWidth,
        CancellationToken cancellationToken = default)
    {
        for (int col = 0; col < headers.Count; col++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int maxLength = headers[col].Length;
            for (int row = 0; row < rows.Count; row++)
            {
                if ((row & 0xFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int len = rows[row][col].Length;
                if (len > maxLength)
                {
                    maxLength = len;
                }
            }

            worksheet.Column(col + 1).Width = Math.Clamp(maxLength + 4, minWidth, maxWidth);
        }
    }


    private static void WriteCasesWorksheet(
        IXLWorksheet worksheet,
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows,
        IReadOnlyCollection<int> centeredColumns,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken,
        IReadOnlyCollection<int>? wrappedColumns = null)
    {
        int colCount = headers.Count;
        int totalRows = rows.Count;

        worksheet.RightToLeft = true;
        worksheet.Style.Font.FontName = "Segoe UI";
        worksheet.Style.Font.FontSize = 11;

        for (int col = 0; col < colCount; col++)
        {
            var headerCell = worksheet.Cell(1, col + 1);
            headerCell.Value = headers[col];
            headerCell.Style.NumberFormat.Format = "@";
        }

        var headerRange = worksheet.Range(1, 1, 1, colCount);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontName = "Segoe UI";
        headerRange.Style.Font.FontSize = 11;
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#1F4E79");
        headerRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#1F4E79");
        worksheet.Row(1).Height = ExcelHeaderRowHeight;
        worksheet.SheetView.FreezeRows(1);

        if (totalRows > 0)
        {
            var dataRange = worksheet.Range(2, 1, totalRows + 1, colCount);
            dataRange.Style.NumberFormat.Format = "@";
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");

            foreach (int centeredCol in centeredColumns)
            {
                if (centeredCol >= 0 && centeredCol < colCount)
                {
                    worksheet.Range(2, centeredCol + 1, totalRows + 1, centeredCol + 1)
                        .Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }
            }

            if (wrappedColumns != null)
            {
                foreach (int wrappedCol in wrappedColumns)
                {
                    if (wrappedCol >= 0 && wrappedCol < colCount)
                    {
                        worksheet.Range(2, wrappedCol + 1, totalRows + 1, wrappedCol + 1)
                            .Style.Alignment.WrapText = true;
                    }
                }
            }

            bool applyZebraStriping = totalRows <= MaxZebraStripingRows;

            for (int rowIndex = 0; rowIndex < totalRows; rowIndex++)
            {
                if ((rowIndex % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = rowIndex,
                        TotalRows = totalRows,
                        StageMessage = "جاري كتابة صفوف Excel...",
                        IsIndeterminate = false
                    });
                }

                int excelRow = rowIndex + 2;
                var rowValues = rows[rowIndex];

                for (int col = 0; col < colCount; col++)
                {
                    var cell = worksheet.Cell(excelRow, col + 1);
                    var rawText = rowValues[col];
                    var text = SanitizeXmlString(rawText);

                    // Store exact literal string as text; never evaluate formulas
                    cell.Value = text;
                    if (StartsWithFormulaTrigger(text) || StartsWithFormulaTrigger(rawText))
                    {
                        cell.Style.IncludeQuotePrefix = true;
                    }
                }

                if (applyZebraStriping)
                {
                    worksheet.Row(excelRow).Height = ExcelDataRowHeight;
                    if (rowIndex % 2 == 1)
                    {
                        worksheet.Range(excelRow, 1, excelRow, colCount).Style.Fill.BackgroundColor =
                            XLColor.FromHtml("#F7F9FC");
                    }
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        worksheet.Range(1, 1, Math.Max(1, totalRows + 1), colCount).SetAutoFilter();

        if (totalRows <= MaxAutoAdjustContentRows)
        {
            try
            {
                worksheet.Columns(1, colCount).AdjustToContents(MinExcelColumnWidth, MaxExcelColumnWidth);
                for (int col = 1; col <= colCount; col++)
                {
                    var column = worksheet.Column(col);
                    column.Width = Math.Clamp(column.Width + 3, MinExcelColumnWidth, MaxExcelColumnWidth);
                }
            }
            catch
            {
                ApplyFallbackColumnWidths(worksheet, headers, rows, MinExcelColumnWidth, MaxExcelColumnWidth, cancellationToken);
            }
        }
        else
        {
            ApplyFallbackColumnWidths(worksheet, headers, rows, MinExcelColumnWidth, MaxExcelColumnWidth, cancellationToken);
        }
    }

}
