using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed partial class MonthlyManagementReportService
{
    public async Task<string> ExportMonthlyReportToExcelAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = EnsureXlsxExtension(outputPath);
        int totalSteps = 4 + Math.Max(1, data.MonthlyCases.Count);

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز مصنف التقرير الإداري الشهري (Excel)...",
                IsIndeterminate = false
            });

            var targetFullPath = Path.GetFullPath(resolvedPath);
            var tempPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(targetFullPath);
            bool movedToTarget = false;

            try
            {
                using var workbook = new XLWorkbook();

                // Create all 4 RTL sheets in canonical executive tab order
                var summarySheet = workbook.Worksheets.Add(ExecutiveSummarySheetName);
                var categorySheet = workbook.Worksheets.Add(CategoriesSlaSheetName);
                var employeeSheet = workbook.Worksheets.Add(EmployeePerformanceSheetName);
                var casesSheet = workbook.Worksheets.Add(MonthlyCasesSheetName);

                // Write detail & breakdown sheets first so summary formulas can validate exact row ranges
                int categoryLastDataRow = WriteCategoriesSlaWorksheet(categorySheet, data, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة أداء الموظفين...",
                    IsIndeterminate = false
                });

                int employeeLastDataRow = WriteEmployeePerformanceWorksheet(employeeSheet, data, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة شكاوى الشهر...",
                    IsIndeterminate = false
                });

                int casesLastDataRow = WriteMonthlyCasesWorksheet(casesSheet, data, progress, totalSteps, cancellationToken);
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 3 + data.MonthlyCases.Count,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة ورقة الملخص التنفيذي والمعادلات...",
                    IsIndeterminate = false
                });

                WriteExecutiveSummaryWorksheet(
                    summarySheet,
                    data,
                    categoryLastDataRow,
                    employeeLastDataRow,
                    casesLastDataRow);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps,
                    TotalRows = totalSteps,
                    StageMessage = "جاري حفظ وضغط ملف Excel...",
                    IsIndeterminate = true
                });

                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps,
                    TotalRows = totalSteps,
                    StageMessage = "اكتمل تصدير التقرير الإداري الشهري (Excel) بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    WordRtlDocumentBuilder.TryDeleteFileQuietly(tempPath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogMonthlyReportAuditAsync("MonthlyReportExcel", "Excel", data, resolvedPath);
        return resolvedPath;
    }

    private static int WriteCategoriesSlaWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        string[] headers =
        {
            "تصنيف الشكوى",
            "الوارد خلال الشهر",
            "المحلولة خلال الشهر",
            "النشطة حالياً",
            "مهلة SLA (أيام)",
            "المتأخرة عن SLA",
            "نسبة الالتزام بـ SLA"
        };

        WriteWorksheetHeaderRow(sheet, headers);

        int count = data.CategoryBreakdown.Count;
        int lastDataRow;
        if (count == 0)
        {
            int r = 2;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "لا توجد تصنيفات بها نشاط خلال هذه الفترة");
            sheet.Cell(r, 2).Value = 0;
            sheet.Cell(r, 3).Value = 0;
            sheet.Cell(r, 4).Value = 0;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
            sheet.Cell(r, 6).Value = 0;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), "—");
            StyleBreakdownRow(sheet, r, 7, isZebra: false, numericCols: new[] { 2, 3, 4, 6 });
            lastDataRow = 2;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = data.CategoryBreakdown[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.CategoryName);
                sheet.Cell(r, 2).Value = item.ReceivedInMonthCount;
                sheet.Cell(r, 3).Value = item.ResolvedInMonthCount;
                sheet.Cell(r, 4).Value = item.ActiveBacklogCount;
                if (item.SlaTargetDays.HasValue)
                {
                    sheet.Cell(r, 5).Value = item.SlaTargetDays.Value;
                    sheet.Cell(r, 5).Style.NumberFormat.Format = "#,##0";
                }
                else
                {
                    CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
                }

                sheet.Cell(r, 6).Value = item.OverdueSlaCount;
                if (item.SlaCompliancePercent.HasValue)
                {
                    sheet.Cell(r, 7).Value = item.SlaCompliancePercent.Value / 100.0;
                    sheet.Cell(r, 7).Style.NumberFormat.Format = "0.0%";
                }
                else
                {
                    CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), "—");
                }

                StyleBreakdownRow(sheet, r, 7, isZebra: i % 2 == 1, numericCols: new[] { 2, 3, 4, 6 });
            }

            lastDataRow = count + 1;
        }

        // Totals Row with canonical English SUM formulas
        int totalRow = lastDataRow + 1;
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 1), "الإجمالي");
        sheet.Cell(totalRow, 2).FormulaA1 = $"SUM(B2:B{lastDataRow})";
        sheet.Cell(totalRow, 3).FormulaA1 = $"SUM(C2:C{lastDataRow})";
        sheet.Cell(totalRow, 4).FormulaA1 = $"SUM(D2:D{lastDataRow})";
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 5), "—");
        sheet.Cell(totalRow, 6).FormulaA1 = $"SUM(F2:F{lastDataRow})";
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 7), "—");
        StyleTotalsRow(sheet, totalRow, 7, numericCols: new[] { 2, 3, 4, 6 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 30;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 18;
        sheet.Column(4).Width = 16;
        sheet.Column(5).Width = 16;
        sheet.Column(6).Width = 18;
        sheet.Column(7).Width = 18;

        return count > 0 ? lastDataRow : 0;
    }

    private static int WriteEmployeePerformanceWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        string[] headers =
        {
            "الموظف المسؤول",
            "المسندة خلال الشهر",
            "المحلولة خلال الشهر",
            "النشطة حالياً",
            "المتأخرة عن SLA"
        };

        WriteWorksheetHeaderRow(sheet, headers);

        int count = data.EmployeePerformance.Count;
        int lastDataRow;
        if (count == 0)
        {
            int r = 2;
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "لا توجد بيانات موظفين خلال هذه الفترة");
            sheet.Cell(r, 2).Value = 0;
            sheet.Cell(r, 3).Value = 0;
            sheet.Cell(r, 4).Value = 0;
            sheet.Cell(r, 5).Value = 0;
            StyleBreakdownRow(sheet, r, 5, isZebra: false, numericCols: new[] { 2, 3, 4, 5 });
            lastDataRow = 2;
        }
        else
        {
            for (int i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = data.EmployeePerformance[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.EmployeeName);
                sheet.Cell(r, 2).Value = item.AssignedInMonthCount;
                sheet.Cell(r, 3).Value = item.ResolvedInMonthCount;
                sheet.Cell(r, 4).Value = item.ActiveOpenCount;
                sheet.Cell(r, 5).Value = item.OverdueSlaCount;
                StyleBreakdownRow(sheet, r, 5, isZebra: i % 2 == 1, numericCols: new[] { 2, 3, 4, 5 });
            }

            lastDataRow = count + 1;
        }

        int totalRow = lastDataRow + 1;
        CaseExportService.WriteSafeTextCell(sheet.Cell(totalRow, 1), "الإجمالي");
        sheet.Cell(totalRow, 2).FormulaA1 = $"SUM(B2:B{lastDataRow})";
        sheet.Cell(totalRow, 3).FormulaA1 = $"SUM(C2:C{lastDataRow})";
        sheet.Cell(totalRow, 4).FormulaA1 = $"SUM(D2:D{lastDataRow})";
        sheet.Cell(totalRow, 5).FormulaA1 = $"SUM(E2:E{lastDataRow})";
        StyleTotalsRow(sheet, totalRow, 5, numericCols: new[] { 2, 3, 4, 5 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 32;
        sheet.Column(2).Width = 20;
        sheet.Column(3).Width = 20;
        sheet.Column(4).Width = 18;
        sheet.Column(5).Width = 18;

        return count > 0 ? lastDataRow : 0;
    }

    private static int WriteMonthlyCasesWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        IProgress<ExportProgressInfo>? progress,
        int totalSteps,
        CancellationToken cancellationToken)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        WriteWorksheetHeaderRow(sheet, MonthlyCasesExcelHeaders);

        int colCount = MonthlyCasesExcelHeaders.Length;
        int totalRows = data.MonthlyCases.Count;

        if (totalRows > 0)
        {
            var dataRange = sheet.Range(2, 1, totalRows + 1, colCount);
            dataRange.Style.NumberFormat.Format = "@";
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");

            int[] centeredCols = { 1, 3, 4, 6, 7, 9, 10, 11, 12 };
            foreach (int c in centeredCols)
            {
                sheet.Range(2, c, totalRows + 1, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            }

            // WrapText for Complaint Subject & Residential Address
            sheet.Range(2, 13, totalRows + 1, 14).Style.Alignment.WrapText = true;

            for (int i = 0; i < totalRows; i++)
            {
                if ((i % 100) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = 2 + i,
                        TotalRows = totalSteps,
                        StageMessage = "جاري كتابة صفوف ورقة شكاوى الشهر...",
                        IsIndeterminate = false
                    });
                }

                var item = data.MonthlyCases[i];
                int r = i + 2;

                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.CaseNumber);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 2), item.CustomerName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), item.Phone ?? string.Empty);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), item.CategoryName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 6), item.Status);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 7), item.Priority);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 8), item.ResponsibleEmployeeName);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 9), DateDisplayFormatter.FormatDate(item.ReceivedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 10), DateDisplayFormatter.FormatDate(item.CreatedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 11), DateDisplayFormatter.FormatDate(item.SolvedDate, string.Empty));
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 12), item.SlaStatusLabel);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 13), item.Title);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 14), item.Address ?? string.Empty);

                sheet.Row(r).Height = ExcelDataRowHeight;
                if (i % 2 == 1)
                {
                    sheet.Range(r, 1, r, colCount).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
                }
            }
        }

        sheet.SheetView.FreezeRows(1);
        sheet.Range(1, 1, Math.Max(1, totalRows + 1), colCount).SetAutoFilter();

        double[] boundedWidths = { 16, 24, 24, 16, 20, 14, 12, 22, 14, 14, 14, 18, 34, 30 };
        for (int c = 1; c <= colCount; c++)
        {
            sheet.Column(c).Width = Math.Clamp(boundedWidths[c - 1], MinExcelColumnWidth, MaxExcelColumnWidth);
        }

        return totalRows > 0 ? totalRows + 1 : 0;
    }

    private static void WriteExecutiveSummaryWorksheet(
        IXLWorksheet sheet,
        MonthlyManagementReportData data,
        int categoryLastDataRow,
        int employeeLastDataRow,
        int casesLastDataRow)
    {
        sheet.RightToLeft = true;
        sheet.Style.Font.FontName = "Segoe UI";
        sheet.Style.Font.FontSize = 11;

        var catRef = $"'{CategoriesSlaSheetName}'";
        var empRef = $"'{EmployeePerformanceSheetName}'";
        var casesRef = $"'{MonthlyCasesSheetName}'";

        // Banner (Row 1)
        sheet.Range(1, 1, 1, 5).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(1, 1), $"التقرير الإداري الشهري للشكاوى — {data.PeriodArabicLabel}");
        var banner = sheet.Range(1, 1, 1, 5);
        banner.Style.Font.Bold = true;
        banner.Style.Font.FontSize = 14;
        banner.Style.Font.FontColor = XLColor.White;
        banner.Style.Fill.BackgroundColor = XLColor.FromHtml("#0F294A");
        banner.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        banner.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Row(1).Height = 32;

        // Metadata (Rows 2-3)
        var periodEndInclusive = data.PeriodEndExclusive.AddDays(-1);
        sheet.Cell(2, 1).Value = "فترة التقرير";
        sheet.Cell(2, 1).Style.Font.Bold = true;
        sheet.Range(2, 2, 2, 3).Merge();
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(2, 2),
            $"{DateDisplayFormatter.FormatDate(data.PeriodStart)} - {DateDisplayFormatter.FormatDate(periodEndInclusive)}");
        sheet.Cell(2, 4).Value = "تاريخ التوليد";
        sheet.Cell(2, 4).Style.Font.Bold = true;
        CaseExportService.WriteSafeTextCell(sheet.Cell(2, 5), DateDisplayFormatter.FormatDate(data.GeneratedAt));

        sheet.Cell(3, 1).Value = "أُعدّ بواسطة";
        sheet.Cell(3, 1).Style.Font.Bold = true;
        sheet.Range(3, 2, 3, 3).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(3, 2), data.PreparedByName);
        sheet.Cell(3, 4).Value = "التصنيف الأكثر شيوعاً";
        sheet.Cell(3, 4).Style.Font.Bold = true;
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(3, 5),
            string.IsNullOrWhiteSpace(data.DashboardSnapshot.MostCommonCategory) ? "غير متوفر" : data.DashboardSnapshot.MostCommonCategory);

        var metaRange = sheet.Range(2, 1, 3, 5);
        metaRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F1F5F9");
        metaRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        metaRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        metaRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        sheet.Row(2).Height = 22;
        sheet.Row(3).Height = 22;

        // Section 1: Executive KPIs & MoM Comparison (Starts Row 5)
        int r = 5;
        bool showMoM = data.IncludePreviousMonthComparison &&
                       data.ExecutiveKpis.ReceivedMoM != null &&
                       data.ExecutiveKpis.ResolvedMoM != null;

        WriteSummarySectionTitle(sheet, ref r, "أولاً: المؤشرات التنفيذية ومقارنة الشهر السابق", 5);
        WriteSummaryTableHeaders(
            sheet,
            ref r,
            "المؤشر التنفيذي",
            "الشهر المحدد",
            showMoM ? "الشهر السابق" : "مرجع",
            showMoM ? "الفرق العددي" : "ملاحظة",
            showMoM ? "نسبة التغير" : "النسبة");

        // Row: Received in month (formula linked to Monthly Cases / Category Breakdown when populated)
        int receivedRow = r;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الشكاوى الواردة خلال الشهر");
        if (casesLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"COUNTA({casesRef}!$A$2:$A${casesLastDataRow})";
        }
        else if (categoryLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"SUM({catRef}!$B$2:$B${categoryLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 2).Value = 0;
        }

        if (showMoM)
        {
            sheet.Cell(r, 3).Value = data.ExecutiveKpis.ReceivedMoM!.PreviousCount;
            sheet.Cell(r, 4).FormulaA1 = $"B{r}-C{r}";
            sheet.Cell(r, 5).FormulaA1 = $"IF(C{r}>0,(B{r}-C{r})/C{r},\"—\")";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "+0.0%;-0.0%;0.0%";
        }
        else
        {
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "المقارنة غير مفعلة");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
        }
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: showMoM ? new[] { 2, 3, 4 } : new[] { 2 });
        r++;

        // Row: Resolved in month
        int resolvedRow = r;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الشكاوى المحلولة / المغلقة خلال الشهر");
        if (categoryLastDataRow >= 2)
        {
            sheet.Cell(r, 2).FormulaA1 = $"SUM({catRef}!$C$2:$C${categoryLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 2).Value = 0;
        }

        if (showMoM)
        {
            sheet.Cell(r, 3).Value = data.ExecutiveKpis.ResolvedMoM!.PreviousCount;
            sheet.Cell(r, 4).FormulaA1 = $"B{r}-C{r}";
            sheet.Cell(r, 5).FormulaA1 = $"IF(C{r}>0,(B{r}-C{r})/C{r},\"—\")";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "+0.0%;-0.0%;0.0%";
        }
        else
        {
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "المقارنة غير مفعلة");
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "—");
        }
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: showMoM ? new[] { 2, 3, 4 } : new[] { 2 });
        r++;

        // Row: Monthly Resolution Rate (live IF formula)
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "نسبة الإنجاز إلى الوارد خلال الشهر");
        sheet.Cell(r, 2).FormulaA1 = $"IF(B{receivedRow}>0,B{resolvedRow}/B{receivedRow},0)";
        sheet.Cell(r, 2).Style.NumberFormat.Format = "0.0%";
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "متوسط زمن الحل (أيام)");
        sheet.Cell(r, 5).Value = data.ExecutiveKpis.MonthlyAverageResolutionDays;
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0";
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: Array.Empty<int>());
        r++;

        // Row: Timeline CaseActions logged in month + Total Active Backlog cross-check
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الإجراءات الزمنية المسجلة خلال الشهر");
        sheet.Cell(r, 2).Value = data.ExecutiveKpis.CaseActionsInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "—");
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 4), "إجمالي النشطة (ورقة الموظفين)");
        if (employeeLastDataRow >= 2)
        {
            sheet.Cell(r, 5).FormulaA1 = $"SUM({empRef}!$D$2:$D${employeeLastDataRow})";
        }
        else
        {
            sheet.Cell(r, 5).Value = data.DashboardSnapshot.ActiveCases;
        }
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: new[] { 2, 5 });
        r += 2;

        // Section 2: Monthly Status Breakdown (with COUNTIF formulas referencing 'شكاوى الشهر' when populated)
        WriteSummarySectionTitle(sheet, ref r, "ثانياً: توزيع الشكاوى حسب الحالة", 5);
        WriteSummaryTableHeaders(sheet, ref r, "حالة الشكوى", "وارد الشهر", "النسبة من الشهر", "الإجمالي العام", "النسبة من الإجمالي");

        int statusFirstRow = r;
        int statusTotalRow = statusFirstRow + data.StatusBreakdown.Count;
        for (int i = 0; i < data.StatusBreakdown.Count; i++)
        {
            var item = data.StatusBreakdown[i];
            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), item.Label);
            if (casesLastDataRow >= 2 && !string.Equals(item.Label, "أخرى", StringComparison.Ordinal))
            {
                sheet.Cell(r, 2).FormulaA1 = $"COUNTIF({casesRef}!$F$2:$F${casesLastDataRow},A{r})";
            }
            else
            {
                sheet.Cell(r, 2).Value = item.MonthlyCount;
            }

            sheet.Cell(r, 3).FormulaA1 = $"IF(B{statusTotalRow}>0,B{r}/B{statusTotalRow},0)";
            sheet.Cell(r, 3).Style.NumberFormat.Format = "0.0%";
            sheet.Cell(r, 4).Value = item.OverallOrActiveCount;
            sheet.Cell(r, 5).FormulaA1 = $"IF(D{statusTotalRow}>0,D{r}/D{statusTotalRow},0)";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
            StyleSummaryMetricRow(sheet, r, isZebra: i % 2 == 1, numericCols: new[] { 2, 4 });
            r++;
        }

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الإجمالي");
        sheet.Cell(r, 2).FormulaA1 = $"SUM(B{statusFirstRow}:B{statusTotalRow - 1})";
        sheet.Cell(r, 3).FormulaA1 = $"IF(B{r}>0,1,0)";
        sheet.Cell(r, 3).Style.NumberFormat.Format = "0.0%";
        sheet.Cell(r, 4).FormulaA1 = $"SUM(D{statusFirstRow}:D{statusTotalRow - 1})";
        sheet.Cell(r, 5).FormulaA1 = $"IF(D{r}>0,1,0)";
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
        StyleTotalsRow(sheet, r, 5, numericCols: new[] { 2, 4 });
        r += 2;

        // Section 3: Active Snapshot, Aging & Correspondences Reconciliation (Dashboard 1:1)
        var snap = data.DashboardSnapshot;
        WriteSummarySectionTitle(sheet, ref r, "ثالثاً: الرصيد النشط وشرائح العمر والمراسلات (مطابقة لوحة التحكم)", 5);
        WriteSummaryTableHeaders(sheet, ref r, "المؤشر التشغيلي", "القيمة", "شريحة عمر الشكاوى النشطة", "عدد النشطة", "النسبة من النشطة");

        var rightAging = new List<(string Label, int Count)>
        {
            (CaseAgingHelper.UnderOneYear, snap.ActiveCasesUnderOneYear),
            (CaseAgingHelper.OneToThreeYears, snap.ActiveCasesOneToThreeYears),
            (CaseAgingHelper.ThreeToFiveYears, snap.ActiveCasesThreeToFiveYears),
            (CaseAgingHelper.OverFiveYears, snap.ActiveCasesOverFiveYears)
        };

        if (snap.ActiveCasesUnknownAge > 0)
        {
            rightAging.Add(("غير محدد التاريخ", snap.ActiveCasesUnknownAge));
        }

        int agingFirstRow = r;
        int agingTotalRow = agingFirstRow + rightAging.Count;
        var leftKpis = new (string Label, double Value, bool IsDecimal)[]
        {
            ("الشكاوى النشطة الإجمالية", snap.ActiveCases, false),
            ("الشكاوى العاجلة النشطة", snap.UrgentActiveCases, false),
            ("الشكاوى المتأخرة عن SLA", snap.OverdueSlaCasesCount, false),
            ("الشكاوى القريبة من انتهاء SLA", snap.DueSoonSlaCasesCount, false),
            ("متوسط زمن الحل العام (أيام)", snap.OverallAverageResolutionDays, true)
        };

        for (int i = 0; i < rightAging.Count; i++)
        {
            bool hasLeft = i < 4;
            if (hasLeft)
            {
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), leftKpis[i].Label);
                sheet.Cell(r, 2).Value = (int)leftKpis[i].Value;
            }
            else
            {
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), string.Empty);
                CaseExportService.WriteSafeTextCell(sheet.Cell(r, 2), string.Empty);
            }

            CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), rightAging[i].Label);
            sheet.Cell(r, 4).Value = rightAging[i].Count;
            sheet.Cell(r, 5).FormulaA1 = $"IF(D{agingTotalRow}>0,D{r}/D{agingTotalRow},0)";
            sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
            StyleSummaryMetricRow(sheet, r, isZebra: i % 2 == 1, numericCols: hasLeft ? new[] { 2, 4 } : new[] { 4 });
            r++;
        }

        // Totals Row of Section 3: Avg resolution days + Aging SUM total
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), leftKpis[4].Label);
        sheet.Cell(r, 2).Value = leftKpis[4].Value;
        sheet.Cell(r, 2).Style.NumberFormat.Format = "0.0";
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المصنفة عمرياً");
        sheet.Cell(r, 4).FormulaA1 = $"SUM(D{agingFirstRow}:D{agingTotalRow - 1})";
        sheet.Cell(r, 5).FormulaA1 = $"IF(D{r}>0,1,0)";
        sheet.Cell(r, 5).Style.NumberFormat.Format = "0.0%";
        StyleTotalsRow(sheet, r, 5, numericCols: new[] { 4 });
        r += 2;

        // Section 4: Correspondences Summary
        WriteSummarySectionTitle(sheet, ref r, "رابعاً: ملخص المراسلات", 5);
        WriteSummaryTableHeaders(sheet, ref r, "المراسلات خلال الشهر", "العدد", "المراسلات العامة (النظام)", "العدد", "ملاحظة");

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "الصادرة / المسجلة خلال الشهر");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.SentInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المراسلات بانتظار الرد");
        sheet.Cell(r, 4).Value = data.CorrespondencesSummary.OverallPendingReplyCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "مطابق للوحة التحكم");
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: new[] { 2, 4 });
        r++;

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "مراسلات الشهر بانتظار الرد");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.AwaitingReplyInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "إجمالي المراسلات المتأخرة عن الموعد");
        sheet.Cell(r, 4).Value = data.CorrespondencesSummary.OverallOverdueReplyCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "تجاوزت موعد الرد المتوقع");
        StyleSummaryMetricRow(sheet, r, isZebra: true, numericCols: new[] { 2, 4 });
        r++;

        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 1), "مراسلات الشهر المتأخرة عن الموعد");
        sheet.Cell(r, 2).Value = data.CorrespondencesSummary.OverdueReplyInMonthCount;
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 3), "الموظف الأكثر نشاطاً");
        CaseExportService.WriteSafeTextCell(
            sheet.Cell(r, 4),
            string.IsNullOrWhiteSpace(snap.MostActiveEmployee) ? "غير متوفر" : snap.MostActiveEmployee);
        CaseExportService.WriteSafeTextCell(sheet.Cell(r, 5), "على مستوى النظام");
        StyleSummaryMetricRow(sheet, r, isZebra: false, numericCols: new[] { 2 });

        sheet.SheetView.FreezeRows(1);
        sheet.Column(1).Width = 34;
        sheet.Column(2).Width = 18;
        sheet.Column(3).Width = 30;
        sheet.Column(4).Width = 22;
        sheet.Column(5).Width = 22;
    }

    private static void WriteWorksheetHeaderRow(IXLWorksheet sheet, IReadOnlyList<string> headers)
    {
        for (int col = 0; col < headers.Count; col++)
        {
            var cell = sheet.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.NumberFormat.Format = "@";
        }

        var range = sheet.Range(1, 1, 1, headers.Count);
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.Row(1).Height = ExcelHeaderRowHeight;
    }

    private static void WriteSummarySectionTitle(IXLWorksheet sheet, ref int row, string title, int colSpan)
    {
        sheet.Range(row, 1, row, colSpan).Merge();
        CaseExportService.WriteSafeTextCell(sheet.Cell(row, 1), title);
        var range = sheet.Range(row, 1, row, colSpan);
        range.Style.Font.Bold = true;
        range.Style.Font.FontSize = 11.5;
        range.Style.Font.FontColor = XLColor.FromHtml("#0F294A");
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#DBEAFE");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#93C5FD");
        sheet.Row(row).Height = 24;
        row++;
    }

    private static void WriteSummaryTableHeaders(IXLWorksheet sheet, ref int row, params string[] headers)
    {
        for (int i = 0; i < headers.Length; i++)
        {
            sheet.Cell(row, i + 1).Value = headers[i];
        }

        var range = sheet.Range(row, 1, row, headers.Length);
        range.Style.Font.Bold = true;
        range.Style.Font.FontColor = XLColor.White;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        range.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        sheet.Row(row).Height = ExcelHeaderRowHeight;
        row++;
    }

    private static void StyleSummaryMetricRow(IXLWorksheet sheet, int row, bool isZebra, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, 5);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
        sheet.Cell(row, 2).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 3).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 4).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        sheet.Cell(row, 5).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        if (isZebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }

        sheet.Row(row).Height = ExcelDataRowHeight;
    }

    private static void StyleBreakdownRow(IXLWorksheet sheet, int row, int colCount, bool isZebra, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, colCount);
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        for (int c = 2; c <= colCount; c++)
        {
            sheet.Cell(row, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        if (isZebra)
        {
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
        }

        sheet.Row(row).Height = ExcelDataRowHeight;
    }

    private static void StyleTotalsRow(IXLWorksheet sheet, int row, int colCount, int[] numericCols)
    {
        var range = sheet.Range(row, 1, row, colCount);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#E2E8F0");
        range.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        range.Style.Border.OutsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Border.InsideBorderColor = XLColor.FromHtml("#94A3B8");
        range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        sheet.Cell(row, 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;

        for (int c = 2; c <= colCount; c++)
        {
            sheet.Cell(row, c).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        foreach (int col in numericCols)
        {
            sheet.Cell(row, col).Style.NumberFormat.Format = "#,##0";
        }

        sheet.Row(row).Height = 24;
    }

}
