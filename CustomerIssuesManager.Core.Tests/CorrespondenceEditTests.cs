using System.Text.Json;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class CorrespondenceEditTests : IDisposable
{
    private readonly string _tempRoot;

    public CorrespondenceEditTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CorrespondenceEditTests_{Guid.NewGuid():N}");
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
    public async Task UpdateCorrespondenceAsync_UpdatesFields_PreservesYearlyNumbering_AndWritesReadableAuditLog()
    {
        var dbPath = Path.Combine(_tempRoot, "correspondence_edit.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int caseId;
        int firstCorrId;
        string originalYearlyNumber;
        int originalCaseSequence;
        DateTime originalSentDate = new(2026, 3, 15, 10, 30, 0);
        DateTime originalCreatedDate = new(2026, 3, 15, 10, 30, 0);

        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);
            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var createdCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "أحمد السيد",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = "جديدة",
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = createdCase.Id;

            var firstCorr = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "خدمة العملاء",
                MessageContent = "المحتوى الأصلي للمراسلة الأولى",
                SentDate = originalSentDate,
                CreatedDate = originalCreatedDate,
                CreatedById = employee.Id
            });
            firstCorrId = firstCorr.Id;
            originalYearlyNumber = firstCorr.YearlySequenceNumber;
            originalCaseSequence = firstCorr.CaseSequenceNumber;

            // Second correspondence in same year to verify numbering stays stable
            await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "الشئون القانونية",
                MessageContent = "المراسلة الثانية",
                SentDate = new DateTime(2026, 4, 1, 9, 0, 0),
                CreatedDate = new DateTime(2026, 4, 1, 9, 0, 0),
                CreatedById = employee.Id
            });
        }

        // Attempt edit from a fresh context, including tampered immutable fields to verify they are ignored
        await using (var editContext = CreateContext(dbPath))
        {
            var service = new CaseService(editContext);
            var updated = await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = firstCorrId,
                CaseId = 99999,
                CaseSequenceNumber = 999,
                YearlySequenceNumber = "2099-9999",
                Sender = "  إدارة الفحص الفني  ",
                MessageContent = "  تم تعديل نص المراسلة بنجاح  ",
                SentDate = new DateTime(2028, 1, 1),
                CreatedDate = new DateTime(2028, 1, 1),
                CreatedById = 999
            }, modifierId: 1);

            Assert.Equal(originalYearlyNumber, updated.YearlySequenceNumber);
            Assert.Equal(originalCaseSequence, updated.CaseSequenceNumber);
            Assert.Equal("إدارة الفحص الفني", updated.Sender);
            Assert.Equal("تم تعديل نص المراسلة بنجاح", updated.MessageContent);
        }

        // Verify persisted DB state and AuditLog from a fresh context
        await using (var verifyContext = CreateContext(dbPath))
        {
            var persisted = await verifyContext.Correspondences.SingleAsync(c => c.Id == firstCorrId);
            Assert.Equal(caseId, persisted.CaseId);
            Assert.Equal(originalCaseSequence, persisted.CaseSequenceNumber);
            Assert.Equal(originalYearlyNumber, persisted.YearlySequenceNumber);
            Assert.Equal("2026-0001", persisted.YearlySequenceNumber);
            Assert.Equal(originalSentDate, persisted.SentDate);
            Assert.Equal(originalCreatedDate, persisted.CreatedDate);
            Assert.Equal(1, persisted.CreatedById);
            Assert.Equal("إدارة الفحص الفني", persisted.Sender);
            Assert.Equal("تم تعديل نص المراسلة بنجاح", persisted.MessageContent);

            var editLogs = await verifyContext.AuditLogs
                .Where(l => l.CaseId == caseId && l.ActionType == "تعديل مراسلة")
                .ToListAsync();
            var auditLog = Assert.Single(editLogs);
            Assert.Equal(1, auditLog.PerformedById);
            Assert.Equal("مدير النظام", auditLog.PerformedByName);
            Assert.Contains(originalYearlyNumber, auditLog.ActionDescription);

            Assert.False(string.IsNullOrWhiteSpace(auditLog.OldValues));
            Assert.False(string.IsNullOrWhiteSpace(auditLog.NewValues));

            // Arabic text must be stored legibly (not \uXXXX escaped)
            Assert.DoesNotContain("\\u", auditLog.OldValues);
            Assert.DoesNotContain("\\u", auditLog.NewValues);
            Assert.Contains("خدمة العملاء", auditLog.OldValues);
            Assert.Contains("المحتوى الأصلي للمراسلة الأولى", auditLog.OldValues);
            Assert.Contains("إدارة الفحص الفني", auditLog.NewValues);
            Assert.Contains("تم تعديل نص المراسلة بنجاح", auditLog.NewValues);

            using var oldDoc = JsonDocument.Parse(auditLog.OldValues!);
            using var newDoc = JsonDocument.Parse(auditLog.NewValues!);
            Assert.Equal("2026-0001", oldDoc.RootElement.GetProperty("YearlySequenceNumber").GetString());
            Assert.Equal("2026-0001", newDoc.RootElement.GetProperty("YearlySequenceNumber").GetString());
            Assert.Equal("خدمة العملاء", oldDoc.RootElement.GetProperty("Sender").GetString());
            Assert.Equal("إدارة الفحص الفني", newDoc.RootElement.GetProperty("Sender").GetString());

            // Adding another correspondence still continues yearly numbering seamlessly
            var service = new CaseService(verifyContext);
            var thirdCorr = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "المتابعة",
                MessageContent = "مراسلة ثالثة بعد التعديل",
                SentDate = new DateTime(2026, 5, 1, 12, 0, 0),
                CreatedById = 1
            });
            Assert.Equal("2026-0003", thirdCorr.YearlySequenceNumber);
            Assert.Equal(3, thirdCorr.CaseSequenceNumber);
        }
    }

    [Fact]
    public async Task UpdateCorrespondenceAsync_WhenNoFieldsChanged_ReturnsExistingWithoutRedundantAuditLog()
    {
        var dbPath = Path.Combine(_tempRoot, "correspondence_noop.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int caseId;
        int corrId;

        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);
            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var createdCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "محمود حسن",
                SubscriberNumber = "02/03/04/05/06/07/08",
                CategoryId = category.Id,
                Category = category,
                Status = "جديدة",
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = createdCase.Id;

            var corr = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "الإدارة",
                MessageContent = "نص ثابت لم يتغير",
                SentDate = new DateTime(2026, 6, 10),
                CreatedById = employee.Id
            });
            corrId = corr.Id;
        }

        await using (var editContext = CreateContext(dbPath))
        {
            var service = new CaseService(editContext);
            var result = await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrId,
                Sender = "  الإدارة  ",
                MessageContent = "  نص ثابت لم يتغير  "
            }, modifierId: 1);

            Assert.Equal("2026-0001", result.YearlySequenceNumber);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var editLogs = await verifyContext.AuditLogs
                .Where(l => l.CaseId == caseId && l.ActionType == "تعديل مراسلة")
                .ToListAsync();
            Assert.Empty(editLogs);
        }
    }

    [Fact]
    public async Task UpdateCorrespondenceAsync_WorksWhenEntityIsAlreadyTracked_AndRejectsInvalidInputsAtomically()
    {
        var dbPath = Path.Combine(_tempRoot, "correspondence_tracked_and_validation.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int caseId;
        int corrId;

        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);
            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var createdCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "سارة علي",
                SubscriberNumber = "03/04/05/06/07/08/09",
                CategoryId = category.Id,
                Category = category,
                Status = "جديدة",
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = createdCase.Id;

            var corr = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "المرسل القديم",
                MessageContent = "المحتوى القديم",
                SentDate = new DateTime(2026, 7, 1),
                CreatedById = employee.Id
            });
            corrId = corr.Id;
        }

        // Validation failures must not modify correspondence or write audit logs
        await using (var invalidContext = CreateContext(dbPath))
        {
            var service = new CaseService(invalidContext);

            await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrId,
                Sender = "مرسل جديد",
                MessageContent = "   "
            }, modifierId: 1));

            await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrId,
                Sender = "مرسل جديد",
                MessageContent = "محتوى صحيح"
            }, modifierId: 9999));

            await Assert.ThrowsAsync<ArgumentException>(() => service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = 99999,
                Sender = "مرسل جديد",
                MessageContent = "محتوى صحيح"
            }, modifierId: 1));
        }

        // Same-context tracked entity edit must still capture original DB values in OldValues
        await using (var trackedContext = CreateContext(dbPath))
        {
            var service = new CaseService(trackedContext);
            var loadedCase = await service.GetCaseByIdAsync(caseId);
            var trackedCorr = Assert.Single(loadedCase.Correspondences);

            trackedCorr.Sender = "المرسل الجديد";
            trackedCorr.MessageContent = "المحتوى الجديد";
            trackedCorr.YearlySequenceNumber = "1999-0001"; // should be ignored and restored

            await service.UpdateCorrespondenceAsync(trackedCorr, modifierId: 1);

            // Immediate same-context GetCaseByIdAsync (as MainWindow RefreshCaseDataAsync does)
            // must return the updated correspondence + new AuditLog with user navigations loaded
            var refreshedCase = await service.GetCaseByIdAsync(caseId);
            Assert.NotNull(refreshedCase);

            var refreshedCorr = Assert.Single(refreshedCase.Correspondences);
            Assert.Equal("2026-0001", refreshedCorr.YearlySequenceNumber);
            Assert.Equal("المرسل الجديد", refreshedCorr.Sender);
            Assert.Equal("المحتوى الجديد", refreshedCorr.MessageContent);
            Assert.NotNull(refreshedCorr.CreatedBy);
            Assert.Equal("مدير النظام", refreshedCorr.CreatedBy!.Name);

            var refreshedEditLog = Assert.Single(refreshedCase.AuditLogs, l => l.ActionType == "تعديل مراسلة");
            Assert.NotNull(refreshedEditLog.PerformedBy);
            Assert.Equal("مدير النظام", refreshedEditLog.PerformedBy.Name);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var persisted = await verifyContext.Correspondences.SingleAsync(c => c.Id == corrId);
            Assert.Equal("2026-0001", persisted.YearlySequenceNumber);
            Assert.Equal("المرسل الجديد", persisted.Sender);
            Assert.Equal("المحتوى الجديد", persisted.MessageContent);

            var editLog = Assert.Single(await verifyContext.AuditLogs
                .Where(l => l.CaseId == caseId && l.ActionType == "تعديل مراسلة")
                .ToListAsync());
            Assert.Contains("المرسل القديم", editLog.OldValues);
            Assert.Contains("المحتوى القديم", editLog.OldValues);
            Assert.Contains("المرسل الجديد", editLog.NewValues);
            Assert.Contains("المحتوى الجديد", editLog.NewValues);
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
