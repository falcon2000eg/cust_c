using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using WpfApplication = System.Windows.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfPrintDialog = System.Windows.Controls.PrintDialog;

namespace CustomerIssuesManager.Services
{
    internal interface IDocumentPrinter
    {
        PrintResult PrintDocument(
            Func<double, double, FlowDocument> documentFactory,
            string jobDescription,
            bool preferLandscape = false);
    }

    internal sealed class WpfDocumentPrinter : IDocumentPrinter
    {
        public PrintResult PrintDocument(
            Func<double, double, FlowDocument> documentFactory,
            string jobDescription,
            bool preferLandscape = false)
        {
            if (documentFactory == null)
            {
                throw new ArgumentNullException(nameof(documentFactory));
            }

            try
            {
                // Check installed local and network printers before opening PrintDialog
                using var printServer = new LocalPrintServer();
                using var queues = printServer.GetPrintQueues(new[]
                {
                    EnumeratedPrintQueueTypes.Local,
                    EnumeratedPrintQueueTypes.Connections
                });

                if (queues == null || !queues.Any())
                {
                    return PrintResult.NoPrinter();
                }
            }
            catch (PrintServerException)
            {
                return PrintResult.Failed("تعذر الاتصال بخدمة الطباعة (Print Spooler). تأكد من تشغيل خدمة الطباعة وحاول مرة أخرى.");
            }
            catch (PrintSystemException)
            {
                return PrintResult.Failed("تعذر الوصول إلى خدمة الطباعة في النظام. تأكد من تشغيل خدمة الطباعة وحاول مرة أخرى.");
            }
            catch (Win32Exception)
            {
                return PrintResult.Failed("تعذر قراءة قائمة الطابعات المثبتة على الجهاز. تأكد من تشغيل خدمة الطباعة وحاول مرة أخرى.");
            }
            catch (COMException)
            {
                return PrintResult.Failed("تعذر الاتصال بخدمة الطباعة في النظام. يرجى المحاولة مرة أخرى.");
            }

            try
            {
                var printDialog = new WpfPrintDialog();
                if (preferLandscape)
                {
                    try
                    {
                        if (printDialog.PrintTicket != null)
                        {
                            printDialog.PrintTicket.PageOrientation = PageOrientation.Landscape;
                        }
                    }
                    catch
                    {
                        // Some legacy or virtual printer drivers reject PrintTicket mutations; continue with driver default
                    }
                }

                bool? dialogResult = printDialog.ShowDialog();
                if (dialogResult != true)
                {
                    return PrintResult.Cancelled();
                }

                if (printDialog.PrintQueue == null)
                {
                    return PrintResult.NoPrinter();
                }

                double fallbackWidth = preferLandscape ? PrintService.DefaultPageHeight : PrintService.DefaultPageWidth;
                double fallbackHeight = preferLandscape ? PrintService.DefaultPageWidth : PrintService.DefaultPageHeight;

                double printableWidth = printDialog.PrintableAreaWidth > 0
                    ? printDialog.PrintableAreaWidth
                    : fallbackWidth;
                double printableHeight = printDialog.PrintableAreaHeight > 0
                    ? printDialog.PrintableAreaHeight
                    : fallbackHeight;

                var document = documentFactory(printableWidth, printableHeight);
                PrintService.ConfigureForPrinting(document, printableWidth, printableHeight);

                IDocumentPaginatorSource paginatorSource = document;
                printDialog.PrintDocument(paginatorSource.DocumentPaginator, jobDescription);

                return PrintResult.Success();
            }
            catch (Exception ex)
            {
                return MapPrintException(ex);
            }
        }

        internal static PrintResult MapPrintException(Exception ex)
        {
            if (ex is PrintingCanceledException || ex is OperationCanceledException)
            {
                return PrintResult.Cancelled();
            }

            if (ex is Win32Exception w32Canceled && w32Canceled.NativeErrorCode == 1223)
            {
                return PrintResult.Cancelled();
            }

            if (ex is COMException comCanceled && unchecked((uint)comCanceled.HResult) == 0x800704C7)
            {
                return PrintResult.Cancelled();
            }

            // Unwrap inner cancellation or IO errors wrapped by WPF print system exceptions
            if (ex.InnerException != null)
            {
                if (ex.InnerException is PrintingCanceledException
                    or OperationCanceledException
                    || (ex.InnerException is Win32Exception innerW32 && innerW32.NativeErrorCode == 1223)
                    || (ex.InnerException is COMException innerCom && unchecked((uint)innerCom.HResult) == 0x800704C7))
                {
                    return PrintResult.Cancelled();
                }

                if (ex.InnerException is IOException)
                {
                    return PrintResult.Failed("تعذر حفظ ملف الطباعة لأن الملف مفتوح حالياً في برنامج آخر أو تعذر الكتابة إليه. برجاء إغلاق الملف أو اختيار مكان آخر والمحاولة مرة أخرى.");
                }
            }

            return ex switch
            {
                IOException => PrintResult.Failed("تعذر حفظ ملف الطباعة لأن الملف مفتوح حالياً في برنامج آخر أو تعذر الكتابة إليه. برجاء إغلاق الملف أو اختيار مكان آخر والمحاولة مرة أخرى."),
                PrintServerException => PrintResult.Failed("تعذر الاتصال بخدمة الطباعة (Print Spooler). تأكد من تشغيل خدمة الطباعة وحاول مرة أخرى."),
                PrintQueueException pqEx => PrintResult.Failed($"تعذرت الطباعة على الطابعة المحددة: {pqEx.Message}"),
                PrintSystemException psEx => PrintResult.Failed($"حدث خطأ في نظام الطباعة: {psEx.Message}"),
                Win32Exception w32Ex => PrintResult.Failed($"تعذر إكمال عملية الطباعة عبر طابعة النظام: {w32Ex.Message}"),
                COMException comEx => PrintResult.Failed($"حدث خطأ أثناء الاتصال بالطابعة: {comEx.Message}"),
                InvalidOperationException invEx => PrintResult.Failed($"تعذر بدء عملية الطباعة: {invEx.Message}"),
                _ => PrintResult.Failed($"حدث خطأ غير متوقع أثناء الطباعة: {ex.Message}")
            };
        }
    }

    public class PrintService : IPrintService
    {
        internal const double DefaultPageWidth = 793.7;  // A4 width at 96 DPI
        internal const double DefaultPageHeight = 1122.5; // A4 height at 96 DPI
        internal const double DefaultPageMargin = 40.0;
        internal const string ArabicFontFamilyName = "Segoe UI, Tahoma, Arial";

        private static readonly WpfFontFamily ArabicFontFamily = new(ArabicFontFamilyName);
        private static readonly XmlLanguage ArabicLanguage = XmlLanguage.GetLanguage("ar-EG");

