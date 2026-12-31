using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.ViewModels;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint30AWordAndExcelOutputsTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint30AWordAndExcelOutputsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30a_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                // Clear read-only attributes on any test template fixtures before cleanup
                foreach (var file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }

                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);
    }

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CustomerIssuesManager.sln.");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (caught != null)
        {
            throw new Xunit.Sdk.XunitException($"STA WPF test failed: {caught}");
        }
    }

    private async Task<(
        TestDbContextFactory Factory,
        CurrentUserSession Session,
        CaseService CaseService,
        CorrespondenceService CorrespondenceService,
        CaseExportService ExportService,
        FileManagerService FileManager,
        Employee Admin,
        IssueCategory Category)> CreateIsolatedEnvAsync(FakeTimeProvider timeProvider)
    {
        var dbPath = Path.Combine(_tempRoot, $"s30a_{Guid.NewGuid():N}.db");
        var attachmentsDir = Path.Combine(_tempRoot, $"att_{Guid.NewGuid():N}");
        Directory.CreateDirectory(attachmentsDir);

        var factory = new TestDbContextFactory(dbPath);
        Employee admin;
        IssueCategory category;

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            await ctx.SaveChangesAsync();
            category = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider: timeProvider);
        var correspondenceService = new CorrespondenceService(factory, session, loggingService: null, timeProvider: timeProvider);
        var exportService = new CaseExportService(factory, session, timeProvider: timeProvider);
        var statsService = new CaseStatisticsService(factory, timeProvider: timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, loggingService: null, timeProvider: timeProvider);
        var caseService = new CaseService(
            factory,
            fileManager,
            session,
            correspondenceService,
            exportService,
            statsService,
            recycleBinService,
            loggingService: null,
            timeProvider: timeProvider);

        return (factory, session, caseService, correspondenceService, exportService, fileManager, admin, category);
    }

    private static string ExtractAllWordText(WordprocessingDocument doc)
    {
        var sb = new StringBuilder();
        var main = doc.MainDocumentPart!;
        foreach (var header in main.HeaderParts)
        {
            sb.AppendLine(header.Header?.InnerText ?? string.Empty);
        }

        sb.AppendLine(main.Document?.Body?.InnerText ?? string.Empty);

        foreach (var footer in main.FooterParts)
        {
            sb.AppendLine(footer.Footer?.InnerText ?? string.Empty);
        }

        return sb.ToString();
    }

    private static Case BuildRichSampleCase(
        int id = 10,
        string caseNumber = "2026-08-0042",
        string customerName = "محمود عبد الرحمن",
        string subscriberNumber = "01091515010100",
        string status = CaseStatuses.InProgress,
        string priority = CasePriorities.Urgent,
        string categoryName = "فواتير",
        string? responsibleName = "سارة حسن")
    {
        var creator = new Employee { Id = 1, Name = "أحمد المدير", PerformanceNumber = "ADM-01", IsActive = true };
        var responsible = responsibleName == null
            ? null
            : new Employee { Id = 2, Name = responsibleName, PerformanceNumber = "EMP-02", IsActive = true };
        var category = new IssueCategory { Id = 1, CategoryName = categoryName };

        return new Case
        {
            Id = id,
            CaseNumber = caseNumber,
            CustomerName = customerName,
            SubscriberNumber = subscriberNumber,
            Title = "ارتفاع غير معتاد في فاتورة الاستهلاك",
            Phone = "01001234567",
            Address = "15 شارع النيل — الدقي",
            CategoryId = category.Id,
            Category = category,
            Status = status,
            Priority = priority,
            ProblemDescription = "يشتكي العميل من ارتفاع قيمة الفاتورة للشهر الحالي مقارنة بالمتوسط المعتاد.",
            ActionsTaken = "تم تكليف فني المعاينة بمراجعة قراءة العداد والتحقق من التسريب.",
            LastMeterReading = 1842.5m,
            LastReadingDate = new DateTime(2026, 8, 10),
            DebtAmount = 450.25m,
            ReceivedDate = new DateTime(2026, 8, 12),
            CreatedDate = new DateTime(2026, 8, 12, 9, 30, 0),
            CreatedById = creator.Id,
            CreatedBy = creator,
            ResponsibleEmployeeId = responsible?.Id,
            ResponsibleEmployee = responsible,
            Correspondences = new List<Correspondence>
            {
                new Correspondence
                {
                    Id = 1,
                    CaseId = id,
                    CaseSequenceNumber = 1,
                    YearlySequenceNumber = "2026-0015",
                    Sender = "إدارة خدمة العملاء",
                    Receiver = "الإدارة الفنية",
                    Subject = "طلب معاينة عداد",
                    MessageContent = "يرجى فحص العداد وإرسال تقرير القراءة الفعلية.",
                    SentDate = new DateTime(2026, 8, 13, 10, 0, 0),
                    RequiresReply = true,
                    ExpectedReplyDate = new DateTime(2026, 8, 20),
                    CreatedById = creator.Id,
                    CreatedBy = creator
                }
            },
            Attachments = new List<Attachment>
            {
                new Attachment
                {
                    Id = 1,
                    CaseId = id,
                    FileName = "صورة_العداد.pdf",
                    FilePath = "Case_10/صورة_العداد.pdf",
                    FileType = "PDF",
                    FileSize = 2048,
                    Description = "صورة قراءة العداد",
                    UploadDate = new DateTime(2026, 8, 12, 10, 0, 0),
                    UploadedById = creator.Id,
                    UploadedBy = creator
                }
            }
        };
    }

    // =========================================================================
    // T19 — Schema, 17 Migrations, WPF-Free Core & OpenXml Pinning
    // =========================================================================

    [Fact]
    public async Task T19_CoreStaysWpfFree_17MigrationsUntouched_ZeroPendingModelChanges_AndNoticeUpdated()
    {
        var repoRoot = ResolveRepoRoot();
        var coreCsproj = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj"));
        Assert.DoesNotContain("<UseWPF>", coreCsproj, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Include=\"DocumentFormat.OpenXml\" Version=\"3.1.1\"", coreCsproj, StringComparison.Ordinal);

        var notice = File.ReadAllText(Path.Combine(repoRoot, "NOTICE"));
        Assert.Contains("DocumentFormat.OpenXml", notice, StringComparison.Ordinal);
        Assert.DoesNotContain("Planned — Stage 4", notice, StringComparison.Ordinal);

        var migrationsDir = Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Migrations");
        var migrationFiles = Directory.GetFiles(migrationsDir, "*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
                     && !f.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(18, migrationFiles.Count);

        foreach (var newCoreFile in new[]
        {
            "WordRtlDocumentBuilder.cs",
            "WordExportService.cs",
            "WordTemplateService.cs",
            "CaseDossierExportService.cs"
        })
        {
            var src = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", newCoreFile));
            Assert.DoesNotContain("using System.Windows", src, StringComparison.Ordinal);
            Assert.DoesNotContain("MessageBox.Show", src, StringComparison.Ordinal);
        }

        // Verify zero PendingModelChangesWarning on isolated DB
        var dbPath = Path.Combine(_tempRoot, "model_check.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        await using var ctx = new AppDbContext(options);
        Assert.False(ctx.Database.HasPendingModelChanges());
        await ctx.Database.MigrateAsync();
        Assert.Equal(18, (await ctx.Database.GetAppliedMigrationsAsync()).Count());
    }

    // =========================================================================
    // T23 — Editable Arabic RTL Word Outputs (.docx) & Split-Run Templates
    // =========================================================================

    [Fact]
    public async Task T23_WordComplaintCard_GeneratesValidArabicRtlDocxWithVerbatimSubscriberAndDynamicFooter()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 11, 45, 0, TimeSpan.Zero));
        var service = new WordExportService(fakeTime);
        var sample = BuildRichSampleCase();
        var outputPath = Path.Combine(_tempRoot, "complaint_card.docx");

        var savedPath = await service.ExportCaseCardToWordAsync(sample, outputPath);
        Assert.Equal(outputPath, savedPath);
        Assert.True(File.Exists(outputPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        using var doc = WordprocessingDocument.Open(outputPath, isEditable: false);
        var main = doc.MainDocumentPart!;
        var body = main.Document.Body!;

        // RTL section, paragraphs, Arabic runs, LTR isolation, and RTL tables
        Assert.NotNull(body.Descendants<SectionProperties>().First().GetFirstChild<BiDi>());
        Assert.Contains(body.Descendants<ParagraphProperties>(), p => p.GetFirstChild<BiDi>() != null);
        Assert.Contains(body.Descendants<RunProperties>(), r => r.GetFirstChild<RightToLeftText>() is { Val: null } or { Val.Value: true });
        Assert.Contains(body.Descendants<RunProperties>(), r => r.GetFirstChild<RightToLeftText>() is { Val.Value: false });
        Assert.Contains(body.Descendants<RunFonts>(), f => string.Equals(f.ComplexScript?.Value, "Segoe UI", StringComparison.Ordinal));

        var tables = body.Descendants<Table>().ToList();
        Assert.True(tables.Count >= 3); // Metadata + Correspondences + Attachments
        Assert.All(tables, tbl => Assert.NotNull(tbl.GetFirstChild<TableProperties>()?.GetFirstChild<BiDiVisual>()));
        Assert.Contains(body.Descendants<TableRowProperties>(), tr => tr.GetFirstChild<TableHeader>() != null);
        Assert.All(body.Descendants<TableRow>(), row => Assert.NotNull(row.GetFirstChild<TableRowProperties>()?.GetFirstChild<CantSplit>()));

        // Dynamic PAGE / NUMPAGES footer fields
        var fieldCodes = main.FooterParts.SelectMany(fp => fp.Footer.Descendants<FieldCode>()).Select(fc => fc.Text.Trim()).ToList();
        Assert.Contains("PAGE", fieldCodes);
        Assert.Contains("NUMPAGES", fieldCodes);

        // Terminology & verbatim SubscriberNumber
        var allText = ExtractAllWordText(doc);
        Assert.Contains("بطاقة شكوى", allText);
        Assert.Contains("01/09/15/15/01/01/00", allText);
        Assert.Contains("2026-08-0042", allText);
        Assert.Contains("2026/08/12", allText);
        Assert.Contains("2026-0015", allText);
        Assert.Contains("صورة_العداد.pdf", allText);
        Assert.DoesNotContain("قضية", allText);
        Assert.DoesNotContain("قضايا", allText);
    }

    [Fact]
    public async Task T23_WordManagementSummary_IncludesFiltersKpisBreakdownsAndZeroLegacyTerms()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 11, 45, 0, TimeSpan.Zero));
        var service = new WordExportService(fakeTime);

        var cases = new List<Case>
        {
            BuildRichSampleCase(id: 1, caseNumber: "2026-08-0001", status: CaseStatuses.New, priority: CasePriorities.Urgent, categoryName: "فواتير"),
            BuildRichSampleCase(id: 2, caseNumber: "2026-08-0002", status: CaseStatuses.Solved, priority: CasePriorities.Normal, categoryName: "عدادات")
        };
        var stats = new CaseStatistics
        {
            TotalCases = 2,
            NewCases = 1,
            SolvedCases = 1,
            ActiveCases = 1,
            PendingReplyCorrespondencesCount = 3,
            OverdueExpectedReplyCorrespondencesCount = 1,
            AverageResolutionTime = 4.5
        };

        var outputPath = Path.Combine(_tempRoot, "management_summary.docx");
        await service.ExportManagementSummaryToWordAsync(
            cases,
            outputPath,
            reportTitle: "الملخص الإداري للشكاوى",
            filterSummary: "الحالة: الكل | الأولوية: الكل",
            statistics: stats);

        Assert.True(File.Exists(outputPath));
        using var doc = WordprocessingDocument.Open(outputPath, isEditable: false);
        var body = doc.MainDocumentPart!.Document.Body!;

        Assert.All(body.Descendants<Table>(), t => Assert.NotNull(t.GetFirstChild<TableProperties>()?.GetFirstChild<BiDiVisual>()));
        Assert.Contains(body.Descendants<TableRowProperties>(), tr => tr.GetFirstChild<TableHeader>() != null);

        var allText = ExtractAllWordText(doc);
        Assert.Contains("الملخص الإداري للشكاوى", allText);
        Assert.Contains("الحالة: الكل | الأولوية: الكل", allText);
        Assert.Contains("2026-08-0001", allText);
        Assert.Contains("2026-08-0002", allText);
        Assert.Contains("المراسلات بانتظار الرد", allText);
        Assert.DoesNotContain("قضية", allText);
        Assert.DoesNotContain("قضايا", allText);
    }

    [Fact]
    public async Task T23_WordTemplateService_SeedsStandardAndPortableTemplates_ReplacesSplitRunsReadOnlyAndAutoLogs()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 12, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvAsync(fakeTime);

        // 1. Verify TemplatesPath seeding in both Standard Mode and Portable Mode
        var stdBase = Path.Combine(_tempRoot, "std_base");
        var stdLocal = Path.Combine(_tempRoot, "std_local");
        var portBase = Path.Combine(_tempRoot, "port_base");
        Directory.CreateDirectory(stdBase);
        Directory.CreateDirectory(stdLocal);
        Directory.CreateDirectory(portBase);
        File.WriteAllText(Path.Combine(portBase, DatabasePathResolver.PortableModeMarkerFileName), "portable");

        using (DatabasePathResolver.UseTestPathOverrides(stdBase, stdLocal))
        {
            var stdSvc = new WordTemplateService(env.CaseService, env.CorrespondenceService, env.FileManager, env.Session, fakeTime);
            var templates = stdSvc.GetAvailableTemplates();
            Assert.Equal(3, templates.Count);
            Assert.StartsWith(stdLocal, stdSvc.GetTemplatesDirectory(), StringComparison.OrdinalIgnoreCase);
        }

        using (DatabasePathResolver.UseTestPathOverrides(portBase, stdLocal))
        {
            var portSvc = new WordTemplateService(env.CaseService, env.CorrespondenceService, env.FileManager, env.Session, fakeTime);
            var templates = portSvc.GetAvailableTemplates();
            Assert.Equal(3, templates.Count);
            Assert.StartsWith(portBase, portSvc.GetTemplatesDirectory(), StringComparison.OrdinalIgnoreCase);
        }

        // 2. Create real persisted complaint for auto-correspondence + auto-attachment test
        var created = await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "طارق محمود",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Title = "فحص تسريب غاز بالمدخل",
            Phone = "01099887766",
            Address = "شارع الجامعة — الجيزة",
            ProblemDescription = "وجود رائحة غاز خفيفة بجوار العداد",
            ActionsTaken = "تم إرسال فرقة الطوارئ",
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2026, 8, 10)
        }, env.Admin.Id);
        var fullCase = await env.CaseService.GetCaseByIdAsync(created.Id);

        // 3. Build a deliberately split-run .docx template (body, table, header, footer) & mark ReadOnly
        var customTemplatesDir = Path.Combine(_tempRoot, "custom_templates");
        Directory.CreateDirectory(customTemplatesDir);
        var splitTemplatePath = Path.Combine(customTemplatesDir, "قالب_مقسم.docx");

        using (var tplDoc = WordprocessingDocument.Create(splitTemplatePath, WordprocessingDocumentType.Document))
        {
            var mainPart = tplDoc.AddMainDocumentPart();
            mainPart.Document = new Document();
            var body = mainPart.Document.AppendChild(new Body());

            // Header with split {{ComplaintSubject}}
            var hdrPart = mainPart.AddNewPart<HeaderPart>();
            var hdrRelId = mainPart.GetIdOfPart(hdrPart);
            hdrPart.Header = new Header(
                new Paragraph(
                    new ParagraphProperties(new BiDi()),
                    WordRtlDocumentBuilder.CreateRun("الموضوع: "),
                    WordRtlDocumentBuilder.CreateRun("{{Complaint", isLtr: true),
                    WordRtlDocumentBuilder.CreateRun("Subject}}", isLtr: true)));
            hdrPart.Header.Save();

            // Footer with split {{CaseNumber}}
            var ftrPart = mainPart.AddNewPart<FooterPart>();
            var ftrRelId = mainPart.GetIdOfPart(ftrPart);
            ftrPart.Footer = new Footer(
                new Paragraph(
                    new ParagraphProperties(new BiDi()),
                    WordRtlDocumentBuilder.CreateRun("رقم الشكوى: "),
                    WordRtlDocumentBuilder.CreateRun("{{", isLtr: true),
                    WordRtlDocumentBuilder.CreateRun("Case", isLtr: true),
                    WordRtlDocumentBuilder.CreateRun("Number}}", isLtr: true)));
            ftrPart.Footer.Save();

            // Body paragraph with split {{SubscriberName}} and unresolved {{UnknownToken}}
            body.AppendChild(new Paragraph(
                new ParagraphProperties(new BiDi()),
                WordRtlDocumentBuilder.CreateRun("السيد / "),
                WordRtlDocumentBuilder.CreateRun("{{", isLtr: true),
                WordRtlDocumentBuilder.CreateRun("Subscriber", isLtr: true),
                WordRtlDocumentBuilder.CreateRun("Name", isLtr: true),
                WordRtlDocumentBuilder.CreateRun("}} المحترم — "),
                WordRtlDocumentBuilder.CreateRun("{{UnknownToken}}", isLtr: true)));

            // RTL Table cell with split {{SubscriberNumber}}
            var tbl = WordRtlDocumentBuilder.CreateRtlTable();
            var cell = new TableCell(
                new Paragraph(
                    new ParagraphProperties(new BiDi()),
                    WordRtlDocumentBuilder.CreateRun("رقم المشترك: "),
                    WordRtlDocumentBuilder.CreateRun("{{Sub", isLtr: true),
                    WordRtlDocumentBuilder.CreateRun("scriber", isLtr: true),
                    WordRtlDocumentBuilder.CreateRun("Number}}", isLtr: true)));
            tbl.AppendChild(WordRtlDocumentBuilder.CreateTableRow(false, cell));
            body.AppendChild(tbl);

            body.AppendChild(WordRtlDocumentBuilder.CreateSectionProperties(hdrRelId, ftrRelId, landscape: false));
            tplDoc.Save();
        }

        var originalTemplateBytes = await File.ReadAllBytesAsync(splitTemplatePath);
        File.SetAttributes(splitTemplatePath, FileAttributes.ReadOnly);

        var templateService = new WordTemplateService(
            env.CaseService,
            env.CorrespondenceService,
            env.FileManager,
            env.Session,
            fakeTime,
            customTemplatesDir);

        var outputLetterPath = Path.Combine(_tempRoot, "generated_letter.docx");
        var result = await templateService.GenerateLetterFromTemplateAsync(
            splitTemplatePath,
            fullCase,
            outputLetterPath,
            new WordLetterGenerationOptions
            {
                LogAsOutgoingCorrespondence = true,
                AttachToComplaint = true,
                Receiver = "طارق محمود",
                CorrespondenceSubject = "رد رسمي على شكوى تسريب",
                RequiresReply = true,
                ExpectedReplyDate = new DateTime(2026, 8, 25),
                AuthorEmployeeId = env.Admin.Id,
                ActorEmployeeId = env.Admin.Id
            });

        // Verify source template was NEVER mutated
        Assert.Equal(originalTemplateBytes, await File.ReadAllBytesAsync(splitTemplatePath));

        // Verify replacements across body, table, header, footer + unresolved tracking
        Assert.Equal(4, result.ReplacedPlaceholderCount);
        Assert.Single(result.UnresolvedPlaceholders);
        Assert.Equal("{{UnknownToken}}", result.UnresolvedPlaceholders[0]);

        using (var generatedDoc = WordprocessingDocument.Open(outputLetterPath, isEditable: false))
        {
            var text = ExtractAllWordText(generatedDoc);
            Assert.Contains("طارق محمود", text);
            Assert.Contains("01/09/15/15/01/01/00", text);
            Assert.Contains("فحص تسريب غاز بالمدخل", text);
            Assert.Contains(fullCase.CaseNumber!, text);
            Assert.DoesNotContain("{{SubscriberName}}", text);
            Assert.DoesNotContain("{{SubscriberNumber}}", text);
            Assert.DoesNotContain("{{ComplaintSubject}}", text);
            Assert.DoesNotContain("{{CaseNumber}}", text);
            Assert.Contains("{{UnknownToken}}", text);
            Assert.DoesNotContain("قضية", text);
        }

        // Verify automatic outgoing correspondence + attachment + audit trail
        Assert.NotNull(result.LoggedCorrespondence);
        Assert.False(string.IsNullOrWhiteSpace(result.LoggedCorrespondence!.YearlySequenceNumber));
        Assert.NotNull(result.AddedAttachment);

        var reloadedCase = await env.CaseService.GetCaseByIdAsync(fullCase.Id);
        Assert.Single(reloadedCase.Correspondences);
        Assert.Single(reloadedCase.Attachments);
        Assert.True(File.Exists(env.FileManager.ResolveAttachmentPath(reloadedCase.Attachments.First().FilePath)));

        // Verify corrupt template fails cleanly with clear Arabic error and no stray .tmp files
        var corruptPath = Path.Combine(customTemplatesDir, "تالف.docx");
        await File.WriteAllTextAsync(corruptPath, "not-a-valid-zip-docx");
        var corruptOutDir = Path.Combine(_tempRoot, "corrupt_out");
        Directory.CreateDirectory(corruptOutDir);
        var corruptEx = await Assert.ThrowsAsync<InvalidDataException>(() =>
            templateService.GenerateLetterFromTemplateAsync(corruptPath, fullCase, Path.Combine(corruptOutDir, "out.docx")));
        Assert.Contains("تالف", corruptEx.Message);
        Assert.Empty(Directory.GetFiles(corruptOutDir, "*.tmp"));
    }

    // =========================================================================
    // T24 — 1-Click Complaint Dossier Export (Atomic ZIP)
    // =========================================================================

    [Fact]
    public async Task T24_CaseDossierExport_PackagesWordExcelAndSafeAttachments_HandlesMissingAndBlocksSecrets()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 14, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvAsync(fakeTime);
        var wordService = new WordExportService(fakeTime);
        var dossierService = new CaseDossierExportService(
            env.CaseService,
            wordService,
            env.FileManager,
            env.Session,
            fakeTime);

        var dirA = Path.Combine(_tempRoot, "att_src_a");
        var dirB = Path.Combine(_tempRoot, "att_src_b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var fileA = Path.Combine(dirA, "report.pdf");
        var fileB = Path.Combine(dirB, "report.pdf");
        var blockedDb = Path.Combine(dirA, "CustomerIssues.db");
        var blockedSettings = Path.Combine(dirA, "settings.json");
        await File.WriteAllTextAsync(fileA, "PDF-CONTENT-A");
        await File.WriteAllTextAsync(fileB, "PDF-CONTENT-B");
        await File.WriteAllTextAsync(blockedDb, "SQLITE-SECRET");
        await File.WriteAllTextAsync(blockedSettings, "{\"secret\":true}");

        var sample = BuildRichSampleCase(id: 55, caseNumber: "2026-08-0055");
        sample.Correspondences.Add(new Correspondence
        {
            Id = 2,
            CaseId = 55,
            CaseSequenceNumber = 2,
            YearlySequenceNumber = "2026-0099",
            Sender = "=CMD|' /C calc'!A0",
            Receiver = "+201001234567",
            Subject = "@ALERT",
            MessageContent = "-2+3 اختبار حماية الحقن",
            SentDate = new DateTime(2026, 8, 14),
            CreatedById = 1
        });
        sample.Attachments = new List<Attachment>
        {
            new Attachment { Id = 1, CaseId = 55, FileName = "report.pdf", FilePath = fileA },
            new Attachment { Id = 2, CaseId = 55, FileName = "report.pdf", FilePath = fileB }, // duplicate filename collision
            new Attachment { Id = 3, CaseId = 55, FileName = "missing_scan.jpg", FilePath = Path.Combine(dirA, "does_not_exist.jpg") },
            new Attachment { Id = 4, CaseId = 55, FileName = "CustomerIssues.db", FilePath = blockedDb },
            new Attachment { Id = 5, CaseId = 55, FileName = "settings.json", FilePath = blockedSettings }
        };

        var outDir = Path.Combine(_tempRoot, "dossier_out");
        Directory.CreateDirectory(outDir);
        var zipPath = Path.Combine(outDir, "dossier_55.zip");

        var result = await dossierService.ExportCaseDossierToZipAsync(sample, zipPath);

        Assert.True(File.Exists(zipPath));
        Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
        Assert.Equal(2, result.ExportedAttachmentsCount);
        Assert.Equal(5, result.TotalLinkedAttachmentsCount);
        Assert.Single(result.MissingOrUnreadableAttachments);
        Assert.Equal(2, result.SkippedBlockedFiles.Count);
        Assert.True(result.HasWarnings);

        using var zip = ZipFile.OpenRead(zipPath);
        var entryNames = zip.Entries.Select(e => e.FullName).ToList();

        // All entries normalized with forward slashes & zero path traversal or secrets
        Assert.All(entryNames, name =>
        {
            Assert.DoesNotContain("\\", name);
            Assert.DoesNotContain("..", name);
            Assert.DoesNotContain(".db", name, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("settings.json", name, StringComparison.OrdinalIgnoreCase);
        });

        Assert.Contains("Attachments/report.pdf", entryNames);
        Assert.Contains("Attachments/report_1.pdf", entryNames);

        // Verify Word card inside ZIP
        var wordEntry = Assert.Single(zip.Entries, e => e.FullName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase));
        var extractedWord = Path.Combine(_tempRoot, "extracted_card.docx");
        wordEntry.ExtractToFile(extractedWord, overwrite: true);
        using (var wdoc = WordprocessingDocument.Open(extractedWord, false))
        {
            var text = ExtractAllWordText(wdoc);
            Assert.Contains("2026-08-0055", text);
            Assert.DoesNotContain("قضية", text);
        }

        // Verify Correspondences Excel inside ZIP (RTL + Formula-Injection Protection)
        var excelEntry = Assert.Single(zip.Entries, e => e.FullName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
        var extractedExcel = Path.Combine(_tempRoot, "extracted_corr.xlsx");
        excelEntry.ExtractToFile(extractedExcel, overwrite: true);
        using (var wb = new XLWorkbook(extractedExcel))
        {
            var ws = wb.Worksheets.First();
            Assert.True(ws.RightToLeft);
            var senderCell = ws.Cell(3, 5); // 2nd correspondence row (sent 2026-08-14)
            Assert.False(senderCell.HasFormula);
            Assert.Equal("=CMD|' /C calc'!A0", senderCell.GetString());
            Assert.True(senderCell.Style.IncludeQuotePrefix);
        }

        // Verify Arabic manifest reports missing attachment & blocked files
        var manifestEntry = Assert.Single(zip.Entries, e => e.FullName == "ملخص_حزمة_الشكوى.txt");
        using var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8);
        var manifestText = await reader.ReadToEndAsync();
        Assert.Contains("missing_scan.jpg", manifestText);
        Assert.Contains("CustomerIssues.db", manifestText);
        Assert.Contains("settings.json", manifestText);

        // Verify pre-cancelled export throws OperationCanceledException and leaves zero .tmp files
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            dossierService.ExportCaseDossierToZipAsync(sample, Path.Combine(outDir, "cancelled.zip"), cancellationToken: cts.Token));
        Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
    }

    // =========================================================================
    // T25 — Upgraded Excel Workbook (KPI Summary Sheet + Formatted Details Sheet)
    // =========================================================================

    [Fact]
    public async Task T25_ExcelKpiWorkbook_HasRtlLiveFormulasEmptySafetyAndFormulaInjectionProtectionOnBothSheets()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 15, 10, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvAsync(fakeTime);

        var cases = new List<Case>
        {
            BuildRichSampleCase(
                id: 1,
                caseNumber: "2026-08-0001",
                customerName: "=SUM(A1)",
                status: CaseStatuses.New,
                priority: CasePriorities.Urgent,
                categoryName: "=EVIL_CAT",
                responsibleName: "+EVIL_EMP"),
            BuildRichSampleCase(
                id: 2,
                caseNumber: "2026-08-0002",
                customerName: "\t=HYPERLINK(\"http://bad\")",
                status: CaseStatuses.InProgress,
                priority: CasePriorities.Medium,
                categoryName: "فواتير",
                responsibleName: "سارة حسن"),
            BuildRichSampleCase(
                id: 3,
                caseNumber: "2026-08-0003",
                customerName: "-2+3",
                status: CaseStatuses.Solved,
                priority: CasePriorities.Normal,
                categoryName: "فواتير",
                responsibleName: "سارة حسن"),
            BuildRichSampleCase(
                id: 4,
                caseNumber: "2026-08-0004",
                customerName: "@SUM(1,2)",
                status: CaseStatuses.Closed,
                priority: CasePriorities.Normal,
                categoryName: "عدادات",
                responsibleName: null)
        };
        cases[0].Phone = "+201001234567";
        cases[1].Title = "\r+INJECT";

        var xlsxPath = Path.Combine(_tempRoot, "kpi_workbook.xlsx");
        await env.ExportService.ExportCasesWorkbookWithKpiAsync(
            cases,
            xlsxPath,
            reportTitle: "ملخص مؤشرات الشكاوى",
            filterSummary: "جميع الشكاوى");

        Assert.True(File.Exists(xlsxPath));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        using (var wb = new XLWorkbook(xlsxPath))
        {
            Assert.Equal(2, wb.Worksheets.Count);

            var kpiSheet = wb.Worksheet(1);
            var detailsSheet = wb.Worksheet(2);

            Assert.Equal(CaseExportService.KpiSummarySheetName, kpiSheet.Name);
            Assert.Equal(CaseExportService.KpiDetailsSheetName, detailsSheet.Name);
            Assert.True(kpiSheet.RightToLeft);
            Assert.True(detailsSheet.RightToLeft);

            // Sheet 1: Verify live canonical English formulas (COUNTIF / SUM) and evaluated values
            var formulaCells = kpiSheet.CellsUsed(c => c.HasFormula).ToList();
            Assert.NotEmpty(formulaCells);
            Assert.Contains(formulaCells, c => c.FormulaA1.Contains("COUNTIF(", StringComparison.Ordinal));
            Assert.Contains(formulaCells, c => c.FormulaA1.Contains("SUM(", StringComparison.Ordinal));

            // Status counts on Sheet 1 (rows 7..10 = New, InProgress, Solved, Closed; row 11 = Total)
            Assert.Equal(CaseStatuses.New, kpiSheet.Cell(7, 1).GetString());
            Assert.Equal(1d, kpiSheet.Cell(7, 2).GetDouble());
            Assert.Equal(1d, kpiSheet.Cell(8, 2).GetDouble());
            Assert.Equal(1d, kpiSheet.Cell(9, 2).GetDouble());
            Assert.Equal(1d, kpiSheet.Cell(10, 2).GetDouble());
            Assert.Equal(4d, kpiSheet.Cell(11, 2).GetDouble()); // Total = 4
            Assert.Equal(2d, kpiSheet.Cell(12, 2).GetDouble()); // Active = 2
            Assert.Equal(2d, kpiSheet.Cell(13, 2).GetDouble()); // Solved+Closed = 2

            // Sheet 1: Verify user-supplied formula-trigger category & employee labels are neutralized (NEVER executed as formulas!)
            var evilCatCell = Assert.Single(kpiSheet.CellsUsed(), c => c.GetString() == "=EVIL_CAT");
            Assert.False(evilCatCell.HasFormula);
            Assert.True(evilCatCell.Style.IncludeQuotePrefix);
            Assert.Equal("@", evilCatCell.Style.NumberFormat.Format);
            Assert.Equal(1d, kpiSheet.Cell(evilCatCell.Address.RowNumber, 2).GetDouble());

            var evilEmpCell = Assert.Single(kpiSheet.CellsUsed(), c => c.GetString() == "+EVIL_EMP");
            Assert.False(evilEmpCell.HasFormula);
            Assert.True(evilEmpCell.Style.IncludeQuotePrefix);
            Assert.Equal("@", evilEmpCell.Style.NumberFormat.Format);
            Assert.Equal(1d, kpiSheet.Cell(evilEmpCell.Address.RowNumber, 2).GetDouble());

            // Sheet 2: Verify locked Arabic «شكوى» headers (zero «قضية»/«مشكلة»), AutoFilter, yyyy/MM/dd dates, WrapText, and Formula-Injection neutralization
            var headers = Enumerable.Range(1, 21).Select(col => detailsSheet.Cell(1, col).GetString()).ToList();
            Assert.All(headers, h =>
            {
                Assert.DoesNotContain("قضية", h);
                Assert.DoesNotContain("مشكلة", h);
            });
            Assert.Contains("موضوع الشكوى", headers);
            Assert.Contains("عنوان السكن", headers);
            Assert.True(detailsSheet.AutoFilter.IsEnabled);
            Assert.Equal("2026/08/12", detailsSheet.Cell(2, 13).GetString()); // ReceivedDate yyyy/MM/dd
            Assert.True(detailsSheet.Cell(2, 17).Style.Alignment.WrapText);

            foreach (int rowIdx in new[] { 2, 3, 4, 5 })
            {
                var custCell = detailsSheet.Cell(rowIdx, 2);
                Assert.False(custCell.HasFormula);
                Assert.Equal(XLDataType.Text, custCell.DataType);
                Assert.True(custCell.Style.IncludeQuotePrefix);
            }

            Assert.True(detailsSheet.Cell(2, 12).Style.IncludeQuotePrefix); // +201001234567
            Assert.True(detailsSheet.Cell(3, 15).Style.IncludeQuotePrefix); // \r+INJECT
        }

        // Empty-dataset edge case: must NEVER emit inverted ranges like $E$2:$E$1 or formula errors
        var emptyPath = Path.Combine(_tempRoot, "kpi_empty.xlsx");
        await env.ExportService.ExportCasesWorkbookWithKpiAsync(Array.Empty<Case>(), emptyPath);

        using (var emptyWb = new XLWorkbook(emptyPath))
        {
            var kpiSheet = emptyWb.Worksheet(1);
            foreach (var cell in kpiSheet.CellsUsed(c => c.HasFormula))
            {
                Assert.DoesNotContain("$2:$E$1", cell.FormulaA1, StringComparison.Ordinal);
                Assert.DoesNotContain("$2:$F$1", cell.FormulaA1, StringComparison.Ordinal);
                Assert.DoesNotContain("$2:$D$1", cell.FormulaA1, StringComparison.Ordinal);
                Assert.DoesNotContain("$2:$K$1", cell.FormulaA1, StringComparison.Ordinal);
                Assert.False(cell.Value.IsError, $"Formula error in empty KPI sheet cell {cell.Address}: {cell.FormulaA1}");
            }

            Assert.Equal(0d, kpiSheet.Cell(11, 2).GetDouble());
        }
    }

    // =========================================================================
    // STA AppTheme.xaml 4 New Vector Icons + GenerateWordLetterDialog XAML Audit
    // =========================================================================

    [Fact]
    public void T22_AppThemeNewVectorIcons_ParseCleanlyOnStaThread_AndGenerateWordLetterDialogFollowsTerminologyAndTypographyRules()
    {
        var repoRoot = ResolveRepoRoot();
        var appThemePath = Path.Combine(repoRoot, "CustomerIssuesManager", "Styles", "AppTheme.xaml");
        var dialogXamlPath = Path.Combine(repoRoot, "CustomerIssuesManager", "GenerateWordLetterDialog.xaml");

        RunOnStaThread(() =>
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            var rawXaml = File.ReadAllText(appThemePath).Replace(
                "xmlns:local=\"clr-namespace:CustomerIssuesManager\"",
                "xmlns:local=\"clr-namespace:CustomerIssuesManager;assembly=CustomerIssuesManager\"",
                StringComparison.Ordinal);

            var dict = Assert.IsType<ResourceDictionary>(XamlReader.Parse(rawXaml));

            foreach (var key in new[]
            {
                "IconWordGeometry",
                "IconTemplateGeometry",
                "IconDossierGeometry",
                "IconExcelGeometry"
            })
            {
                Assert.True(dict.Contains(key), $"AppTheme.xaml missing '{key}'.");
                var geometry = Assert.IsAssignableFrom<Geometry>(dict[key]);
                Assert.False(geometry.IsEmpty(), $"Geometry '{key}' is empty.");
                var bounds = geometry.Bounds;
                Assert.True(bounds.Width > 0 && !double.IsNaN(bounds.Width) && !double.IsInfinity(bounds.Width));
                Assert.True(bounds.Height > 0 && !double.IsNaN(bounds.Height) && !double.IsInfinity(bounds.Height));
            }
        });

        var dialogDoc = XDocument.Load(dialogXamlPath);
        Assert.Equal("RightToLeft", dialogDoc.Root?.Attribute("FlowDirection")?.Value);

        // Zero hardcoded numeric FontSize in GenerateWordLetterDialog.xaml
        foreach (var elem in dialogDoc.Descendants())
        {
            var fontSize = elem.Attribute("FontSize")?.Value;
            if (!string.IsNullOrWhiteSpace(fontSize))
            {
                Assert.False(double.TryParse(fontSize, out _), $"Hardcoded numeric FontSize '{fontSize}' found in GenerateWordLetterDialog.xaml");
            }
        }

        // Zero forbidden terms or raw emojis in GenerateWordLetterDialog.xaml
        var rawDialog = File.ReadAllText(dialogXamlPath);
        Assert.DoesNotContain("قضية", rawDialog);
        Assert.DoesNotContain("مشكلة", rawDialog);
        Assert.DoesNotContain("DarkMode", rawDialog, StringComparison.OrdinalIgnoreCase);
        Assert.False(Regex.IsMatch(rawDialog, @"[\uD83C-\uDBFF][\uDC00-\uDFFF]"), "Raw emoji surrogate pair found in GenerateWordLetterDialog.xaml");
    }
}

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint30ARealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint30ARealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30a_di_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private static Dictionary<string, DateTime> SnapshotDirectory(string directoryPath)
    {
        var snapshot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directoryPath))
        {
            return snapshot;
        }

        foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            snapshot[file] = File.GetLastWriteTimeUtc(file);
        }

        return snapshot;
    }

    [Fact]
    public void T20_AppConfigureServices_ResolvesAllSprint30AServicesDialogAndWindows_WithSinglePublicConstructors()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        var isolatedAppBase = Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        var singlePublicConstructorTypes = new[]
        {
            typeof(WordExportService),
            typeof(WordTemplateService),
            typeof(CaseDossierExportService),
            typeof(GenerateWordLetterDialog),
            typeof(CaseExportPrintCoordinator),
            typeof(CaseDetailWindow),
            typeof(AllCasesWindow),
            typeof(DashboardWindow),
            typeof(MainWindow)
        };

        try
        {
            using var pathScope = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);

            var services = new ServiceCollection();
            App.ConfigureServices(services);

            foreach (var type in singlePublicConstructorTypes)
            {
                Assert.Single(type.GetConstructors());
            }

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            Assert.NotNull(provider.GetRequiredService<IWordExportService>());
            Assert.NotNull(provider.GetRequiredService<IWordTemplateService>());
            Assert.NotNull(provider.GetRequiredService<ICaseDossierExportService>());

            var coordinator = provider.GetRequiredService<CaseExportPrintCoordinator>();
            Assert.NotNull(coordinator.WordExportService);
            Assert.NotNull(coordinator.WordTemplateService);
            Assert.NotNull(coordinator.CaseDossierExportService);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore.Count, snapshotAfter.Count);
        foreach (var (filePath, writeTimeBefore) in snapshotBefore)
        {
            Assert.True(snapshotAfter.TryGetValue(filePath, out var writeTimeAfter));
            Assert.Equal(writeTimeBefore, writeTimeAfter);
        }
    }
}
