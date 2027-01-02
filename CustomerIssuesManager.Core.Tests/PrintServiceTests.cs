using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Printing;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class PrintServiceTests : IDisposable
{
    private readonly string _tempDir;

    public PrintServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"cust_c_print_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempDir))
        {
            try
            {
                Directory.Delete(_tempDir, recursive: true);
            }
            catch
            {
                // Ignore transient file cleanup issues in temp dir
            }
        }
    }

    [Fact]
    public void BuildCaseReportDocument_UsesRtlArabicFontStarTablesAndFormatsSubscriberNumber()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var sampleCase = CreateSampleCase(subscriberNumber: "01091515010100");

            var doc = printService.BuildCaseReportDocument(sampleCase);

            Assert.Equal(FlowDirection.RightToLeft, doc.FlowDirection);
            Assert.Equal(PrintService.DefaultPageWidth, doc.PageWidth);
            Assert.Contains("Segoe UI", doc.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Consolas", doc.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.False(doc.IsHyphenationEnabled);
            Assert.Equal(double.PositiveInfinity, doc.ColumnWidth);
            Assert.Equal(new Thickness(PrintService.DefaultPageMargin), doc.PagePadding);

            var allText = ExtractPlainText(doc);
            Assert.Contains("تقرير تفصيلي لشكوى عميل", allText);
            Assert.Contains("أحمد محمود علي", allText);
            Assert.Contains("01/09/15/15/01/01/00", allText);
            Assert.Contains("2026/001", allText);
            Assert.Contains("فاتورة.pdf", allText);
            Assert.Contains("تم تسجيل المشكلة", allText);

            // All section headings must prevent orphaned titles across page breaks
            var sectionHeadings = doc.Blocks
                .OfType<Paragraph>()
                .Where(p => p.FontWeight == FontWeights.Bold)
                .ToList();
            Assert.NotEmpty(sectionHeadings);
            Assert.All(sectionHeadings, heading => Assert.True(heading.KeepWithNext));

            // All tables must use proportional Star widths so columns never clip/overflow A4 margins
            var tables = doc.Blocks.OfType<Table>().ToList();
            Assert.Equal(4, tables.Count); // Basic info, Correspondences, Attachments, AuditLogs
            foreach (var table in tables)
            {
                Assert.NotEmpty(table.Columns);
                Assert.All(table.Columns, col => Assert.Equal(GridUnitType.Star, col.Width.GridUnitType));
            }

            // Subscriber number must be isolated in an LTR Span inside RTL layout
            var ltrSpans = FindLtrSpans(doc);
            Assert.Contains(ltrSpans, text => text == "01/09/15/15/01/01/00");
            Assert.Contains(ltrSpans, text => text == "2026/001");

            // Legacy correspondence with null reply fields must omit reply labels cleanly
            Assert.DoesNotContain("الموضوع:", allText);
            Assert.DoesNotContain("المستلم:", allText);
            Assert.DoesNotContain("تاريخ الاستلام:", allText);
            Assert.DoesNotContain("محتوى الرد:", allText);
            Assert.DoesNotContain("تاريخ الرد:", allText);
        });
    }

    [Fact]
    public void BuildCaseReportDocument_ShowsCorrespondenceReplyFieldsWhenPresent_AndOmitsNullOrMinDatesCleanly()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var sampleCase = CreateSampleCase(subscriberNumber: "01091515010100");

            // First correspondence has null / DateTime.MinValue reply fields
            sampleCase.Correspondences.First().DateReceived = DateTime.MinValue;
            sampleCase.Correspondences.First().ResponseDate = null;

            // Second correspondence has all 5 reply/tracking fields populated
            sampleCase.Correspondences.Add(new Correspondence
            {
                Id = 2,
                CaseId = sampleCase.Id,
                CaseSequenceNumber = 2,
                YearlySequenceNumber = "2026/002",
                Sender = "خدمة العملاء",
                Receiver = "الإدارة الفنية",
                Subject = "طلب فحص عداد",
                MessageContent = "برجاء فحص العداد وإفادتنا.",
                SentDate = new DateTime(2026, 12, 23, 10, 0, 0),
                DateReceived = new DateTime(2026, 12, 24),
                ResponseContent = "تم الفحص والعداد يعمل بكفاءة.",
                ResponseDate = new DateTime(2026, 12, 25),
                CreatedById = sampleCase.CreatedById,
                CreatedBy = sampleCase.CreatedBy
            });

            var doc = printService.BuildCaseReportDocument(sampleCase);
            var allText = ExtractPlainText(doc);

            Assert.Contains("الموضوع: طلب فحص عداد", allText);
            Assert.Contains("المستلم: الإدارة الفنية", allText);
            Assert.Contains("تاريخ الاستلام: 2026/12/24", allText);
            Assert.Contains("محتوى الرد: تم الفحص والعداد يعمل بكفاءة.", allText);
            Assert.Contains("تاريخ الرد: 2026/12/25", allText);
            Assert.DoesNotContain("0001", allText);

            var ltrSpans = FindLtrSpans(doc);
            Assert.Contains(ltrSpans, text => text == "2026/12/24");
            Assert.Contains(ltrSpans, text => text == "2026/12/25");

            // Verify first (legacy) correspondence content cell has exactly 1 paragraph (no extra blank lines/labels)
            var tables = doc.Blocks.OfType<Table>().ToList();
            var corrTable = tables[1];
            var dataRows = corrTable.RowGroups[1].Rows;
            Assert.Equal(2, dataRows.Count);
            Assert.Single(dataRows[0].Cells[3].Blocks);
            Assert.Equal(6, dataRows[1].Cells[3].Blocks.Count);
        });
    }

    [Fact]
    public void BuildCaseReportDocument_PreservesLegacySubscriberNumberAndFormatsMissingDatesDefensively()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var legacyCase = CreateSampleCase(subscriberNumber: "OLD-987");
            legacyCase.ReceivedDate = null;
            legacyCase.LastReadingDate = DateTime.MinValue;
            legacyCase.CreatedDate = DateTime.MinValue;
            legacyCase.ModifiedDate = null;
            legacyCase.SolvedDate = DateTime.MinValue;
            legacyCase.Correspondences.Clear();
            legacyCase.Attachments.Clear();
            legacyCase.AuditLogs.Clear();

            var doc = printService.BuildCaseReportDocument(legacyCase);
            var allText = ExtractPlainText(doc);

            Assert.Contains("OLD-987", allText);
            Assert.Contains("غير محدد", allText);
            Assert.DoesNotContain("0001", allText);
            Assert.Contains("لا توجد مراسلات مسجلة", allText);
            Assert.Contains("لا توجد مرفقات مسجلة", allText);
            Assert.Contains("لا يوجد سجل تعديلات", allText);
        });
    }

    [Fact]
    public void BuildCasesListDocument_RendersRtlStarTableWithExactCountAndFormattedSubscriberNumbers()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));

            var case1 = CreateSampleCase("01091515010100", id: 1, customerName: "عميل أول");
            var case2 = CreateSampleCase("LEGACY-42", id: 2, customerName: "عميل ثاني");
            case2.CreatedDate = DateTime.MinValue;
            var case3 = CreateSampleCase("٠٢/٠٣/٠٤/٠٥/٠٦/٠٧/٠٨", id: 3, customerName: "عميل ثالث");

            var doc = printService.BuildCasesListDocument(new[] { case1, case2, case3 });

            Assert.Equal(FlowDirection.RightToLeft, doc.FlowDirection);
            Assert.Equal(PrintService.DefaultPageHeight, doc.PageWidth);
            Assert.Contains("Segoe UI", doc.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Consolas", doc.FontFamily.Source, StringComparison.OrdinalIgnoreCase);
            Assert.False(doc.IsHyphenationEnabled);
            Assert.Equal(double.PositiveInfinity, doc.ColumnWidth);

            var allText = ExtractPlainText(doc);
            Assert.Contains("تقرير قائمة المشاكل", allText);
            Assert.Contains("عدد المشاكل: 3", allText);
            Assert.Contains("01/09/15/15/01/01/00", allText);
            Assert.Contains("LEGACY-42", allText);
            Assert.Contains("02/03/04/05/06/07/08", allText);
            Assert.Contains("الأولوية", allText);
            Assert.Contains("متوسطة", allText);
            Assert.Contains("الموظف المسؤول", allText);
            Assert.DoesNotContain("0001", allText);

            var table = Assert.Single(doc.Blocks.OfType<Table>());
            Assert.Equal(11, table.Columns.Count);
            Assert.All(table.Columns, col => Assert.Equal(GridUnitType.Star, col.Width.GridUnitType));
        });
    }

    [Fact]
    public void BuildCasesListDocument_EmptyList_ShowsClearArabicMessage()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));

            var doc = printService.BuildCasesListDocument(Array.Empty<Case>());
            var allText = ExtractPlainText(doc);

            Assert.Contains("عدد المشاكل: 0", allText);
            Assert.Contains("لا توجد مشاكل معروضة في هذا التقرير.", allText);
            Assert.Empty(doc.Blocks.OfType<Table>());
        });
    }

    [Fact]
    public void ConfigureForPrinting_SetsPrintableAreaAndPaginatesCleanly()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var doc = printService.BuildCaseReportDocument(CreateSampleCase("01091515010100"));

            PrintService.ConfigureForPrinting(doc, 793.7, 1122.5);

            Assert.Equal(793.7, doc.PageWidth);
            Assert.Equal(1122.5, doc.PageHeight);
            Assert.Equal(new Thickness(40), doc.PagePadding);
            Assert.Equal(double.PositiveInfinity, doc.ColumnWidth);
            Assert.False(doc.IsHyphenationEnabled);
            Assert.Equal(FlowDirection.RightToLeft, doc.FlowDirection);

            IDocumentPaginatorSource paginatorSource = doc;
            var paginator = paginatorSource.DocumentPaginator;
            Assert.NotNull(paginator);
            paginator.ComputePageCount();
            Assert.True(paginator.PageCount >= 1);
        });
    }

    [Fact]
    public void PrintCaseAsync_WhenPrinterSucceeds_PassesConfiguredRtlDocumentAndReturnsSuccess()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            string? capturedJob = null;
            FlowDocument? capturedDoc = null;

            var stubPrinter = new StubDocumentPrinter((factory, job) =>
            {
                capturedJob = job;
                capturedDoc = factory(793.7, 1122.5);
                PrintService.ConfigureForPrinting(capturedDoc, 793.7, 1122.5);
                return PrintResult.Success();
            });

            var printService = new PrintService(new CaseService(context), stubPrinter);
            var sampleCase = CreateSampleCase("01091515010100");

            var result = printService.PrintCaseAsync(sampleCase).GetAwaiter().GetResult();

            Assert.Equal(PrintStatus.Success, result.Status);
            Assert.True(result.IsSuccess);
            Assert.NotNull(capturedJob);
            Assert.Contains("أحمد محمود علي", capturedJob);
            Assert.NotNull(capturedDoc);
            Assert.Equal(FlowDirection.RightToLeft, capturedDoc!.FlowDirection);
        });
    }

    [Fact]
    public void PrintCasesAsync_HandlesNoPrinterCancelAndFailureGracefullyWithArabicMessages()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var cases = new List<Case> { CreateSampleCase("01091515010100") };

            var noPrinterService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.NoPrinter()));
            var noPrinterResult = noPrinterService.PrintCasesAsync(cases).GetAwaiter().GetResult();
            Assert.Equal(PrintStatus.NoPrinter, noPrinterResult.Status);
            Assert.Contains("طابعة", noPrinterResult.Message);

            var cancelledService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Cancelled()));
            var cancelledResult = cancelledService.PrintCasesAsync(cases).GetAwaiter().GetResult();
            Assert.Equal(PrintStatus.Cancelled, cancelledResult.Status);
            Assert.True(cancelledResult.IsCancelled);
            Assert.Contains("إلغاء", cancelledResult.Message);

            var throwingPrinter = new StubDocumentPrinter(_ => throw new PrintingCanceledException());
            var pdfCancelledService = new PrintService(new CaseService(context), throwingPrinter);
            var pdfCancelledResult = pdfCancelledService.PrintCasesAsync(cases).GetAwaiter().GetResult();
            Assert.Equal(PrintStatus.Cancelled, pdfCancelledResult.Status);
            Assert.Contains("إلغاء", pdfCancelledResult.Message);
        });
    }

    [Fact]
    public async Task PrintCaseReportAsync_WhenCaseDoesNotExist_ReturnsFailedArabicResult()
    {
        using var context = CreateInitializedContext();
        var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));

        var result = await printService.PrintCaseReportAsync(999999);

        Assert.Equal(PrintStatus.Failed, result.Status);
        Assert.Contains("تعذر العثور", result.Message);
    }

    [Fact]
    public void WpfDocumentPrinter_MapPrintException_MapsCancelIoAndSpoolerErrorsGracefully()
    {
        var canceled1 = WpfDocumentPrinter.MapPrintException(new PrintingCanceledException());
        Assert.Equal(PrintStatus.Cancelled, canceled1.Status);

        var canceled2 = WpfDocumentPrinter.MapPrintException(new OperationCanceledException());
        Assert.Equal(PrintStatus.Cancelled, canceled2.Status);

        var canceled3 = WpfDocumentPrinter.MapPrintException(new Win32Exception(1223));
        Assert.Equal(PrintStatus.Cancelled, canceled3.Status);

        var canceled4 = WpfDocumentPrinter.MapPrintException(new COMException("Cancelled", unchecked((int)0x800704C7)));
        Assert.Equal(PrintStatus.Cancelled, canceled4.Status);

        var wrappedCancel = WpfDocumentPrinter.MapPrintException(new InvalidOperationException("Wrapped", new PrintingCanceledException()));
        Assert.Equal(PrintStatus.Cancelled, wrappedCancel.Status);

        var ioResult = WpfDocumentPrinter.MapPrintException(new IOException("File in use"));
        Assert.Equal(PrintStatus.Failed, ioResult.Status);
        Assert.Contains("مفتوح", ioResult.Message);

        var wrappedIoResult = WpfDocumentPrinter.MapPrintException(new InvalidOperationException("Wrapped IO", new IOException("Locked")));
        Assert.Equal(PrintStatus.Failed, wrappedIoResult.Status);
        Assert.Contains("مفتوح", wrappedIoResult.Message);

        var spoolerResult = WpfDocumentPrinter.MapPrintException(new PrintServerException());
        Assert.Equal(PrintStatus.Failed, spoolerResult.Status);
        Assert.Contains("Spooler", spoolerResult.Message);

        var invalidOpResult = WpfDocumentPrinter.MapPrintException(new InvalidOperationException("Bad queue"));
        Assert.Equal(PrintStatus.Failed, invalidOpResult.Status);
        Assert.NotEmpty(invalidOpResult.Message);
    }

    [Fact]
    public void FormatDate_ReturnsFallbackForNullAndMinValue()
    {
        Assert.Equal("غير محدد", PrintService.FormatDate(null));
        Assert.Equal("غير محدد", PrintService.FormatDate(DateTime.MinValue));
        Assert.Equal("2026/12/25", PrintService.FormatDate(new DateTime(2026, 12, 25, 14, 30, 0)));
        Assert.Equal("2026/12/25 14:30", PrintService.FormatDate(new DateTime(2026, 12, 25, 14, 30, 0), includeTime: true));
    }

    [Fact]
    public void BuildStatisticsReportDocument_PopulatedStatistics_RendersRtlTablesAndBreakdowns()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var stats = new CaseStatistics
            {
                TotalCases = 10,
                NewCases = 3,
                InProgressCases = 2,
                SolvedCases = 4,
                ClosedCases = 1,
                ActiveCases = 5,
                CasesThisMonth = 2,
                CasesThisYear = 7,
                AverageResolutionTime = 2.5,
                MostCommonCategory = "مشكلة فواتير",
                MostActiveEmployee = "منى حسن",
                LastCaseDate = new DateTime(2026, 12, 24),
                TotalAttachments = 15,
                TotalCorrespondences = 8,
                CasesByCategory = new Dictionary<string, int>
                {
                    ["مشكلة فواتير"] = 6,
                    ["عطل عداد"] = 4
                },
                CasesByYear = new Dictionary<int, int>
                {
                    [2026] = 7,
                    [2025] = 3
                }
            };

            var generatedAt = new DateTime(2026, 12, 25, 16, 45, 0);
            var doc = printService.BuildStatisticsReportDocument(stats, generatedAt);

            Assert.Equal(FlowDirection.RightToLeft, doc.FlowDirection);
            Assert.Equal(PrintService.DefaultPageWidth, doc.PageWidth);
            Assert.Contains("Segoe UI", doc.FontFamily.Source, StringComparison.OrdinalIgnoreCase);

            var allText = ExtractPlainText(doc);
            Assert.Contains("تقرير إحصائيات لوحة التحكم", allText);
            Assert.Contains("2026/12/25 16:45", allText);
            Assert.Contains("2.5 يوم", allText);
            Assert.Contains("مشكلة فواتير", allText);
            Assert.Contains("منى حسن", allText);
            Assert.Contains("2026", allText);
            Assert.Contains("2025", allText);

            Assert.Contains("توزيع عمر الشكاوى النشطة", allText);

            var tables = doc.Blocks.OfType<Table>().ToList();
            Assert.Equal(5, tables.Count);
            foreach (var table in tables)
            {
                Assert.All(table.Columns, col => Assert.Equal(GridUnitType.Star, col.Width.GridUnitType));
            }
        });
    }

    [Fact]
    public void BuildStatisticsReportDocument_EmptyStatistics_HandlesZerosAndFallbacksGracefully()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var emptyStats = new CaseStatistics();

            var doc = printService.BuildStatisticsReportDocument(emptyStats, new DateTime(2026, 12, 25, 17, 0, 0));
            var allText = ExtractPlainText(doc);

            Assert.Contains("لا يوجد", allText);
            Assert.DoesNotContain("0001", allText);
        });
    }

    [Fact]
    public void PrintCasesAsync_RequestsLandscapeOrientation_WhileSingleCaseAndStatisticsUsePortrait()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var capturedOrientations = new List<(string Job, bool PreferLandscape)>();

            var stubPrinter = new StubDocumentPrinter((factory, job, preferLandscape) =>
            {
                capturedOrientations.Add((job, preferLandscape));
                _ = factory(preferLandscape ? PrintService.DefaultPageHeight : PrintService.DefaultPageWidth,
                    preferLandscape ? PrintService.DefaultPageWidth : PrintService.DefaultPageHeight);
                return PrintResult.Success();
            });

            var printService = new PrintService(new CaseService(context), stubPrinter);
            var sampleCase = CreateSampleCase("01091515010100");

            Assert.True(printService.PrintCasesAsync(new[] { sampleCase }).GetAwaiter().GetResult().IsSuccess);
            Assert.True(printService.PrintCasesListAsync().GetAwaiter().GetResult().IsSuccess);
            Assert.True(printService.PrintCaseAsync(sampleCase).GetAwaiter().GetResult().IsSuccess);
            Assert.True(printService.PrintStatisticsAsync(new CaseStatistics()).GetAwaiter().GetResult().IsSuccess);

            Assert.Equal(4, capturedOrientations.Count);
            Assert.True(capturedOrientations[0].PreferLandscape);
            Assert.True(capturedOrientations[1].PreferLandscape);
            Assert.False(capturedOrientations[2].PreferLandscape);
            Assert.False(capturedOrientations[3].PreferLandscape);
        });
    }

    [Fact]
    public void BuildCaseReportDocument_ExcludesSoftDeletedInMemoryCorrespondences_Aud019()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));
            var sampleCase = CreateSampleCase("01091515010100");
            sampleCase.Correspondences.Add(new Correspondence
            {
                Id = 999,
                CaseId = sampleCase.Id,
                YearlySequenceNumber = "2026/999",
                Sender = "جهة محذوفة",
                MessageContent = "محتوى مراسلة محذوفة لا يجب طباعته",
                SentDate = new DateTime(2026, 12, 22, 9, 0, 0),
                IsDeleted = true,
                DeletedAt = new DateTime(2026, 12, 23, 9, 0, 0)
            });

            var doc = printService.BuildCaseReportDocument(sampleCase);
            var allText = ExtractPlainText(doc);

            Assert.DoesNotContain("2026/999", allText);
            Assert.DoesNotContain("محتوى مراسلة محذوفة لا يجب طباعته", allText);
        });
    }

    [Fact]
    public void BuildStatisticsReportDocument_ShowsUnknownAgeRowOnlyWhenPositive_Aud021()
    {
        RunOnStaThread(() =>
        {
            using var context = CreateInitializedContext();
            var printService = new PrintService(new CaseService(context), new StubDocumentPrinter(_ => PrintResult.Success()));

            var statsWithUnknown = new CaseStatistics
            {
                TotalCases = 2,
                ActiveCases = 2,
                ActiveCasesUnderOneYear = 1,
                ActiveCasesUnknownAge = 1
            };
            var textWith = ExtractPlainText(printService.BuildStatisticsReportDocument(statsWithUnknown));
            Assert.Contains("غير محدد التاريخ", textWith);

            var statsWithoutUnknown = new CaseStatistics
            {
                TotalCases = 1,
                ActiveCases = 1,
                ActiveCasesUnderOneYear = 1,
                ActiveCasesUnknownAge = 0
            };
            var textWithout = ExtractPlainText(printService.BuildStatisticsReportDocument(statsWithoutUnknown));
            Assert.DoesNotContain("غير محدد التاريخ", textWithout);
        });
    }

    private AppDbContext CreateInitializedContext()
    {
        var dbPath = Path.Combine(_tempDir, $"print_{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        var context = new AppDbContext(options);
        context.Database.Migrate();
        return context;
    }

    private static Case CreateSampleCase(
        string? subscriberNumber,
        int id = 101,
        string customerName = "أحمد محمود علي")
    {
        var category = new IssueCategory { Id = 1, CategoryName = "شكاوى الفواتير" };
        var employee = new Employee { Id = 1, Name = "محمد حسن", PerformanceNumber = "1001" };

        return new Case
        {
            Id = id,
            CustomerName = customerName,
            SubscriberNumber = subscriberNumber,
            Phone = "01012345678",
            Address = "15 شارع التحرير، القاهرة",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            ProblemDescription = "ارتفاع غير مبرر في قيمة الفاتورة الشهرية.",
            ActionsTaken = "تم فحص العداد وتحويل الشكوى للمراجعة.",
            LastMeterReading = 4520.5m,
            LastReadingDate = new DateTime(2026, 12, 20),
            DebtAmount = 1250.75m,
            ReceivedDate = new DateTime(2026, 12, 21),
            CreatedDate = new DateTime(2026, 12, 21, 10, 15, 0),
            CreatedById = employee.Id,
            CreatedBy = employee,
            ModifiedDate = new DateTime(2026, 12, 22, 11, 30, 0),
            ModifiedById = employee.Id,
            ModifiedBy = employee,
            Correspondences = new List<Correspondence>
            {
                new Correspondence
                {
                    Id = 1,
                    CaseId = id,
                    CaseSequenceNumber = 1,
                    YearlySequenceNumber = "2026/001",
                    Sender = "إدارة الشكاوى",
                    MessageContent = "تم إرسال خطاب للفحص الفني.",
                    SentDate = new DateTime(2026, 12, 22, 9, 0, 0),
                    CreatedById = employee.Id,
                    CreatedBy = employee
                }
            },
            Attachments = new List<Attachment>
            {
                new Attachment
                {
                    Id = 1,
                    CaseId = id,
                    FileName = "فاتورة.pdf",
                    FilePath = "Attachments/فاتورة.pdf",
                    Description = "صورة الفاتورة محل الشكوى",
                    FileSize = 20480,
                    UploadDate = new DateTime(2026, 12, 21, 10, 30, 0),
                    UploadedById = employee.Id,
                    UploadedBy = employee
                }
            },
            AuditLogs = new List<AuditLog>
            {
                new AuditLog
                {
                    Id = 1,
                    CaseId = id,
                    ActionType = "إنشاء",
                    ActionDescription = "تم تسجيل المشكلة بنجاح",
                    PerformedById = employee.Id,
                    PerformedBy = employee,
                    PerformedByName = employee.Name,
                    Timestamp = new DateTime(2026, 12, 21, 10, 15, 0)
                }
            }
        };
    }

    private static string ExtractPlainText(FlowDocument doc)
    {
        return new TextRange(doc.ContentStart, doc.ContentEnd).Text;
    }

    private static List<string> FindLtrSpans(FlowDocument doc)
    {
        var spans = new List<string>();
        CollectLtrSpansFromBlocks(doc.Blocks, spans);
        return spans;
    }

    private static void CollectLtrSpansFromBlocks(BlockCollection blocks, List<string> output)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case Paragraph p:
                    CollectLtrSpansFromInlines(p.Inlines, output);
                    break;
                case Section s:
                    CollectLtrSpansFromBlocks(s.Blocks, output);
                    break;
                case Table t:
                    foreach (var group in t.RowGroups)
                    {
                        foreach (var row in group.Rows)
                        {
                            foreach (var cell in row.Cells)
                            {
                                CollectLtrSpansFromBlocks(cell.Blocks, output);
                            }
                        }
                    }
                    break;
            }
        }
    }

    private static void CollectLtrSpansFromInlines(InlineCollection inlines, List<string> output)
    {
        foreach (var inline in inlines)
        {
            if (inline is Span span)
            {
                if (span.FlowDirection == FlowDirection.LeftToRight)
                {
                    output.Add(new TextRange(span.ContentStart, span.ContentEnd).Text);
                }

                CollectLtrSpansFromInlines(span.Inlines, output);
            }
        }
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? capturedException = null;

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                capturedException = ex;
            }
            finally
            {
                var dispatcher = Dispatcher.FromThread(Thread.CurrentThread);
                dispatcher?.InvokeShutdown();
            }
        })
        {
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        if (!thread.Join(TimeSpan.FromSeconds(20)))
        {
            throw new TimeoutException("STA test thread timed out.");
        }

        if (capturedException != null)
        {
            ExceptionDispatchInfo.Capture(capturedException).Throw();
        }
    }

    private sealed class StubDocumentPrinter : IDocumentPrinter
    {
        private readonly Func<Func<double, double, FlowDocument>, string, bool, PrintResult> _handler;

        public StubDocumentPrinter(Func<string, PrintResult> simpleHandler)
            : this((_, job, _) => simpleHandler(job))
        {
        }

        public StubDocumentPrinter(Func<Func<double, double, FlowDocument>, string, PrintResult> handler)
            : this((factory, job, _) => handler(factory, job))
        {
        }

        public StubDocumentPrinter(Func<Func<double, double, FlowDocument>, string, bool, PrintResult> handler)
        {
            _handler = handler;
        }

        public PrintResult PrintDocument(
            Func<double, double, FlowDocument> documentFactory,
            string jobDescription,
            bool preferLandscape = false)
        {
            return _handler(documentFactory, jobDescription, preferLandscape);
        }
    }
}
