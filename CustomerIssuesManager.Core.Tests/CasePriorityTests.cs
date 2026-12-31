using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class CasePriorityTests : IDisposable
{
    private readonly string _tempRoot;

    public CasePriorityTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CasePriorityTests_{Guid.NewGuid():N}");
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
                // Best-effort cleanup of temp directory
            }
        }
    }

    private (AppDbContext Context, CaseService Service, SqliteConnection Connection) CreateSqliteService()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return (context, new CaseService(context), connection);
    }

    [Fact]
    public async Task DefaultPriority_IsMediumOnModelNormalizeAndPersistedCases()
    {
        Assert.Equal(new[] { "عادية", "متوسطة", "عاجلة" }, CasePriorities.All);
        Assert.Equal("متوسطة", CasePriorities.Default);

        Assert.Equal("متوسطة", CasePriorities.Normalize(null));
        Assert.Equal("متوسطة", CasePriorities.Normalize(""));
        Assert.Equal("متوسطة", CasePriorities.Normalize("   "));
        Assert.Equal("متوسطة", CasePriorities.Normalize("غير معروفة"));
        Assert.Equal("عاجلة", CasePriorities.Normalize("  عاجلة  "));
        Assert.Equal("عادية", CasePriorities.Normalize("عادية"));
        Assert.Equal("متوسطة", CasePriorities.Normalize("متوسطة"));

        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var employee = await context.Employees.SingleAsync(e => e.Id == 1);
        var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);

        var defaultCase = new Case
        {
            CustomerName = "عميل أولوية افتراضية",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.New,
            CreatedById = employee.Id,
            CreatedBy = employee
        };
        Assert.Equal(CasePriorities.Medium, defaultCase.Priority);

        var createdDefault = await service.CreateCaseAsync(defaultCase, employee.Id);

        var blankPriorityCase = new Case
        {
            CustomerName = "عميل أولوية فارغة",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.New,
            Priority = "   ",
            CreatedById = employee.Id,
            CreatedBy = employee
        };
        var createdNormalized = await service.CreateCaseAsync(blankPriorityCase, employee.Id);

        context.ChangeTracker.Clear();

        var reloadedDefault = await context.Cases.SingleAsync(c => c.Id == createdDefault.Id);
        var reloadedNormalized = await context.Cases.SingleAsync(c => c.Id == createdNormalized.Id);

        Assert.Equal("متوسطة", reloadedDefault.Priority);
        Assert.Equal("متوسطة", reloadedNormalized.Priority);
    }

    [Fact]
    public void CaseFilterHelper_FiltersByPriorityAloneAndCombinedWithOtherFilters()
    {
        var categoryBilling = new IssueCategory { Id = 1, CategoryName = "فواتير" };
        var categoryMeter = new IssueCategory { Id = 2, CategoryName = "عدادات" };
        var creator = new Employee { Id = 1, Name = "كريم علي", PerformanceNumber = "EMP-1", IsActive = true };

        var cases = new[]
        {
            new Case
            {
                Id = 1,
                CustomerName = "أحمد عاجل",
                CategoryId = 1,
                Category = categoryBilling,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Urgent,
                CreatedDate = new DateTime(2026, 3, 10),
                CreatedById = 1,
                CreatedBy = creator
            },
            new Case
            {
                Id = 2,
                CustomerName = "سارة متوسطة",
                CategoryId = 1,
                Category = categoryBilling,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Medium,
                CreatedDate = new DateTime(2026, 3, 12),
                CreatedById = 1,
                CreatedBy = creator
            },
            new Case
            {
                Id = 3,
                CustomerName = "يوسف عادي",
                CategoryId = 2,
                Category = categoryMeter,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Normal,
                CreatedDate = new DateTime(2025, 11, 5),
                CreatedById = 1,
                CreatedBy = creator
            },
            new Case
            {
                Id = 4,
                CustomerName = "عميل قديم بدون أولوية",
                CategoryId = 2,
                Category = categoryMeter,
                Status = CaseStatuses.Solved,
                Priority = "",
                CreatedDate = new DateTime(2026, 4, 1),
                CreatedById = 1,
                CreatedBy = creator
            }
        };

        Assert.False(CaseFilterHelper.HasActiveFilter("", "الكل", "الكل", "الكل", "الكل"));
        Assert.True(CaseFilterHelper.HasActiveFilter("", "الكل", "الكل", "الكل", CasePriorities.Urgent));

        var urgentOnly = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", CasePriorities.Urgent);
        Assert.Single(urgentOnly);
        Assert.Equal("أحمد عاجل", urgentOnly[0].CustomerName);

        var normalOnly = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", CasePriorities.Normal);
        Assert.Single(normalOnly);
        Assert.Equal("يوسف عادي", normalOnly[0].CustomerName);

        // Blank/legacy priority normalizes to "متوسطة"
        var mediumOnly = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", CasePriorities.Medium);
        Assert.Equal(2, mediumOnly.Count);
        Assert.Contains(mediumOnly, c => c.CustomerName == "سارة متوسطة");
        Assert.Contains(mediumOnly, c => c.CustomerName == "عميل قديم بدون أولوية");

        var allWithSentinel = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", CaseFilterHelper.AllSentinel);
        Assert.Equal(4, allWithSentinel.Count);

        // Combined priority + status + category + year
        var combined = CaseFilterHelper.FilterCases(cases, "", "الكل", "2026", CaseStatuses.New, "فواتير", CasePriorities.Urgent);
        Assert.Single(combined);
        Assert.Equal("أحمد عاجل", combined[0].CustomerName);
    }

    [Fact]
    public async Task UpdateCaseAsync_RecordsAuditLogRowOnlyWhenPriorityChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "priority_audit.db");
        var backupDir = Path.Combine(_tempRoot, "backups");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        int caseId;
        await using (var setupContext = CreateFileContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);

            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var caseService = new CaseService(setupContext);

            var created = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "طارق محمود",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = created.Id;

            // Update without changing Priority -> must NOT record "تغيير الأولوية"
            created.ProblemDescription = "تحديث الوصف بدون تغيير الأولوية";
            await caseService.UpdateCaseAsync(created, employee.Id);
        }

        await using (var verifyNoPriorityChangeContext = CreateFileContext(dbPath))
        {
            var logs = await verifyNoPriorityChangeContext.AuditLogs
                .Where(l => l.CaseId == caseId)
                .ToListAsync();

            Assert.Equal(2, logs.Count); // إنشاء + تعديل
            Assert.DoesNotContain(logs, l => l.ActionType == "تغيير الأولوية");
        }

        // Now change Priority from "متوسطة" to "عاجلة"
        await using (var changePriorityContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(changePriorityContext);
            var loaded = await changePriorityContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.Priority = CasePriorities.Urgent;
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        await using (var verifyPriorityChangeContext = CreateFileContext(dbPath))
        {
            var savedCase = await verifyPriorityChangeContext.Cases.SingleAsync(c => c.Id == caseId);
            Assert.Equal(CasePriorities.Urgent, savedCase.Priority);

            var priorityLogs = await verifyPriorityChangeContext.AuditLogs
                .Where(l => l.CaseId == caseId && l.ActionType == "تغيير الأولوية")
                .ToListAsync();

            var priorityLog = Assert.Single(priorityLogs);
            Assert.Contains("متوسطة", priorityLog.ActionDescription);
            Assert.Contains("عاجلة", priorityLog.ActionDescription);
            Assert.NotNull(priorityLog.OldValues);
            Assert.NotNull(priorityLog.NewValues);
            Assert.Contains("متوسطة", priorityLog.OldValues);
            Assert.Contains("عاجلة", priorityLog.NewValues);
        }

        // Updating with whitespace-padded identical priority must NOT add another "تغيير الأولوية" row
        await using (var noopPriorityContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(noopPriorityContext);
            var loaded = await noopPriorityContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.Priority = "  عاجلة  ";
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        await using (var verifyStillSinglePriorityLog = CreateFileContext(dbPath))
        {
            var savedCase = await verifyStillSinglePriorityLog.Cases.SingleAsync(c => c.Id == caseId);
            Assert.Equal(CasePriorities.Urgent, savedCase.Priority);

            var priorityLogsCount = await verifyStillSinglePriorityLog.AuditLogs
                .CountAsync(l => l.CaseId == caseId && l.ActionType == "تغيير الأولوية");
            Assert.Equal(1, priorityLogsCount);
        }
    }

    [Fact]
    public async Task ExportsAndReports_IncludeCasePriority()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var employee = await context.Employees.SingleAsync(e => e.Id == 1);
        var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);

        var urgentCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "منى حسن",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            CreatedById = employee.Id,
            CreatedBy = employee,
            ReceivedDate = new DateTime(2026, 5, 1)
        }, employee.Id);

        // Text report includes priority
        var textReport = await service.GenerateCaseReportAsync(urgentCase.Id);
        Assert.Contains("الأولوية: عاجلة", textReport);

        // CSV & Excel include priority column and value
        var csvPath = Path.Combine(_tempRoot, "priority_export.csv");
        var xlsxPath = Path.Combine(_tempRoot, "priority_export.xlsx");
        await service.ExportCasesToCsvAsync(new[] { urgentCase }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { urgentCase }, xlsxPath);

        var csvContent = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);
        Assert.Contains("الأولوية", csvContent);
        Assert.Contains("عاجلة", csvContent);

        using (var workbook = new XLWorkbook(xlsxPath))
        {
            var ws = workbook.Worksheets.First();
            Assert.Equal("الأولوية", ws.Cell(1, 6).GetString());
            Assert.Equal("عاجلة", ws.Cell(2, 6).GetString());
        }

        // PDF single-case & filtered summary reports succeed with priority
        var pdfService = new PdfReportService();
        using var singleStream = new MemoryStream();
        await pdfService.GenerateSingleCaseReportAsync(urgentCase, singleStream);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(singleStream.ToArray(), 0, 5));

        using var summaryStream = new MemoryStream();
        await pdfService.GenerateFilteredCasesSummaryReportAsync(
            new[] { urgentCase },
            summaryStream,
            filterSummary: "الأولوية: عاجلة");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(summaryStream.ToArray(), 0, 5));
    }

    private static AppDbContext CreateFileContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }
}
