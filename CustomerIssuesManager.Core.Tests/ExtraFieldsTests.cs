using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class ExtraFieldsTests : IDisposable
{
    private readonly string _tempRoot;

    public ExtraFieldsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ExtraFieldsTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore best-effort cleanup failure in temp directory
            }
        }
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

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(CreateDbContext());
    }

    // =========================================================================
    // (a) Migration safety on fresh & legacy DBs + EF Core 8 ProductVersion
    // =========================================================================

    [Fact]
    public async Task Migration_AppliesCleanlyOnFreshAndLegacyDatabases_KeepsLegacyColumnsNullAndProductVersion800()
    {
        // 1. Fresh database via IDbContextFactory
        var freshDbPath = Path.Combine(_tempRoot, "fresh_extra.db");
        var freshBackupDir = Path.Combine(_tempRoot, "fresh_backups");
        var freshFactory = new TestDbContextFactory(freshDbPath);
        var freshMigrationService = new DatabaseMigrationService(new BackupService(freshDbPath, freshBackupDir), freshFactory);

        var freshResult = await freshMigrationService.InitializeDatabaseAsync(freshBackupDir);
        Assert.Contains(freshResult.AppliedMigrations, m => m.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));

        Assert.True(await IsColumnNullableAsync(freshDbPath, "Cases", "Title"));
        Assert.True(await IsColumnNullableAsync(freshDbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.True(await NonUniqueIndexExistsAsync(freshDbPath, "Correspondences", "IX_Correspondences_ManualReferenceNumber"));

        var freshHistory = await GetMigrationHistoryAsync(freshDbPath);
        var extraMigrationEntry = Assert.Single(freshHistory, kv => kv.Key.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));
        Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, extraMigrationEntry.Value);
        Assert.All(freshHistory.Values, v => Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, v));

        // 2. Legacy database migrated forward preserves existing rows with Title = null and ManualReferenceNumber = null
        var legacyDbPath = Path.Combine(_tempRoot, "legacy_extra.db");
        var legacyBackupDir = Path.Combine(_tempRoot, "legacy_backups");
        await CreatePreSprint17DatabaseAsync(legacyDbPath);

        var legacyFactory = new TestDbContextFactory(legacyDbPath);
        var legacyMigrationService = new DatabaseMigrationService(new BackupService(legacyDbPath, legacyBackupDir), legacyFactory);
        var legacyResult = await legacyMigrationService.InitializeDatabaseAsync(legacyBackupDir);

        Assert.True(legacyResult.BackupCreated);
        Assert.Contains(legacyResult.AppliedMigrations, m => m.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));

        var legacyCaseService = new CaseService(legacyFactory);
        var legacyCase = await legacyCaseService.GetCaseByIdAsync(10);
        Assert.NotNull(legacyCase);
        Assert.Equal("عميل قديم قبل التحديث", legacyCase.CustomerName);
        Assert.Null(legacyCase.Title);

        var legacyCorr = Assert.Single(legacyCase.Correspondences);
        Assert.Equal("2025-0001", legacyCorr.YearlySequenceNumber);
        Assert.Null(legacyCorr.ManualReferenceNumber);
        Assert.Equal(1, legacyCorr.CreatedById);
        Assert.NotNull(legacyCorr.CreatedBy);
        Assert.Equal("مدير النظام", legacyCorr.CreatedBy!.Name);

        // Legacy case with null Title can be saved seamlessly without setting Title
        legacyCase.ProblemDescription = "تحديث بدون عنوان";
        await legacyCaseService.UpdateCaseAsync(legacyCase, modifierId: 1);

        var reloadedLegacy = await legacyCaseService.GetCaseByIdAsync(10);
        Assert.Null(reloadedLegacy.Title);
        Assert.Equal("تحديث بدون عنوان", reloadedLegacy.ProblemDescription);
    }

    // =========================================================================
    // (b) E5: Case.Title CRUD, Search, AuditLog, CSV/Excel Export, Print & PDF
    // =========================================================================

    [Fact]
    public async Task CaseTitle_CrudSearchAuditExportPrintAndPdf_WorkWithAndWithoutTitle()
    {
        var dbPath = Path.Combine(_tempRoot, "case_title.db");
        var backupDir = Path.Combine(_tempRoot, "case_title_backups");
        var factory = new TestDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);
        await migrationService.InitializeDatabaseAsync(backupDir);

        var caseService = new CaseService(factory);

        // Create case WITH padded title (should trim)
        var withTitle = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "محمود عبد الفتاح",
            Title = "   شكوى تراكم فواتير ثلاث شهور   ",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 4,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2026, 5, 1)
        }, creatorId: 1);

        Assert.Equal("شكوى تراكم فواتير ثلاث شهور", withTitle.Title);

        // Create case WITHOUT title (whitespace normalizes to null)
        var withoutTitle = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "هالة سمير",
            Title = "    ",
            SubscriberNumber = "02/03/04/05/06/07/08",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedById = 1,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2026, 5, 2)
        }, creatorId: 1);

        Assert.Null(withoutTitle.Title);

        // Max length > 200 rejected on create and update
        var overLengthTitle = new string('أ', CaseService.MaxCaseTitleLength + 1);
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل عنوان طويل",
            Title = overLengthTitle,
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1));

        // Search matches Title in SearchCasesAsync, AdvancedSearchCasesAsync, SearchCasesComprehensiveAsync, and CaseFilterHelper
        var quickHits = (await caseService.SearchCasesAsync("تراكم فواتير")).ToList();
        Assert.Single(quickHits);
        Assert.Equal(withTitle.Id, quickHits[0].Id);

        var advHits = (await caseService.AdvancedSearchCasesAsync(
            null, null, null, null, null, null, null, null, null, title: "تراكم فواتير")).ToList();
        Assert.Single(advHits);
        Assert.Equal(withTitle.Id, advHits[0].Id);

        var comprehensiveHits = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            SearchField = SearchFieldTypes.Comprehensive,
            SearchValue = "تراكم فواتير"
        })).ToList();
        Assert.Single(comprehensiveHits);
        Assert.Equal(withTitle.Id, comprehensiveHits[0].Id);

        var titleCriteriaHits = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            Title = "ثلاث شهور"
        })).ToList();
        Assert.Single(titleCriteriaHits);
        Assert.Equal(withTitle.Id, titleCriteriaHits[0].Id);

        var allLoaded = (await caseService.GetAllCasesAsync()).ToList();
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "تراكم فواتير", "عنوان القضية", "الكل", "الكل", "الكل"));
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "تراكم فواتير", "الكل", "الكل", "الكل", "الكل"));

        // Update Title and verify flat-JSON AuditLog tracks old & new Title
        var loadedForEdit = await caseService.GetCaseByIdAsync(withTitle.Id);
        loadedForEdit.Title = "  تعديل عنوان الشكوى المالية  ";
        await caseService.UpdateCaseAsync(loadedForEdit, modifierId: 1);

        var afterUpdate = await caseService.GetCaseByIdAsync(withTitle.Id);
        Assert.Equal("تعديل عنوان الشكوى المالية", afterUpdate.Title);

        var editAudit = Assert.Single(afterUpdate.AuditLogs, l => l.ActionType == "تعديل");
        Assert.DoesNotContain("\\u", editAudit.OldValues);
        Assert.DoesNotContain("\\u", editAudit.NewValues);
        using (var oldJson = JsonDocument.Parse(editAudit.OldValues!))
        using (var newJson = JsonDocument.Parse(editAudit.NewValues!))
        {
            Assert.Equal("شكوى تراكم فواتير ثلاث شهور", oldJson.RootElement.GetProperty("Title").GetString());
            Assert.Equal("تعديل عنوان الشكوى المالية", newJson.RootElement.GetProperty("Title").GetString());
            Assert.False(newJson.RootElement.TryGetProperty("Correspondences", out _));
            Assert.False(newJson.RootElement.TryGetProperty("Category", out _));
        }

        // Max length > 200 rejected on update
        afterUpdate.Title = overLengthTitle;
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.UpdateCaseAsync(afterUpdate, modifierId: 1));

        // CSV & Excel export including formula-injection guard on Title
        var formulaCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار معادلة",
            Title = "=SUM(A1:A5)",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var exportCases = (await caseService.GetCasesForExportAsync()).ToList();
        var csvPath = Path.Combine(_tempRoot, "titles.csv");
        var xlsxPath = Path.Combine(_tempRoot, "titles.xlsx");
        await caseService.ExportCasesToCsvAsync(exportCases, csvPath);
        await caseService.ExportCasesToExcelAsync(exportCases, xlsxPath);

        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal("عنوان القضية", csvRows[0][14]);
        var updatedRow = Assert.Single(csvRows.Skip(1), r => r[1] == "محمود عبد الفتاح");
        Assert.Equal("تعديل عنوان الشكوى المالية", updatedRow[14]);
        var nullTitleRow = Assert.Single(csvRows.Skip(1), r => r[1] == "هالة سمير");
        Assert.Equal(string.Empty, nullTitleRow[14]);
        var formulaRow = Assert.Single(csvRows.Skip(1), r => r[1] == "عميل اختبار معادلة");
        Assert.Equal("'=SUM(A1:A5)", formulaRow[14]);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal("عنوان القضية", ws.Cell(1, 15).GetString());

            int formulaExcelRow = Enumerable.Range(2, exportCases.Count)
                .Single(r => ws.Cell(r, 2).GetString() == "عميل اختبار معادلة");
            var formulaCell = ws.Cell(formulaExcelRow, 15);
            Assert.False(formulaCell.HasFormula);
            Assert.Equal(XLDataType.Text, formulaCell.DataType);
            Assert.Equal("=SUM(A1:A5)", formulaCell.GetString());
            Assert.True(formulaCell.Style.IncludeQuotePrefix);
        }

        // Plain-text report, WPF FlowDocument printouts, and QuestPDF reports
        var reloadedWithTitle = await caseService.GetCaseByIdAsync(withTitle.Id);
        var reloadedWithoutTitle = await caseService.GetCaseByIdAsync(withoutTitle.Id);

        var textReportWithTitle = await caseService.GenerateCaseReportAsync(withTitle.Id);
        Assert.Contains("عنوان القضية: تعديل عنوان الشكوى المالية", textReportWithTitle);
        var textReportWithoutTitle = await caseService.GenerateCaseReportAsync(withoutTitle.Id);
        Assert.Contains("عنوان القضية: —", textReportWithoutTitle);

        RunOnStaThread(() =>
        {
            var printService = new PrintService(caseService);

            var docWithTitle = printService.BuildCaseReportDocument(reloadedWithTitle);
            var textWithTitle = ExtractPlainText(docWithTitle);
            Assert.Contains("عنوان القضية", textWithTitle);
            Assert.Contains("تعديل عنوان الشكوى المالية", textWithTitle);

            var docWithoutTitle = printService.BuildCaseReportDocument(reloadedWithoutTitle);
            var textWithoutTitle = ExtractPlainText(docWithoutTitle);
            Assert.Contains("عنوان القضية", textWithoutTitle);
            Assert.Contains("—", textWithoutTitle);

            var listDoc = printService.BuildCasesListDocument(new[] { reloadedWithTitle, reloadedWithoutTitle });
            var listText = ExtractPlainText(listDoc);
            Assert.Contains("عنوان القضية", listText);
            Assert.Contains("تعديل عنوان الشكوى المالية", listText);
            var table = Assert.Single(listDoc.Blocks.OfType<Table>());
            Assert.Equal(11, table.Columns.Count);
            Assert.All(table.Columns, col => Assert.Equal(GridUnitType.Star, col.Width.GridUnitType));
        });

        var pdfService = new PdfReportService();
        using (var singleWithStream = new MemoryStream())
        {
            await pdfService.GenerateSingleCaseReportAsync(reloadedWithTitle, singleWithStream);
            AssertValidPdfBytes(singleWithStream.ToArray());
        }
        using (var singleWithoutStream = new MemoryStream())
        {
            await pdfService.GenerateSingleCaseReportAsync(reloadedWithoutTitle, singleWithoutStream);
            AssertValidPdfBytes(singleWithoutStream.ToArray());
        }
        using (var summaryStream = new MemoryStream())
        {
            await pdfService.GenerateFilteredCasesSummaryReportAsync(
                new[] { reloadedWithTitle, reloadedWithoutTitle },
                summaryStream);
            AssertValidPdfBytes(summaryStream.ToArray());
        }
    }

    // =========================================================================
    // (c) E6: Correspondence.ManualReferenceNumber add/edit/audit/search/print/PDF
    // =========================================================================

    [Fact]
    public async Task ManualReferenceNumber_AddEditAuditSearchPrintAndPdf_PreserveYearlySequenceNumber()
    {
        var dbPath = Path.Combine(_tempRoot, "manual_ref.db");
        var backupDir = Path.Combine(_tempRoot, "manual_ref_backups");
        var factory = new TestDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);
        await migrationService.InitializeDatabaseAsync(backupDir);

        var caseService = new CaseService(factory);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "طارق الشريف",
            Title = "فحص خطاب صادر",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        // Add correspondence with padded ManualReferenceNumber
        var corr1 = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = "  صادر-458/2026  ",
            Sender = "خدمة العملاء",
            MessageContent = "خطاب موجه للإدارة الفنية",
            SentDate = new DateTime(2026, 6, 10, 9, 0, 0),
            CreatedById = 1
        }, modifierId: 1, authorEmployeeId: 1);

        Assert.Equal("2026-0001", corr1.YearlySequenceNumber);
        Assert.Equal("صادر-458/2026", corr1.ManualReferenceNumber);

        // Duplicate ManualReferenceNumber on second correspondence is allowed (non-unique index)
        var corr2 = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = "صادر-458/2026",
            Sender = "المتابعة",
            MessageContent = "مراسلة متابعة بنفس المرجع الورقي",
            SentDate = new DateTime(2026, 6, 11, 10, 0, 0),
            CreatedById = 1
        }, modifierId: 1, authorEmployeeId: 1);

        Assert.Equal("2026-0002", corr2.YearlySequenceNumber);
        Assert.Equal("صادر-458/2026", corr2.ManualReferenceNumber);

        // Max length > 100 rejected on add and edit
        var overLengthRef = new string('9', CaseService.MaxManualReferenceNumberLength + 1);
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = overLengthRef,
            Sender = "خدمة العملاء",
            MessageContent = "اختبار طول المرجع",
            SentDate = new DateTime(2026, 6, 12),
            CreatedById = 1
        }, modifierId: 1, authorEmployeeId: 1));

        // Verify "إضافة مراسلة" audit log captured ManualReferenceNumber in flat JSON
        var loadedAfterAdd = await caseService.GetCaseByIdAsync(createdCase.Id);
        var addLogs = loadedAfterAdd.AuditLogs.Where(l => l.ActionType == "إضافة مراسلة").ToList();
        Assert.Equal(2, addLogs.Count);
        Assert.Contains(addLogs, l => l.NewValues != null && l.NewValues.Contains("صادر-458/2026"));

        // Edit ManualReferenceNumber and verify YearlySequenceNumber stays immutable + AuditLog diff
        var updated = await caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = corr1.Id,
            ManualReferenceNumber = "  وارد-777/2026  ",
            Sender = "خدمة العملاء",
            MessageContent = "خطاب موجه للإدارة الفنية",
            YearlySequenceNumber = "2099-9999" // must be ignored
        }, modifierId: 1, authorEmployeeId: 1);

        Assert.Equal("2026-0001", updated.YearlySequenceNumber);
        Assert.Equal("وارد-777/2026", updated.ManualReferenceNumber);

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = corr1.Id,
            ManualReferenceNumber = overLengthRef,
            Sender = "خدمة العملاء",
            MessageContent = "خطاب موجه للإدارة الفنية"
        }, modifierId: 1, authorEmployeeId: 1));

        var loadedAfterEdit = await caseService.GetCaseByIdAsync(createdCase.Id);
        var editLog = Assert.Single(loadedAfterEdit.AuditLogs, l => l.ActionType == "تعديل مراسلة");
        using (var oldJson = JsonDocument.Parse(editLog.OldValues!))
        using (var newJson = JsonDocument.Parse(editLog.NewValues!))
        {
            Assert.Equal("صادر-458/2026", oldJson.RootElement.GetProperty("ManualReferenceNumber").GetString());
            Assert.Equal("وارد-777/2026", newJson.RootElement.GetProperty("ManualReferenceNumber").GetString());
            Assert.Equal("2026-0001", newJson.RootElement.GetProperty("YearlySequenceNumber").GetString());
        }

        // Search matches ManualReferenceNumber
        var advRefHits = (await caseService.AdvancedSearchCasesAsync(
            null, null, null, null, null, null, null, "وارد-777/2026", null)).ToList();
        Assert.Single(advRefHits);
        Assert.Equal(createdCase.Id, advRefHits[0].Id);

        var compRefHits = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            SearchField = SearchFieldTypes.Comprehensive,
            SearchValue = "وارد-777/2026"
        })).ToList();
        Assert.Single(compRefHits);
        Assert.Equal(createdCase.Id, compRefHits[0].Id);

        // Add correspondence with null ManualReferenceNumber to verify clean omission in print & PDF
        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = "   ",
            Sender = "القانونية",
            MessageContent = "مراسلة بدون رقم ورقي",
            SentDate = new DateTime(2026, 6, 12, 11, 0, 0),
            CreatedById = 1
        }, modifierId: 1, authorEmployeeId: 1);

        var fullCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        var corrWithRef = fullCase.Correspondences.Single(c => c.Id == corr1.Id);
        var corrWithoutRef = fullCase.Correspondences.Single(c => c.YearlySequenceNumber == "2026-0003");
        Assert.Null(corrWithoutRef.ManualReferenceNumber);

        // Plain-text report, Print FlowDocument, and PDF
        var plainReport = await caseService.GenerateCaseReportAsync(createdCase.Id);
        Assert.Contains("رقم المراسلة الورقي / المرجعي: وارد-777/2026", plainReport);
        Assert.Contains("كاتب المراسلة: مدير النظام", plainReport);

        RunOnStaThread(() =>
        {
            var printService = new PrintService(caseService);
            var doc = printService.BuildCaseReportDocument(fullCase);
            var allText = ExtractPlainText(doc);
            Assert.Contains("الرقم المرجعي: وارد-777/2026", allText);
            Assert.Contains("كاتب المراسلة", allText);
            Assert.Contains("مدير النظام", allText);

            var corrTable = doc.Blocks.OfType<Table>().ElementAt(1);
            Assert.Equal(5, corrTable.Columns.Count);
            var rows = corrTable.RowGroups[1].Rows;
            Assert.Equal(3, rows.Count);
            // Third correspondence (null ManualReferenceNumber) has only its single MessageContent paragraph
            Assert.Single(rows[2].Cells[3].Blocks);
        });

        var withRefLines = PdfReportService.GetPopulatedCorrespondenceDetailLines(corrWithRef);
        Assert.Contains(withRefLines, l => l.Label == "الرقم المرجعي: " && l.Value == "وارد-777/2026" && l.IsLtr);
        Assert.Empty(PdfReportService.GetPopulatedCorrespondenceDetailLines(corrWithoutRef));

        var pdfService = new PdfReportService();
        using var singlePdf = new MemoryStream();
        await pdfService.GenerateSingleCaseReportAsync(fullCase, singlePdf);
        AssertValidPdfBytes(singlePdf.ToArray());
    }

    // =========================================================================
    // (d) E8: Selectable Correspondence Author, Separate Audit Modifier, Inactive Safety
    // =========================================================================

    [Fact]
    public async Task CorrespondenceAuthor_SelectsActiveAuthor_RecordsLoggedInModifier_PreservesInactiveAuthorOnEdit_AndRejectsInvalidIds()
    {
        var dbPath = Path.Combine(_tempRoot, "corr_author.db");
        var backupDir = Path.Combine(_tempRoot, "corr_author_backups");
        var factory = new TestDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);
        await migrationService.InitializeDatabaseAsync(backupDir);

        int authorBId;
        int authorCId;
        int inactiveDId;

        await using (var seedCtx = await factory.CreateDbContextAsync())
        {
            var empB = new Employee { Name = "سلمى طارق", PerformanceNumber = "AUTH-B", IsActive = true };
            var empC = new Employee { Name = "كريم محمود", PerformanceNumber = "AUTH-C", IsActive = true };
            var empD = new Employee { Name = "موظف موقوف", PerformanceNumber = "AUTH-D", IsActive = false };
            seedCtx.Employees.AddRange(empB, empC, empD);
            await seedCtx.SaveChangesAsync();
            authorBId = empB.Id;
            authorCId = empC.Id;
            inactiveDId = empD.Id;
        }

        var caseService = new CaseService(factory);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "أمل عبد العزيز",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        // 1. Add correspondence authored by Employee B while logged-in modifier is Admin (Id = 1)
        var createdCorr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = "REF-100",
            Sender = "قسم خدمة العملاء",
            MessageContent = "مراسلة كتبها موظف آخر غير المسجل الدخول",
            SentDate = new DateTime(2026, 7, 1, 10, 0, 0),
            CreatedById = authorBId
        }, modifierId: 1, authorEmployeeId: authorBId);

        Assert.Equal(authorBId, createdCorr.CreatedById);

        var afterCreate = await caseService.GetCaseByIdAsync(createdCase.Id);
        var loadedCorr = Assert.Single(afterCreate.Correspondences);
        Assert.Equal(authorBId, loadedCorr.CreatedById);
        Assert.NotNull(loadedCorr.CreatedBy);
        Assert.Equal("سلمى طارق", loadedCorr.CreatedBy!.Name);

        var addAudit = Assert.Single(afterCreate.AuditLogs, l => l.ActionType == "إضافة مراسلة");
        Assert.Equal(1, addAudit.PerformedById);
        Assert.Equal("مدير النظام", addAudit.PerformedByName);
        using (var addJson = JsonDocument.Parse(addAudit.NewValues!))
        {
            Assert.Equal(authorBId, addJson.RootElement.GetProperty("CreatedById").GetInt32());
            Assert.Equal("سلمى طارق", addJson.RootElement.GetProperty("AuthorName").GetString());
        }

        // 2. Reject invalid, missing (<= 0), non-existent, and inactive author IDs on NEW correspondence
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            MessageContent = "كاتب غير صالح",
            SentDate = new DateTime(2026, 7, 2)
        }, modifierId: 1, authorEmployeeId: 0));

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            MessageContent = "كاتب غير موجود",
            SentDate = new DateTime(2026, 7, 2)
        }, modifierId: 1, authorEmployeeId: 99999));

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            MessageContent = "كاتب غير نشط",
            SentDate = new DateTime(2026, 7, 2)
        }, modifierId: 1, authorEmployeeId: inactiveDId));

        // 3. Deactivate Employee B, then edit correspondence while PRESERVING inactive Employee B as author -> must SUCCEED
        var employeeService = new EmployeeService(factory);
        await employeeService.DeleteEmployeeAsync(authorBId);

        var preservedEdit = await caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = createdCorr.Id,
            ManualReferenceNumber = "REF-100-EDITED",
            Sender = "قسم خدمة العملاء",
            MessageContent = "تعديل مع الحفاظ على الكاتب غير النشط"
        }, modifierId: 1, authorEmployeeId: authorBId);

        Assert.Equal(authorBId, preservedEdit.CreatedById);
        Assert.Equal("REF-100-EDITED", preservedEdit.ManualReferenceNumber);

        // 4. Reject switching to a DIFFERENT inactive employee or invalid/missing author ID on edit
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = createdCorr.Id,
            Sender = "قسم خدمة العملاء",
            MessageContent = "محاولة التغيير لموظف غير نشط آخر"
        }, modifierId: 1, authorEmployeeId: inactiveDId));

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = createdCorr.Id,
            Sender = "قسم خدمة العملاء",
            MessageContent = "محاولة التغيير لمعرف غير صالح"
        }, modifierId: 1, authorEmployeeId: 0));

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = createdCorr.Id,
            Sender = "قسم خدمة العملاء",
            MessageContent = "محاولة التغيير لمعرف غير موجود"
        }, modifierId: 1, authorEmployeeId: 88888));

        // 5. Switch author to active Employee C while logged-in modifier is Admin (Id = 1) -> succeeds and logs modifier=1
        var reassigned = await caseService.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = createdCorr.Id,
            ManualReferenceNumber = "REF-100-EDITED",
            Sender = "قسم خدمة العملاء",
            MessageContent = "تعديل مع الحفاظ على الكاتب غير النشط"
        }, modifierId: 1, authorEmployeeId: authorCId);

        Assert.Equal(authorCId, reassigned.CreatedById);

        var finalCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        var finalCorr = Assert.Single(finalCase.Correspondences);
        Assert.Equal(authorCId, finalCorr.CreatedById);
        Assert.Equal("كريم محمود", finalCorr.CreatedBy?.Name);

        var latestEditAudit = finalCase.AuditLogs
            .Where(l => l.ActionType == "تعديل مراسلة")
            .OrderByDescending(l => l.Id)
            .First();
        Assert.Equal(1, latestEditAudit.PerformedById);
        Assert.Equal("مدير النظام", latestEditAudit.PerformedByName);
        using (var oldJson = JsonDocument.Parse(latestEditAudit.OldValues!))
        using (var newJson = JsonDocument.Parse(latestEditAudit.NewValues!))
        {
            Assert.Equal(authorBId, oldJson.RootElement.GetProperty("CreatedById").GetInt32());
            Assert.Equal("سلمى طارق", oldJson.RootElement.GetProperty("AuthorName").GetString());
            Assert.Equal(authorCId, newJson.RootElement.GetProperty("CreatedById").GetInt32());
            Assert.Equal("كريم محمود", newJson.RootElement.GetProperty("AuthorName").GetString());
        }
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private static async Task CreatePreSprint17DatabaseAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE "Employees" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Employees" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Position" TEXT NULL,
                "PerformanceNumber" TEXT NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                "IsActive" INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX "IX_Employees_PerformanceNumber" ON "Employees" ("PerformanceNumber");

            CREATE TABLE "IssueCategories" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_IssueCategories" PRIMARY KEY AUTOINCREMENT,
                "CategoryName" TEXT NOT NULL,
                "Description" TEXT NULL,
                "ColorCode" TEXT NULL
            );
            CREATE UNIQUE INDEX "IX_IssueCategories_CategoryName" ON "IssueCategories" ("CategoryName");

            CREATE TABLE "Cases" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Cases" PRIMARY KEY AUTOINCREMENT,
                "CustomerName" TEXT NOT NULL,
                "SubscriberNumber" TEXT NULL,
                "Phone" TEXT NULL,
                "Address" TEXT NULL,
                "CategoryId" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "ProblemDescription" TEXT NULL,
                "ActionsTaken" TEXT NULL,
                "LastMeterReading" TEXT NULL,
                "LastReadingDate" TEXT NULL,
                "DebtAmount" TEXT NULL,
                "ReceivedDate" TEXT NULL,
                "CreatedDate" TEXT NULL,
                "CreatedById" INTEGER NOT NULL,
                "ModifiedDate" TEXT NULL,
                "ModifiedById" INTEGER NULL,
                "SolvedDate" TEXT NULL,
                "SolvedById" INTEGER NULL,
                CONSTRAINT "FK_Cases_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE RESTRICT,
                CONSTRAINT "FK_Cases_Employees_ModifiedById" FOREIGN KEY ("ModifiedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_Employees_SolvedById" FOREIGN KEY ("SolvedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_IssueCategories_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES "IssueCategories" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Attachments" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Attachments" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL,
                "FilePath" TEXT NOT NULL,
                "FileType" TEXT NULL,
                "Description" TEXT NULL,
                "UploadDate" TEXT NOT NULL,
                "FileSize" INTEGER NULL,
                "UploadedById" INTEGER NOT NULL,
                CONSTRAINT "FK_Attachments_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Attachments_Employees_UploadedById" FOREIGN KEY ("UploadedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "AuditLogs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "ActionType" TEXT NOT NULL,
                "ActionDescription" TEXT NULL,
                "PerformedById" INTEGER NOT NULL,
                "PerformedByName" TEXT NULL,
                "Timestamp" TEXT NOT NULL,
                "OldValues" TEXT NULL,
                "NewValues" TEXT NULL,
                CONSTRAINT "FK_AuditLogs_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_AuditLogs_Employees_PerformedById" FOREIGN KEY ("PerformedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Correspondences" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Correspondences" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "CaseSequenceNumber" INTEGER NOT NULL,
                "YearlySequenceNumber" TEXT NOT NULL,
                "Sender" TEXT NULL,
                "MessageContent" TEXT NOT NULL,
                "SentDate" TEXT NOT NULL,
                "CreatedById" INTEGER NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                CONSTRAINT "FK_Correspondences_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Correspondences_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            INSERT INTO "Employees" ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive")
            VALUES (1, 'مدير النظام', 'Admin', '1', '2024-01-01 00:00:00', 1);

            INSERT INTO "IssueCategories" ("Id", "CategoryName", "Description", "ColorCode")
            VALUES (1, 'عبث بالعداد', 'التلاعب في قراءات العداد أو كسره', '#e74c3c');

            INSERT INTO "Cases" ("Id", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "CreatedDate", "CreatedById")
            VALUES (10, 'عميل قديم قبل التحديث', '01/09/15/15/01/01/00', 1, 'جديدة', '2025-07-20 10:00:00', 1);

            INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "MessageContent", "SentDate", "CreatedById", "CreatedDate")
            VALUES (40, 10, 1, '2025-0001', 'خدمة العملاء', 'مراسلة قديمة', '2025-07-20 10:10:00', 1, '2025-07-20 10:10:00');
            """;

        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }

    private static async Task<Dictionary<string, string>> GetMigrationHistoryAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT \"MigrationId\", \"ProductVersion\" FROM \"__EFMigrationsHistory\";";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        SqliteConnection.ClearAllPools();
        return result;
    }

    private static async Task<bool> IsColumnNullableAsync(string dbPath, string tableName, string columnName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                var notNullFlag = reader.GetInt32(3);
                SqliteConnection.ClearAllPools();
                return notNullFlag == 0;
            }
        }

        SqliteConnection.ClearAllPools();
        throw new InvalidOperationException($"Column {tableName}.{columnName} not found.");
    }

    private static async Task<bool> NonUniqueIndexExistsAsync(string dbPath, string tableName, string indexName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA index_list(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), indexName, StringComparison.OrdinalIgnoreCase))
            {
                var isUnique = reader.GetInt32(2) != 0;
                SqliteConnection.ClearAllPools();
                return !isUnique;
            }
        }

        SqliteConnection.ClearAllPools();
        return false;
    }

    private static List<string[]> ReadCsvRows(string filePath)
    {
        var rows = new List<string[]>();
        using var reader = new StreamReader(filePath, Encoding.UTF8);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = false
        };
        using var csv = new CsvReader(reader, config);
        while (csv.Read())
        {
            var record = new string[csv.Parser.Count];
            for (int i = 0; i < csv.Parser.Count; i++)
            {
                record[i] = csv.GetField(i) ?? string.Empty;
            }
            rows.Add(record);
        }

        return rows;
    }

    private static void AssertValidPdfBytes(byte[] bytes)
    {
        Assert.NotNull(bytes);
        Assert.True(bytes.Length > 100);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
        int tailLength = Math.Min(bytes.Length, 64);
        Assert.Contains("%%EOF", Encoding.ASCII.GetString(bytes, bytes.Length - tailLength, tailLength));
    }

    private static string ExtractPlainText(FlowDocument doc)
    {
        return new TextRange(doc.ContentStart, doc.ContentEnd).Text;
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
}