        private static readonly SolidColorBrush HeaderBackgroundBrush = CreateFrozenBrush(44, 62, 80);       // #2C3E50
        private static readonly SolidColorBrush TableHeaderBrush = CreateFrozenBrush(52, 73, 94);            // #34495E
        private static readonly SolidColorBrush AccentBrush = CreateFrozenBrush(41, 128, 185);               // #2980B9
        private static readonly SolidColorBrush AlternatingRowBrush = CreateFrozenBrush(248, 249, 250);      // #F8F9FA
        private static readonly SolidColorBrush LabelCellBrush = CreateFrozenBrush(241, 245, 249);           // #F1F5F9
        private static readonly SolidColorBrush ContentBoxBrush = CreateFrozenBrush(250, 251, 252);          // #FAFBFC
        private static readonly SolidColorBrush BorderBrush = CreateFrozenBrush(213, 219, 219);              // #D5DBDB
        private static readonly SolidColorBrush BodyTextBrush = CreateFrozenBrush(34, 34, 34);               // #222222
        private static readonly SolidColorBrush MutedTextBrush = CreateFrozenBrush(95, 106, 106);            // #5F6A6A

        private readonly ICaseService _caseService;
        private readonly IDocumentPrinter _documentPrinter;
        private readonly TimeProvider _timeProvider;

        [ActivatorUtilitiesConstructor]
        public PrintService(ICaseService caseService, TimeProvider? timeProvider = null)
            : this(caseService, new WpfDocumentPrinter(), timeProvider)
        {
        }

        internal PrintService(
            ICaseService caseService,
            IDocumentPrinter documentPrinter,
            TimeProvider? timeProvider = null)
        {
            _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
            _documentPrinter = documentPrinter ?? throw new ArgumentNullException(nameof(documentPrinter));
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public async Task<PrintResult> PrintCaseReportAsync(int caseId)
        {
            var caseData = await _caseService.GetCaseByIdAsync(caseId);
            if (caseData == null)
            {
                return PrintResult.Failed("تعذر العثور على بيانات الشكوى المطلوبة للطباعة.");
            }

            return await PrintCaseAsync(caseData);
        }

        public Task<PrintResult> PrintCaseAsync(Case caseData)
        {
            if (caseData == null)
            {
                return Task.FromResult(PrintResult.Failed("لا توجد بيانات شكوى متاحة للطباعة."));
            }

            string jobTitle = string.IsNullOrWhiteSpace(caseData.CustomerName)
                ? $"تقرير شكوى رقم {caseData.Id}"
                : $"تقرير شكوى - {caseData.CustomerName}";

            return InvokeOnUiThreadAsync(() => ExecutePrintSafe(
                (_, _) => BuildCaseReportDocument(caseData),
                jobTitle));
        }

        public async Task<PrintResult> PrintCasesListAsync()
        {
            var cases = (await _caseService.GetCasesForExportAsync()).ToList();
            return await PrintCasesAsync(cases);
        }

        public Task<PrintResult> PrintCases(List<Case> cases)
        {
            return PrintCasesAsync(cases ?? new List<Case>());
        }

        public Task<PrintResult> PrintCasesAsync(IEnumerable<Case> cases, string? reportTitle = null)
        {
            var snapshot = (cases ?? Enumerable.Empty<Case>()).ToList();
            string title = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير قائمة الشكاوى" : reportTitle.Trim();

            return InvokeOnUiThreadAsync(() => ExecutePrintSafe(
                (_, _) => BuildCasesListDocument(snapshot, title),
                title,
                preferLandscape: true));
        }

        public Task<PrintResult> PrintStatisticsAsync(CaseStatistics statistics, DateTime? generatedAt = null, string? reportTitle = null)
        {
            if (statistics == null)
            {
                return Task.FromResult(PrintResult.Failed("لا توجد بيانات إحصائيات متاحة للطباعة."));
            }

            var reportTime = generatedAt ?? _timeProvider.GetLocalNow().DateTime;
            string title = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير إحصائيات لوحة التحكم" : reportTitle.Trim();

            return InvokeOnUiThreadAsync(() => ExecutePrintSafe(
                (_, _) => BuildStatisticsReportDocument(statistics, reportTime, title),
                title));
        }

        private PrintResult ExecutePrintSafe(
            Func<double, double, FlowDocument> documentFactory,
            string jobDescription,
            bool preferLandscape = false)
        {
            try
            {
                return _documentPrinter.PrintDocument(documentFactory, jobDescription, preferLandscape);
            }
            catch (Exception ex)
            {
                return WpfDocumentPrinter.MapPrintException(ex);
            }
        }

        public async Task<FlowDocument> BuildCaseReportDocumentAsync(int caseId)
        {
            var caseData = await _caseService.GetCaseByIdAsync(caseId);
            if (caseData == null)
            {
                throw new ArgumentException("لم يتم العثور على الشكوى المطلوبة.", nameof(caseId));
            }

            return await InvokeOnUiThreadAsync(() => BuildCaseReportDocument(caseData));
        }

        public FlowDocument BuildCaseReportDocument(Case caseData)
        {
            if (caseData == null)
            {
                throw new ArgumentNullException(nameof(caseData));
            }

            var doc = CreateBaseFlowDocument(DefaultPageWidth);

            // Header banner
            var headerSection = new Section
            {
                Background = HeaderBackgroundBrush,
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 14)
            };

            var titleParagraph = new Paragraph
            {
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 4),
                KeepTogether = true,
                KeepWithNext = true
            };
            titleParagraph.Inlines.Add(new Run("تقرير تفصيلي لشكوى عميل"));
            var headerCaseDisplay = !string.IsNullOrWhiteSpace(caseData.CaseNumber)
                ? caseData.CaseNumber.Trim()
                : (caseData.Id > 0 ? caseData.Id.ToString(CultureInfo.InvariantCulture) : null);
            if (!string.IsNullOrWhiteSpace(headerCaseDisplay))
            {
                titleParagraph.Inlines.Add(new Run(" — رقم الشكوى: "));
                titleParagraph.Inlines.Add(CreateLtrInline(headerCaseDisplay, isBold: true));
            }
            headerSection.Blocks.Add(titleParagraph);

            var metaParagraph = new Paragraph
            {
                FontSize = 10.5,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0),
                KeepTogether = true
            };
            metaParagraph.Inlines.Add(new Run("تاريخ الطباعة: "));
            metaParagraph.Inlines.Add(CreateLtrInline(FormatDate(_timeProvider.GetLocalNow().DateTime, includeTime: true)));
            headerSection.Blocks.Add(metaParagraph);

            doc.Blocks.Add(headerSection);

            // Basic Data section
            doc.Blocks.Add(CreateSectionHeading("البيانات الأساسية"));

            var basicTable = CreateStyledTable(new[] { 1.5, 2.5, 1.5, 2.5 });
            var basicGroup = new TableRowGroup();

