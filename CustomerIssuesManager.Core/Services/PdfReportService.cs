using CustomerIssuesManager.Core.Models;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    /// <summary>
    /// خدمة إنشاء تقارير PDF باللغة العربية واتجاه من اليمين إلى اليسار باستخدام QuestPDF وخط Cairo المدمج.
    /// </summary>
    // Intentionally restores PDF export previously removed in ../cust_test5/reports_utils.py:4.
    public sealed class PdfReportService : IPdfReportService
    {
        public const string BundledFontFamilyName = "Cairo";

        internal static readonly string[] RequiredFontFileNames =
        {
            "Cairo-Regular.ttf",
            "Cairo-Bold.ttf"
        };

        private const string HeaderBgHex = "#2C3E50";
        private const string TableHeaderBgHex = "#34495E";
        private const string AccentHex = "#2980B9";
        private const string AlternatingRowHex = "#F8F9FA";
        private const string LabelCellHex = "#F1F5F9";
        private const string ContentBoxHex = "#FAFBFC";
        private const string SummaryCardBgHex = "#F4F7FA";
        private const string BorderHex = "#D5DBDB";
        private const string BodyTextHex = "#222222";
        private const string MutedTextHex = "#5F6A6A";
        private const string WhiteHex = "#FFFFFF";

        private static readonly object InitLock = new();
        private static bool _isInitialized;
        private readonly string? _customFontsDirectory;
        private readonly TimeProvider _timeProvider;

        public PdfReportService(TimeProvider? timeProvider = null)
        {
            // Lazy initialization: never load/validate font files in the constructor so a missing
            // font asset cannot crash startup, login, or DashboardWindow construction.
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        internal PdfReportService(string customFontsDirectory, TimeProvider? timeProvider = null)
        {
            _customFontsDirectory = customFontsDirectory;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public static string ResolveFontsDirectory()
        {
            return Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        }

        public void EnsureInitialized()
        {
            if (_customFontsDirectory != null)
            {
                InitializeFromDirectory(_customFontsDirectory);
                return;
            }

            if (_isInitialized)
            {
                return;
            }

            lock (InitLock)
            {
                if (_isInitialized)
                {
                    return;
                }

                InitializeFromDirectory(ResolveFontsDirectory());
                _isInitialized = true;
            }
        }

        private static void InitializeFromDirectory(string fontsDir)
        {
            QuestPDF.Settings.License = LicenseType.Community;
            QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;

            foreach (var fontFileName in RequiredFontFileNames)
            {
                var fontPath = Path.Combine(fontsDir, fontFileName);
                if (!File.Exists(fontPath))
                {
                    throw new FileNotFoundException(
                        $"تعذر العثور على ملف الخط العربي المطلوب لإنشاء تقارير PDF: {fontFileName}. تأكد من وجود مجلد Assets\\Fonts بجانب ملف التشغيل.",
                        fontPath);
                }

                using var fontStream = File.OpenRead(fontPath);
                FontManager.RegisterFontFromStream(fontStream);
            }
        }

        private static void WriteDocumentAtomically(IDocument document, string filePath)
        {
            var fullPath = Path.GetFullPath(filePath);
            EnsureParentDirectoryExists(fullPath);
            var tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                using (var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    document.GeneratePdf(fileStream);
                }

                File.Move(tempPath, fullPath, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
                catch
                {
                    // Best-effort temp cleanup
                }

                throw;
            }
        }

        // =========================================================================
        // 1. Single Case Report
        // =========================================================================

        public Task GenerateSingleCaseReportAsync(Case caseData, string filePath)
        {
            if (caseData == null)
            {
                throw new ArgumentNullException(nameof(caseData));
            }

            ValidateFilePath(filePath);

            return Task.Run(() =>
            {
                EnsureInitialized();
                var document = BuildSingleCaseDocument(caseData);
                WriteDocumentAtomically(document, filePath);
            });
        }

        public Task GenerateSingleCaseReportAsync(Case caseData, Stream outputStream)
        {
            if (caseData == null)
            {
                throw new ArgumentNullException(nameof(caseData));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            return Task.Run(() => GenerateSingleCaseReport(caseData, outputStream));
        }

        public void GenerateSingleCaseReport(Case caseData, Stream outputStream)
        {
            if (caseData == null)
            {
                throw new ArgumentNullException(nameof(caseData));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            EnsureInitialized();
            var document = BuildSingleCaseDocument(caseData);
            document.GeneratePdf(outputStream);
        }

        // =========================================================================
        // 2. Filtered Issues Summary Report
        // =========================================================================

        public Task GenerateFilteredCasesSummaryReportAsync(
            IEnumerable<Case> cases,
            string filePath,
            string? reportTitle = null,
            string? filterSummary = null)
        {
            if (cases == null)
            {
                throw new ArgumentNullException(nameof(cases));
            }

            ValidateFilePath(filePath);

            var snapshot = cases.ToList();
            return Task.Run(() =>
            {
                EnsureInitialized();
                var document = BuildFilteredCasesSummaryDocument(snapshot, reportTitle, filterSummary);
                WriteDocumentAtomically(document, filePath);
            });
        }

        public Task GenerateFilteredCasesSummaryReportAsync(
            IEnumerable<Case> cases,
            Stream outputStream,
            string? reportTitle = null,
            string? filterSummary = null)
        {
            if (cases == null)
            {
                throw new ArgumentNullException(nameof(cases));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            var snapshot = cases.ToList();
            return Task.Run(() => GenerateFilteredCasesSummaryReport(snapshot, outputStream, reportTitle, filterSummary));
        }

        public void GenerateFilteredCasesSummaryReport(
            IEnumerable<Case> cases,
            Stream outputStream,
            string? reportTitle = null,
            string? filterSummary = null)
        {
            if (cases == null)
            {
                throw new ArgumentNullException(nameof(cases));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            EnsureInitialized();
            var snapshot = cases.ToList();
            var document = BuildFilteredCasesSummaryDocument(snapshot, reportTitle, filterSummary);
            document.GeneratePdf(outputStream);
        }

        // =========================================================================
        // 3. Correspondence Report
        // =========================================================================

        public Task GenerateCorrespondenceReportAsync(
            IEnumerable<Correspondence> correspondences,
            string filePath,
            string? reportTitle = null,
            Case? singleCaseContext = null)
        {
            if (correspondences == null)
            {
                throw new ArgumentNullException(nameof(correspondences));
            }

            ValidateFilePath(filePath);

            var snapshot = correspondences.ToList();
            return Task.Run(() =>
            {
                EnsureInitialized();
                var document = BuildCorrespondenceDocument(snapshot, reportTitle, singleCaseContext);
                WriteDocumentAtomically(document, filePath);
            });
        }

        public Task GenerateCorrespondenceReportAsync(
            IEnumerable<Correspondence> correspondences,
            Stream outputStream,
            string? reportTitle = null,
            Case? singleCaseContext = null)
        {
            if (correspondences == null)
            {
                throw new ArgumentNullException(nameof(correspondences));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            var snapshot = correspondences.ToList();
            return Task.Run(() => GenerateCorrespondenceReport(snapshot, outputStream, reportTitle, singleCaseContext));
        }

        public void GenerateCorrespondenceReport(
            IEnumerable<Correspondence> correspondences,
            Stream outputStream,
            string? reportTitle = null,
            Case? singleCaseContext = null)
        {
            if (correspondences == null)
            {
                throw new ArgumentNullException(nameof(correspondences));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            EnsureInitialized();
            var snapshot = correspondences.ToList();
            var document = BuildCorrespondenceDocument(snapshot, reportTitle, singleCaseContext);
            document.GeneratePdf(outputStream);
        }

        // =========================================================================
        // 4. Dashboard Statistics Report
        // =========================================================================

        public Task GenerateStatisticsReportAsync(
            CaseStatistics statistics,
            string filePath,
            string? reportTitle = null)
        {
            if (statistics == null)
            {
                throw new ArgumentNullException(nameof(statistics));
            }

            ValidateFilePath(filePath);

            return Task.Run(() =>
            {
                EnsureInitialized();
                var document = BuildStatisticsDocument(statistics, reportTitle);
                WriteDocumentAtomically(document, filePath);
            });
        }

        public Task GenerateStatisticsReportAsync(
            CaseStatistics statistics,
            Stream outputStream,
            string? reportTitle = null)
        {
            if (statistics == null)
            {
                throw new ArgumentNullException(nameof(statistics));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            return Task.Run(() => GenerateStatisticsReport(statistics, outputStream, reportTitle));
        }

        public void GenerateStatisticsReport(
            CaseStatistics statistics,
            Stream outputStream,
            string? reportTitle = null)
        {
            if (statistics == null)
            {
                throw new ArgumentNullException(nameof(statistics));
            }

            if (outputStream == null)
            {
                throw new ArgumentNullException(nameof(outputStream));
            }

            EnsureInitialized();
            var document = BuildStatisticsDocument(statistics, reportTitle);
            document.GeneratePdf(outputStream);
        }

        // =========================================================================
        // Document Builders
        // =========================================================================

        private IDocument BuildSingleCaseDocument(Case caseData)
        {
            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var formattedSubscriber = FormatSubscriberNumber(caseData.SubscriberNumber);
            var hasSubscriber = !string.IsNullOrWhiteSpace(SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber));

            var correspondences = (caseData.Correspondences ?? Enumerable.Empty<Correspondence>())
                .Where(c => c != null && !c.IsDeleted)
                .OrderBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                .ThenBy(c => c.SentDate)
                .ToList();

            var attachments = (caseData.Attachments ?? Enumerable.Empty<Attachment>())
                .OrderByDescending(a => a.UploadDate)
                .ToList();

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    ConfigureBasePage(page, PageSizes.A4);

                    page.Header().PaddingBottom(10).Element(header =>
                    {
                        var headerCaseDisplay = !string.IsNullOrWhiteSpace(caseData.CaseNumber)
                            ? caseData.CaseNumber.Trim()
                            : (caseData.Id > 0 ? caseData.Id.ToString(CultureInfo.InvariantCulture) : null);
                        ComposeBannerHeader(
                            header,
                            title: !string.IsNullOrWhiteSpace(headerCaseDisplay)
                                ? $"تقرير تفصيلي لشكوى عميل — رقم الشكوى: {headerCaseDisplay}"
                                : "تقرير تفصيلي لشكوى عميل",
                            subtitle: $"اسم العميل: {FormatText(caseData.CustomerName)}",
                            generatedAt: generatedAt);
                    });

                    page.Content().Column(col =>
                    {
                        col.Spacing(10);

                        // Basic Info
                        col.Item().Element(e => ComposeSectionHeading(e, "البيانات الأساسية"));
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(1.4f);
                                columns.RelativeColumn(2.6f);
                                columns.RelativeColumn(1.4f);
                                columns.RelativeColumn(2.6f);
                            });

                            var caseNumDisplay = CaseNumberHelper.GetDisplayNumber(caseData, "—");
                            AddFullWidthKeyValueRow(table,
                                "رقم الشكوى", caseNumDisplay, !string.Equals(caseNumDisplay, "—", StringComparison.Ordinal));

                            AddKeyValueRow(table,
                                "اسم العميل", FormatText(caseData.CustomerName), false,
                                "رقم المشترك", formattedSubscriber, hasSubscriber);

                            AddFullWidthKeyValueRow(table,
                                "موضوع الشكوى", FormatText(caseData.Title, "—"), false);

                            AddKeyValueRow(table,
                                "رقم الهاتف", FormatText(caseData.Phone), !string.IsNullOrWhiteSpace(caseData.Phone),
                                "تصنيف الشكوى", FormatText(caseData.Category?.CategoryName), false);

                            AddKeyValueRow(table,
                                "حالة الشكوى", FormatText(caseData.Status), false,
                                "الأولوية", CasePriorities.Normalize(caseData.Priority), false);

                            AddKeyValueRow(table,
                                "تاريخ الاستلام", FormatDate(caseData.ReceivedDate), IsValidDate(caseData.ReceivedDate),
                                "تاريخ الإنشاء", FormatDate(caseData.CreatedDate, includeTime: true), IsValidDate(caseData.CreatedDate));

                            AddKeyValueRow(table,
                                "آخر قراءة عداد", FormatMeterReading(caseData.LastMeterReading), caseData.LastMeterReading.HasValue,
                                "تاريخ آخر قراءة", FormatDate(caseData.LastReadingDate), IsValidDate(caseData.LastReadingDate));

                            AddKeyValueRow(table,
                                "مبلغ المديونية", FormatCurrency(caseData.DebtAmount), false,
                                "تاريخ آخر تعديل", FormatDate(caseData.ModifiedDate, includeTime: true), IsValidDate(caseData.ModifiedDate));

                            AddKeyValueRow(table,
                                "أنشئ بواسطة", FormatText(caseData.CreatedBy?.Name), false,
                                "عُدّل بواسطة", FormatText(caseData.ModifiedBy?.Name), false);

                            AddFullWidthKeyValueRow(table,
                                "الموظف المسؤول", FormatText(caseData.ResponsibleEmployee?.Name), false);

                            AddKeyValueRow(table,
                                "تم الحل بواسطة", FormatText(caseData.SolvedBy?.Name), false,
                                "تاريخ الحل", FormatDate(caseData.SolvedDate, includeTime: true), IsValidDate(caseData.SolvedDate));

                            AddFullWidthKeyValueRow(table,
                                "عنوان السكن", FormatText(caseData.Address), false);

                            if (CaseV2ExportFormatter.HasAnySubscriberOrMeterV2Fields(caseData))
                            {
                                var meterNum = CaseV2ExportFormatter.FormatMeterNumber(caseData.MeterNumber);
                                var hasMeterNum = !string.Equals(meterNum, "—", StringComparison.Ordinal);

                                AddKeyValueRow(table,
                                    "نوع المشترك", CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType), false,
                                    "النشاط التجاري", CaseV2ExportFormatter.FormatBusinessActivity(caseData), false);

                                AddKeyValueRow(table,
                                    "رقم العداد", meterNum, hasMeterNum,
                                    "كود العداد", CaseV2ExportFormatter.FormatMeterCode(caseData), false);
                            }
                        });

                        // Problem Description (never wrapped in ShowEntire so multi-page text paginates cleanly)
                        col.Item().Element(e => ComposeSectionHeading(e, "وصف الشكوى"));
                        col.Item().Element(e => ComposeContentBox(e, FormatText(caseData.ProblemDescription, "لا يوجد وصف مسجل للشكوى.")));

                        // Actions Taken (never wrapped in ShowEntire so multi-page text paginates cleanly)
                        col.Item().Element(e => ComposeSectionHeading(e, "الإجراءات المتخذة"));
                        col.Item().Element(e => ComposeContentBox(e, FormatText(caseData.ActionsTaken, "لا توجد إجراءات مسجلة حتى الآن.")));

                        // Conditional v2.0 Technical Details & CaseActions Timeline (never wrapped in ShowEntire for clean multi-page flow)
                        ComposeV2TechnicalAndActionsSections(col, caseData, generatedAt.Date);

                        // Correspondences
                        col.Item().Element(e => ComposeSectionHeading(e, $"المراسلات ({correspondences.Count.ToString(CultureInfo.InvariantCulture)})"));
                        if (correspondences.Count == 0)
                        {
                            col.Item().Text("لا توجد مراسلات مسجلة لهذه الشكوى.").FontSize(9.5f).FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(1.2f); // الرقم السنوي
                                    columns.RelativeColumn(1.4f); // المرسل
                                    columns.RelativeColumn(1.4f); // التاريخ
                                    columns.RelativeColumn(3.3f); // المحتوى
                                    columns.RelativeColumn(1.3f); // أنشئ بواسطة
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "الرقم السنوي");
                                    AddTableHeaderCell(header, "المرسل");
                                    AddTableHeaderCell(header, "تاريخ الإرسال");
                                    AddTableHeaderCell(header, "محتوى المراسلة");
                                    AddTableHeaderCell(header, "كاتب المراسلة");
                                });

                                for (int i = 0; i < correspondences.Count; i++)
                                {
                                    var item = correspondences[i];
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;

                                    AddTableBodyCell(table, FormatText(item.YearlySequenceNumber, "—"), bg, isLtr: !string.IsNullOrWhiteSpace(item.YearlySequenceNumber));
                                    AddTableBodyCell(table, FormatText(item.Sender, "—"), bg);
                                    AddTableBodyCell(table, FormatDate(item.SentDate, includeTime: true), bg, isLtr: IsValidDate(item.SentDate));
                                    AddCorrespondenceContentCell(table, item, bg);
                                    AddTableBodyCell(table, FormatText(item.CreatedBy?.Name, "—"), bg);
                                }
                            });
                        }

                        // Attachments
                        col.Item().Element(e => ComposeSectionHeading(e, $"المرفقات ({attachments.Count.ToString(CultureInfo.InvariantCulture)})"));
                        if (attachments.Count == 0)
                        {
                            col.Item().Text("لا توجد مرفقات مسجلة لهذه الشكوى.").FontSize(9.5f).FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(2.2f); // اسم الملف
                                    columns.RelativeColumn(0.9f); // النوع
                                    columns.RelativeColumn(1.0f); // الحجم
                                    columns.RelativeColumn(2.4f); // الوصف
                                    columns.RelativeColumn(1.3f); // تاريخ الرفع
                                    columns.RelativeColumn(1.3f); // رفع بواسطة
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "اسم الملف");
                                    AddTableHeaderCell(header, "النوع");
                                    AddTableHeaderCell(header, "الحجم");
                                    AddTableHeaderCell(header, "الوصف");
                                    AddTableHeaderCell(header, "تاريخ الرفع");
                                    AddTableHeaderCell(header, "رفع بواسطة");
                                });

                                for (int i = 0; i < attachments.Count; i++)
                                {
                                    var item = attachments[i];
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;

                                    AddTableBodyCell(table, FormatText(item.FileName, "—"), bg);
                                    AddTableBodyCell(table, FormatText(item.FileType, "—"), bg, isLtr: !string.IsNullOrWhiteSpace(item.FileType));
                                    AddTableBodyCell(table, FormatText(item.FormattedFileSize, "—"), bg, isLtr: item.FileSize.HasValue);
                                    AddTableBodyCell(table, FormatText(item.Description, "—"), bg);
                                    AddTableBodyCell(table, FormatDate(item.UploadDate, includeTime: true), bg, isLtr: IsValidDate(item.UploadDate));
                                    AddTableBodyCell(table, FormatText(item.UploadedBy?.Name, "—"), bg);
                                }
                            });
                        }
                    });

                    page.Footer().Element(ComposeFooter);
                });
            });
        }

        private static void ComposeV2TechnicalAndActionsSections(
            ColumnDescriptor col,
            Case caseData,
            DateTime referenceToday)
        {
            var faults = CaseV2ExportFormatter.FormatMeterFaults(caseData, referenceToday);
            if (faults.Count > 0)
            {
                col.Item().Element(e => ComposeSectionHeading(e, $"أعطال العداد ({faults.Count.ToString(CultureInfo.InvariantCulture)})"));
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.6f);
                        columns.RelativeColumn(1.1f);
                        columns.RelativeColumn(1.1f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(1.2f);
                        columns.RelativeColumn(2.0f);
                    });

                    table.Header(header =>
                    {
                        AddTableHeaderCell(header, "نوع العطل");
                        AddTableHeaderCell(header, "بداية العطل");
                        AddTableHeaderCell(header, "عودة العداد");
                        AddTableHeaderCell(header, "فترة المحاسبة");
                        AddTableHeaderCell(header, "مدة العطل");
                        AddTableHeaderCell(header, "ملاحظات");
                    });

                    for (int i = 0; i < faults.Count; i++)
                    {
                        var f = faults[i];
                        var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                        AddTableBodyCell(table, f.FaultTypeName, bg, fontSize: 8.5f);
                        AddTableBodyCell(table, f.StartDate, bg, isLtr: !string.Equals(f.StartDate, "—", StringComparison.Ordinal), fontSize: 8.5f);
                        AddTableBodyCell(table, f.ReturnDateOrOngoing, bg, isLtr: !f.IsOngoing && !string.Equals(f.ReturnDateOrOngoing, "—", StringComparison.Ordinal), fontSize: 8.5f);
                        AddTableBodyCell(table, f.BillingPeriod, bg, fontSize: 8.5f);
                        AddTableBodyCell(table, f.DaysDisplay, bg, fontSize: 8.5f);
                        AddTableBodyCell(table, f.Notes, bg, fontSize: 8.5f);
                    }
                });
            }

            var readingErr = CaseV2ExportFormatter.FormatReadingError(caseData);
            if (readingErr != null)
            {
                col.Item().Element(e => ComposeSectionHeading(e, "بيانات خطأ القراءة"));
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                    });

                    AddKeyValueRow(table, "القراءة الخاطئة", readingErr.WrongReading, true, "القراءة الصحيحة", readingErr.CorrectReading, true);
                    AddKeyValueRow(table, "الفرق الحسابي", readingErr.Difference, true, "اتجاه الفرق", readingErr.Direction, false);
                    AddKeyValueRow(table, "تاريخ بداية الخطأ", readingErr.StartDate, !string.Equals(readingErr.StartDate, "—", StringComparison.Ordinal), "تاريخ القراءة الصحيحة", readingErr.CorrectDate, !string.Equals(readingErr.CorrectDate, "—", StringComparison.Ordinal));
                    AddKeyValueRow(table, "مدة الخطأ", readingErr.Duration, false, "المتسبب في الخطأ", readingErr.CausedBy, false);
                    AddFullWidthKeyValueRow(table, "معالجة فرق الاستهلاك", readingErr.HandlingNotes, false);
                });
            }

            var tampering = CaseV2ExportFormatter.FormatTampering(caseData);
            if (tampering != null)
            {
                col.Item().Element(e => ComposeSectionHeading(e, "بيانات العبث بالعداد"));
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                    });

                    AddKeyValueRow(table, "نوع العبث", tampering.TamperingTypeName, false, "تاريخ ضبط العبث", tampering.DetectedDate, !string.Equals(tampering.DetectedDate, "—", StringComparison.Ordinal));
                    AddFullWidthKeyValueRow(table, "تفاصيل واقعة العبث", tampering.Details, false);
                });
            }

            var transfer = CaseV2ExportFormatter.FormatTransfer(caseData);
            if (transfer != null)
            {
                col.Item().Element(e => ComposeSectionHeading(e, "بيانات نقل رقم المشترك"));
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(2.5f);
                    });

                    AddKeyValueRow(table, "رقم المشترك المنقول", transfer.TransferredSubscriberNumber, !string.Equals(transfer.TransferredSubscriberNumber, "—", StringComparison.Ordinal), "تاريخ النقل", transfer.TransferDate, !string.Equals(transfer.TransferDate, "—", StringComparison.Ordinal));
                    AddKeyValueRow(table, "العميل السابق", transfer.PreviousCustomerName, false, "تاريخ تعاقد السابق", transfer.PreviousContractDate, !string.Equals(transfer.PreviousContractDate, "—", StringComparison.Ordinal));
                    AddKeyValueRow(table, "العميل الجديد", transfer.NewCustomerName, false, "تاريخ تعاقد الجديد", transfer.NewContractDate, !string.Equals(transfer.NewContractDate, "—", StringComparison.Ordinal));
                    AddKeyValueRow(table, "بدء الاستهلاك الفعلي", transfer.ActualConsumptionStartDate, !string.Equals(transfer.ActualConsumptionStartDate, "—", StringComparison.Ordinal), "ملاحظات النقل", transfer.Notes, false);
                });
            }

            var actions = CaseV2ExportFormatter.FormatActiveCaseActions(caseData);
            if (actions.Count > 0)
            {
                col.Item().Element(e => ComposeSectionHeading(e, $"السجل الزمني للإجراءات ({actions.Count.ToString(CultureInfo.InvariantCulture)})"));
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns =>
                    {
                        columns.RelativeColumn(1.2f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(1.5f);
                        columns.RelativeColumn(3.8f);
                    });

                    table.Header(header =>
                    {
                        AddTableHeaderCell(header, "التاريخ");
                        AddTableHeaderCell(header, "نوع الإجراء");
                        AddTableHeaderCell(header, "الموظف");
                        AddTableHeaderCell(header, "الملاحظات والتفاصيل");
                    });

                    for (int i = 0; i < actions.Count; i++)
                    {
                        var act = actions[i];
                        var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                        AddTableBodyCell(table, act.ActionDate, bg, isLtr: !string.Equals(act.ActionDate, "—", StringComparison.Ordinal), fontSize: 8.5f);
                        AddTableBodyCell(table, act.ActionType, bg, fontSize: 8.5f);
                        AddTableBodyCell(table, act.PerformedByName, bg, fontSize: 8.5f);
                        AddTableBodyCell(table, act.Notes, bg, fontSize: 8.5f);
                    }
                });
            }
        }

        private IDocument BuildFilteredCasesSummaryDocument(
            IReadOnlyList<Case> cases,
            string? reportTitle,
            string? filterSummary)
        {
            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var title = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير ملخص الشكاوى المفلترة" : reportTitle.Trim();

            int totalCount = cases.Count;
            int newCount = cases.Count(c => string.Equals(c.Status, CaseStatuses.New, StringComparison.Ordinal));
            int inProgressCount = cases.Count(c => string.Equals(c.Status, CaseStatuses.InProgress, StringComparison.Ordinal));
            int solvedCount = cases.Count(c => string.Equals(c.Status, CaseStatuses.Solved, StringComparison.Ordinal));
            int closedCount = cases.Count(c => string.Equals(c.Status, CaseStatuses.Closed, StringComparison.Ordinal));
            int otherCount = totalCount - (newCount + inProgressCount + solvedCount + closedCount);
            decimal totalDebt = cases.Where(c => c.DebtAmount.HasValue).Sum(c => c.DebtAmount!.Value);

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    ConfigureBasePage(page, PageSizes.A4.Landscape());

                    page.Header().PaddingBottom(10).Element(header =>
                    {
                        ComposeBannerHeader(
                            header,
                            title: title,
                            subtitle: string.IsNullOrWhiteSpace(filterSummary) ? null : $"نطاق التصفية: {filterSummary.Trim()}",
                            generatedAt: generatedAt);
                    });

                    page.Content().Column(col =>
                    {
                        col.Spacing(10);

                        // Totals strip
                        col.Item().Row(row =>
                        {
                            row.Spacing(8);
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, "إجمالي الشكاوى", totalCount.ToString(CultureInfo.InvariantCulture), HeaderBgHex));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.New, newCount.ToString(CultureInfo.InvariantCulture), "#2980B9"));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.InProgress, inProgressCount.ToString(CultureInfo.InvariantCulture), "#D68910"));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.Solved, solvedCount.ToString(CultureInfo.InvariantCulture), "#229954"));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.Closed, closedCount.ToString(CultureInfo.InvariantCulture), "#5D6D7E"));
                            if (otherCount > 0)
                            {
                                row.RelativeItem().Element(e => ComposeSummaryCard(e, "حالات أخرى", otherCount.ToString(CultureInfo.InvariantCulture), "#7D3C98"));
                            }
                            row.RelativeItem(1.4f).Element(e => ComposeSummaryCard(e, "إجمالي المديونيات", $"{totalDebt.ToString("N2", CultureInfo.InvariantCulture)} ج.م", "#A93226"));
                        });

                        col.Item().Element(e => ComposeSectionHeading(e, "تفاصيل الشكاوى المعروضة"));

                        if (cases.Count == 0)
                        {
                            col.Item().PaddingVertical(20).AlignCenter()
                                .Text("لا توجد شكاوى مطابقة للتصفية الحالية.")
                                .FontSize(11)
                                .FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(0.35f); // #
                                    columns.RelativeColumn(1.25f); // رقم الشكوى (fits 12-char YYYY-MM-NNNN cleanly)
                                    columns.RelativeColumn(1.35f); // اسم العميل
                                    columns.RelativeColumn(1.50f); // موضوع الشكوى
                                    columns.RelativeColumn(1.75f); // رقم المشترك
                                    columns.RelativeColumn(1.05f); // التصنيف
                                    columns.RelativeColumn(0.80f); // الحالة
                                    columns.RelativeColumn(0.70f); // الأولوية
                                    columns.RelativeColumn(0.95f); // تاريخ الاستلام
                                    columns.RelativeColumn(0.90f); // المديونية
                                    columns.RelativeColumn(0.95f); // تاريخ الإنشاء
                                    columns.RelativeColumn(1.00f); // أنشئ بواسطة
                                    columns.RelativeColumn(1.05f); // الموظف المسؤول
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "#");
                                    AddTableHeaderCell(header, "رقم الشكوى");
                                    AddTableHeaderCell(header, "اسم العميل");
                                    AddTableHeaderCell(header, "موضوع الشكوى");
                                    AddTableHeaderCell(header, "رقم المشترك");
                                    AddTableHeaderCell(header, "التصنيف");
                                    AddTableHeaderCell(header, "الحالة");
                                    AddTableHeaderCell(header, "الأولوية");
                                    AddTableHeaderCell(header, "تاريخ الاستلام");
                                    AddTableHeaderCell(header, "المديونية");
                                    AddTableHeaderCell(header, "تاريخ الإنشاء");
                                    AddTableHeaderCell(header, "أنشئ بواسطة");
                                    AddTableHeaderCell(header, "الموظف المسؤول");
                                });

                                for (int i = 0; i < cases.Count; i++)
                                {
                                    var item = cases[i];
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                    var rawFormattedSub = SubscriberNumberFormatter.FormatForDisplay(item.SubscriberNumber);
                                    var subDisplay = string.IsNullOrWhiteSpace(rawFormattedSub) ? "—" : rawFormattedSub;
                                    var caseNumDisplay = CaseNumberHelper.GetDisplayNumber(item, "—");

                                    AddTableBodyCell(table, (i + 1).ToString(CultureInfo.InvariantCulture), bg, isLtr: true, fontSize: 8.5f);
                                    AddTableBodyCell(table, caseNumDisplay, bg, isLtr: !string.Equals(caseNumDisplay, "—", StringComparison.Ordinal), fontSize: 8.0f);
                                    AddTableBodyCell(table, FormatText(item.CustomerName, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.Title, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, subDisplay, bg, isLtr: !string.IsNullOrWhiteSpace(rawFormattedSub), fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.Category?.CategoryName, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.Status, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, CasePriorities.Normalize(item.Priority), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatDate(item.ReceivedDate, includeTime: false, fallback: "—"), bg, isLtr: IsValidDate(item.ReceivedDate), fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatCurrency(item.DebtAmount, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatDate(item.CreatedDate, includeTime: false, fallback: "—"), bg, isLtr: IsValidDate(item.CreatedDate), fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.CreatedBy?.Name, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.ResponsibleEmployee?.Name, "—"), bg, fontSize: 8.5f);
                                }
                            });
                        }
                    });

                    page.Footer().Element(ComposeFooter);
                });
            });
        }

        private IDocument BuildCorrespondenceDocument(
            IReadOnlyList<Correspondence> correspondences,
            string? reportTitle,
            Case? singleCaseContext)
        {
            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var title = string.IsNullOrWhiteSpace(reportTitle)
                ? (singleCaseContext != null
                    ? $"تقرير مراسلات الشكوى رقم {CaseNumberHelper.GetDisplayNumber(singleCaseContext)}"
                    : "تقرير المراسلات")
                : reportTitle.Trim();

            string? subtitle = null;
            if (singleCaseContext != null)
            {
                var sub = FormatSubscriberNumber(singleCaseContext.SubscriberNumber);
                subtitle = $"العميل: {FormatText(singleCaseContext.CustomerName)} | رقم المشترك: {sub}";
            }

            var ordered = correspondences
                .Where(c => c != null && !c.IsDeleted)
                .OrderByDescending(c => c.SentDate)
                .ThenByDescending(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                .ToList();

            int distinctCasesCount = ordered
                .Select(c => c.CaseId)
                .Where(id => id > 0)
                .Distinct()
                .Count();
            if (distinctCasesCount == 0 && singleCaseContext != null && singleCaseContext.Id > 0)
            {
                distinctCasesCount = 1;
            }

            var validDates = ordered
                .Select(c => (DateTime?)c.SentDate)
                .Where(IsValidDate)
                .Select(d => d!.Value)
                .ToList();

            string dateRangeText = validDates.Count > 0
                ? $"{FormatDate(validDates.Min())} — {FormatDate(validDates.Max())}"
                : "غير محدد";

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    ConfigureBasePage(page, PageSizes.A4.Landscape());

                    page.Header().PaddingBottom(10).Element(header =>
                    {
                        ComposeBannerHeader(
                            header,
                            title: title,
                            subtitle: subtitle,
                            generatedAt: generatedAt);
                    });

                    page.Content().Column(col =>
                    {
                        col.Spacing(10);

                        // Totals strip
                        col.Item().Row(row =>
                        {
                            row.Spacing(8);
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, "إجمالي المراسلات", ordered.Count.ToString(CultureInfo.InvariantCulture), HeaderBgHex));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, "عدد الشكاوى المرتبطة", distinctCasesCount.ToString(CultureInfo.InvariantCulture), AccentHex));
                            row.RelativeItem(1.6f).Element(e => ComposeSummaryCard(e, "نطاق التواريخ", dateRangeText, "#229954", valueIsLtr: validDates.Count > 0));
                        });

                        col.Item().Element(e => ComposeSectionHeading(e, "سجل المراسلات"));

                        if (ordered.Count == 0)
                        {
                            col.Item().PaddingVertical(20).AlignCenter()
                                .Text("لا توجد مراسلات مسجلة لعرضها في هذا التقرير.")
                                .FontSize(11)
                                .FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(0.5f);  // #
                                    columns.RelativeColumn(1.2f);  // الرقم السنوي
                                    columns.RelativeColumn(1.25f); // رقم الشكوى
                                    columns.RelativeColumn(1.5f);  // اسم العميل
                                    columns.RelativeColumn(1.9f);  // رقم المشترك
                                    columns.RelativeColumn(1.25f); // المرسل
                                    columns.RelativeColumn(1.35f); // تاريخ الإرسال
                                    columns.RelativeColumn(3.05f); // محتوى المراسلة
                                    columns.RelativeColumn(1.15f); // أنشئ بواسطة
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "#");
                                    AddTableHeaderCell(header, "الرقم السنوي");
                                    AddTableHeaderCell(header, "رقم الشكوى");
                                    AddTableHeaderCell(header, "اسم العميل");
                                    AddTableHeaderCell(header, "رقم المشترك");
                                    AddTableHeaderCell(header, "المرسل");
                                    AddTableHeaderCell(header, "تاريخ الإرسال");
                                    AddTableHeaderCell(header, "محتوى المراسلة");
                                    AddTableHeaderCell(header, "كاتب المراسلة");
                                });

                                for (int i = 0; i < ordered.Count; i++)
                                {
                                    var item = ordered[i];
                                    var caseRef = item.Case ?? singleCaseContext;
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                    var rawFormattedSub = SubscriberNumberFormatter.FormatForDisplay(caseRef?.SubscriberNumber);
                                    var subDisplay = string.IsNullOrWhiteSpace(rawFormattedSub) ? "—" : rawFormattedSub;

                                    int displayCaseId = item.CaseId > 0 ? item.CaseId : (caseRef?.Id ?? 0);
                                    string displayCaseNumber = !string.IsNullOrWhiteSpace(caseRef?.CaseNumber)
                                        ? caseRef!.CaseNumber!.Trim()
                                        : (displayCaseId > 0 ? displayCaseId.ToString(CultureInfo.InvariantCulture) : "—");

                                    AddTableBodyCell(table, (i + 1).ToString(CultureInfo.InvariantCulture), bg, isLtr: true, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.YearlySequenceNumber, "—"), bg, isLtr: !string.IsNullOrWhiteSpace(item.YearlySequenceNumber), fontSize: 8.5f);
                                    AddTableBodyCell(table, displayCaseNumber, bg, isLtr: !string.Equals(displayCaseNumber, "—", StringComparison.Ordinal), fontSize: 8.0f);
                                    AddTableBodyCell(table, FormatText(caseRef?.CustomerName, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, subDisplay, bg, isLtr: !string.IsNullOrWhiteSpace(rawFormattedSub), fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.Sender, "—"), bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatDate(item.SentDate, includeTime: true, fallback: "—"), bg, isLtr: IsValidDate(item.SentDate), fontSize: 8.5f);
                                    AddCorrespondenceContentCell(table, item, bg, fontSize: 8.5f);
                                    AddTableBodyCell(table, FormatText(item.CreatedBy?.Name, "—"), bg, fontSize: 8.5f);
                                }
                            });
                        }
                    });

                    page.Footer().Element(ComposeFooter);
                });
            });
        }

        private IDocument BuildStatisticsDocument(CaseStatistics statistics, string? reportTitle)
        {
            var generatedAt = _timeProvider.GetLocalNow().DateTime;
            var title = string.IsNullOrWhiteSpace(reportTitle)
                ? "تقرير إحصائيات لوحة التحكم"
                : reportTitle.Trim();

            var categoryEntries = (statistics.CasesByCategory ?? new Dictionary<string, int>())
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToList();

            var yearEntries = (statistics.CasesByYear ?? new Dictionary<int, int>())
                .OrderByDescending(kv => kv.Key)
                .ToList();

            string avgResolutionText = statistics.AverageResolutionTime > 0
                ? $"{statistics.AverageResolutionTime.ToString("F1", CultureInfo.InvariantCulture)} يوم"
                : "لا يوجد";
            string commonCategoryText = FormatText(statistics.MostCommonCategory, "لا يوجد");
            string activeEmployeeText = FormatText(statistics.MostActiveEmployee, "لا يوجد");
            string lastCaseDateText = IsValidDate(statistics.LastCaseDate)
                ? FormatDate(statistics.LastCaseDate)
                : "لا يوجد";

            return Document.Create(container =>
            {
                container.Page(page =>
                {
                    ConfigureBasePage(page, PageSizes.A4);

                    page.Header().PaddingBottom(10).Element(header =>
                    {
                        ComposeBannerHeader(
                            header,
                            title: title,
                            subtitle: "ملخص شامل لإحصائيات شكاوى العملاء والمؤشرات",
                            generatedAt: generatedAt);
                    });

                    page.Content().Column(col =>
                    {
                        col.Spacing(10);

                        // Top Summary Cards Row
                        col.Item().Row(row =>
                        {
                            row.Spacing(6);
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, "إجمالي الشكاوى", statistics.TotalCases.ToString(CultureInfo.InvariantCulture), HeaderBgHex, valueIsLtr: true));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.New, statistics.NewCases.ToString(CultureInfo.InvariantCulture), "#2980B9", valueIsLtr: true));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.InProgress, statistics.InProgressCases.ToString(CultureInfo.InvariantCulture), "#D68910", valueIsLtr: true));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.Solved, statistics.SolvedCases.ToString(CultureInfo.InvariantCulture), "#229954", valueIsLtr: true));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, CaseStatuses.Closed, statistics.ClosedCases.ToString(CultureInfo.InvariantCulture), "#5D6D7E", valueIsLtr: true));
                            row.RelativeItem().Element(e => ComposeSummaryCard(e, "نشطة", statistics.ActiveCases.ToString(CultureInfo.InvariantCulture), "#C0392B", valueIsLtr: true));
                        });

                        // Totals by Status Table
                        col.Item().Element(e => ComposeSectionHeading(e, "إجمالي الشكاوى حسب الحالة والفترة"));
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(3.2f);
                                columns.RelativeColumn(1.4f);
                                columns.RelativeColumn(1.4f);
                            });

                            table.Header(header =>
                            {
                                AddTableHeaderCell(header, "البند");
                                AddTableHeaderCell(header, "العدد");
                                AddTableHeaderCell(header, "النسبة");
                            });

                            var statusItems = new (string Label, int Count)[]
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

                            for (int i = 0; i < statusItems.Length; i++)
                            {
                                var (label, count) = statusItems[i];
                                var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                AddTableBodyCell(table, label, bg);
                                AddTableBodyCell(table, count.ToString(CultureInfo.InvariantCulture), bg, isLtr: true);
                                AddTableBodyCell(table, FormatPercentage(count, statistics.TotalCases), bg, isLtr: true);
                            }
                        });

                        // KPIs & Attachments / Correspondences
                        col.Item().Element(e => ComposeSectionHeading(e, "المؤشرات العامة والمرفقات والمراسلات"));
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(1.7f);
                                columns.RelativeColumn(2.3f);
                                columns.RelativeColumn(1.7f);
                                columns.RelativeColumn(2.3f);
                            });

                            AddKeyValueRow(table,
                                "متوسط وقت الحل", avgResolutionText, false,
                                "التصنيف الأكثر شيوعاً", commonCategoryText, false);

                            AddKeyValueRow(table,
                                "الموظف الأكثر نشاطاً", activeEmployeeText, false,
                                "تاريخ آخر شكوى", lastCaseDateText, IsValidDate(statistics.LastCaseDate));

                            AddKeyValueRow(table,
                                "إجمالي المرفقات", statistics.TotalAttachments.ToString(CultureInfo.InvariantCulture), true,
                                "إجمالي المراسلات", statistics.TotalCorrespondences.ToString(CultureInfo.InvariantCulture), true);

                            AddKeyValueRow(table,
                                "مراسلات بانتظار الرد", statistics.PendingReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), true,
                                "متأخرة عن الموعد المتوقع", statistics.OverdueExpectedReplyCorrespondencesCount.ToString(CultureInfo.InvariantCulture), true);
                        });

                        // Active Case Aging Breakdown (UI-P1-7)
                        col.Item().Element(e => ComposeSectionHeading(e, "توزيع عمر الشكاوى النشطة"));
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.RelativeColumn(3.2f);
                                columns.RelativeColumn(1.4f);
                                columns.RelativeColumn(1.4f);
                            });

                            table.Header(header =>
                            {
                                AddTableHeaderCell(header, "الشريحة العمرية");
                                AddTableHeaderCell(header, "عدد الشكاوى النشطة");
                                AddTableHeaderCell(header, "النسبة من النشطة");
                            });

                            var agingItems = new List<(string Label, int Count)>
                            {
                                (CaseAgingHelper.UnderOneYear, statistics.ActiveCasesUnderOneYear),
                                (CaseAgingHelper.OneToThreeYears, statistics.ActiveCasesOneToThreeYears),
                                (CaseAgingHelper.ThreeToFiveYears, statistics.ActiveCasesThreeToFiveYears),
                                (CaseAgingHelper.OverFiveYears, statistics.ActiveCasesOverFiveYears)
                            };

                            if (statistics.ActiveCasesUnknownAge > 0)
                            {
                                agingItems.Add(("غير محدد التاريخ", statistics.ActiveCasesUnknownAge));
                            }

                            for (int i = 0; i < agingItems.Count; i++)
                            {
                                var (label, count) = agingItems[i];
                                var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                AddTableBodyCell(table, label, bg);
                                AddTableBodyCell(table, count.ToString(CultureInfo.InvariantCulture), bg, isLtr: true);
                                AddTableBodyCell(table, FormatPercentage(count, statistics.ActiveCases), bg, isLtr: true);
                            }
                        });

                        // Breakdown by Category
                        col.Item().Element(e => ComposeSectionHeading(e, "التوزيع حسب التصنيف"));
                        if (categoryEntries.Count == 0)
                        {
                            col.Item().Text("لا يوجد").FontSize(9.5f).FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(3.2f);
                                    columns.RelativeColumn(1.4f);
                                    columns.RelativeColumn(1.4f);
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "التصنيف");
                                    AddTableHeaderCell(header, "عدد المشاكل");
                                    AddTableHeaderCell(header, "النسبة");
                                });

                                for (int i = 0; i < categoryEntries.Count; i++)
                                {
                                    var item = categoryEntries[i];
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                    AddTableBodyCell(table, FormatText(item.Key, "غير مصنف"), bg);
                                    AddTableBodyCell(table, item.Value.ToString(CultureInfo.InvariantCulture), bg, isLtr: true);
                                    AddTableBodyCell(table, FormatPercentage(item.Value, statistics.TotalCases), bg, isLtr: true);
                                }
                            });
                        }

                        // Breakdown by Year
                        col.Item().Element(e => ComposeSectionHeading(e, "التوزيع حسب السنة"));
                        if (yearEntries.Count == 0)
                        {
                            col.Item().Text("لا يوجد").FontSize(9.5f).FontColor(MutedTextHex);
                        }
                        else
                        {
                            col.Item().Table(table =>
                            {
                                table.ColumnsDefinition(columns =>
                                {
                                    columns.RelativeColumn(3.2f);
                                    columns.RelativeColumn(1.4f);
                                    columns.RelativeColumn(1.4f);
                                });

                                table.Header(header =>
                                {
                                    AddTableHeaderCell(header, "السنة");
                                    AddTableHeaderCell(header, "عدد المشاكل");
                                    AddTableHeaderCell(header, "النسبة");
                                });

                                for (int i = 0; i < yearEntries.Count; i++)
                                {
                                    var item = yearEntries[i];
                                    var bg = i % 2 == 1 ? AlternatingRowHex : WhiteHex;
                                    AddTableBodyCell(table, item.Key.ToString(CultureInfo.InvariantCulture), bg, isLtr: true);
                                    AddTableBodyCell(table, item.Value.ToString(CultureInfo.InvariantCulture), bg, isLtr: true);
                                    AddTableBodyCell(table, FormatPercentage(item.Value, statistics.TotalCases), bg, isLtr: true);
                                }
                            });
                        }
                    });

                    page.Footer().Element(ComposeFooter);
                });
            });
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

        // =========================================================================
        // Shared Layout & Formatting Helpers
        // =========================================================================

        private static void ConfigureBasePage(PageDescriptor page, PageSize pageSize)
        {
            page.Size(pageSize);
            page.Margin(28);
            page.PageColor(Colors.White);
            page.ContentFromRightToLeft();
            page.DefaultTextStyle(x => x
                .FontFamily(BundledFontFamilyName)
                .FontSize(9.5f)
                .FontColor(BodyTextHex));
        }

        private static void ComposeBannerHeader(IContainer container, string title, string? subtitle, DateTime generatedAt)
        {
            container
                .Background(HeaderBgHex)
                .PaddingVertical(10)
                .PaddingHorizontal(14)
                .Column(col =>
                {
                    col.Spacing(3);
                    col.Item().Text(title)
                        .FontSize(14)
                        .Bold()
                        .FontColor(Colors.White);

                    if (!string.IsNullOrWhiteSpace(subtitle))
                    {
                        col.Item().Text(subtitle)
                            .FontSize(9.5f)
                            .FontColor("#E5E8E8");
                    }

                    col.Item().Text(text =>
                    {
                        text.Span("نظام إدارة مشاكل العملاء  |  تاريخ إنشاء التقرير: ")
                            .FontSize(8.5f)
                            .FontColor("#D5DBDB");
                        text.Span(FormatDate(generatedAt, includeTime: true))
                            .DirectionFromLeftToRight()
                            .FontSize(8.5f)
                            .FontColor("#D5DBDB");
                    });
                });
        }

        private static void ComposeSectionHeading(IContainer container, string heading)
        {
            container
                .PaddingTop(4)
                .BorderBottom(1.5f)
                .BorderColor(AccentHex)
                .PaddingBottom(3)
                .Text(heading)
                .FontSize(11.5f)
                .Bold()
                .FontColor(HeaderBgHex);
        }

        private static void ComposeContentBox(IContainer container, string content)
        {
            container
                .Background(ContentBoxHex)
                .Border(0.75f)
                .BorderColor(BorderHex)
                .Padding(9)
                .Text(content)
                .FontSize(9.5f)
                .LineHeight(1.45f);
        }

        private static void ComposeSummaryCard(
            IContainer container,
            string label,
            string value,
            string accentColorHex,
            bool valueIsLtr = false)
        {
            container
                .Border(0.75f)
                .BorderColor(BorderHex)
                .Background(SummaryCardBgHex)
                .BorderRight(3)
                .BorderColor(accentColorHex)
                .PaddingVertical(6)
                .PaddingHorizontal(8)
                .Column(col =>
                {
                    col.Spacing(2);
                    col.Item().Text(label)
                        .FontSize(8.5f)
                        .FontColor(MutedTextHex);

                    col.Item().Text(text =>
                    {
                        var span = text.Span(value)
                            .FontSize(11)
                            .Bold()
                            .FontColor(accentColorHex);
                        if (valueIsLtr)
                        {
                            span.DirectionFromLeftToRight();
                        }
                    });
                });
        }

        private static void ComposeFooter(IContainer container)
        {
            container
                .PaddingTop(6)
                .BorderTop(0.75f)
                .BorderColor(BorderHex)
                .PaddingTop(4)
                .Row(row =>
                {
                    row.RelativeItem().Text("نظام إدارة مشاكل العملاء")
                        .FontSize(8.5f)
                        .FontColor(MutedTextHex);

                    row.AutoItem().Text(text =>
                    {
                        text.Span("صفحة ").FontSize(8.5f).FontColor(MutedTextHex);
                        text.CurrentPageNumber().FontSize(8.5f).Bold().FontColor(HeaderBgHex);
                        text.Span(" من ").FontSize(8.5f).FontColor(MutedTextHex);
                        text.TotalPages().FontSize(8.5f).Bold().FontColor(HeaderBgHex);
                    });
                });
        }

        private static void AddKeyValueRow(
            TableDescriptor table,
            string label1, string value1, bool isLtr1,
            string label2, string value2, bool isLtr2)
        {
            table.Cell()
                .Background(LabelCellHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(5)
                .PaddingHorizontal(6)
                .Text(label1)
                .FontSize(9)
                .Bold()
                .FontColor(HeaderBgHex);

            AddTableBodyCell(table, value1, WhiteHex, isLtr: isLtr1, fontSize: 9);

            table.Cell()
                .Background(LabelCellHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(5)
                .PaddingHorizontal(6)
                .Text(label2)
                .FontSize(9)
                .Bold()
                .FontColor(HeaderBgHex);

            AddTableBodyCell(table, value2, WhiteHex, isLtr: isLtr2, fontSize: 9);
        }

        private static void AddFullWidthKeyValueRow(
            TableDescriptor table,
            string label,
            string value,
            bool isLtr)
        {
            table.Cell()
                .Background(LabelCellHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(5)
                .PaddingHorizontal(6)
                .Text(label)
                .FontSize(9)
                .Bold()
                .FontColor(HeaderBgHex);

            table.Cell()
                .ColumnSpan(3)
                .Background(WhiteHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(4.5f)
                .PaddingHorizontal(5)
                .Text(text =>
                {
                    var span = text.Span(value).FontSize(9);
                    if (isLtr)
                    {
                        span.DirectionFromLeftToRight();
                    }
                });
        }

        private static void AddTableHeaderCell(TableCellDescriptor header, string title)
        {
            header.Cell()
                .Background(TableHeaderBgHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(6)
                .PaddingHorizontal(5)
                .Text(title)
                .FontSize(8.5f)
                .Bold()
                .FontColor(Colors.White);
        }

        private static void AddTableBodyCell(
            TableDescriptor table,
            string value,
            string backgroundHex,
            bool isLtr = false,
            float fontSize = 9f)
        {
            table.Cell()
                .Background(backgroundHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(4.5f)
                .PaddingHorizontal(5)
                .Text(text =>
                {
                    var span = text.Span(value).FontSize(fontSize);
                    if (isLtr)
                    {
                        span.DirectionFromLeftToRight();
                    }
                });
        }

        internal static IReadOnlyList<(string Label, string Value, bool IsLtr)> GetPopulatedCorrespondenceDetailLines(Correspondence item)
        {
            var lines = new List<(string Label, string Value, bool IsLtr)>(6);

            if (!string.IsNullOrWhiteSpace(item.ManualReferenceNumber))
                lines.Add(("الرقم المرجعي: ", item.ManualReferenceNumber.Trim(), true));

            if (!string.IsNullOrWhiteSpace(item.Subject))
                lines.Add(("الموضوع: ", item.Subject.Trim(), false));

            if (!string.IsNullOrWhiteSpace(item.Receiver))
                lines.Add(("المستلم: ", item.Receiver.Trim(), false));

            if (IsValidDate(item.DateReceived))
                lines.Add(("تاريخ الاستلام: ", FormatDate(item.DateReceived, includeTime: false), true));

            if (!string.IsNullOrWhiteSpace(item.ResponseContent))
                lines.Add(("محتوى الرد: ", item.ResponseContent.Trim(), false));

            if (IsValidDate(item.ResponseDate))
                lines.Add(("تاريخ الرد: ", FormatDate(item.ResponseDate, includeTime: false), true));

            return lines;
        }

        private static void AddCorrespondenceContentCell(
            TableDescriptor table,
            Correspondence item,
            string backgroundHex,
            float fontSize = 9f)
        {
            var detailLines = GetPopulatedCorrespondenceDetailLines(item);
            if (detailLines.Count == 0)
            {
                AddTableBodyCell(table, FormatText(item.MessageContent, "—"), backgroundHex, fontSize: fontSize);
                return;
            }

            float detailFontSize = Math.Max(7.5f, fontSize - 0.8f);
            table.Cell()
                .Background(backgroundHex)
                .Border(0.5f)
                .BorderColor(BorderHex)
                .PaddingVertical(4.5f)
                .PaddingHorizontal(5)
                .Column(col =>
                {
                    col.Spacing(2);
                    col.Item().Text(FormatText(item.MessageContent, "—")).FontSize(fontSize);

                    foreach (var (label, value, isLtr) in detailLines)
                    {
                        col.Item().Text(text =>
                        {
                            text.Span(label).FontSize(detailFontSize).Bold().FontColor(HeaderBgHex);
                            var valueSpan = text.Span(value).FontSize(detailFontSize).FontColor(BodyTextHex);
                            if (isLtr)
                            {
                                valueSpan.DirectionFromLeftToRight();
                            }
                        });
                    }
                });
        }

        internal static string FormatSubscriberNumber(string? subscriberNumber)
        {
            var formatted = SubscriberNumberFormatter.FormatForDisplay(subscriberNumber);
            return string.IsNullOrWhiteSpace(formatted) ? "غير محدد" : formatted;
        }

        internal static string FormatDate(DateTime? date, bool includeTime = false, string fallback = "غير محدد")
        {
            if (!IsValidDate(date))
            {
                return fallback;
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

        private static string FormatCurrency(decimal? amount, string fallback = "غير محدد")
        {
            return amount.HasValue
                ? $"{amount.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م"
                : fallback;
        }

        private static void ValidateFilePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                throw new ArgumentException("مسار حفظ ملف PDF غير صحيح.", nameof(filePath));
            }
        }

        private static void EnsureParentDirectoryExists(string filePath)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }
    }
}
