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
    public async Task<string> ExportMonthlyReportToWordAsync(
        MonthlyManagementReportData data,
        string outputPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = WordRtlDocumentBuilder.EnsureDocxExtension(outputPath);
        int totalSteps = 5 + (data.IncludeCaseDetails ? Math.Max(1, data.MonthlyCases.Count) : 0);

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز التقرير الإداري الشهري بصيغة Word...",
                IsIndeterminate = false
            });

            var reportTitle = $"التقرير الإداري الشهري للشكاوى — {data.PeriodArabicLabel}";
            var periodEndInclusive = data.PeriodEndExclusive.AddDays(-1);
            var subtitle =
                $"الفترة: {DateDisplayFormatter.FormatDate(data.PeriodStart)} إلى {DateDisplayFormatter.FormatDate(periodEndInclusive)}   |   " +
                $"تاريخ الإصدار: {DateDisplayFormatter.FormatDate(data.GeneratedAt)}   |   " +
                $"أُعدّ بواسطة: {WordRtlDocumentBuilder.SafeText(data.PreparedByName, "النظام")}";

            WordRtlDocumentBuilder.WriteAtomicDocx(resolvedPath, doc =>
            {
                var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(
                    doc,
                    headerTitle: reportTitle,
                    generatedAt: data.GeneratedAt,
                    landscape: true);

                // Top Executive Banner
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBannerParagraph(
                    title: reportTitle,
                    subtitle: subtitle));

                // Section 1: Executive KPI Summary (Selected Month + MoM)
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"أولاً: الملخص التنفيذي ومؤشرات شهر {data.PeriodArabicLabel}"));

                var execTable = WordRtlDocumentBuilder.CreateRtlTable();
                bool showMoM = data.IncludePreviousMonthComparison &&
                               data.ExecutiveKpis.ReceivedMoM != null &&
                               data.ExecutiveKpis.ResolvedMoM != null;

                if (showMoM)
                {
                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("المؤشر التنفيذي", widthPct: 40, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الشهر المحدد", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الشهر السابق", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الفرق العددي", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة التغير", widthPct: 15, isHeader: true)));

                    var recMom = data.ExecutiveKpis.ReceivedMoM!;
                    var resMom = data.ExecutiveKpis.ResolvedMoM!;

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الشكاوى الواردة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(recMom.CurrentCount), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(recMom.PreviousCount), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(recMom.FormattedDelta, widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(recMom.FormattedPercentChange, widthPct: 15, isLtr: true, centered: true)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الشكاوى المحلولة / المغلقة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(resMom.CurrentCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(resMom.PreviousCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(resMom.FormattedDelta, widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell(resMom.FormattedPercentChange, widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الإنجاز إلى الوارد خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatPercentValue(data.ExecutiveKpis.MonthlyResolutionRatePercent), widthPct: 15, isLtr: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell("متوسط زمن الحل (الشهر)", widthPct: 15, isLabel: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatDays(data.ExecutiveKpis.MonthlyAverageResolutionDays), widthPct: 30, isLtr: false, centered: true, gridSpan: 2)));

                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("الإجراءات الزمنية المسجلة خلال الشهر", widthPct: 40, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatInt(data.ExecutiveKpis.CaseActionsInMonthCount), widthPct: 15, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الإنجاز الإجمالية", widthPct: 15, isLabel: true, centered: true),
                        WordRtlDocumentBuilder.CreateTableCell(FormatPercentValue(data.ExecutiveKpis.OverallResolutionRatePercent), widthPct: 30, isLtr: true, centered: true, backgroundHex: WordRtlDocumentBuilder.ColorZebraBg, gridSpan: 2)));
                }
                else
                {
                    execTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("المؤشر التنفيذي", widthPct: 65, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("القيمة", widthPct: 35, isHeader: true)));

                    AppendTwoColRow(execTable, "الشكاوى الواردة خلال الشهر", FormatInt(data.ExecutiveKpis.ReceivedInMonthCount), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "الشكاوى المحلولة / المغلقة خلال الشهر", FormatInt(data.ExecutiveKpis.ResolvedInMonthCount), isLtrValue: true, zebra: true);
                    AppendTwoColRow(execTable, "نسبة الإنجاز إلى الوارد خلال الشهر", FormatPercentValue(data.ExecutiveKpis.MonthlyResolutionRatePercent), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "متوسط زمن الحل للشكاوى المحلولة خلال الشهر", FormatDays(data.ExecutiveKpis.MonthlyAverageResolutionDays), isLtrValue: false, zebra: true);
                    AppendTwoColRow(execTable, "الإجراءات الزمنية المسجلة خلال الشهر", FormatInt(data.ExecutiveKpis.CaseActionsInMonthCount), isLtrValue: true, zebra: false);
                    AppendTwoColRow(execTable, "نسبة الإنجاز الإجمالية في النظام", FormatPercentValue(data.ExecutiveKpis.OverallResolutionRatePercent), isLtrValue: true, zebra: true);
                }

                WordRtlDocumentBuilder.AppendToBody(body, execTable);

                // Overall Active Snapshot (Dashboard Reconciliation)
                var snap = data.DashboardSnapshot;
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "ثانياً: الرصيد العام النشط ومؤشرات المطابقة مع لوحة التحكم"));

                var snapTable = WordRtlDocumentBuilder.CreateRtlTable();
                snapTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("إجمالي الشكاوى", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("عاجلة نشطة", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("متأخرة عن SLA", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("قريبة انتهاء SLA", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("مراسلات منتظرة", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("ردود متأخرة", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("متوسط الحل العام", widthPct: 13, isHeader: true)));

                snapTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.TotalCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.ActiveCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.UrgentActiveCases), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.OverdueSlaCasesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.DueSoonSlaCasesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.PendingReplyCorrespondencesCount), widthPct: 13, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatInt(snap.OverdueExpectedReplyCorrespondencesCount), widthPct: 12, isLtr: true, centered: true, halfPoints: 21),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDays(snap.OverallAverageResolutionDays), widthPct: 13, isLtr: false, centered: true, halfPoints: 19)));

                WordRtlDocumentBuilder.AppendToBody(body, snapTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جداول الحالة والأولوية...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 3: Status & Priority Breakdown
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "ثالثاً: توزيع شكاوى الشهر حسب الحالة والأولوية"));

                var statusPriorityTable = WordRtlDocumentBuilder.CreateRtlTable();
                statusPriorityTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("حالة الشكوى", widthPct: 20, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("وارد الشهر", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("الإجمالي العام", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 20, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("وارد الشهر", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 10, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 10, isHeader: true)));

                int maxSpRows = Math.Max(data.StatusBreakdown.Count, data.PriorityBreakdown.Count);
                for (int i = 0; i < maxSpRows; i++)
                {
                    var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                    var hasSt = i < data.StatusBreakdown.Count;
                    var hasPr = i < data.PriorityBreakdown.Count;

                    statusPriorityTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? data.StatusBreakdown[i].Label : string.Empty, widthPct: 20, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatInt(data.StatusBreakdown[i].MonthlyCount) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatPercentValue(data.StatusBreakdown[i].MonthlyPercent) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasSt ? FormatInt(data.StatusBreakdown[i].OverallOrActiveCount) : string.Empty, widthPct: 10, isLtr: hasSt, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? data.PriorityBreakdown[i].Label : string.Empty, widthPct: 20, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatInt(data.PriorityBreakdown[i].MonthlyCount) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatPercentValue(data.PriorityBreakdown[i].MonthlyPercent) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPr ? FormatInt(data.PriorityBreakdown[i].OverallOrActiveCount) : string.Empty, widthPct: 10, isLtr: hasPr, centered: true, backgroundHex: bg)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, statusPriorityTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جدول التصنيفات ومؤشرات SLA...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 4: Category & SLA Compliance
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "رابعاً: توزيع الشكاوى والالتزام بمهلة الاستجابة (SLA) حسب التصنيف"));

                if (data.CategoryBreakdown.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد بيانات تصنيفات نشطة أو مسجلة خلال هذه الفترة.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var catTable = WordRtlDocumentBuilder.CreateRtlTable();
                    catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("تصنيف الشكوى", widthPct: 28, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الوارد خلال الشهر", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المحلولة خلال الشهر", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("مهلة SLA (أيام)", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المتأخرة عن SLA", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("نسبة الالتزام", widthPct: 12, isHeader: true)));

                    for (int i = 0; i < data.CategoryBreakdown.Count; i++)
                    {
                        var row = data.CategoryBreakdown[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(row.CategoryName, widthPct: 28, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ReceivedInMonthCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ResolvedInMonthCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.ActiveBacklogCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(row.SlaTargetDays.HasValue ? FormatInt(row.SlaTargetDays.Value) : "—", widthPct: 12, isLtr: row.SlaTargetDays.HasValue, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(row.OverdueSlaCount), widthPct: 12, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(row.SlaCompliancePercent.HasValue ? FormatPercentValue(row.SlaCompliancePercent.Value) : "—", widthPct: 12, isLtr: row.SlaCompliancePercent.HasValue, centered: true, backgroundHex: bg)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, catTable);
                }

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 3,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة جدول أداء الموظفين والمراسلات...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 5: Employee Performance
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "خامساً: أداء الموظفين المسؤولين عن الشكاوى"));

                if (data.EmployeePerformance.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد شكاوى مسندة خلال هذه الفترة أو ضمن الرصيد النشط.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var empTable = WordRtlDocumentBuilder.CreateRtlTable();
                    empTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("الموظف المسؤول", widthPct: 36, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المسندة خلال الشهر", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المحلولة خلال الشهر", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النشطة حالياً", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المتأخرة عن SLA", widthPct: 16, isHeader: true)));

                    for (int i = 0; i < data.EmployeePerformance.Count; i++)
                    {
                        var emp = data.EmployeePerformance[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        empTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(emp.EmployeeName, widthPct: 36, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.AssignedInMonthCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.ResolvedInMonthCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.ActiveOpenCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatInt(emp.OverdueSlaCount), widthPct: 16, isLtr: true, centered: true, backgroundHex: bg)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, empTable);
                }

                // Section 6: Correspondences & Active Aging Summary
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    "سادساً: ملخص المراسلات وشرائح عمر الشكاوى النشطة"));

                var corrAgeTable = WordRtlDocumentBuilder.CreateRtlTable();
                corrAgeTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("مؤشر المراسلات", widthPct: 34, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("العدد", widthPct: 16, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("شريحة عمر الشكاوى النشطة", widthPct: 34, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("العدد", widthPct: 16, isHeader: true)));

                var corrMetrics = new (string Label, int Count)[]
                {
                    ("المراسلات الصادرة/المسجلة خلال الشهر", data.CorrespondencesSummary.SentInMonthCount),
                    ("مراسلات الشهر بانتظار الرد", data.CorrespondencesSummary.AwaitingReplyInMonthCount),
                    ("مراسلات الشهر المتأخرة عن الموعد", data.CorrespondencesSummary.OverdueReplyInMonthCount),
                    ("إجمالي المراسلات بانتظار الرد (النظام)", data.CorrespondencesSummary.OverallPendingReplyCount),
                    ("إجمالي المراسلات المتأخرة عن الموعد (النظام)", data.CorrespondencesSummary.OverallOverdueReplyCount)
                };

                var agingMetrics = new List<(string Label, int Count)>
                {
                    (CaseAgingHelper.UnderOneYear, snap.ActiveCasesUnderOneYear),
                    (CaseAgingHelper.OneToThreeYears, snap.ActiveCasesOneToThreeYears),
                    (CaseAgingHelper.ThreeToFiveYears, snap.ActiveCasesThreeToFiveYears),
                    (CaseAgingHelper.OverFiveYears, snap.ActiveCasesOverFiveYears)
                };

                if (snap.ActiveCasesUnknownAge > 0)
                {
                    agingMetrics.Add(("غير محدد التاريخ", snap.ActiveCasesUnknownAge));
                }

                agingMetrics.Add(("إجمالي الشكاوى النشطة", snap.ActiveCases));

                int maxRows = Math.Max(corrMetrics.Length, agingMetrics.Count);
                for (int i = 0; i < maxRows; i++)
                {
                    var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                    bool hasCorr = i < corrMetrics.Length;
                    bool hasAge = i < agingMetrics.Count;
                    corrAgeTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell(hasCorr ? corrMetrics[i].Label : string.Empty, widthPct: 34, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasCorr ? FormatInt(corrMetrics[i].Count) : string.Empty, widthPct: 16, isLtr: hasCorr, centered: true, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasAge ? agingMetrics[i].Label : string.Empty, widthPct: 34, backgroundHex: bg),
                        WordRtlDocumentBuilder.CreateTableCell(hasAge ? FormatInt(agingMetrics[i].Count) : string.Empty, widthPct: 16, isLtr: hasAge, centered: true, backgroundHex: bg)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, corrAgeTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 4,
                    TotalRows = totalSteps,
                    StageMessage = "جاري كتابة قائمة الشكاوى العاجلة والمتأخرة عن SLA...",
                    IsIndeterminate = false
                });
                cancellationToken.ThrowIfCancellationRequested();

                // Section 7: Active Urgent / Overdue SLA Executive Focus List
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"سابعاً: الشكاوى النشطة ذات الأولوية والمتأخرة عن SLA ({data.UrgentAndOverdueFocusCases.Count.ToString(CultureInfo.InvariantCulture)})"));

                if (data.UrgentAndOverdueFocusCases.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد شكاوى نشطة عاجلة أو متأخرة عن مهلة الاستجابة (SLA) حالياً.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var focusTable = WordRtlDocumentBuilder.CreateRtlTable();
                    focusTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 16, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 19, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("التصنيف", widthPct: 10, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 8, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المسؤول", widthPct: 10, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("حالة SLA", widthPct: 10, isHeader: true)));

                    for (int i = 0; i < data.UrgentAndOverdueFocusCases.Count; i++)
                    {
                        var item = data.UrgentAndOverdueFocusCases[i];
                        var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                        var subDisplay = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                        var hasSub = !string.IsNullOrWhiteSpace(subDisplay);

                        focusTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(item.CaseNumber, widthPct: 12, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.CustomerName), widthPct: 15, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(hasSub ? subDisplay : "—", widthPct: 16, isLtr: hasSub, centered: true, backgroundHex: bg, halfPoints: 17, fontName: hasSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Title), widthPct: 19, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.CategoryName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.Priority, widthPct: 8, centered: true, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(item.ResponsibleEmployeeName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.SlaStatusLabel), widthPct: 10, centered: true, backgroundHex: bg, halfPoints: 17)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, focusTable);
                }

                // Section 8: Optional Monthly Complaints Appendix
                if (data.IncludeCaseDetails)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                        $"ثامناً: ملحق شكاوى شهر {data.PeriodArabicLabel} ({data.MonthlyCases.Count.ToString(CultureInfo.InvariantCulture)})"));

                    if (data.MonthlyCases.Count == 0)
                    {
                        WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                            $"لا توجد شكاوى مسجلة خلال شهر {data.PeriodArabicLabel}.",
                            colorHex: WordRtlDocumentBuilder.ColorMuted,
                            centered: true));
                    }
                    else
                    {
                        var casesTable = WordRtlDocumentBuilder.CreateRtlTable();
                        casesTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: true,
                            WordRtlDocumentBuilder.CreateTableCell("#", widthPct: 4, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 11, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 14, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 15, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 18, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("التصنيف", widthPct: 10, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("حالة الشكوى", widthPct: 9, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 8, isHeader: true),
                            WordRtlDocumentBuilder.CreateTableCell("التاريخ", widthPct: 11, isHeader: true)));

                        for (int i = 0; i < data.MonthlyCases.Count; i++)
                        {
                            if ((i % 50) == 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                progress?.Report(new ExportProgressInfo
                                {
                                    ProcessedRows = 5 + i,
                                    TotalRows = totalSteps,
                                    StageMessage = "جاري كتابة ملحق شكاوى الشهر في Word...",
                                    IsIndeterminate = false
                                });
                            }

                            var item = data.MonthlyCases[i];
                            var bg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                            var subDisplay = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                            var hasSub = !string.IsNullOrWhiteSpace(subDisplay);

                            casesTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                                isHeader: false,
                                WordRtlDocumentBuilder.CreateTableCell((i + 1).ToString(CultureInfo.InvariantCulture), widthPct: 4, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.CaseNumber, widthPct: 11, isLtr: true, centered: true, backgroundHex: bg, halfPoints: 17, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                                WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.CustomerName), widthPct: 14, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(hasSub ? subDisplay : "—", widthPct: 15, isLtr: hasSub, centered: true, backgroundHex: bg, halfPoints: 17, fontName: hasSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                                WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Title), widthPct: 18, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.CategoryName, widthPct: 10, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.Status, widthPct: 9, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(item.Priority, widthPct: 8, centered: true, backgroundHex: bg, halfPoints: 17),
                                WordRtlDocumentBuilder.CreateTableCell(DateDisplayFormatter.FormatDate(item.EffectiveDate, "—"), widthPct: 11, isLtr: item.EffectiveDate.HasValue, centered: true, backgroundHex: bg, halfPoints: 17)));
                        }

                        WordRtlDocumentBuilder.AppendToBody(body, casesTable);
                    }
                }
            }, cancellationToken);

            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = totalSteps,
                TotalRows = totalSteps,
                StageMessage = "اكتمل تصدير التقرير الإداري الشهري (Word) بنجاح",
                IsIndeterminate = false
            });
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogMonthlyReportAuditAsync("MonthlyReportWord", "Word", data, resolvedPath);
        return resolvedPath;
    }


    private static void AppendTwoColRow(Table table, string label, string value, bool isLtrValue, bool zebra)
    {
        var bg = zebra ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
        table.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
            isHeader: false,
            WordRtlDocumentBuilder.CreateTableCell(label, widthPct: 65, isLabel: true),
            WordRtlDocumentBuilder.CreateTableCell(value, widthPct: 35, isLtr: isLtrValue, centered: true, backgroundHex: bg)));
    }

}