            var formattedSubscriber = SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber);
            string subscriberDisplay = string.IsNullOrWhiteSpace(formattedSubscriber) ? "غير محدد" : formattedSubscriber;
            string caseNumberDisplay = CaseNumberHelper.GetDisplayNumber(caseData, "—");

            basicGroup.Rows.Add(CreateFullWidthKeyValueRow(
                "رقم الشكوى", caseNumberDisplay, !string.Equals(caseNumberDisplay, "—", StringComparison.Ordinal)));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "اسم العميل", FormatText(caseData.CustomerName), false,
                "رقم المشترك", subscriberDisplay, !string.IsNullOrWhiteSpace(formattedSubscriber)));

            basicGroup.Rows.Add(CreateFullWidthKeyValueRow(
                "موضوع الشكوى", FormatText(caseData.Title, "—"), false));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "رقم الهاتف", FormatText(caseData.Phone), !string.IsNullOrWhiteSpace(caseData.Phone),
                "تصنيف الشكوى", FormatText(caseData.Category?.CategoryName), false));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "حالة الشكوى", FormatText(caseData.Status), false,
                "الأولوية", CasePriorities.Normalize(caseData.Priority), false));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "تاريخ الورود", FormatDate(caseData.ReceivedDate), IsValidDate(caseData.ReceivedDate),
                "تاريخ الإنشاء", FormatDate(caseData.CreatedDate, includeTime: true), IsValidDate(caseData.CreatedDate)));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "آخر قراءة عداد", FormatMeterReading(caseData.LastMeterReading), caseData.LastMeterReading.HasValue,
                "تاريخ آخر قراءة", FormatDate(caseData.LastReadingDate), IsValidDate(caseData.LastReadingDate)));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "مبلغ المديونية", FormatCurrency(caseData.DebtAmount), false,
                "تاريخ آخر تعديل", FormatDate(caseData.ModifiedDate, includeTime: true), IsValidDate(caseData.ModifiedDate)));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "أنشئ بواسطة", FormatText(caseData.CreatedBy?.Name), false,
                "عُدّل بواسطة", FormatText(caseData.ModifiedBy?.Name), false));

            basicGroup.Rows.Add(CreateFullWidthKeyValueRow(
                "الموظف المسؤول", FormatText(caseData.ResponsibleEmployee?.Name), false));

            basicGroup.Rows.Add(CreateKeyValuePairRow(
                "تم الحل بواسطة", FormatText(caseData.SolvedBy?.Name), false,
                "تاريخ الحل", FormatDate(caseData.SolvedDate, includeTime: true), IsValidDate(caseData.SolvedDate)));

            basicGroup.Rows.Add(CreateFullWidthKeyValueRow(
                "عنوان السكن", FormatText(caseData.Address), false));

            if (CaseV2ExportFormatter.HasAnySubscriberOrMeterV2Fields(caseData))
            {
                var meterNum = CaseV2ExportFormatter.FormatMeterNumber(caseData.MeterNumber);
                var hasMeterNum = !string.Equals(meterNum, "—", StringComparison.Ordinal);

                basicGroup.Rows.Add(CreateKeyValuePairRow(
                    "نوع المشترك", CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType), false,
                    "النشاط التجاري", CaseV2ExportFormatter.FormatBusinessActivity(caseData), false));

                basicGroup.Rows.Add(CreateKeyValuePairRow(
                    "رقم العداد", meterNum, hasMeterNum,
                    "كود العداد", CaseV2ExportFormatter.FormatMeterCode(caseData), false));
            }

            basicTable.RowGroups.Add(basicGroup);
            doc.Blocks.Add(basicTable);

            // Problem description & actions taken
            doc.Blocks.Add(CreateSectionHeading("وصف الشكوى"));
            doc.Blocks.Add(CreateContentBox(FormatText(caseData.ProblemDescription, "لا يوجد وصف مسجل للشكوى.")));

            doc.Blocks.Add(CreateSectionHeading("الإجراءات المتخذة"));
            doc.Blocks.Add(CreateContentBox(FormatText(caseData.ActionsTaken, "لا توجد إجراءات مسجلة حتى الآن.")));

            // Conditional v2.0 Technical Details & CaseActions Timeline (rendered only when populated)
            AppendV2TechnicalAndActionsBlocks(doc, caseData, _timeProvider.GetLocalNow().DateTime.Date);

            // Correspondences section
            doc.Blocks.Add(CreateSectionHeading("المراسلات"));
            var correspondences = (caseData.Correspondences ?? Enumerable.Empty<Correspondence>())
                .Where(c => c != null && !c.IsDeleted)
                .OrderBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                .ThenBy(c => c.SentDate)
                .ToList();

            if (correspondences.Count == 0)
            {
                doc.Blocks.Add(CreateMutedParagraph("لا توجد مراسلات مسجلة لهذه الشكوى."));
            }
            else
            {
                var corrTable = CreateStyledTable(new[] { 1.15, 1.35, 1.35, 3.15, 1.30 });
                corrTable.RowGroups.Add(CreateHeaderRowGroup("الرقم السنوي", "المرسل", "تاريخ الإرسال", "محتوى المراسلة", "كاتب المراسلة"));

                var corrRows = new TableRowGroup();
                for (int i = 0; i < correspondences.Count; i++)
                {
                    var item = correspondences[i];
                    var row = new TableRow
                    {
                        Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                    };
                    row.Cells.Add(CreateDataCell(
                        FormatText(item.YearlySequenceNumber, "—"),
                        isLtr: !string.IsNullOrWhiteSpace(item.YearlySequenceNumber)));
                    row.Cells.Add(CreateDataCell(FormatText(item.Sender, "—")));
                    row.Cells.Add(CreateDataCell(
                        FormatDate(item.SentDate, includeTime: true),
                        isLtr: IsValidDate(item.SentDate)));
                    row.Cells.Add(CreateCorrespondenceContentCell(item));
                    row.Cells.Add(CreateDataCell(FormatText(item.CreatedBy?.Name, "—")));
                    corrRows.Rows.Add(row);
                }

                corrTable.RowGroups.Add(corrRows);
                doc.Blocks.Add(corrTable);
            }

            // Attachments section
            doc.Blocks.Add(CreateSectionHeading("المرفقات"));
            var attachments = (caseData.Attachments ?? Enumerable.Empty<Attachment>())
                .OrderByDescending(a => a.UploadDate)
                .ToList();

            if (attachments.Count == 0)
            {
                doc.Blocks.Add(CreateMutedParagraph("لا توجد مرفقات مسجلة لهذه الشكوى."));
            }
            else
            {
                var attTable = CreateStyledTable(new[] { 2.5, 2.7, 1.2, 1.6 });
                attTable.RowGroups.Add(CreateHeaderRowGroup("اسم الملف", "الوصف", "الحجم", "تاريخ الرفع"));

                var attRows = new TableRowGroup();
                for (int i = 0; i < attachments.Count; i++)
                {
                    var item = attachments[i];
                    var row = new TableRow
                    {
                        Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                    };
                    row.Cells.Add(CreateDataCell(FormatText(item.FileName, "—")));
                    row.Cells.Add(CreateDataCell(FormatText(item.Description, "—")));
                    row.Cells.Add(CreateDataCell(
                        FormatText(item.FormattedFileSize, "—"),
                        isLtr: item.FileSize.HasValue));
                    row.Cells.Add(CreateDataCell(
                        FormatDate(item.UploadDate, includeTime: true),
                        isLtr: IsValidDate(item.UploadDate)));
                    attRows.Rows.Add(row);
                }

                attTable.RowGroups.Add(attRows);
                doc.Blocks.Add(attTable);
            }

            // Audit logs section
            doc.Blocks.Add(CreateSectionHeading("سجل التعديلات"));
            var auditLogs = (caseData.AuditLogs ?? Enumerable.Empty<AuditLog>())
                .OrderByDescending(l => l.Timestamp)
                .ToList();

            if (auditLogs.Count == 0)
            {
                doc.Blocks.Add(CreateMutedParagraph("لا يوجد سجل تعديلات لهذه الشكوى."));
            }
            else
            {
                var logTable = CreateStyledTable(new[] { 1.3, 3.5, 1.6, 1.6 });
                logTable.RowGroups.Add(CreateHeaderRowGroup("نوع الإجراء", "الوصف", "بواسطة", "التاريخ والوقت"));

                var logRows = new TableRowGroup();
                for (int i = 0; i < auditLogs.Count; i++)
                {
                    var log = auditLogs[i];
                    var row = new TableRow
                    {
                        Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                    };
                    row.Cells.Add(CreateDataCell(FormatText(log.ActionType, "—")));
                    row.Cells.Add(CreateDataCell(FormatText(log.ActionDescription, "—")));
                    row.Cells.Add(CreateDataCell(FormatText(log.PerformedByName ?? log.PerformedBy?.Name, "—")));
                    row.Cells.Add(CreateDataCell(
                        FormatDate(log.Timestamp, includeTime: true),
                        isLtr: IsValidDate(log.Timestamp)));
                    logRows.Rows.Add(row);
                }

                logTable.RowGroups.Add(logRows);
                doc.Blocks.Add(logTable);
            }

            return doc;
        }

        public FlowDocument BuildCasesListDocument(IEnumerable<Case> cases, string? reportTitle = null)
        {
            var list = (cases ?? Enumerable.Empty<Case>()).ToList();
            string title = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير قائمة الشكاوى" : reportTitle.Trim();

            var doc = CreateBaseFlowDocument(DefaultPageHeight);

            // Header banner
            var headerSection = new Section
            {
                Background = HeaderBackgroundBrush,
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 14)
            };

            var titleParagraph = new Paragraph(new Run(title))
            {
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 4),
                KeepTogether = true,
                KeepWithNext = true
            };
            headerSection.Blocks.Add(titleParagraph);

            var metaParagraph = new Paragraph
            {
                FontSize = 10.5,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0),
                KeepTogether = true
            };
            metaParagraph.Inlines.Add(new Run("تاريخ التقرير: "));
            metaParagraph.Inlines.Add(CreateLtrInline(FormatDate(_timeProvider.GetLocalNow().DateTime, includeTime: true)));
            metaParagraph.Inlines.Add(new Run("   |   عدد الشكاوى: "));
            metaParagraph.Inlines.Add(CreateLtrInline(list.Count.ToString(CultureInfo.InvariantCulture), isBold: true));
            headerSection.Blocks.Add(metaParagraph);

            doc.Blocks.Add(headerSection);

            if (list.Count == 0)
            {
                var emptyParagraph = new Paragraph(new Run("لا توجد شكاوى معروضة في هذا التقرير."))
                {
                    FontSize = 13,
                    Foreground = MutedTextBrush,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 30, 0, 30)
                };
                doc.Blocks.Add(emptyParagraph);
                return doc;
            }

            doc.Blocks.Add(CreateSectionHeading("تفاصيل قائمة الشكاوى"));

            // Proportional star widths tuned for Landscape A4 so all 11 columns, 12-char CaseNumber, headers, and dates never wrap mid-word
            var table = CreateStyledTable(new[] { 0.35, 1.30, 1.40, 1.50, 1.85, 1.05, 0.85, 0.75, 1.05, 1.00, 1.05 });
            table.RowGroups.Add(CreateHeaderRowGroup(
                fontSize: 9.5,
                "#",
                "رقم الشكوى",
                "اسم العميل",
                "موضوع الشكوى",
                "رقم المشترك",
                "التصنيف",
                "الحالة",
                "الأولوية",
                "تاريخ الإنشاء",
                "أنشئ بواسطة",
                "الموظف المسؤول"));

            var dataRows = new TableRowGroup();
            for (int i = 0; i < list.Count; i++)
            {
                var caseItem = list[i];
                var row = new TableRow
                {
                    Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                };

                var formattedSubscriber = SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber);
                string subscriberDisplay = string.IsNullOrWhiteSpace(formattedSubscriber) ? "—" : formattedSubscriber;
                string caseNumDisplay = CaseNumberHelper.GetDisplayNumber(caseItem, "—");

                row.Cells.Add(CreateDataCell((i + 1).ToString(CultureInfo.InvariantCulture), isLtr: true, fontSize: 9.5));
                row.Cells.Add(CreateDataCell(caseNumDisplay, isLtr: !string.Equals(caseNumDisplay, "—", StringComparison.Ordinal), fontSize: 9.0));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.CustomerName, "—"), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.Title, "—"), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(subscriberDisplay, isLtr: !string.IsNullOrWhiteSpace(formattedSubscriber), fontSize: 9.0));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.Category?.CategoryName, "—"), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.Status, "—"), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(CasePriorities.Normalize(caseItem.Priority), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(
                    FormatDate(caseItem.CreatedDate, includeTime: false),
                    isLtr: IsValidDate(caseItem.CreatedDate),
                    fontSize: 9.0));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.CreatedBy?.Name, "—"), fontSize: 9.5));
                row.Cells.Add(CreateDataCell(FormatText(caseItem.ResponsibleEmployee?.Name, "—"), fontSize: 9.5));

                dataRows.Rows.Add(row);
            }

            table.RowGroups.Add(dataRows);
            doc.Blocks.Add(table);

            return doc;
        }

        public FlowDocument BuildStatisticsReportDocument(
            CaseStatistics statistics,
            DateTime? generatedAt = null,
            string? reportTitle = null)
        {
            if (statistics == null)
            {
                throw new ArgumentNullException(nameof(statistics));
            }

            var reportTime = generatedAt ?? _timeProvider.GetLocalNow().DateTime;
            string title = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير إحصائيات لوحة التحكم" : reportTitle.Trim();
            var doc = CreateBaseFlowDocument(DefaultPageWidth);

            // Header banner
            var headerSection = new Section
            {
                Background = HeaderBackgroundBrush,
                Padding = new Thickness(16, 12, 16, 12),
                Margin = new Thickness(0, 0, 0, 14)
            };

            var titleParagraph = new Paragraph(new Run(title))
            {
                FontSize = 17,
                FontWeight = FontWeights.Bold,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 4),
                KeepTogether = true,
                KeepWithNext = true
            };
            headerSection.Blocks.Add(titleParagraph);

            var metaParagraph = new Paragraph
            {
                FontSize = 10.5,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0),
                KeepTogether = true
            };
            metaParagraph.Inlines.Add(new Run("نظام إدارة شكاوى العملاء   |   تاريخ ووقت إنشاء التقرير: "));
            metaParagraph.Inlines.Add(CreateLtrInline(FormatDate(reportTime, includeTime: true)));
            headerSection.Blocks.Add(metaParagraph);
            doc.Blocks.Add(headerSection);

            // Section 1: Totals by Status
            doc.Blocks.Add(CreateSectionHeading("إجمالي الشكاوى حسب الحالة"));
            var statusTable = CreateStyledTable(new[] { 3.2, 1.4, 1.4 });
            statusTable.RowGroups.Add(CreateHeaderRowGroup("البند", "العدد", "النسبة"));
            var statusRows = new TableRowGroup();

            var statusEntries = new (string Label, int Count)[]
            {
                ("إجمالي الشكاوى", statistics.TotalCases),
                ("الشكاوى الجديدة", statistics.NewCases),
                (CaseStatuses.InProgress, statistics.InProgressCases),
                (CaseStatuses.Solved, statistics.SolvedCases),
                (CaseStatuses.Closed, statistics.ClosedCases),
                ("الشكاوى النشطة (غير محلولة وغير مغلقة)", statistics.ActiveCases),
                ("شكاوى هذا الشهر", statistics.CasesThisMonth),
                ("شكاوى هذا العام", statistics.CasesThisYear)
            };

            for (int i = 0; i < statusEntries.Length; i++)
            {
                var (label, count) = statusEntries[i];
                var row = new TableRow
                {
                    Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                };
                row.Cells.Add(CreateDataCell(label));
                row.Cells.Add(CreateDataCell(count.ToString(CultureInfo.InvariantCulture), isLtr: true));
                row.Cells.Add(CreateDataCell(FormatPercentage(count, statistics.TotalCases), isLtr: true));
                statusRows.Rows.Add(row);
            }

            statusTable.RowGroups.Add(statusRows);
            doc.Blocks.Add(statusTable);

            // Section 2: Key Performance Indicators & Related Totals
            doc.Blocks.Add(CreateSectionHeading("المؤشرات العامة والمرفقات والمراسلات"));
            var kpiTable = CreateStyledTable(new[] { 1.8, 2.2, 1.8, 2.2 });
            var kpiGroup = new TableRowGroup();

            string avgResolutionText = statistics.AverageResolutionTime > 0
                ? $"{statistics.AverageResolutionTime.ToString("F1", CultureInfo.InvariantCulture)} يوم"
                : "لا يوجد";
            string commonCategoryText = FormatText(statistics.MostCommonCategory, "لا يوجد");
            string activeEmployeeText = FormatText(statistics.MostActiveEmployee, "لا يوجد");
            string lastCaseDateText = IsValidDate(statistics.LastCaseDate)
                ? FormatDate(statistics.LastCaseDate)
                : "لا يوجد";

            kpiGroup.Rows.Add(CreateKeyValuePairRow(
                "متوسط وقت الحل", avgResolutionText, false,
                "التصنيف الأكثر شيوعاً", commonCategoryText, false));

            kpiGroup.Rows.Add(CreateKeyValuePairRow(
                "الموظف الأكثر نشاطاً", activeEmployeeText, false,
                "تاريخ آخر شكوى", lastCaseDateText, IsValidDate(statistics.LastCaseDate)));

            kpiGroup.Rows.Add(CreateKeyValuePairRow(
                "إجمالي المرفقات", statistics.TotalAttachments.ToString(CultureInfo.InvariantCulture), true,
                "إجمالي المراسلات", statistics.TotalCorrespondences.ToString(CultureInfo.InvariantCulture), true));

            kpiGroup.Rows.Add(CreateKeyValuePairRow(
                "مراسلات بانتظار الرد", statistics.PendingReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), true,
                "متأخرة عن الموعد المتوقع", statistics.OverdueExpectedReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), true));

            kpiTable.RowGroups.Add(kpiGroup);
            doc.Blocks.Add(kpiTable);

            // Section 2.5: Active Case Aging Breakdown (UI-P1-7)
            doc.Blocks.Add(CreateSectionHeading("توزيع عمر الشكاوى النشطة"));
            var agingTable = CreateStyledTable(new[] { 3.2, 1.4, 1.4 });
            agingTable.RowGroups.Add(CreateHeaderRowGroup("الشريحة العمرية", "عدد الشكاوى النشطة", "النسبة من النشطة"));
            var agingRows = new TableRowGroup();
            var agingEntries = new List<(string Label, int Count)>
            {
                (CaseAgingHelper.UnderOneYear, statistics.ActiveCasesUnderOneYear),
                (CaseAgingHelper.OneToThreeYears, statistics.ActiveCasesOneToThreeYears),
                (CaseAgingHelper.ThreeToFiveYears, statistics.ActiveCasesThreeToFiveYears),
                (CaseAgingHelper.OverFiveYears, statistics.ActiveCasesOverFiveYears)
            };

            if (statistics.ActiveCasesUnknownAge > 0)
            {
                agingEntries.Add(("غير محدد التاريخ", statistics.ActiveCasesUnknownAge));
            }

            for (int i = 0; i < agingEntries.Count; i++)
            {
                var (label, count) = agingEntries[i];
                var row = new TableRow
                {
                    Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                };
                row.Cells.Add(CreateDataCell(label));
                row.Cells.Add(CreateDataCell(count.ToString(CultureInfo.InvariantCulture), isLtr: true));
                row.Cells.Add(CreateDataCell(FormatPercentage(count, statistics.ActiveCases), isLtr: true));
                agingRows.Rows.Add(row);
            }

            agingTable.RowGroups.Add(agingRows);
            doc.Blocks.Add(agingTable);

            // Section 3: Breakdown by Category
            doc.Blocks.Add(CreateSectionHeading("التوزيع حسب التصنيف"));
            var categoryRowsData = (statistics.CasesByCategory ?? new Dictionary<string, int>())
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToList();

            if (categoryRowsData.Count == 0)
            {
                doc.Blocks.Add(CreateMutedParagraph("لا يوجد"));
            }
            else
            {
                var catTable = CreateStyledTable(new[] { 3.2, 1.4, 1.4 });
                catTable.RowGroups.Add(CreateHeaderRowGroup("التصنيف", "عدد الشكاوى", "النسبة"));
                var catRows = new TableRowGroup();

                for (int i = 0; i < categoryRowsData.Count; i++)
                {
                    var item = categoryRowsData[i];
                    var row = new TableRow
                    {
                        Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                    };
                    row.Cells.Add(CreateDataCell(FormatText(item.Key, "غير مصنف")));
                    row.Cells.Add(CreateDataCell(item.Value.ToString(CultureInfo.InvariantCulture), isLtr: true));
                    row.Cells.Add(CreateDataCell(FormatPercentage(item.Value, statistics.TotalCases), isLtr: true));
                    catRows.Rows.Add(row);
                }

                catTable.RowGroups.Add(catRows);
                doc.Blocks.Add(catTable);
            }

            // Section 4: Breakdown by Year
            doc.Blocks.Add(CreateSectionHeading("التوزيع حسب السنة"));
            var yearRowsData = (statistics.CasesByYear ?? new Dictionary<int, int>())
                .OrderByDescending(kv => kv.Key)
                .ToList();

            if (yearRowsData.Count == 0)
            {
                doc.Blocks.Add(CreateMutedParagraph("لا يوجد"));
            }
            else
            {
                var yearTable = CreateStyledTable(new[] { 3.2, 1.4, 1.4 });
                yearTable.RowGroups.Add(CreateHeaderRowGroup("السنة", "عدد الشكاوى", "النسبة"));
                var yearRows = new TableRowGroup();

                for (int i = 0; i < yearRowsData.Count; i++)
                {
                    var item = yearRowsData[i];
                    var row = new TableRow
                    {
                        Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White
                    };
                    row.Cells.Add(CreateDataCell(item.Key.ToString(CultureInfo.InvariantCulture), isLtr: true));
                    row.Cells.Add(CreateDataCell(item.Value.ToString(CultureInfo.InvariantCulture), isLtr: true));
                    row.Cells.Add(CreateDataCell(FormatPercentage(item.Value, statistics.TotalCases), isLtr: true));
                    yearRows.Rows.Add(row);
                }

                yearTable.RowGroups.Add(yearRows);
                doc.Blocks.Add(yearTable);
            }

            return doc;
        }

        private static void AppendV2TechnicalAndActionsBlocks(FlowDocument doc, Case caseData, DateTime referenceToday)
        {
            var faults = CaseV2ExportFormatter.FormatMeterFaults(caseData, referenceToday);
            if (faults.Count > 0)
            {
                doc.Blocks.Add(CreateSectionHeading($"أعطال العداد ({faults.Count.ToString(CultureInfo.InvariantCulture)})"));
                var faultTable = CreateStyledTable(new[] { 1.6, 1.15, 1.15, 1.55, 1.15, 1.9 });
                faultTable.RowGroups.Add(CreateHeaderRowGroup("نوع العطل", "بداية العطل", "عودة العداد", "فترة المحاسبة", "مدة العطل", "ملاحظات"));
                var rows = new TableRowGroup();
                for (int i = 0; i < faults.Count; i++)
                {
                    var f = faults[i];
                    var row = new TableRow { Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White };
                    row.Cells.Add(CreateDataCell(f.FaultTypeName, fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(f.StartDate, isLtr: !string.Equals(f.StartDate, "—", StringComparison.Ordinal), fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(f.ReturnDateOrOngoing, isLtr: !f.IsOngoing && !string.Equals(f.ReturnDateOrOngoing, "—", StringComparison.Ordinal), fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(f.BillingPeriod, fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(f.DaysDisplay, fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(f.Notes, fontSize: 9.5));
                    rows.Rows.Add(row);
                }

                faultTable.RowGroups.Add(rows);
                doc.Blocks.Add(faultTable);
            }

            var readingErr = CaseV2ExportFormatter.FormatReadingError(caseData);
            if (readingErr != null)
            {
                doc.Blocks.Add(CreateSectionHeading("بيانات خطأ القراءة"));
                var errTable = CreateStyledTable(new[] { 1.6, 2.4, 1.6, 2.4 });
                var errGroup = new TableRowGroup();
                errGroup.Rows.Add(CreateKeyValuePairRow("القراءة الخاطئة", readingErr.WrongReading, true, "القراءة الصحيحة", readingErr.CorrectReading, true));
                errGroup.Rows.Add(CreateKeyValuePairRow("الفرق الحسابي", readingErr.Difference, true, "اتجاه الفرق", readingErr.Direction, false));
                errGroup.Rows.Add(CreateKeyValuePairRow("تاريخ بداية الخطأ", readingErr.StartDate, !string.Equals(readingErr.StartDate, "—", StringComparison.Ordinal), "تاريخ القراءة الصحيحة", readingErr.CorrectDate, !string.Equals(readingErr.CorrectDate, "—", StringComparison.Ordinal)));
                errGroup.Rows.Add(CreateKeyValuePairRow("مدة الخطأ", readingErr.Duration, false, "المتسبب في الخطأ", readingErr.CausedBy, false));
                errGroup.Rows.Add(CreateFullWidthKeyValueRow("معالجة فرق الاستهلاك", readingErr.HandlingNotes, false));
                errTable.RowGroups.Add(errGroup);
                doc.Blocks.Add(errTable);
            }

            var tampering = CaseV2ExportFormatter.FormatTampering(caseData);
            if (tampering != null)
            {
                doc.Blocks.Add(CreateSectionHeading("بيانات العبث بالعداد"));
                var tampTable = CreateStyledTable(new[] { 1.6, 2.4, 1.6, 2.4 });
                var tampGroup = new TableRowGroup();
                tampGroup.Rows.Add(CreateKeyValuePairRow("نوع العبث", tampering.TamperingTypeName, false, "تاريخ ضبط العبث", tampering.DetectedDate, !string.Equals(tampering.DetectedDate, "—", StringComparison.Ordinal)));
                tampGroup.Rows.Add(CreateFullWidthKeyValueRow("تفاصيل واقعة العبث", tampering.Details, false));
                tampTable.RowGroups.Add(tampGroup);
                doc.Blocks.Add(tampTable);
            }

            var transfer = CaseV2ExportFormatter.FormatTransfer(caseData);
            if (transfer != null)
            {
                doc.Blocks.Add(CreateSectionHeading("بيانات نقل رقم المشترك"));
                var trTable = CreateStyledTable(new[] { 1.6, 2.4, 1.6, 2.4 });
                var trGroup = new TableRowGroup();
                trGroup.Rows.Add(CreateKeyValuePairRow("رقم المشترك المنقول", transfer.TransferredSubscriberNumber, !string.Equals(transfer.TransferredSubscriberNumber, "—", StringComparison.Ordinal), "تاريخ النقل", transfer.TransferDate, !string.Equals(transfer.TransferDate, "—", StringComparison.Ordinal)));
                trGroup.Rows.Add(CreateKeyValuePairRow("العميل السابق", transfer.PreviousCustomerName, false, "تاريخ تعاقد السابق", transfer.PreviousContractDate, !string.Equals(transfer.PreviousContractDate, "—", StringComparison.Ordinal)));
                trGroup.Rows.Add(CreateKeyValuePairRow("العميل الجديد", transfer.NewCustomerName, false, "تاريخ تعاقد الجديد", transfer.NewContractDate, !string.Equals(transfer.NewContractDate, "—", StringComparison.Ordinal)));
                trGroup.Rows.Add(CreateKeyValuePairRow("بدء الاستهلاك الفعلي", transfer.ActualConsumptionStartDate, !string.Equals(transfer.ActualConsumptionStartDate, "—", StringComparison.Ordinal), "ملاحظات النقل", transfer.Notes, false));
                trTable.RowGroups.Add(trGroup);
                doc.Blocks.Add(trTable);
            }

            var actions = CaseV2ExportFormatter.FormatActiveCaseActions(caseData);
            if (actions.Count > 0)
            {
                doc.Blocks.Add(CreateSectionHeading($"السجل الزمني للإجراءات ({actions.Count.ToString(CultureInfo.InvariantCulture)})"));
                var actTable = CreateStyledTable(new[] { 1.25, 1.5, 1.55, 3.7 });
                actTable.RowGroups.Add(CreateHeaderRowGroup("التاريخ", "نوع الإجراء", "الموظف", "الملاحظات والتفاصيل"));
                var rows = new TableRowGroup();
                for (int i = 0; i < actions.Count; i++)
                {
                    var act = actions[i];
                    var row = new TableRow { Background = i % 2 == 1 ? AlternatingRowBrush : WpfBrushes.White };
                    row.Cells.Add(CreateDataCell(act.ActionDate, isLtr: !string.Equals(act.ActionDate, "—", StringComparison.Ordinal), fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(act.ActionType, fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(act.PerformedByName, fontSize: 9.5));
                    row.Cells.Add(CreateDataCell(act.Notes, fontSize: 9.5));
                    rows.Rows.Add(row);
                }

                actTable.RowGroups.Add(rows);
                doc.Blocks.Add(actTable);
            }
        }

        private static string FormatPercentage(int count, int total)
        {
            if (total <= 0)
            {
                return "0%";
            }

            double pct = (double)count / total * 100.0;
            return $"{pct.ToString("F1", CultureInfo.InvariantCulture)}%";
        }

        public async Task<string> GeneratePrintPreviewAsync(int caseId)
        {
            return await _caseService.GenerateCaseReportAsync(caseId);
        }

        public string GeneratePrintPreview(List<Case> cases)
        {
            return GenerateCasesListReport(cases ?? new List<Case>());
        }

        public async Task<string> GenerateCaseReportAsync(int caseId)
        {
            return await _caseService.GenerateCaseReportAsync(caseId);
        }

        public Task<string> GenerateAllCasesReportAsync(IEnumerable<Case> cases)
        {
            return Task.FromResult(GenerateCasesListReport(cases ?? Enumerable.Empty<Case>()));
        }

        internal static void ConfigureForPrinting(FlowDocument document, double printableWidth, double printableHeight)
        {
            double safeWidth = printableWidth > 0 && !double.IsNaN(printableWidth) && !double.IsInfinity(printableWidth)
                ? printableWidth
                : DefaultPageWidth;
            double safeHeight = printableHeight > 0 && !double.IsNaN(printableHeight) && !double.IsInfinity(printableHeight)
                ? printableHeight
                : DefaultPageHeight;

            double horizontalPadding = safeWidth > 160 ? DefaultPageMargin : Math.Max(10, safeWidth * 0.05);
            double verticalPadding = safeHeight > 160 ? DefaultPageMargin : Math.Max(10, safeHeight * 0.05);

            document.PageWidth = safeWidth;
            document.PageHeight = safeHeight;
            document.PagePadding = new Thickness(horizontalPadding, verticalPadding, horizontalPadding, verticalPadding);
            document.ColumnWidth = double.PositiveInfinity;
            document.ColumnGap = 0;
            document.IsHyphenationEnabled = false;
            document.IsOptimalParagraphEnabled = false;
            document.FlowDirection = WpfFlowDirection.RightToLeft;
            document.FontFamily = ArabicFontFamily;
            document.Language = ArabicLanguage;
        }

        internal static string FormatDate(DateTime? date, bool includeTime = false)
        {
            if (!IsValidDate(date))
            {
                return "غير محدد";
            }

            return includeTime
                ? date!.Value.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)
                : date!.Value.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
        }

        private static bool IsValidDate(DateTime? date)
        {
            return date.HasValue && date.Value != DateTime.MinValue && date.Value.Year > 1;
        }

        private static string FormatText(string? value, string fallback = "غير محدد")
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private static string FormatMeterReading(decimal? reading)
        {
            return reading.HasValue
                ? reading.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : "غير محدد";
        }

        private static string FormatCurrency(decimal? amount)
        {
            return amount.HasValue
                ? $"{amount.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م"
                : "غير محدد";
        }

        private static FlowDocument CreateBaseFlowDocument(double pageWidth = DefaultPageWidth)
        {
            return new FlowDocument
            {
                FlowDirection = WpfFlowDirection.RightToLeft,
                FontFamily = ArabicFontFamily,
                FontSize = 11.5,
                Foreground = BodyTextBrush,
                Background = WpfBrushes.White,
                Language = ArabicLanguage,
                PageWidth = pageWidth,
                PagePadding = new Thickness(DefaultPageMargin),
                ColumnWidth = double.PositiveInfinity,
                ColumnGap = 0,
                IsHyphenationEnabled = false,
                IsOptimalParagraphEnabled = false
            };
        }

        private static Paragraph CreateSectionHeading(string text)
        {
            return new Paragraph(new Run(text))
            {
                FontSize = 13.5,
                FontWeight = FontWeights.Bold,
                Foreground = HeaderBackgroundBrush,
                Margin = new Thickness(0, 12, 0, 6),
                Padding = new Thickness(0, 0, 6, 3),
                BorderBrush = AccentBrush,
                BorderThickness = new Thickness(0, 0, 3, 1),
                KeepTogether = true,
                KeepWithNext = true
            };
        }

        private static Paragraph CreateMutedParagraph(string text)
        {
            return new Paragraph(new Run(text))
            {
                FontSize = 11,
                Foreground = MutedTextBrush,
                Margin = new Thickness(0, 2, 4, 8)
            };
        }

        private static Section CreateContentBox(string text)
        {
            var section = new Section
            {
                Background = ContentBoxBrush,
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 10)
            };

            var paragraph = new Paragraph(new Run(text))
            {
                FontSize = 11.5,
                LineHeight = 20,
                Margin = new Thickness(0)
            };
            section.Blocks.Add(paragraph);

            return section;
        }

        private static Table CreateStyledTable(double[] starColumnWeights)
        {
            var table = new Table
            {
                CellSpacing = 0,
                Margin = new Thickness(0, 0, 0, 10),
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(1),
                FlowDirection = WpfFlowDirection.RightToLeft
            };

            foreach (var weight in starColumnWeights)
            {
                table.Columns.Add(new TableColumn
                {
                    Width = new GridLength(weight, GridUnitType.Star)
                });
            }

            return table;
        }

        private static TableRowGroup CreateHeaderRowGroup(params string[] headers)
        {
            return CreateHeaderRowGroup(fontSize: 10.5, headers);
        }

        private static TableRowGroup CreateHeaderRowGroup(double fontSize, params string[] headers)
        {
            var group = new TableRowGroup();
            var row = new TableRow
            {
                Background = TableHeaderBrush
            };

            foreach (var header in headers)
            {
                var p = new Paragraph(new Run(header))
                {
                    FontSize = fontSize,
                    FontWeight = FontWeights.Bold,
                    Foreground = WpfBrushes.White,
                    Margin = new Thickness(0),
                    KeepTogether = true
                };

                row.Cells.Add(new TableCell(p)
                {
                    Padding = new Thickness(5, 6, 5, 6),
                    BorderBrush = BorderBrush,
                    BorderThickness = new Thickness(0.5)
                });
            }

            group.Rows.Add(row);
            return group;
        }

        private static TableRow CreateKeyValuePairRow(
            string label1, string value1, bool isLtr1,
            string label2, string value2, bool isLtr2)
        {
            var row = new TableRow();
            row.Cells.Add(CreateLabelCell(label1));
            row.Cells.Add(CreateDataCell(value1, isLtr: isLtr1));
            row.Cells.Add(CreateLabelCell(label2));
            row.Cells.Add(CreateDataCell(value2, isLtr: isLtr2));
            return row;
        }

        private static TableRow CreateFullWidthKeyValueRow(string label, string value, bool isLtr)
        {
            var row = new TableRow();
            row.Cells.Add(CreateLabelCell(label));
            var valueCell = CreateDataCell(value, isLtr: isLtr);
            valueCell.ColumnSpan = 3;
            row.Cells.Add(valueCell);
            return row;
        }

        private static TableCell CreateLabelCell(string label)
        {
            var paragraph = new Paragraph(new Run(label))
            {
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = HeaderBackgroundBrush,
                Margin = new Thickness(0),
                KeepTogether = true
            };

            return new TableCell(paragraph)
            {
                Background = LabelCellBrush,
                Padding = new Thickness(6, 5, 6, 5),
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(0.5)
            };
        }

        private static TableCell CreateDataCell(string value, bool isLtr = false, double fontSize = 11.0)
        {
            var paragraph = new Paragraph
            {
                FontSize = fontSize,
                Foreground = BodyTextBrush,
                Margin = new Thickness(0),
                LineHeight = 18
            };

            paragraph.Inlines.Add(isLtr ? CreateLtrInline(value) : new Run(value));

            return new TableCell(paragraph)
            {
                Padding = new Thickness(6, 5, 6, 5),
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(0.5)
            };
        }

        private static TableCell CreateCorrespondenceContentCell(Correspondence item)
        {
            var cell = new TableCell
            {
                Padding = new Thickness(6, 5, 6, 5),
                BorderBrush = BorderBrush,
                BorderThickness = new Thickness(0.5)
            };

            var contentParagraph = new Paragraph
            {
                FontSize = 11.0,
                Foreground = BodyTextBrush,
                Margin = new Thickness(0),
                LineHeight = 18
            };
            contentParagraph.Inlines.Add(new Run(FormatText(item.MessageContent, "—")));
            cell.Blocks.Add(contentParagraph);

            AddOptionalCorrespondenceFieldParagraph(cell, "الرقم المرجعي: ", item.ManualReferenceNumber, isLtr: true);
            AddOptionalCorrespondenceFieldParagraph(cell, "الموضوع: ", item.Subject, isLtr: false);
            AddOptionalCorrespondenceFieldParagraph(cell, "المستلم: ", item.Receiver, isLtr: false);
            if (IsValidDate(item.DateReceived))
            {
                AddOptionalCorrespondenceFieldParagraph(cell, "تاريخ الاستلام: ", FormatDate(item.DateReceived, includeTime: false), isLtr: true);
            }
            AddOptionalCorrespondenceFieldParagraph(cell, "محتوى الرد: ", item.ResponseContent, isLtr: false);
            if (IsValidDate(item.ResponseDate))
            {
                AddOptionalCorrespondenceFieldParagraph(cell, "تاريخ الرد: ", FormatDate(item.ResponseDate, includeTime: false), isLtr: true);
            }

            return cell;
        }

        private static void AddOptionalCorrespondenceFieldParagraph(TableCell cell, string label, string? value, bool isLtr)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            var detailParagraph = new Paragraph
            {
                FontSize = 10.0,
                Foreground = BodyTextBrush,
                Margin = new Thickness(0, 3, 0, 0),
                LineHeight = 16
            };
            detailParagraph.Inlines.Add(new Run(label)
            {
                FontWeight = FontWeights.SemiBold,
                Foreground = HeaderBackgroundBrush
            });
            detailParagraph.Inlines.Add(isLtr ? CreateLtrInline(value.Trim()) : new Run(value.Trim()));
            cell.Blocks.Add(detailParagraph);
        }

        private static Inline CreateLtrInline(string text, bool isBold = false)
        {
            var run = new Run(text);
            if (isBold)
            {
                run.FontWeight = FontWeights.Bold;
            }

            return new Span(run)
            {
                FlowDirection = WpfFlowDirection.LeftToRight
            };
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static Task<T> InvokeOnUiThreadAsync<T>(Func<T> action)
        {
            var dispatcher = WpfApplication.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                return dispatcher.InvokeAsync(action).Task;
            }

            return Task.FromResult(action());
        }

        private string GenerateCasesListReport(IEnumerable<Case> cases)
        {
            var caseList = cases.ToList();
            var report = new StringBuilder();
            report.AppendLine("========== تقرير قائمة المشاكل ==========");
            report.AppendLine();
            report.AppendLine($"تاريخ التقرير: {FormatDate(_timeProvider.GetLocalNow().DateTime, includeTime: true)}");
            report.AppendLine($"إجمالي المشاكل: {caseList.Count}");
            report.AppendLine();
            report.AppendLine("--- تفاصيل المشاكل ---");

            foreach (var caseItem in caseList)
            {
                report.AppendLine($"اسم العميل: {caseItem.CustomerName}");
                report.AppendLine($"موضوع الشكوى: {FormatText(caseItem.Title, "—")}");
                report.AppendLine($"رقم المشترك: {SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber)}");
                report.AppendLine($"تصنيف الشكوى: {caseItem.Category?.CategoryName ?? ""}");
                report.AppendLine($"حالة الشكوى: {caseItem.Status}");
                report.AppendLine($"الأولوية: {CasePriorities.Normalize(caseItem.Priority)}");
                report.AppendLine($"تاريخ الإنشاء: {FormatDate(caseItem.CreatedDate, includeTime: true)}");
                report.AppendLine($"أنشئ بواسطة: {caseItem.CreatedBy?.Name ?? ""}");
                report.AppendLine($"الموظف المسؤول: {caseItem.ResponsibleEmployee?.Name ?? "غير محدد"}");
                report.AppendLine("---");
            }

            return report.ToString();
        }
    }
}
