using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class CaseServiceAuditLogTests : IDisposable
{
    private readonly string _tempRoot;

    public CaseServiceAuditLogTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesAuditTests_{Guid.NewGuid():N}");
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

    [Fact]
    public async Task DeleteCaseAsync_RemovesCaseWhilePreservingHistoricalAndDeletionAuditLogs()
    {
        var dbPath = Path.Combine(_tempRoot, "audit_test.db");
        var backupDir = Path.Combine(_tempRoot, "backups");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        int createdCaseId;
        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);

            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);

            var caseService = new CaseService(setupContext);
            var newCase = new Case
            {
                CustomerName = "محمد علي",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = "جديدة",
                CreatedById = employee.Id,
                CreatedBy = employee,
                ProblemDescription = "وصف تجريبي"
            };

            var created = await caseService.CreateCaseAsync(newCase, employee.Id);
            createdCaseId = created.Id;

            created.Status = "قيد التنفيذ";
            await caseService.UpdateCaseAsync(created, employee.Id);
        }

        // Delete from a fresh DbContext scope (ensuring DB-level ON DELETE SET NULL also preserves untracked AuditLogs)
        await using (var deleteContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(deleteContext);
            await caseService.DeleteCaseAsync(createdCaseId, deleterId: 1);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var deletedCase = await verifyContext.Cases.FindAsync(createdCaseId);
            Assert.Null(deletedCase);

            var logs = await verifyContext.AuditLogs
                .OrderBy(l => l.Id)
                .ToListAsync();

            Assert.Equal(3, logs.Count);
            Assert.Contains(logs, l => l.ActionType == "إنشاء");
            Assert.Contains(logs, l => l.ActionType == "تعديل");
            Assert.Contains(logs, l => l.ActionType == "حذف");

            Assert.All(logs, l => Assert.Null(l.CaseId));

            var deleteLog = logs.Single(l => l.ActionType == "حذف");
            Assert.False(string.IsNullOrWhiteSpace(deleteLog.OldValues));
            Assert.Contains("01/09/15/15/01/01/00", deleteLog.OldValues);
        }

        // Verify deleting with tracked AuditLogs in the same DbContext also preserves all logs
        int secondCaseId;
        await using (var sameContext = CreateContext(dbPath))
        {
            var employee = await sameContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await sameContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var caseService = new CaseService(sameContext);

            var secondCase = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "سارة حسن",
                SubscriberNumber = "02/03/04/05/06/07/08",
                CategoryId = category.Id,
                Category = category,
                Status = "جديدة",
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            secondCaseId = secondCase.Id;

            _ = await caseService.GetCaseByIdAsync(secondCaseId); // loads AuditLogs into tracker
            await caseService.DeleteCaseAsync(secondCaseId, deleterId: 1);
        }

        await using (var verifySecondContext = CreateContext(dbPath))
        {
            Assert.Null(await verifySecondContext.Cases.FindAsync(secondCaseId));
            var allLogs = await verifySecondContext.AuditLogs.ToListAsync();
            Assert.Equal(5, allLogs.Count); // 3 from first case + 2 ("إنشاء" + "حذف") from second case
            Assert.All(allLogs, l => Assert.Null(l.CaseId));
        }
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }
}
