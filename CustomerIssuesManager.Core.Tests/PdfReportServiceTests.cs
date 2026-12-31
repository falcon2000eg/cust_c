using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class PdfReportServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly PdfReportService _pdfService;

    public PdfReportServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"cust_c_pdf_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _pdfService = new PdfReportService();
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
                // Best-effort cleanup of temp test directory
            }
        }
    }

    [Fact]
    public void BundledFonts_ExistAreStaticTrueTypeBinariesAndHandlesAreReleased()
    {
        _pdfService.EnsureInitialized();
        // Idempotent second call must not throw
        _pdfService.EnsureInitialized();

        Assert.Equal(LicenseType.Community, QuestPDF.Settings.License);
        Assert.False(QuestPDF.Settings.ThrowOnMissingTextGlyphs);

        var fontsDir = PdfReportService.ResolveFontsDirectory();
        Assert.True(Directory.Exists(fontsDir), $"Expected fonts directory at {fontsDir}");
        Assert.True(File.Exists(Path.Combine(fontsDir, "OFL.txt")), "Expected bundled OFL.txt license file");

        foreach (var fontFile in PdfReportService.RequiredFontFileNames)
        {
            var fontPath = Path.Combine(fontsDir, fontFile);
            Assert.True(File.Exists(fontPath), $"Missing bundled font: {fontPath}");

            // Opening with FileShare.Read proves registration did not leak an exclusive handle
            using var fs = new FileStream(fontPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            Assert.True(fs.Length > 20_000, $"Font file {fontFile} looks too small ({fs.Length} bytes)");

            var header = new byte[12];
            int read = fs.Read(header, 0, header.Length);
            Assert.Equal(12, read);

            // Standard TrueType sfnt signature: 0x00 0x01 0x00 0x00
            Assert.Equal(0x00, header[0]);
            Assert.Equal(0x01, header[1]);
            Assert.Equal(0x00, header[2]);
            Assert.Equal(0x00, header[3]);

            int numTables = (header[4] << 8) | header[5];
            var tableTags = new HashSet<string>(StringComparer.Ordinal);
            var tableRecord = new byte[16];
            for (int i = 0; i < numTables; i++)
            {
                Assert.Equal(16, fs.Read(tableRecord, 0, 16));
                tableTags.Add(Encoding.ASCII.GetString(tableRecord, 0, 4));
            }

            Assert.DoesNotContain("fvar", tableTags); // Must be a static TTF, not a variable font
            Assert.Contains("GSUB", tableTags);       // Required for Arabic shaping
            Assert.Contains("cmap", tableTags);
        }
    }

    [Fact]
    public async Task GenerateSingleCaseReport_WritesValidPdfToStreamAndFile()
    {
        var sampleCase = CreateSampleCase(
            id: 42,
            subscriberNumber: "01091515010100",
            problemDescription: "شكوى من ارتفاع قيمة الفاتورة الشهرية مقارنة بالاستهلاك الفعلي ⚡📄 مع وجود فروق قراءة عداد.",
            actionsTaken: "تم مراجعة آخر قراءتين للعداد وإرسال فني للفحص الميداني ✅.");

        using var stream = new MemoryStream();
        await _pdfService.GenerateSingleCaseReportAsync(sampleCase, stream);
        AssertValidPdfBytes(stream.ToArray());

        var outputPath = Path.Combine(_tempDir, $"تقرير_حالة_{sampleCase.Id}.pdf");
        await _pdfService.GenerateSingleCaseReportAsync(sampleCase, outputPath);
        AssertValidPdfFile(outputPath);
    }

    [Fact]
    public async Task GenerateSingleCaseReport_HandlesLegacySubscriberEmptyCollectionsMinDatesAndMultiPageText()
    {
        var longParagraph = string.Join("\n\n", Enumerable.Range(1, 70).Select(i =>
            $"فقرة رقم {i}: تم فحص شكوى المشترك ومراجعة جميع الفواتير السابقة والقراءات الدورية للعداد خلال العام المالي الحالي ومقارنتها بمتوسط الاستهلاك الفعلي في المنطقة."));

        var edgeCase = CreateSampleCase(
            id: 77,
            subscriberNumber: "OLD-LEGACY-987",
            problemDescription: longParagraph,
            actionsTaken: longParagraph,
            includeRelated: false);

        edgeCase.ReceivedDate = null;
        edgeCase.LastReadingDate = DateTime.MinValue;
        edgeCase.CreatedDate = DateTime.MinValue;
        edgeCase.ModifiedDate = null;
        edgeCase.SolvedDate = DateTime.MinValue;
        edgeCase.DebtAmount = null;
        edgeCase.LastMeterReading = null;

        using var stream = new MemoryStream();
        await _pdfService.GenerateSingleCaseReportAsync(edgeCase, stream);
        var bytes = stream.ToArray();
        AssertValidPdfBytes(bytes);

        // Multi-page PDF should be substantially larger than a minimal empty PDF
        Assert.True(bytes.Length > 5_000);
    }

    [Fact]
    public async Task GenerateFilteredCasesSummaryReport_WritesValidPdfToStreamAndFile_WithTotalsAndMultiPageRows()
    {
        var cases = new List<Case>();
        string[] statuses = { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed, "معلقة" };

        for (int i = 1; i <= 45; i++)
        {
            var c = CreateSampleCase(
                id: i,
                customerName: $"العميل التجريبي رقم {i}",
                subscriberNumber: i % 5 == 0 ? $"OLD-{i}" : $"010915150101{i:D2}",
                status: statuses[(i - 1) % statuses.Length],
                debtAmount: i % 3 == 0 ? null : i * 125.50m,
                includeRelated: false);

            if (i % 7 == 0)
            {
                c.CreatedDate = DateTime.MinValue;
                c.ReceivedDate = null;
            }

            cases.Add(c);
        }

        using var stream = new MemoryStream();
        await _pdfService.GenerateFilteredCasesSummaryReportAsync(
            cases,
            stream,
            reportTitle: "تقرير ملخص المشاكل المفلترة",
            filterSummary: "الحالة: الكل | السنة: 2026");
        AssertValidPdfBytes(stream.ToArray());

        var outputPath = Path.Combine(_tempDir, "filtered_summary.pdf");
        await _pdfService.GenerateFilteredCasesSummaryReportAsync(
            cases,
            outputPath,
            reportTitle: "تقرير ملخص المشاكل المفلترة",
            filterSummary: "نتائج البحث المتقدم");
        AssertValidPdfFile(outputPath);
    }

    [Fact]
    public async Task GenerateFilteredCasesSummaryReport_HandlesEmptyListGracefully()
    {
        using var stream = new MemoryStream();
        await _pdfService.GenerateFilteredCasesSummaryReportAsync(
            Array.Empty<Case>(),
            stream,
            reportTitle: "تقرير فارغ");

        AssertValidPdfBytes(stream.ToArray());
    }

    [Fact]
    public async Task GenerateCorrespondenceReport_WritesValidPdfToStreamAndFile_ForSingleCaseAndMultiCase()
    {
        var case1 = CreateSampleCase(id: 101, customerName: "أحمد محمود علي", subscriberNumber: "01091515010100");
        var case2 = CreateSampleCase(id: 102, customerName: "سارة إبراهيم", subscriberNumber: "LEGACY-55");

        var longMessage = string.Join(" ", Enumerable.Repeat(
            "مراسلة رسمية مطولة بخصوص متابعة شكوى العميل ومراجعة بيانات الاشتراك والفواتير المستحقة.", 40));

        var allCorrespondences = new List<Correspondence>
        {
            new()
            {
                Id = 1,
                CaseId = case1.Id,
                Case = case1,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0001",
                Sender = "قسم خدمة العملاء",
                MessageContent = "تم استلام الشكوى وتحويلها للإدارة الفنية للمراجعة.",
                SentDate = new DateTime(2026, 3, 10, 10, 30, 0),
                CreatedById = case1.CreatedById,
                CreatedBy = case1.CreatedBy
            },
            new()
            {
                Id = 2,
                CaseId = case2.Id,
                Case = case2,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0002",
                Sender = "الإدارة المالية",
                MessageContent = longMessage,
                SentDate = DateTime.MinValue,
                CreatedById = case2.CreatedById,
                CreatedBy = case2.CreatedBy
            }
        };

        // Multi-case stream & file
        using var multiStream = new MemoryStream();
        await _pdfService.GenerateCorrespondenceReportAsync(
            allCorrespondences,
            multiStream,
            reportTitle: "تقرير جميع المراسلات");
        AssertValidPdfBytes(multiStream.ToArray());

        var outputPath = Path.Combine(_tempDir, "correspondences_report.pdf");
        await _pdfService.GenerateCorrespondenceReportAsync(
            allCorrespondences,
            outputPath,
            reportTitle: "تقرير جميع المراسلات");
        AssertValidPdfFile(outputPath);

        // Single-case context stream
        using var singleCaseStream = new MemoryStream();
        await _pdfService.GenerateCorrespondenceReportAsync(
            case1.Correspondences,
            singleCaseStream,
            singleCaseContext: case1);
        AssertValidPdfBytes(singleCaseStream.ToArray());
    }

    [Fact]
    public async Task GenerateCorrespondenceReport_HandlesEmptyListGracefully()
    {
        using var stream = new MemoryStream();
        await _pdfService.GenerateCorrespondenceReportAsync(
            Array.Empty<Correspondence>(),
            stream,
            reportTitle: "تقرير مراسلات فارغ");

        AssertValidPdfBytes(stream.ToArray());
    }

    [Fact]
    public async Task GetAllCorrespondencesAsync_LoadsRelatedCaseAndCreatorAndGeneratesValidPdf()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var category = new IssueCategory { CategoryName = "فواتير", ColorCode = "#3498DB" };
        var employee = new Employee { Name = "محمود حسن", PerformanceNumber = "EMP-900", IsActive = true };
        context.IssueCategories.Add(category);
        context.Employees.Add(employee);
        await context.SaveChangesAsync();

        var caseService = new CaseService(context);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "خالد عبد الله",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            CreatedById = employee.Id,
            CreatedBy = employee,
            ReceivedDate = new DateTime(2026, 4, 1)
        }, employee.Id);

        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "مكتب المتابعة",
            MessageContent = "تمت مخاطبة الفرع المختص لإرسال إفادة فنية.",
            SentDate = new DateTime(2026, 4, 2, 11, 15, 0),
            CreatedById = employee.Id,
            CreatedDate = new DateTime(2026, 4, 2, 11, 15, 0)
        });

        var correspondences = (await caseService.GetAllCorrespondencesAsync()).ToList();
        Assert.Single(correspondences);
        Assert.NotNull(correspondences[0].Case);
        Assert.Equal("خالد عبد الله", correspondences[0].Case!.CustomerName);
        Assert.NotNull(correspondences[0].CreatedBy);
        Assert.Equal("محمود حسن", correspondences[0].CreatedBy!.Name);

        using var stream = new MemoryStream();
        await _pdfService.GenerateCorrespondenceReportAsync(correspondences, stream);
        AssertValidPdfBytes(stream.ToArray());
    }

    [Fact]
    public void FormatHelpers_FormatDatesAndSubscriberNumbersDefensively()
    {
        Assert.Equal("01/09/15/15/01/01/00", PdfReportService.FormatSubscriberNumber("01091515010100"));
        Assert.Equal("OLD-123", PdfReportService.FormatSubscriberNumber("OLD-123"));
        Assert.Equal("غير محدد", PdfReportService.FormatSubscriberNumber(null));
        Assert.Equal("غير محدد", PdfReportService.FormatDate(null));
        Assert.Equal("غير محدد", PdfReportService.FormatDate(DateTime.MinValue));
        Assert.Equal("2026/05/12", PdfReportService.FormatDate(new DateTime(2026, 5, 12)));
        Assert.Equal("2026/05/12 14:30", PdfReportService.FormatDate(new DateTime(2026, 5, 12, 14, 30, 0), includeTime: true));
    }

    [Fact]
    public async Task CorrespondenceReplyFields_RenderCleanlyInSingleCaseAndCorrespondencePdfs_AndOmitWhenNullOrMinDate()
    {
        var sampleCase = CreateSampleCase(id: 205, customerName: "حسام الدين علي", subscriberNumber: "01091515010100");

        var legacyCorr = sampleCase.Correspondences.First();
        legacyCorr.Receiver = null;
        legacyCorr.Subject = "   ";
        legacyCorr.DateReceived = DateTime.MinValue;
        legacyCorr.ResponseContent = null;
        legacyCorr.ResponseDate = DateTime.MinValue;

        var populatedCorr = new Correspondence
        {
            Id = 11,
            CaseId = sampleCase.Id,
            Case = sampleCase,
            CaseSequenceNumber = 2,
            YearlySequenceNumber = "2026-0002",
            Sender = "مكتب الشكاوى",
            Receiver = "الإدارة الهندسية",
            Subject = "استفسار عن قراءة العداد",
            MessageContent = "برجاء مراجعة القراءة الميدانية وإرسال الرد.",
            SentDate = new DateTime(2026, 3, 7, 10, 0, 0),
            DateReceived = new DateTime(2026, 3, 8),
            ResponseContent = "تمت المراجعة وتعديل القراءة بنجاح.",
            ResponseDate = new DateTime(2026, 3, 10),
            CreatedById = sampleCase.CreatedById,
            CreatedBy = sampleCase.CreatedBy
        };
        sampleCase.Correspondences.Add(populatedCorr);

        // Legacy/null/MinValue row must produce zero extra detail lines
        Assert.Empty(PdfReportService.GetPopulatedCorrespondenceDetailLines(legacyCorr));

        // Populated row must produce all 5 Arabic detail lines with LTR flags on dates
        var detailLines = PdfReportService.GetPopulatedCorrespondenceDetailLines(populatedCorr);
        Assert.Equal(5, detailLines.Count);
        Assert.Contains(detailLines, l => l.Label == "الموضوع: " && l.Value == "استفسار عن قراءة العداد" && !l.IsLtr);
        Assert.Contains(detailLines, l => l.Label == "المستلم: " && l.Value == "الإدارة الهندسية" && !l.IsLtr);
        Assert.Contains(detailLines, l => l.Label == "تاريخ الاستلام: " && l.Value == "2026/03/08" && l.IsLtr);
        Assert.Contains(detailLines, l => l.Label == "محتوى الرد: " && l.Value == "تمت المراجعة وتعديل القراءة بنجاح." && !l.IsLtr);
        Assert.Contains(detailLines, l => l.Label == "تاريخ الرد: " && l.Value == "2026/03/10" && l.IsLtr);

        using var singleCaseStream = new MemoryStream();
        await _pdfService.GenerateSingleCaseReportAsync(sampleCase, singleCaseStream);
        AssertValidPdfBytes(singleCaseStream.ToArray());

        using var corrReportStream = new MemoryStream();
        await _pdfService.GenerateCorrespondenceReportAsync(sampleCase.Correspondences, corrReportStream, singleCaseContext: sampleCase);
        AssertValidPdfBytes(corrReportStream.ToArray());
    }

    [Fact]
    public async Task GenerateStatisticsReport_PopulatedStatistics_WritesValidPdfToStreamAndFile()
    {
        var statistics = new CaseStatistics
        {
            TotalCases = 25,
            NewCases = 6,
            InProgressCases = 8,
            SolvedCases = 7,
            ClosedCases = 4,
            ActiveCases = 14,
            CasesThisMonth = 5,
            CasesThisYear = 18,
            AverageResolutionTime = 3.6,
            MostCommonCategory = "مشكلة فواتير",
            MostActiveEmployee = "أحمد محمود",
            LastCaseDate = new DateTime(2026, 12, 20),
            TotalAttachments = 32,
            TotalCorrespondences = 19,
            CasesByCategory = new Dictionary<string, int>
            {
                ["مشكلة فواتير"] = 12,
                ["عطل عداد"] = 8,
                ["خطأ قراءة"] = 5
            },
            CasesByYear = new Dictionary<int, int>
            {
                [2026] = 18,
                [2025] = 7
            }
        };

        using var stream = new MemoryStream();
        await _pdfService.GenerateStatisticsReportAsync(statistics, stream, "تقرير إحصائيات لوحة التحكم");
        AssertValidPdfBytes(stream.ToArray());

        var outputPath = Path.Combine(_tempDir, "dashboard_statistics_populated.pdf");
        await _pdfService.GenerateStatisticsReportAsync(statistics, outputPath, "تقرير إحصائيات لوحة التحكم");
        AssertValidPdfFile(outputPath);
    }

    [Fact]
    public async Task GenerateStatisticsReport_EmptyZeroStatistics_WritesValidPdfWithoutExceptions()
    {
        var emptyStatistics = new CaseStatistics
        {
            TotalCases = 0,
            NewCases = 0,
            InProgressCases = 0,
            SolvedCases = 0,
            ClosedCases = 0,
            ActiveCases = 0,
            CasesThisMonth = 0,
            CasesThisYear = 0,
            AverageResolutionTime = 0,
            MostCommonCategory = string.Empty,
            MostActiveEmployee = string.Empty,
            LastCaseDate = DateTime.MinValue,
            TotalAttachments = 0,
            TotalCorrespondences = 0,
            CasesByCategory = new Dictionary<string, int>(),
            CasesByYear = new Dictionary<int, int>()
        };

        using var stream = new MemoryStream();
        await _pdfService.GenerateStatisticsReportAsync(emptyStatistics, stream);
        AssertValidPdfBytes(stream.ToArray());

        var outputPath = Path.Combine(_tempDir, "dashboard_statistics_empty.pdf");
        await _pdfService.GenerateStatisticsReportAsync(emptyStatistics, outputPath);
        AssertValidPdfFile(outputPath);
    }

    [Fact]
    public async Task GetCaseStatisticsAsync_PopulatedAndEmptyDatabase_PopulatesBreakdownsAndGeneratesValidPdf()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        await using var context = new AppDbContext(options);
        await context.Database.EnsureCreatedAsync();

        var caseService = new CaseService(context);

        // Empty DB: must return zeros and empty dictionaries cleanly
        var emptyStats = await caseService.GetCaseStatisticsAsync();
        Assert.Equal(0, emptyStats.TotalCases);
        Assert.Empty(emptyStats.CasesByCategory);
        Assert.Empty(emptyStats.CasesByYear);
        Assert.Equal(DateTime.MinValue, emptyStats.LastCaseDate);

        using (var emptyPdfStream = new MemoryStream())
        {
            await _pdfService.GenerateStatisticsReportAsync(emptyStats, emptyPdfStream);
            AssertValidPdfBytes(emptyPdfStream.ToArray());
        }

        // Seed populated data across categories and years (plus an invalid DateTime.MinValue row)
        var cat1 = new IssueCategory { CategoryName = "فواتير اختبار", ColorCode = "#3498DB" };
        var cat2 = new IssueCategory { CategoryName = "عداد اختبار", ColorCode = "#E74C3C" };
        var emp = new Employee { Name = "سعيد علي", PerformanceNumber = "EMP-777", IsActive = true };
        context.IssueCategories.AddRange(cat1, cat2);
        context.Employees.Add(emp);
        await context.SaveChangesAsync();

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 1",
            CategoryId = cat1.Id,
            Category = cat1,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 2, 10),
            CreatedById = emp.Id,
            CreatedBy = emp
        }, emp.Id);

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 2",
            CategoryId = cat1.Id,
            Category = cat1,
            Status = CaseStatuses.Solved,
            CreatedDate = new DateTime(2026, 3, 1),
            SolvedDate = new DateTime(2026, 3, 5),
            CreatedById = emp.Id,
            CreatedBy = emp
        }, emp.Id);

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 3",
            CategoryId = cat2.Id,
            Category = cat2,
            Status = CaseStatuses.Closed,
            CreatedDate = new DateTime(2025, 11, 15),
            CreatedById = emp.Id,
            CreatedBy = emp
        }, emp.Id);

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل قديم بدون تاريخ",
            CategoryId = cat2.Id,
            Category = cat2,
            Status = CaseStatuses.InProgress,
            CreatedDate = DateTime.MinValue,
            CreatedById = emp.Id,
            CreatedBy = emp
        }, emp.Id);

        var stats = await caseService.GetCaseStatisticsAsync();
        Assert.Equal(4, stats.TotalCases);
        Assert.Equal(1, stats.NewCases);
        Assert.Equal(1, stats.InProgressCases);
        Assert.Equal(1, stats.SolvedCases);
        Assert.Equal(1, stats.ClosedCases);
        Assert.Equal(2, stats.ActiveCases);
        Assert.Equal(4.0, stats.AverageResolutionTime, precision: 2);
        Assert.Equal("سعيد علي", stats.MostActiveEmployee);
        Assert.Equal(2, stats.CasesByCategory["فواتير اختبار"]);
        Assert.Equal(2, stats.CasesByCategory["عداد اختبار"]);
        Assert.Equal(2, stats.CasesByYear[2026]);
        Assert.Equal(1, stats.CasesByYear[2025]);
        Assert.DoesNotContain(1, stats.CasesByYear.Keys);

        using var populatedPdfStream = new MemoryStream();
        await _pdfService.GenerateStatisticsReportAsync(stats, populatedPdfStream);
        AssertValidPdfBytes(populatedPdfStream.ToArray());
    }

    [Fact]
    public async Task Constructor_DoesNotEagerlyLoadFonts_AndMissingFontsThrowsClearArabicErrorOnlyOnGenerate()
    {
        var missingFontsDir = Path.Combine(_tempDir, "nonexistent_fonts");

        // Constructor MUST NOT throw when fonts directory is missing (protects startup/login/DashboardWindow)
        var lazyService = new PdfReportService(missingFontsDir);

        var outputPath = Path.Combine(_tempDir, "should_not_exist.pdf");
        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            lazyService.GenerateSingleCaseReportAsync(CreateSampleCase(), outputPath));

        Assert.Contains("تعذر العثور على ملف الخط العربي", ex.Message);
        Assert.False(File.Exists(outputPath));
        Assert.Empty(Directory.GetFiles(_tempDir, "*.tmp"));
    }

    [Fact]
    public async Task GenerateReportToFile_WritesAtomicallyAndLeavesNoTempFiles()
    {
        var atomicDir = Path.Combine(_tempDir, "atomic_pdf");
        Directory.CreateDirectory(atomicDir);
        var outputPath = Path.Combine(atomicDir, "atomic_case.pdf");

        var sampleCase = CreateSampleCase(id: 301);
        await _pdfService.GenerateSingleCaseReportAsync(sampleCase, outputPath);
        AssertValidPdfFile(outputPath);
        Assert.Empty(Directory.GetFiles(atomicDir, "*.tmp"));

        // Re-exporting over an existing target file replaces atomically without leftover .tmp files
        sampleCase.CustomerName = "العميل بعد التحديث";
        await _pdfService.GenerateSingleCaseReportAsync(sampleCase, outputPath);
        AssertValidPdfFile(outputPath);
        Assert.Empty(Directory.GetFiles(atomicDir, "*.tmp"));
    }

    private static void AssertValidPdfFile(string path)
    {
        Assert.True(File.Exists(path), $"Expected PDF file at {path}");
        var bytes = File.ReadAllBytes(path);
        AssertValidPdfBytes(bytes);
    }

    private static void AssertValidPdfBytes(byte[] bytes)
    {
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 100, $"Generated PDF is unexpectedly small ({bytes.Length} bytes)");

        // Valid PDF header: %PDF-
        var header = Encoding.ASCII.GetString(bytes, 0, 5);
        Assert.Equal("%PDF-", header);

        // Valid PDF EOF marker near end of stream
        int tailLength = Math.Min(bytes.Length, 64);
        var tail = Encoding.ASCII.GetString(bytes, bytes.Length - tailLength, tailLength);
        Assert.Contains("%%EOF", tail);
    }

    private static Case CreateSampleCase(
        int id = 1,
        string customerName = "أحمد محمود علي",
        string? subscriberNumber = "01091515010100",
        string status = CaseStatuses.InProgress,
        decimal? debtAmount = 450.75m,
        string? problemDescription = "ارتفاع غير مبرر في فاتورة الشهر الأخير.",
        string? actionsTaken = "تم فحص العداد وتسجيل القراءة الجديدة.",
        bool includeRelated = true)
    {
        var category = new IssueCategory { Id = 1, CategoryName = "مشكلة فواتير", ColorCode = "#3498DB" };
        var creator = new Employee { Id = 1, Name = "كريم علي", PerformanceNumber = "EMP-001", IsActive = true };
        var modifier = new Employee { Id = 2, Name = "منى حسن", PerformanceNumber = "EMP-002", IsActive = true };

        var caseObj = new Case
        {
            Id = id,
            CustomerName = customerName,
            SubscriberNumber = subscriberNumber,
            Phone = "01001234567",
            Address = "15 شارع التحرير - الدقي - الجيزة",
            CategoryId = category.Id,
            Category = category,
            Status = status,
            ProblemDescription = problemDescription,
            ActionsTaken = actionsTaken,
            LastMeterReading = 1524.5m,
            LastReadingDate = new DateTime(2026, 3, 1),
            DebtAmount = debtAmount,
            ReceivedDate = new DateTime(2026, 3, 5),
            CreatedDate = new DateTime(2026, 3, 5, 9, 15, 0),
            CreatedById = creator.Id,
            CreatedBy = creator,
            ModifiedDate = new DateTime(2026, 3, 8, 13, 45, 0),
            ModifiedById = modifier.Id,
            ModifiedBy = modifier
        };

        if (includeRelated)
        {
            caseObj.Correspondences.Add(new Correspondence
            {
                Id = 10,
                CaseId = id,
                Case = caseObj,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0001",
                Sender = "الإدارة التجارية",
                MessageContent = "برجاء مراجعة آخر ثلاث فواتير وإفادتنا بالنتيجة.",
                SentDate = new DateTime(2026, 3, 6, 12, 0, 0),
                CreatedById = creator.Id,
                CreatedBy = creator
            });

            caseObj.Attachments.Add(new Attachment
            {
                Id = 20,
                CaseId = id,
                Case = caseObj,
                FileName = "صورة_الفاتورة.pdf",
                FilePath = @"C:\Attachments\Case_1\صورة_الفاتورة.pdf",
                FileType = ".pdf",
                FileSize = 245_760,
                Description = "صورة فاتورة شهر مارس",
                UploadDate = new DateTime(2026, 3, 5, 10, 0, 0),
                UploadedById = creator.Id,
                UploadedBy = creator
            });
        }

        return caseObj;
    }
}
