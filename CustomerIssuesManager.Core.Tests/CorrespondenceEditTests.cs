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
                Status = CaseStatuses.New,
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
                Status = CaseStatuses.New,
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
                Status = CaseStatuses.New,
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

    [Fact]
    public async Task MigrateAsync_SaveAndUpdateCorrespondences_WithAndWithoutReplyFields_PreservesYearlyNumberingAndSearch()
    {
        var dbPath = Path.Combine(_tempRoot, "correspondence_reply_fields.db");
        int case1Id;
        int case2Id;
        int corrWithoutReplyId;
        int corrWithReplyId;

        var dateReceived = new DateTime(2026, 8, 12);
        var responseDate = new DateTime(2026, 8, 15);

        await using (var setupContext = CreateContext(dbPath))
        {
            await setupContext.Database.MigrateAsync();

            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var case1 = await service.CreateCaseAsync(new Case
            {
                CustomerName = "طارق محمود",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.InProgress,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            case1Id = case1.Id;

            var case2 = await service.CreateCaseAsync(new Case
            {
                CustomerName = "منى عبد الرحمن",
                SubscriberNumber = "02/03/04/05/06/07/08",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            case2Id = case2.Id;

            // 1) Save correspondence WITHOUT reply fields (and verify DateTime.MinValue is normalized to null)
            var withoutReply = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                Sender = "قسم الشكاوى",
                MessageContent = "مراسلة أساسية بدون بيانات رد",
                SentDate = new DateTime(2026, 8, 10, 9, 0, 0),
                DateReceived = DateTime.MinValue,
                ResponseDate = DateTime.MinValue,
                CreatedById = employee.Id,
                CreatedDate = new DateTime(2026, 8, 10, 9, 0, 0)
            });
            corrWithoutReplyId = withoutReply.Id;
            Assert.Equal("2026-0001", withoutReply.YearlySequenceNumber);
            Assert.Equal(1, withoutReply.CaseSequenceNumber);

            // 2) Save correspondence WITH all 5 reply/tracking fields
            var withReply = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case2Id,
                Sender = "خدمة العملاء",
                Receiver = "  إدارة الفحص الفني  ",
                Subject = "  طلب معاينة عداد ميدانية  ",
                MessageContent = "يرجى فحص العداد وإرسال تقرير فني.",
                SentDate = new DateTime(2026, 8, 11, 10, 0, 0),
                DateReceived = dateReceived,
                ResponseContent = "  تمت المعاينة والعداد سليم  ",
                ResponseDate = responseDate,
                CreatedById = employee.Id,
                CreatedDate = new DateTime(2026, 8, 11, 10, 0, 0)
            });
            corrWithReplyId = withReply.Id;
            Assert.Equal("2026-0002", withReply.YearlySequenceNumber);
            Assert.Equal(1, withReply.CaseSequenceNumber);
        }

        // Verify persisted values and search from a fresh context
        await using (var readContext = CreateContext(dbPath))
        {
            var service = new CaseService(readContext);

            var loadedWithoutReply = await readContext.Correspondences.SingleAsync(c => c.Id == corrWithoutReplyId);
            Assert.Equal("2026-0001", loadedWithoutReply.YearlySequenceNumber);
            Assert.Equal("قسم الشكاوى", loadedWithoutReply.Sender);
            Assert.Equal("مراسلة أساسية بدون بيانات رد", loadedWithoutReply.MessageContent);
            Assert.Null(loadedWithoutReply.Receiver);
            Assert.Null(loadedWithoutReply.Subject);
            Assert.Null(loadedWithoutReply.DateReceived);
            Assert.Null(loadedWithoutReply.ResponseContent);
            Assert.Null(loadedWithoutReply.ResponseDate);

            var loadedWithReply = await readContext.Correspondences.SingleAsync(c => c.Id == corrWithReplyId);
            Assert.Equal("2026-0002", loadedWithReply.YearlySequenceNumber);
            Assert.Equal("إدارة الفحص الفني", loadedWithReply.Receiver);
            Assert.Equal("طلب معاينة عداد ميدانية", loadedWithReply.Subject);
            Assert.Equal(dateReceived, loadedWithReply.DateReceived);
            Assert.Equal("تمت المعاينة والعداد سليم", loadedWithReply.ResponseContent);
            Assert.Equal(responseDate, loadedWithReply.ResponseDate);

            // Preserve yearly number search
            var yearlyHits = (await service.SearchCorrespondencesByYearlyNumberAsync("2026-0002")).ToList();
            Assert.Single(yearlyHits);
            Assert.Equal(corrWithReplyId, yearlyHits[0].Id);

            // Preserve existing MessageContent search & extend safely to Subject/Receiver/ResponseContent
            var contentHits = (await service.AdvancedSearchCasesAsync(null, null, null, null, null, null, null, "بدون بيانات رد", null)).ToList();
            Assert.Single(contentHits);
            Assert.Equal(case1Id, contentHits[0].Id);

            var subjectHits = (await service.AdvancedSearchCasesAsync(null, null, null, null, null, null, null, "معاينة عداد", null)).ToList();
            Assert.Single(subjectHits);
            Assert.Equal(case2Id, subjectHits[0].Id);

            var receiverHits = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SearchField = SearchFieldTypes.Comprehensive,
                SearchValue = "إدارة الفحص الفني"
            })).ToList();
            Assert.Single(receiverHits);
            Assert.Equal(case2Id, receiverHits[0].Id);

            var responseHits = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                CorrespondenceText = "العداد سليم"
            })).ToList();
            Assert.Single(responseHits);
            Assert.Equal(case2Id, responseHits[0].Id);

            // Plain-text report omits reply lines for null row and includes them for populated row
            var reportWithoutReply = await service.GenerateCaseReportAsync(case1Id);
            Assert.DoesNotContain("الموضوع:", reportWithoutReply);
            Assert.DoesNotContain("المستلم:", reportWithoutReply);
            Assert.DoesNotContain("تاريخ الاستلام:", reportWithoutReply);
            Assert.DoesNotContain("محتوى الرد:", reportWithoutReply);
            Assert.DoesNotContain("تاريخ الرد:", reportWithoutReply);

            var reportWithReply = await service.GenerateCaseReportAsync(case2Id);
            Assert.Contains("الموضوع: طلب معاينة عداد ميدانية", reportWithReply);
            Assert.Contains("المستلم: إدارة الفحص الفني", reportWithReply);
            Assert.Contains("تاريخ الاستلام: 2026/08/12", reportWithReply);
            Assert.Contains("محتوى الرد: تمت المعاينة والعداد سليم", reportWithReply);
            Assert.Contains("تاريخ الرد: 2026/08/15", reportWithReply);
        }

        // Update the row without reply fields to populate all 5 reply fields, and verify no-op + clearing back to null
        await using (var updateContext = CreateContext(dbPath))
        {
            var service = new CaseService(updateContext);

            var updated = await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrWithoutReplyId,
                Sender = "قسم الشكاوى",
                Receiver = "الشئون القانونية",
                Subject = "متابعة رد العميل",
                MessageContent = "مراسلة أساسية بدون بيانات رد",
                DateReceived = new DateTime(2026, 8, 20),
                ResponseContent = "تم الرد كتابياً",
                ResponseDate = new DateTime(2026, 8, 22)
            }, modifierId: 1);

            Assert.Equal("2026-0001", updated.YearlySequenceNumber);
            Assert.Equal("الشئون القانونية", updated.Receiver);
            Assert.Equal("متابعة رد العميل", updated.Subject);
            Assert.Equal(new DateTime(2026, 8, 20), updated.DateReceived);
            Assert.Equal("تم الرد كتابياً", updated.ResponseContent);
            Assert.Equal(new DateTime(2026, 8, 22), updated.ResponseDate);

            // No-op update with identical reply fields should not create a second audit log
            await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrWithoutReplyId,
                Sender = "قسم الشكاوى",
                Receiver = "  الشئون القانونية  ",
                Subject = "متابعة رد العميل",
                MessageContent = "مراسلة أساسية بدون بيانات رد",
                DateReceived = new DateTime(2026, 8, 20),
                ResponseContent = "تم الرد كتابياً",
                ResponseDate = new DateTime(2026, 8, 22)
            }, modifierId: 1);
        }

        await using (var verifyUpdateContext = CreateContext(dbPath))
        {
            var logs = await verifyUpdateContext.AuditLogs
                .Where(l => l.CaseId == case1Id && l.ActionType == "تعديل مراسلة")
                .ToListAsync();
            var singleLog = Assert.Single(logs);
            Assert.Contains("الشئون القانونية", singleLog.NewValues);
            Assert.Contains("متابعة رد العميل", singleLog.NewValues);
            Assert.Contains("تم الرد كتابياً", singleLog.NewValues);

            // Now clear all 5 reply fields back to null and confirm persistence
            var service = new CaseService(verifyUpdateContext);
            await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = corrWithoutReplyId,
                Sender = "قسم الشكاوى",
                Receiver = "   ",
                Subject = null,
                MessageContent = "مراسلة أساسية بدون بيانات رد",
                DateReceived = null,
                ResponseContent = "",
                ResponseDate = DateTime.MinValue
            }, modifierId: 1);
        }

        await using (var finalContext = CreateContext(dbPath))
        {
            var cleared = await finalContext.Correspondences.SingleAsync(c => c.Id == corrWithoutReplyId);
            Assert.Equal("2026-0001", cleared.YearlySequenceNumber);
            Assert.Equal("مراسلة أساسية بدون بيانات رد", cleared.MessageContent);
            Assert.Null(cleared.Receiver);
            Assert.Null(cleared.Subject);
            Assert.Null(cleared.DateReceived);
            Assert.Null(cleared.ResponseContent);
            Assert.Null(cleared.ResponseDate);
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
