using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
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
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee,
                ProblemDescription = "وصف تجريبي"
            };

            var created = await caseService.CreateCaseAsync(newCase, employee.Id);
            createdCaseId = created.Id;

            created.Status = CaseStatuses.InProgress;
            await caseService.UpdateCaseAsync(created, employee.Id);
        }

        // Soft-delete from a fresh DbContext scope: hides Case from normal queries while keeping CaseId linked on AuditLogs
        await using (var deleteContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(deleteContext);
            await caseService.DeleteCaseAsync(createdCaseId, deleterId: 1);
        }

        await using (var verifySoftContext = CreateContext(dbPath))
        {
            var hiddenCase = await verifySoftContext.Cases.FirstOrDefaultAsync(c => c.Id == createdCaseId);
            Assert.Null(hiddenCase);

            var softDeletedRow = await verifySoftContext.Cases.IgnoreQueryFilters().SingleAsync(c => c.Id == createdCaseId);
            Assert.True(softDeletedRow.IsDeleted);

            var softLogs = await verifySoftContext.AuditLogs
                .OrderBy(l => l.Id)
                .ToListAsync();

            Assert.Equal(3, softLogs.Count);
            Assert.Contains(softLogs, l => l.ActionType == "إنشاء");
            Assert.Contains(softLogs, l => l.ActionType == "تعديل");
            Assert.Contains(softLogs, l => l.ActionType == "نقل إلى سلة المحذوفات");
            Assert.All(softLogs, l => Assert.Equal(createdCaseId, l.CaseId));

            var softDeleteLog = softLogs.Single(l => l.ActionType == "نقل إلى سلة المحذوفات");
            Assert.False(string.IsNullOrWhiteSpace(softDeleteLog.OldValues));
            Assert.Contains("01/09/15/15/01/01/00", softDeleteLog.OldValues);
        }

        // Permanent delete from a fresh DbContext scope: DB-level ON DELETE SET NULL preserves all historical & deletion AuditLogs
        await using (var permDeleteContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(permDeleteContext);
            await caseService.PermanentDeleteCaseAsync(createdCaseId, actorId: 1);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var permanentlyDeletedCase = await verifyContext.Cases.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == createdCaseId);
            Assert.Null(permanentlyDeletedCase);

            var logs = await verifyContext.AuditLogs
                .OrderBy(l => l.Id)
                .ToListAsync();

            Assert.Equal(4, logs.Count);
            Assert.Contains(logs, l => l.ActionType == "إنشاء");
            Assert.Contains(logs, l => l.ActionType == "تعديل");
            Assert.Contains(logs, l => l.ActionType == "نقل إلى سلة المحذوفات");
            Assert.Contains(logs, l => l.ActionType == "حذف نهائي");

            Assert.All(logs, l => Assert.Null(l.CaseId));

            var permDeleteLog = logs.Single(l => l.ActionType == "حذف نهائي");
            Assert.False(string.IsNullOrWhiteSpace(permDeleteLog.OldValues));
            Assert.Contains("01/09/15/15/01/01/00", permDeleteLog.OldValues);
        }

        // Verify soft + permanent delete with tracked AuditLogs in the same DbContext also preserves all logs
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
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            secondCaseId = secondCase.Id;

            _ = await caseService.GetCaseByIdAsync(secondCaseId); // loads AuditLogs into tracker
            await caseService.DeleteCaseAsync(secondCaseId, deleterId: 1);
            await caseService.PermanentDeleteCaseAsync(secondCaseId, actorId: 1);
        }

        await using (var verifySecondContext = CreateContext(dbPath))
        {
            Assert.Null(await verifySecondContext.Cases.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == secondCaseId));
            var allLogs = await verifySecondContext.AuditLogs.ToListAsync();
            Assert.Equal(7, allLogs.Count); // 4 from first case + 3 ("إنشاء" + "نقل إلى سلة المحذوفات" + "حذف نهائي") from second case
            Assert.All(allLogs, l => Assert.Null(l.CaseId));
        }
    }

    [Fact]
    public async Task CreateUpdateAndDeleteCaseAsync_WithLargeTrackedGraphAndPriorAuditLogs_WritesCompactFlatJsonWithoutExplosion()
    {
        var dbPath = Path.Combine(_tempRoot, "audit_graph_explosion_regression.db");
        var backupDir = Path.Combine(_tempRoot, "backups_graph");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        int responsibleEmployeeId;
        int lastCreatedCaseId = 0;

        await using (var initContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(initContext, backupDir);

            var secondEmployee = new Employee
            {
                Name = "كريم محمود",
                Position = "فني متابعة",
                PerformanceNumber = "2025",
                IsActive = true,
                CreatedDate = new DateTime(2024, 1, 10)
            };
            initContext.Employees.Add(secondEmployee);
            await initContext.SaveChangesAsync();
            responsibleEmployeeId = secondEmployee.Id;

            var adminEmployee = await initContext.Employees.SingleAsync(e => e.Id == 1);

            // Seed a legacy large AuditLog payload attached to Employee #1 to mimic a long-running real DB
            initContext.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "إنشاء",
                ActionDescription = "سجل قديم ضخم",
                PerformedById = adminEmployee.Id,
                PerformedBy = adminEmployee,
                PerformedByName = adminEmployee.Name,
                Timestamp = DateTime.Now.AddDays(-1),
                NewValues = new string('A', 200_000)
            });
            await initContext.SaveChangesAsync();
        }

        // Simulate a single long-lived WPF AppDbContext that tracks all categories, employees, cases, and audit logs
        await using (var sharedContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(sharedContext);

            // Load everything into the ChangeTracker (just like MainWindow + CaseDetailWindow do)
            var categories = (await caseService.GetAllCategoriesAsync()).ToList();
            var employees = await sharedContext.Employees.ToListAsync();
            var priorAuditLogs = await sharedContext.AuditLogs.ToListAsync();
            Assert.NotEmpty(categories);
            Assert.NotEmpty(employees);
            Assert.NotEmpty(priorAuditLogs);

            var categoryId = categories[0].Id;

            // Create 12 sequential cases + update them repeatedly in the SAME tracked DbContext.
            // Previously, ReferenceHandler.Preserve serialized Employee.AuditLogs -> AuditLog.NewValues
            // recursively and caused exponential JSON explosion (>250 MB).
            for (int i = 1; i <= 12; i++)
            {
                var created = await caseService.CreateCaseAsync(new Case
                {
                    CustomerName = $"عميل اختبار {i}",
                    SubscriberNumber = $"01/02/03/04/05/06/{i:D2}",
                    Phone = "01012345678",
                    Address = "القاهرة - مدينة نصر",
                    CategoryId = categoryId,
                    Category = null!,
                    Status = CaseStatuses.New,
                    Priority = CasePriorities.Medium,
                    ProblemDescription = $"وصف المشكلة رقم {i}",
                    ReceivedDate = DateTime.Today,
                    CreatedById = 1,
                    CreatedBy = null!,
                    ResponsibleEmployeeId = responsibleEmployeeId
                }, creatorId: 1);

                lastCreatedCaseId = created.Id;

                // Load full graph including AuditLogs into the same tracker
                var loaded = await caseService.GetCaseByIdAsync(created.Id);
                Assert.NotNull(loaded);

                loaded.Status = CaseStatuses.InProgress;
                loaded.ActionsTaken = $"تم فحص الحالة رقم {i}";
                await caseService.UpdateCaseAsync(loaded, modifierId: 1);
            }

            // Also verify DeleteCaseAsync with the fully populated tracked graph stays compact
            await caseService.DeleteCaseAsync(lastCreatedCaseId, deleterId: 1);
        }

        // Verify every newly generated AuditLog JSON is flat, compact (< 4 KB), valid JSON, and has zero navigation properties
        await using (var verifyContext = CreateContext(dbPath))
        {
            var newAuditLogs = await verifyContext.AuditLogs
                .Where(l => l.ActionDescription != "سجل قديم ضخم")
                .OrderBy(l => l.Id)
                .ToListAsync();

            Assert.Equal(25, newAuditLogs.Count); // 12 creates + 12 updates + 1 delete

            string[] forbiddenNavigationKeys =
            {
                "$id", "$ref", "$values",
                "Category", "CreatedBy", "ModifiedBy", "SolvedBy", "ResponsibleEmployee",
                "AuditLogs", "Correspondences", "Attachments"
            };

            foreach (var log in newAuditLogs)
            {
                if (!string.IsNullOrEmpty(log.NewValues))
                {
                    Assert.True(
                        log.NewValues.Length < 4096,
                        $"Expected compact NewValues JSON (<4096 chars) for log {log.Id} ({log.ActionType}), actual length: {log.NewValues.Length}");

                    using var doc = JsonDocument.Parse(log.NewValues);
                    Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                    foreach (var forbidden in forbiddenNavigationKeys)
                    {
                        Assert.False(doc.RootElement.TryGetProperty(forbidden, out _),
                            $"NewValues JSON must not serialize navigation/reference property '{forbidden}'.");
                    }
                    Assert.True(doc.RootElement.TryGetProperty("CustomerName", out _));
                    if (log.ActionType is "إنشاء" or "تعديل")
                    {
                        Assert.True(doc.RootElement.TryGetProperty("CategoryId", out _));
                        Assert.True(doc.RootElement.TryGetProperty("ResponsibleEmployeeId", out _));
                    }
                }

                if (!string.IsNullOrEmpty(log.OldValues))
                {
                    Assert.True(
                        log.OldValues.Length < 4096,
                        $"Expected compact OldValues JSON (<4096 chars) for log {log.Id} ({log.ActionType}), actual length: {log.OldValues.Length}");

                    using var doc = JsonDocument.Parse(log.OldValues);
                    Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                    foreach (var forbidden in forbiddenNavigationKeys)
                    {
                        Assert.False(doc.RootElement.TryGetProperty(forbidden, out _),
                            $"OldValues JSON must not serialize navigation/reference property '{forbidden}'.");
                    }
                    Assert.True(doc.RootElement.TryGetProperty("CustomerName", out _));
                    Assert.True(doc.RootElement.TryGetProperty("CategoryId", out _));
                }
            }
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
