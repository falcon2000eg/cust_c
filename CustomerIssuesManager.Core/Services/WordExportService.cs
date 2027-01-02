using CustomerIssuesManager.Core.Models;
using DocumentFormat.OpenXml.Wordprocessing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة تصدير بطاقة الشكوى والملخص الإداري بصيغة Word (.docx) عربية RTL قابلة للتعديل بالكامل.
/// خالية تماماً من WPF وMicrosoft Word COM، وتلتزم بالكتابة الذرية الآمنة في نفس المجلد الوجهة.
/// </summary>
public sealed class WordExportService : IWordExportService
{
    private readonly TimeProvider _timeProvider;

    public WordExportService(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public Task<string> ExportCaseCardToWordAsync(
        Case caseData,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = WordRtlDocumentBuilder.EnsureDocxExtension(filePath);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = 3,
                StageMessage = "جاري تجهيز بطاقة الشكوى بصيغة Word...",
                IsIndeterminate = false
            });

            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var caseNumberDisplay = CaseNumberHelper.GetDisplayNumber(caseData, "—");
            var subscriberDisplay = SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber);
            var hasSubscriber = !string.IsNullOrWhiteSpace(subscriberDisplay);

            var correspondences = (caseData.Correspondences ?? Enumerable.Empty<Correspondence>())
                .Where(c => c != null && !c.IsDeleted)
                .OrderBy(c => c.SentDate)
                .ThenBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                .ToList();

            var attachments = (caseData.Attachments ?? Enumerable.Empty<Attachment>())
                .OrderByDescending(a => a.UploadDate)
                .ToList();

            WordRtlDocumentBuilder.WriteAtomicDocx(resolvedPath, doc =>
            {
                var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(
                    doc,
                    headerTitle: $"بطاقة شكوى — رقم {caseNumberDisplay}",
                    generatedAt: generatedAt,
                    landscape: false);

                // Top Banner
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBannerParagraph(
                    title: $"بطاقة شكوى — رقم الشكوى: {caseNumberDisplay}",
                    subtitle: $"اسم العميل: {WordRtlDocumentBuilder.SafeText(caseData.CustomerName)}"));

                // Section 1: Metadata
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("البيانات الأساسية للشكوى"));

                var metaTable = WordRtlDocumentBuilder.CreateRtlTable();

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(caseNumberDisplay, widthPct: 32, isLtr: !string.Equals(caseNumberDisplay, "—", StringComparison.Ordinal), fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                    WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(hasSubscriber ? subscriberDisplay : "—", widthPct: 32, isLtr: hasSubscriber, fontName: hasSubscriber ? WordRtlDocumentBuilder.DefaultMonoFont : null)));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.CustomerName), widthPct: 32),
                    WordRtlDocumentBuilder.CreateTableCell("رقم الهاتف", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.Phone), widthPct: 32, isLtr: !string.IsNullOrWhiteSpace(caseData.Phone))));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("عنوان السكن", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.Address), widthPct: 82, gridSpan: 3)));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.Title), widthPct: 82, gridSpan: 3)));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("تصنيف الشكوى", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.Category?.CategoryName), widthPct: 32),
                    WordRtlDocumentBuilder.CreateTableCell("حالة الشكوى", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.Status), widthPct: 32)));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(CasePriorities.Normalize(caseData.Priority), widthPct: 32),
                    WordRtlDocumentBuilder.CreateTableCell("الموظف المسؤول", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.ResponsibleEmployee?.Name, "غير محدد"), widthPct: 32)));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("تاريخ الاستلام", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDateOrDash(caseData.ReceivedDate), widthPct: 32, isLtr: DateDisplayFormatter.IsValidDisplayDate(caseData.ReceivedDate)),
                    WordRtlDocumentBuilder.CreateTableCell("تاريخ الإنشاء", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDateTimeOrDash(caseData.CreatedDate), widthPct: 32, isLtr: DateDisplayFormatter.IsValidDisplayDate(caseData.CreatedDate))));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("آخر قراءة للعداد", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDecimalOrDash(caseData.LastMeterReading), widthPct: 32, isLtr: caseData.LastMeterReading.HasValue),
                    WordRtlDocumentBuilder.CreateTableCell("تاريخ آخر قراءة", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDateOrDash(caseData.LastReadingDate), widthPct: 32, isLtr: DateDisplayFormatter.IsValidDisplayDate(caseData.LastReadingDate))));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("مبلغ المديونية", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatCurrencyOrDash(caseData.DebtAmount), widthPct: 32),
                    WordRtlDocumentBuilder.CreateTableCell("تاريخ الحل", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(FormatDateTimeOrDash(caseData.SolvedDate), widthPct: 32, isLtr: DateDisplayFormatter.IsValidDisplayDate(caseData.SolvedDate))));

                metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell("أنشئت بواسطة", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.CreatedBy?.Name), widthPct: 32),
                    WordRtlDocumentBuilder.CreateTableCell("حُلّت بواسطة", widthPct: 18, isLabel: true),
                    WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(caseData.SolvedBy?.Name), widthPct: 32)));

                if (CaseV2ExportFormatter.HasAnySubscriberOrMeterV2Fields(caseData))
                {
                    var meterNum = CaseV2ExportFormatter.FormatMeterNumber(caseData.MeterNumber);
                    var hasMeterNum = !string.Equals(meterNum, "—", StringComparison.Ordinal);

                    metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("نوع المشترك", widthPct: 18, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType), widthPct: 32),
                        WordRtlDocumentBuilder.CreateTableCell("النشاط التجاري", widthPct: 18, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(CaseV2ExportFormatter.FormatBusinessActivity(caseData), widthPct: 32)));

                    metaTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell("رقم العداد", widthPct: 18, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(meterNum, widthPct: 32, isLtr: hasMeterNum, fontName: hasMeterNum ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                        WordRtlDocumentBuilder.CreateTableCell("كود العداد", widthPct: 18, isLabel: true),
                        WordRtlDocumentBuilder.CreateTableCell(CaseV2ExportFormatter.FormatMeterCode(caseData), widthPct: 32)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, metaTable);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = 3,
                    StageMessage = "جاري كتابة تفاصيل الشكوى والإجراءات المتخذة...",
                    IsIndeterminate = false
                });

                // Section 2: Description & Resolution Notes
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("وصف الشكوى"));
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                    WordRtlDocumentBuilder.SafeText(caseData.ProblemDescription, "لا يوجد وصف مسجل للشكوى."),
                    shadingHex: WordRtlDocumentBuilder.ColorZebraBg));

                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("الإجراءات المتخذة وملاحظات الحل"));
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                    WordRtlDocumentBuilder.SafeText(caseData.ActionsTaken, "لا توجد إجراءات مسجلة حتى الآن."),
                    shadingHex: WordRtlDocumentBuilder.ColorZebraBg));

                // Conditional v2.0 Technical Details & CaseActions Timeline (rendered only when populated)
                AppendV2TechnicalAndActionsSections(body, caseData, generatedAt.Date, cancellationToken);

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = 3,
                    StageMessage = "جاري كتابة جداول المراسلات والمرفقات...",
                    IsIndeterminate = false
                });

                // Section 3: Correspondences
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"سجل المراسلات ({correspondences.Count.ToString(CultureInfo.InvariantCulture)})"));

                if (correspondences.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد مراسلات مسجلة لهذه الشكوى.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var corrTable = WordRtlDocumentBuilder.CreateRtlTable();
                    corrTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("الرقم السنوي", widthPct: 14, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("تاريخ الإرسال", widthPct: 14, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("المرسل / المستلم", widthPct: 18, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الموضوع والمحتوى", widthPct: 34, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("حالة الرد", widthPct: 20, isHeader: true)));

                    for (int i = 0; i < correspondences.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var item = correspondences[i];
                        var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        var parties = $"المرسل: {WordRtlDocumentBuilder.SafeText(item.Sender)}\nالمستلم: {WordRtlDocumentBuilder.SafeText(item.Receiver)}";
                        var contentSummary = string.IsNullOrWhiteSpace(item.Subject)
                            ? WordRtlDocumentBuilder.SafeText(item.MessageContent)
                            : $"{item.Subject.Trim()}\n{WordRtlDocumentBuilder.SafeText(item.MessageContent)}";
                        var replyInfo = item.IsReplyRecorded
                            ? $"تم الرد ({FormatDateOrDash(item.ResponseDate)})\n{WordRtlDocumentBuilder.SafeText(item.ResponseContent, string.Empty)}".Trim()
                            : (item.RequiresReply
                                ? (DateDisplayFormatter.IsValidDisplayDate(item.ExpectedReplyDate)
                                    ? $"بانتظار الرد (متوقع: {FormatDateOrDash(item.ExpectedReplyDate)})"
                                    : "بانتظار الرد")
                                : "لا تحتاج رد");

                        corrTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.YearlySequenceNumber), widthPct: 14, isLtr: !string.IsNullOrWhiteSpace(item.YearlySequenceNumber), centered: true, backgroundHex: rowBg, halfPoints: 18, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                            WordRtlDocumentBuilder.CreateTableCell(FormatDateOrDash(item.SentDate), widthPct: 14, isLtr: DateDisplayFormatter.IsValidDisplayDate(item.SentDate), centered: true, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(parties, widthPct: 18, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(contentSummary, widthPct: 34, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(replyInfo, widthPct: 20, backgroundHex: rowBg, halfPoints: 18)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, corrTable);
                }

                // Section 4: Attachments Metadata
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"بيانات المرفقات ({attachments.Count.ToString(CultureInfo.InvariantCulture)})"));

                if (attachments.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد مرفقات مسجلة لهذه الشكوى.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted));
                }
                else
                {
                    var attTable = WordRtlDocumentBuilder.CreateRtlTable();
                    attTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("اسم الملف", widthPct: 30, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النوع", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الحجم", widthPct: 13, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الوصف", widthPct: 25, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("تاريخ الرفع", widthPct: 20, isHeader: true)));

                    for (int i = 0; i < attachments.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var item = attachments[i];
                        var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;

                        attTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.FileName), widthPct: 30, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.FileType), widthPct: 12, centered: true, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.FormattedFileSize), widthPct: 13, isLtr: item.FileSize.HasValue, centered: true, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Description), widthPct: 25, backgroundHex: rowBg, halfPoints: 18),
                            WordRtlDocumentBuilder.CreateTableCell(FormatDateOrDash(item.UploadDate), widthPct: 20, isLtr: DateDisplayFormatter.IsValidDisplayDate(item.UploadDate), centered: true, backgroundHex: rowBg, halfPoints: 18)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, attTable);
                }
            }, cancellationToken);

            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 3,
                TotalRows = 3,
                StageMessage = "اكتمل تصدير بطاقة الشكوى بنجاح",
                IsIndeterminate = false
            });

            return resolvedPath;
        }, cancellationToken);
    }

    public Task<string> ExportManagementSummaryToWordAsync(
        IReadOnlyList<Case> cases,
        string filePath,
        string? reportTitle = null,
        string? filterSummary = null,
        CaseStatistics? statistics = null,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = WordRtlDocumentBuilder.EnsureDocxExtension(filePath);
        var snapshot = cases.ToList();

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var totalSteps = Math.Max(1, snapshot.Count);
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز الملخص الإداري بصيغة Word...",
                IsIndeterminate = snapshot.Count == 0
            });

            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var today = generatedAt.Date;
            var title = string.IsNullOrWhiteSpace(reportTitle) ? "الملخص الإداري للشكاوى" : reportTitle.Trim();
            var activeFilterText = string.IsNullOrWhiteSpace(filterSummary) ? "جميع الشكاوى المعروضة" : filterSummary.Trim();

            int totalCases = snapshot.Count;
            int newCount = snapshot.Count(c => CaseStatuses.IsNew(c.Status));
            int inProgressCount = snapshot.Count(c => CaseStatuses.IsInProgress(c.Status));
            int solvedCount = snapshot.Count(c => CaseStatuses.IsSolved(c.Status));
            int closedCount = snapshot.Count(c => CaseStatuses.IsClosed(c.Status));
            int activeCount = snapshot.Count(c => CaseStatuses.IsActive(c.Status));
            decimal totalDebt = snapshot.Where(c => c.DebtAmount.HasValue).Sum(c => c.DebtAmount!.Value);

            var priorityGroups = CasePriorities.All
                .OrderBy(CasePriorities.GetSortOrder)
                .Select(p => (Label: p, Count: snapshot.Count(c => string.Equals(CasePriorities.Normalize(c.Priority), p, StringComparison.Ordinal))))
                .ToList();

            var categoryGroups = snapshot
                .GroupBy(c => string.IsNullOrWhiteSpace(c.Category?.CategoryName) ? "غير مصنف" : c.Category!.CategoryName.Trim(), StringComparer.Ordinal)
                .Select(g => (Label: g.Key, Count: g.Count()))
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Label, StringComparer.Ordinal)
                .ToList();

            var agingGroups = CaseAgingHelper.AllBuckets
                .Select(bucket => (
                    Label: bucket,
                    Count: snapshot.Count(c => string.Equals(CaseAgingHelper.GetActiveCaseAgingBucket(c, today), bucket, StringComparison.Ordinal))))
                .ToList();

            int unknownAgeCount = snapshot.Count(c =>
                CaseStatuses.IsActive(c.Status) &&
                CaseAgingHelper.GetActiveCaseAgingBucket(c, today) == null);
            if (unknownAgeCount > 0)
            {
                agingGroups.Add(("غير محدد التاريخ", unknownAgeCount));
            }

            WordRtlDocumentBuilder.WriteAtomicDocx(resolvedPath, doc =>
            {
                var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(
                    doc,
                    headerTitle: title,
                    generatedAt: generatedAt,
                    landscape: true);

                // Top Banner
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBannerParagraph(
                    title: title,
                    subtitle: $"نطاق التصفية: {activeFilterText}   |   تاريخ التقرير: {DateDisplayFormatter.FormatDate(generatedAt)}"));

                // Executive KPI Table
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("مؤشرات الأداء الرئيسية"));

                var kpiTable = WordRtlDocumentBuilder.CreateRtlTable();
                kpiTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("إجمالي الشكاوى", widthPct: 16, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("الشكاوى النشطة", widthPct: 16, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell(CaseStatuses.New, widthPct: 14, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell(CaseStatuses.InProgress, widthPct: 14, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell(CaseStatuses.Solved, widthPct: 14, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell(CaseStatuses.Closed, widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("إجمالي المديونيات", widthPct: 14, isHeader: true)));

                kpiTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell(totalCases.ToString(CultureInfo.InvariantCulture), widthPct: 16, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(activeCount.ToString(CultureInfo.InvariantCulture), widthPct: 16, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(newCount.ToString(CultureInfo.InvariantCulture), widthPct: 14, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(inProgressCount.ToString(CultureInfo.InvariantCulture), widthPct: 14, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(solvedCount.ToString(CultureInfo.InvariantCulture), widthPct: 14, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(closedCount.ToString(CultureInfo.InvariantCulture), widthPct: 12, isLtr: true, centered: true, halfPoints: 22),
                    WordRtlDocumentBuilder.CreateTableCell(FormatCurrencyOrDash(totalDebt), widthPct: 14, centered: true, halfPoints: 20)));

                WordRtlDocumentBuilder.AppendToBody(body, kpiTable);

                if (statistics != null)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateMixedParagraph(
                        new[]
                        {
                            new WordRtlDocumentBuilder.TextSegment("المراسلات بانتظار الرد: ", Bold: true, ColorHex: WordRtlDocumentBuilder.ColorNavy),
                            new WordRtlDocumentBuilder.TextSegment(statistics.PendingReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), IsLtr: true, Bold: true),
                            new WordRtlDocumentBuilder.TextSegment("   |   المتأخرة عن موعد الرد: ", Bold: true, ColorHex: WordRtlDocumentBuilder.ColorNavy),
                            new WordRtlDocumentBuilder.TextSegment(statistics.OverdueExpectedReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), IsLtr: true, Bold: true),
                            new WordRtlDocumentBuilder.TextSegment("   |   متوسط زمن الحل (يوم): ", Bold: true, ColorHex: WordRtlDocumentBuilder.ColorNavy),
                            new WordRtlDocumentBuilder.TextSegment(statistics.AverageResolutionTime.ToString("0.0", CultureInfo.InvariantCulture), IsLtr: true, Bold: true)
                        },
                        spaceBefore: "100",
                        spaceAfter: "80"));
                }

                // Breakdown Tables: Priority, Aging, Category
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("التوزيع حسب الأولوية وشرائح عمر الشكاوى النشطة"));
                var breakdownTable = WordRtlDocumentBuilder.CreateRtlTable();
                breakdownTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: true,
                    WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 24, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("عدد الشكاوى", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 13, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("شريحة عمر الشكاوى النشطة", widthPct: 26, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("عدد النشطة", widthPct: 12, isHeader: true),
                    WordRtlDocumentBuilder.CreateTableCell("النسبة من النشطة", widthPct: 12, isHeader: true)));

                int maxBreakRows = Math.Max(priorityGroups.Count, agingGroups.Count);
                for (int i = 0; i < maxBreakRows; i++)
                {
                    var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                    var hasPri = i < priorityGroups.Count;
                    var hasAge = i < agingGroups.Count;

                    breakdownTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: false,
                        WordRtlDocumentBuilder.CreateTableCell(hasPri ? priorityGroups[i].Label : string.Empty, widthPct: 24, backgroundHex: rowBg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPri ? priorityGroups[i].Count.ToString(CultureInfo.InvariantCulture) : string.Empty, widthPct: 13, isLtr: hasPri, centered: true, backgroundHex: rowBg),
                        WordRtlDocumentBuilder.CreateTableCell(hasPri ? FormatPercent(priorityGroups[i].Count, totalCases) : string.Empty, widthPct: 13, isLtr: hasPri, centered: true, backgroundHex: rowBg),
                        WordRtlDocumentBuilder.CreateTableCell(hasAge ? agingGroups[i].Label : string.Empty, widthPct: 26, backgroundHex: rowBg),
                        WordRtlDocumentBuilder.CreateTableCell(hasAge ? agingGroups[i].Count.ToString(CultureInfo.InvariantCulture) : string.Empty, widthPct: 12, isLtr: hasAge, centered: true, backgroundHex: rowBg),
                        WordRtlDocumentBuilder.CreateTableCell(hasAge ? FormatPercent(agingGroups[i].Count, activeCount) : string.Empty, widthPct: 12, isLtr: hasAge, centered: true, backgroundHex: rowBg)));
                }

                WordRtlDocumentBuilder.AppendToBody(body, breakdownTable);

                // Category breakdown
                if (categoryGroups.Count > 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("التوزيع حسب التصنيف"));
                    var catTable = WordRtlDocumentBuilder.CreateRtlTable();
                    catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("تصنيف الشكوى", widthPct: 60, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("عدد الشكاوى", widthPct: 20, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("النسبة", widthPct: 20, isHeader: true)));

                    for (int i = 0; i < categoryGroups.Count; i++)
                    {
                        var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                        catTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell(categoryGroups[i].Label, widthPct: 60, backgroundHex: rowBg),
                            WordRtlDocumentBuilder.CreateTableCell(categoryGroups[i].Count.ToString(CultureInfo.InvariantCulture), widthPct: 20, isLtr: true, centered: true, backgroundHex: rowBg),
                            WordRtlDocumentBuilder.CreateTableCell(FormatPercent(categoryGroups[i].Count, totalCases), widthPct: 20, isLtr: true, centered: true, backgroundHex: rowBg)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, catTable);
                }

                // Concise Editable Complaints Table
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                    $"قائمة الشكاوى المشمولة في التقرير ({totalCases.ToString(CultureInfo.InvariantCulture)})"));

                if (snapshot.Count == 0)
                {
                    WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                        "لا توجد شكاوى مطابقة لنطاق التصفية الحالي.",
                        colorHex: WordRtlDocumentBuilder.ColorMuted,
                        centered: true));
                }
                else
                {
                    var listTable = WordRtlDocumentBuilder.CreateRtlTable();
                    listTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                        isHeader: true,
                        WordRtlDocumentBuilder.CreateTableCell("#", widthPct: 4, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("رقم الشكوى", widthPct: 12, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("اسم العميل", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("رقم المشترك", widthPct: 15, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("موضوع الشكوى", widthPct: 18, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("التصنيف", widthPct: 10, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الحالة", widthPct: 8, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("الأولوية", widthPct: 7, isHeader: true),
                        WordRtlDocumentBuilder.CreateTableCell("تاريخ الاستلام", widthPct: 11, isHeader: true)));

                    for (int i = 0; i < snapshot.Count; i++)
                    {
                        if ((i % 50) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            progress?.Report(new ExportProgressInfo
                            {
                                ProcessedRows = i,
                                TotalRows = totalSteps,
                                StageMessage = "جاري كتابة جدول الشكاوى في مستند Word...",
                                IsIndeterminate = false
                            });
                        }

                        var item = snapshot[i];
                        var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                        var caseNum = CaseNumberHelper.GetDisplayNumber(item, "—");
                        var subNum = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                        var hasSub = !string.IsNullOrWhiteSpace(subNum);
                        var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(item);

                        listTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                            isHeader: false,
                            WordRtlDocumentBuilder.CreateTableCell((i + 1).ToString(CultureInfo.InvariantCulture), widthPct: 4, isLtr: true, centered: true, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(caseNum, widthPct: 12, isLtr: !string.Equals(caseNum, "—", StringComparison.Ordinal), centered: true, backgroundHex: rowBg, halfPoints: 17, fontName: WordRtlDocumentBuilder.DefaultMonoFont),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.CustomerName), widthPct: 15, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(hasSub ? subNum : "—", widthPct: 15, isLtr: hasSub, centered: true, backgroundHex: rowBg, halfPoints: 17, fontName: hasSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Title), widthPct: 18, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Category?.CategoryName), widthPct: 10, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(WordRtlDocumentBuilder.SafeText(item.Status), widthPct: 8, centered: true, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(CasePriorities.Normalize(item.Priority), widthPct: 7, centered: true, backgroundHex: rowBg, halfPoints: 17),
                            WordRtlDocumentBuilder.CreateTableCell(FormatDateOrDash(effectiveDate), widthPct: 11, isLtr: effectiveDate.HasValue, centered: true, backgroundHex: rowBg, halfPoints: 17)));
                    }

                    WordRtlDocumentBuilder.AppendToBody(body, listTable);
                }
            }, cancellationToken);

            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = totalSteps,
                TotalRows = totalSteps,
                StageMessage = "اكتمل تصدير الملخص الإداري بنجاح",
                IsIndeterminate = false
            });

            return resolvedPath;
        }, cancellationToken);
    }

    private static void AppendV2TechnicalAndActionsSections(
        Body body,
        Case caseData,
        DateTime referenceToday,
        CancellationToken cancellationToken)
    {
        var faults = CaseV2ExportFormatter.FormatMeterFaults(caseData, referenceToday);
        if (faults.Count > 0)
        {
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                $"أعطال العداد ({faults.Count.ToString(CultureInfo.InvariantCulture)})"));

            var faultTable = WordRtlDocumentBuilder.CreateRtlTable();
            faultTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: true,
                WordRtlDocumentBuilder.CreateTableCell("نوع العطل", widthPct: 18, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("بداية العطل", widthPct: 13, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("عودة العداد", widthPct: 13, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("فترة المحاسبة", widthPct: 18, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("مدة العطل", widthPct: 14, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("ملاحظات", widthPct: 24, isHeader: true)));

            for (int i = 0; i < faults.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var f = faults[i];
                var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                faultTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell(f.FaultTypeName, widthPct: 18, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(f.StartDate, widthPct: 13, isLtr: !string.Equals(f.StartDate, "—", StringComparison.Ordinal), centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(f.ReturnDateOrOngoing, widthPct: 13, isLtr: !f.IsOngoing && !string.Equals(f.ReturnDateOrOngoing, "—", StringComparison.Ordinal), centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(f.BillingPeriod, widthPct: 18, centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(f.DaysDisplay, widthPct: 14, centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(f.Notes, widthPct: 24, backgroundHex: rowBg, halfPoints: 18)));
            }

            WordRtlDocumentBuilder.AppendToBody(body, faultTable);
        }

        var readingError = CaseV2ExportFormatter.FormatReadingError(caseData);
        if (readingError != null)
        {
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("بيانات خطأ القراءة"));
            var errTable = WordRtlDocumentBuilder.CreateRtlTable();

            errTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("القراءة الخاطئة", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.WrongReading, widthPct: 30, isLtr: true),
                WordRtlDocumentBuilder.CreateTableCell("القراءة الصحيحة", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.CorrectReading, widthPct: 30, isLtr: true)));

            errTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("الفرق الحسابي", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.Difference, widthPct: 30, isLtr: true),
                WordRtlDocumentBuilder.CreateTableCell("اتجاه الفرق", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.Direction, widthPct: 30)));

            errTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("تاريخ بداية الخطأ", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.StartDate, widthPct: 30, isLtr: !string.Equals(readingError.StartDate, "—", StringComparison.Ordinal)),
                WordRtlDocumentBuilder.CreateTableCell("تاريخ القراءة الصحيحة", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.CorrectDate, widthPct: 30, isLtr: !string.Equals(readingError.CorrectDate, "—", StringComparison.Ordinal))));

            errTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("مدة الخطأ", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.Duration, widthPct: 30),
                WordRtlDocumentBuilder.CreateTableCell("المتسبب في الخطأ", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.CausedBy, widthPct: 30)));

            errTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("معالجة فرق الاستهلاك", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(readingError.HandlingNotes, widthPct: 80, gridSpan: 3)));

            WordRtlDocumentBuilder.AppendToBody(body, errTable);
        }

        var tampering = CaseV2ExportFormatter.FormatTampering(caseData);
        if (tampering != null)
        {
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("بيانات العبث بالعداد"));
            var tampTable = WordRtlDocumentBuilder.CreateRtlTable();

            tampTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("نوع العبث", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(tampering.TamperingTypeName, widthPct: 30),
                WordRtlDocumentBuilder.CreateTableCell("تاريخ ضبط العبث", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(tampering.DetectedDate, widthPct: 30, isLtr: !string.Equals(tampering.DetectedDate, "—", StringComparison.Ordinal))));

            tampTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("تفاصيل واقعة العبث", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(tampering.Details, widthPct: 80, gridSpan: 3)));

            WordRtlDocumentBuilder.AppendToBody(body, tampTable);
        }

        var transfer = CaseV2ExportFormatter.FormatTransfer(caseData);
        if (transfer != null)
        {
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading("بيانات نقل رقم المشترك"));
            var trTable = WordRtlDocumentBuilder.CreateRtlTable();
            bool hasTransSub = !string.Equals(transfer.TransferredSubscriberNumber, "—", StringComparison.Ordinal);

            trTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("رقم المشترك المنقول", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.TransferredSubscriberNumber, widthPct: 30, isLtr: hasTransSub, fontName: hasTransSub ? WordRtlDocumentBuilder.DefaultMonoFont : null),
                WordRtlDocumentBuilder.CreateTableCell("تاريخ النقل", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.TransferDate, widthPct: 30, isLtr: !string.Equals(transfer.TransferDate, "—", StringComparison.Ordinal))));

            trTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("العميل السابق", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.PreviousCustomerName, widthPct: 30),
                WordRtlDocumentBuilder.CreateTableCell("تاريخ تعاقد السابق", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.PreviousContractDate, widthPct: 30, isLtr: !string.Equals(transfer.PreviousContractDate, "—", StringComparison.Ordinal))));

            trTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("العميل الجديد", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.NewCustomerName, widthPct: 30),
                WordRtlDocumentBuilder.CreateTableCell("تاريخ تعاقد الجديد", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.NewContractDate, widthPct: 30, isLtr: !string.Equals(transfer.NewContractDate, "—", StringComparison.Ordinal))));

            trTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: false,
                WordRtlDocumentBuilder.CreateTableCell("بدء الاستهلاك الفعلي", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.ActualConsumptionStartDate, widthPct: 30, isLtr: !string.Equals(transfer.ActualConsumptionStartDate, "—", StringComparison.Ordinal)),
                WordRtlDocumentBuilder.CreateTableCell("ملاحظات النقل", widthPct: 20, isLabel: true),
                WordRtlDocumentBuilder.CreateTableCell(transfer.Notes, widthPct: 30)));

            WordRtlDocumentBuilder.AppendToBody(body, trTable);
        }

        var actions = CaseV2ExportFormatter.FormatActiveCaseActions(caseData);
        if (actions.Count > 0)
        {
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateSectionHeading(
                $"السجل الزمني للإجراءات ({actions.Count.ToString(CultureInfo.InvariantCulture)})"));

            var actTable = WordRtlDocumentBuilder.CreateRtlTable();
            actTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                isHeader: true,
                WordRtlDocumentBuilder.CreateTableCell("التاريخ", widthPct: 15, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("نوع الإجراء", widthPct: 20, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("الموظف", widthPct: 20, isHeader: true),
                WordRtlDocumentBuilder.CreateTableCell("الملاحظات والتفاصيل", widthPct: 45, isHeader: true)));

            for (int i = 0; i < actions.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var act = actions[i];
                var rowBg = i % 2 == 1 ? WordRtlDocumentBuilder.ColorZebraBg : WordRtlDocumentBuilder.ColorWhite;
                actTable.AppendChild(WordRtlDocumentBuilder.CreateTableRow(
                    isHeader: false,
                    WordRtlDocumentBuilder.CreateTableCell(act.ActionDate, widthPct: 15, isLtr: !string.Equals(act.ActionDate, "—", StringComparison.Ordinal), centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(act.ActionType, widthPct: 20, centered: true, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(act.PerformedByName, widthPct: 20, backgroundHex: rowBg, halfPoints: 18),
                    WordRtlDocumentBuilder.CreateTableCell(act.Notes, widthPct: 45, backgroundHex: rowBg, halfPoints: 18)));
            }

            WordRtlDocumentBuilder.AppendToBody(body, actTable);
        }
    }

    private static string FormatDateOrDash(DateTime? date) =>
        DateDisplayFormatter.FormatDate(date, "—");

    private static string FormatDateTimeOrDash(DateTime? date) =>
        DateDisplayFormatter.FormatDateTime(date, "—");

    private static string FormatDecimalOrDash(decimal? value) =>
        value.HasValue ? value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "—";

    private static string FormatCurrencyOrDash(decimal? value) =>
        value.HasValue ? $"{value.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م" : "—";

    private static string FormatPercent(int part, int total) =>
        total > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{(double)part / total * 100.0:F1}%")
            : "0.0%";
}
