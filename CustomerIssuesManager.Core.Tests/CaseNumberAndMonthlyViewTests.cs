using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Threading;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class CaseNumberAndMonthlyViewTests : IDisposable
{
    private readonly string _tempRoot;

    public CaseNumberAndMonthlyViewTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CaseNumberTests_{Guid.NewGuid():N}");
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
                // Best-effort temp cleanup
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

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir)> CreateMigratedDbAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"Backups_{name}");
        var factory = new TestDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        return (factory, dbPath, backupDir);
    }

    [Fact]
    public async Task MigrationAddCaseNumber_BackfillsPerMonthResetAndInvalidDateFallbacks_WithMandatoryPreMigrationBackup()
    {
        var dbPath = Path.Combine(_tempRoot, "pre_casenumber.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_pre_casenumber");
        var factory = new TestDbContextFactory(dbPath);

        // 1. Migrate ONLY up to AddEmployeeAuthAndRoles (the migration right before AddCaseNumber)
        await using (var setupCtx = factory.CreateDbContext())
        {
            var migrator = setupCtx.GetService<IMigrator>();
            await migrator.MigrateAsync("20261225202932_AddEmployeeAuthAndRoles");
            await setupCtx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        // 2. Insert legacy rows across two different months in 2026 + DateTime.MinValue + malformed date
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "Cases" ("Id", "CustomerName", "CategoryId", "Status", "Priority", "CreatedDate", "CreatedById")
                VALUES
                    (101, 'عميل نوفمبر 2', 1, 'جديدة', 'متوسطة', '2026-11-20 15:00:00', 1),
                    (102, 'عميل نوفمبر 1', 1, 'جديدة', 'متوسطة', '2026-11-05 09:00:00', 1),
                    (103, 'عميل ديسمبر 1', 1, 'قيد التنفيذ', 'عاجلة', '2026-12-02 10:00:00', 1),
                    (104, 'عميل تاريخ فارغ MinValue', 1, 'جديدة', 'متوسطة', '0001-01-01 00:00:00', 1),
                    (105, 'عميل تاريخ تالف', 1, 'جديدة', 'عادية', 'bad-date', 1);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        // 3. Apply pending AddCaseNumber migration via DatabaseMigrationService -> MUST create backup first
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        var result = await migrationService.InitializeDatabaseAsync(backupDir);

        Assert.True(result.BackupCreated);
        Assert.NotNull(result.BackupFilePath);
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseNumber", StringComparison.Ordinal));

        // 4. Verify per-month reset, chronological ordering, fallback, and zero data loss
        var now = DateTime.Now;
        var currentMonthPrefix = $"{now.Year:D4}-{now.Month:D2}-";

        await using (var verifyCtx = factory.CreateDbContext())
        {
            var cases = await verifyCtx.Cases
                .AsNoTracking()
                .OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.CaseNumber, c.CustomerName })
                .ToListAsync();
            Assert.Equal(5, cases.Count);
            Assert.All(cases, c => Assert.False(string.IsNullOrWhiteSpace(c.CaseNumber)));
            Assert.Equal(5, cases.Select(c => c.CaseNumber).Distinct(StringComparer.Ordinal).Count());

            var novFirst = cases.Single(c => c.Id == 102);  // 2026-11-05
            var novSecond = cases.Single(c => c.Id == 101); // 2026-11-20
            var decFirst = cases.Single(c => c.Id == 103);  // 2026-12-02
            var minValRow = cases.Single(c => c.Id == 104); // 0001-01-01
            var badDateRow = cases.Single(c => c.Id == 105);

            Assert.Equal("2026-11-0001", novFirst.CaseNumber);
            Assert.Equal("2026-11-0002", novSecond.CaseNumber);
            Assert.Equal("2026-12-0001", decFirst.CaseNumber);
            Assert.StartsWith(currentMonthPrefix, minValRow.CaseNumber, StringComparison.Ordinal);
            Assert.StartsWith(currentMonthPrefix, badDateRow.CaseNumber, StringComparison.Ordinal);
            Assert.NotEqual(minValRow.CaseNumber, badDateRow.CaseNumber);
            Assert.Equal("عميل تاريخ تالف", badDateRow.CustomerName);
        }

        // 5. Verify UNIQUE index IX_Cases_CaseNumber enforces uniqueness at the SQLite level
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var dupCmd = conn.CreateCommand();
            dupCmd.CommandText = """
                INSERT INTO "Cases" ("CaseNumber", "CustomerName", "CategoryId", "Status", "Priority", "CreatedDate", "CreatedById")
                VALUES ('2026-11-0001', 'عميل مكرر', 1, 'جديدة', 'متوسطة', '2026-11-25 10:00:00', 1);
                """;
            var sqliteEx = await Assert.ThrowsAsync<SqliteException>(() => dupCmd.ExecuteNonQueryAsync());
            Assert.Equal(19, sqliteEx.SqliteErrorCode); // SQLITE_CONSTRAINT
        }
    }

    [Fact]
    public async Task CreateCaseAsync_ConcurrentSameMonthMonthResetAndBeyond9999_GeneratesUniqueSequentialNumbers()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("concurrent_case_numbers");
        var service = new CaseService(factory);

        // 1. 12 parallel creations in 2026-12 -> unique sequential 2026-12-0001 .. 2026-12-0012
        var tasks = Enumerable.Range(1, 12).Select(i => Task.Run(async () =>
        {
            var created = await service.CreateCaseAsync(new Case
            {
                CustomerName = $"عميل متزامن {i}",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(2026, 12, 15, 10, i, 0),
                CreatedBy = null!
            }, creatorId: 1);
            return created.CaseNumber!;
        })).ToArray();

        var generated = await Task.WhenAll(tasks);
        Assert.Equal(12, generated.Distinct(StringComparer.Ordinal).Count());
        var expectedDec = Enumerable.Range(1, 12).Select(n => $"2026-12-{n:D4}").ToArray();
        Assert.Equal(expectedDec, generated.OrderBy(s => s, StringComparer.Ordinal).ToArray());

        // 2. Different month resets to 0001
        var janCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل يناير",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2027, 1, 3, 9, 0, 0),
            CreatedBy = null!
        }, creatorId: 1);
        Assert.Equal("2027-01-0001", janCase.CaseNumber);

        // 3. Numeric suffix parsing works cleanly past 9999 (unlike lexicographical SQL MAX)
        await using (var seedCtx = factory.CreateDbContext())
        {
            var cat = await seedCtx.IssueCategories.FirstAsync();
            var emp = await seedCtx.Employees.FirstAsync();
            seedCtx.Cases.Add(new Case
            {
                CaseNumber = "2026-08-9999",
                CustomerName = "عميل رقم 9999",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(2026, 8, 20, 12, 0, 0),
                CreatedById = emp.Id,
                CreatedBy = emp
            });
            await seedCtx.SaveChangesAsync();
        }

        var beyondCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل رقم 10000",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 8, 21, 12, 0, 0),
            CreatedBy = null!
        }, creatorId: 1);
        Assert.Equal("2026-08-10000", beyondCase.CaseNumber);

        var nextBeyondCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل رقم 10001",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 8, 22, 12, 0, 0),
            CreatedBy = null!
        }, creatorId: 1);
        Assert.Equal("2026-08-10001", nextBeyondCase.CaseNumber);
    }

    [Fact]
    public async Task UpdateCaseAsync_KeepsCaseNumberStrictlyImmutable_AndIncludesCaseNumberInFlatAuditLog()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("immutability_and_audit");
        var service = new CaseService(factory);

        var created = await service.CreateCaseAsync(new Case
        {
            CustomerName = "أحمد سالم",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 10, 5, 11, 0, 0),
            CreatedBy = null!
        }, creatorId: 1);

        Assert.Equal("2026-10-0001", created.CaseNumber);

        // Attempt to tamper with CaseNumber via UpdateCaseAsync
        created.CaseNumber = "1999-01-9999";
        created.CustomerName = "أحمد سالم المعدل";
        created.Status = CaseStatuses.InProgress;
        await service.UpdateCaseAsync(created, modifierId: 1);

        Assert.Equal("2026-10-0001", created.CaseNumber);

        var reloaded = await service.GetCaseByIdAsync(created.Id);
        Assert.Equal("2026-10-0001", reloaded.CaseNumber);
        Assert.Equal("أحمد سالم المعدل", reloaded.CustomerName);

        // Verify AuditLogs include CaseNumber in flat JSON without navigation keys
        var createLog = Assert.Single(reloaded.AuditLogs, l => l.ActionType == "إنشاء");
        var updateLog = Assert.Single(reloaded.AuditLogs, l => l.ActionType == "تعديل");

        using (var createDoc = JsonDocument.Parse(createLog.NewValues!))
        {
            Assert.Equal("2026-10-0001", createDoc.RootElement.GetProperty("CaseNumber").GetString());
            Assert.False(createDoc.RootElement.TryGetProperty("Category", out _));
            Assert.False(createDoc.RootElement.TryGetProperty("AuditLogs", out _));
        }

        using (var oldDoc = JsonDocument.Parse(updateLog.OldValues!))
        using (var newDoc = JsonDocument.Parse(updateLog.NewValues!))
        {
            Assert.Equal("2026-10-0001", oldDoc.RootElement.GetProperty("CaseNumber").GetString());
            Assert.Equal("2026-10-0001", newDoc.RootElement.GetProperty("CaseNumber").GetString());
        }
    }

    [Fact]
    public async Task SmartSearchAndMonthFilter_MatchFullPartialArabicIndicCaseNumbersSubscribersAndYearMonth()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("search_and_month_filter");
        var service = new CaseService(factory);

        // Seed a specific CaseNumber 2026-12-0142 + another in Nov 2026 + another in Dec 2025
        await using (var ctx = factory.CreateDbContext())
        {
            var cat = await ctx.IssueCategories.FirstAsync();
            var emp = await ctx.Employees.FirstAsync();
            ctx.Cases.AddRange(
                new Case
                {
                    CaseNumber = "2026-12-0142",
                    CustomerName = "إبراهيم مصطفى",
                    SubscriberNumber = "01/09/15/15/01/01/00",
                    CategoryId = cat.Id,
                    Category = cat,
                    Status = CaseStatuses.New,
                    CreatedDate = new DateTime(2026, 12, 12, 9, 0, 0),
                    CreatedById = emp.Id,
                    CreatedBy = emp
                },
                new Case
                {
                    CaseNumber = "2026-11-0005",
                    CustomerName = "منى خليل",
                    SubscriberNumber = "02/03/04/05/06/07/08",
                    CategoryId = cat.Id,
                    Category = cat,
                    Status = CaseStatuses.InProgress,
                    CreatedDate = new DateTime(2026, 11, 8, 9, 0, 0),
                    CreatedById = emp.Id,
                    CreatedBy = emp
                },
                new Case
                {
                    CaseNumber = "2025-12-0003",
                    CustomerName = "خالد منصور",
                    SubscriberNumber = "09/08/07/06/05/04/03",
                    CategoryId = cat.Id,
                    Category = cat,
                    Status = CaseStatuses.Solved,
                    CreatedDate = new DateTime(2025, 12, 20, 9, 0, 0),
                    CreatedById = emp.Id,
                    CreatedBy = emp
                });
            await ctx.SaveChangesAsync();
        }

        // 1. SearchCasesAsync: full, partial, suffix, Arabic-Indic digits, and last 6 subscriber digits
        foreach (var query in new[] { "2026-12-0142", "2026-12", "12-0142", "0142", "142", "٢٠٢٦-١٢", "١٤٢", "150101", "١٥٠١٠١" })
        {
            var hits = (await service.SearchCasesAsync(query)).ToList();
            var hit = Assert.Single(hits);
            Assert.Equal("2026-12-0142", hit.CaseNumber);
        }

        // 2. SearchCasesComprehensiveAsync: Year + Month, Month alone, CaseNumber, and Comprehensive
        var dec2026 = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            Year = 2026,
            Month = 12,
            DateField = DateFieldTypes.CreatedDate
        })).ToList();
        Assert.Single(dec2026);
        Assert.Equal("2026-12-0142", dec2026[0].CaseNumber);

        var allDecembers = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            Month = 12,
            DateField = DateFieldTypes.CreatedDate
        })).ToList();
        Assert.Equal(2, allDecembers.Count);

        var byCaseNumberField = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            CaseNumber = "٢٠٢٦-١١-٥"
        })).ToList();
        Assert.Single(byCaseNumberField);
        Assert.Equal("2026-11-0005", byCaseNumberField[0].CaseNumber);

        // 3. AdvancedSearchCasesAsync with optional month + caseNumber
        var advHits = (await service.AdvancedSearchCasesAsync(
            customerName: null,
            subscriberNumber: null,
            address: null,
            status: null,
            year: 2026,
            dateField: "CreatedDate",
            category: null,
            correspondenceText: null,
            attachmentText: null,
            title: null,
            month: 12,
            caseNumber: "142")).ToList();
        Assert.Single(advHits);
        Assert.Equal("2026-12-0142", advHits[0].CaseNumber);

        // 4. CaseFilterHelper parity (CaseNumber search + Year + Month filter)
        var allCases = (await service.GetAllCasesAsync()).ToList();
        Assert.True(CaseFilterHelper.HasActiveFilter(null, "الكل", "الكل", "الكل", monthFilter: "ديسمبر (12)"));
        Assert.False(CaseFilterHelper.HasActiveFilter(null, "الكل", "الكل", "الكل", monthFilter: "الكل"));

        var helperByCaseNum = CaseFilterHelper.FilterCases(allCases, "١٢-٠١٤٢", "رقم الشكوى", "الكل", "الكل", "الكل");
        Assert.Single(helperByCaseNum);
        Assert.Equal("2026-12-0142", helperByCaseNum[0].CaseNumber);

        var helperByYearMonth = CaseFilterHelper.FilterCases(allCases, "", "الكل", "2026", "الكل", "الكل", monthFilter: "ديسمبر (12)");
        Assert.Single(helperByYearMonth);
        Assert.Equal("2026-12-0142", helperByYearMonth[0].CaseNumber);

        var helperBySubLast6 = CaseFilterHelper.FilterCases(allCases, "٠٦٠٧٠٨", "رقم المشترك", "الكل", "الكل", "الكل");
        Assert.Single(helperBySubLast6);
        Assert.Equal("2026-11-0005", helperBySubLast6[0].CaseNumber);

        // 5. Grouping key & Arabic month header helpers
        Assert.Equal("2026-12", CaseNumberHelper.GetMonthGroupKey(new DateTime(2026, 12, 12)));
        Assert.Equal("ديسمبر 2026", CaseNumberHelper.FormatMonthGroupHeader("2026-12"));
        Assert.Equal(CaseNumberHelper.InvalidDateGroupKey, CaseNumberHelper.GetMonthGroupKey(DateTime.MinValue));
        Assert.Equal(CaseNumberHelper.InvalidDateGroupHeader, CaseNumberHelper.FormatMonthGroupHeader(CaseNumberHelper.InvalidDateGroupKey));
    }

    [Fact]
    public async Task ExportPrintAndPdf_IncludeCaseNumberWith15ColumnParityAndLtrIsolation()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("export_print_pdf_parity");
        var service = new CaseService(factory);

        var created = await service.CreateCaseAsync(new Case
        {
            CustomerName = "طارق محمود",
            Title = "شكوى قراءة عداد",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            ProblemDescription = "فرق قراءة ملحوظ",
            CreatedDate = new DateTime(2026, 12, 18, 10, 0, 0),
            CreatedBy = null!
        }, creatorId: 1);

        Assert.Equal("2026-12-0001", created.CaseNumber);
        var loaded = await service.GetCaseByIdAsync(created.Id);

        // 1. CSV & Excel 15-column parity
        var csvPath = Path.Combine(_tempRoot, "cases_15.csv");
        var xlsxPath = Path.Combine(_tempRoot, "cases_15.xlsx");
        await service.ExportCasesToCsvAsync(new[] { loaded }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { loaded }, xlsxPath);

        var csvRows = new List<string[]>();
        using (var reader = new StreamReader(csvPath, Encoding.UTF8))
        using (var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { HasHeaderRecord = false }))
        {
            while (csv.Read())
            {
                csvRows.Add(Enumerable.Range(0, csv.Parser.Count).Select(i => csv.GetField(i) ?? string.Empty).ToArray());
            }
        }

        Assert.Equal(2, csvRows.Count);
        Assert.Equal(25, csvRows[0].Length);
        Assert.Equal("رقم الشكوى", csvRows[0][0]);
        Assert.Equal("2026-12-0001", csvRows[1][0]);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal(25, ws.LastColumnUsed()!.ColumnNumber());
            Assert.Equal("رقم الشكوى", ws.Cell(1, 1).GetString());
            Assert.Equal("2026-12-0001", ws.Cell(2, 1).GetString());
            Assert.Equal(XLDataType.Text, ws.Cell(2, 1).DataType);
        }

        // 2. PrintService FlowDocument (single case + 11-column landscape list) with LTR Span
        RunOnStaThread(() =>
        {
            var printService = new PrintService(service);

            var singleDoc = printService.BuildCaseReportDocument(loaded);
            var singleText = new TextRange(singleDoc.ContentStart, singleDoc.ContentEnd).Text;
            Assert.Contains("رقم الشكوى", singleText);
            Assert.Contains("2026-12-0001", singleText);
            Assert.Contains("2026-12-0001", FindLtrSpans(singleDoc));

            var listDoc = printService.BuildCasesListDocument(new[] { loaded });
            var listText = new TextRange(listDoc.ContentStart, listDoc.ContentEnd).Text;
            Assert.Contains("رقم الشكوى", listText);
            Assert.Contains("2026-12-0001", listText);
            Assert.Contains("2026-12-0001", FindLtrSpans(listDoc));
            var table = Assert.Single(listDoc.Blocks.OfType<Table>());
            Assert.Equal(11, table.Columns.Count);
        });

        // 3. PdfReportService (single case + filtered summary)
        var pdfService = new PdfReportService();
        using (var singlePdf = new MemoryStream())
        {
            await pdfService.GenerateSingleCaseReportAsync(loaded, singlePdf);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(singlePdf.ToArray(), 0, 5));
        }

        using (var summaryPdf = new MemoryStream())
        {
            await pdfService.GenerateFilteredCasesSummaryReportAsync(
                new[] { loaded },
                summaryPdf,
                reportTitle: "تقرير ديسمبر 2026",
                filterSummary: "السنة: 2026 | الشهر: ديسمبر (12)");
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(summaryPdf.ToArray(), 0, 5));
        }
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
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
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

        if (captured != null)
        {
            ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
