using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class ProductivityPackTests : IDisposable
{
    private readonly string _tempRoot;

    public ProductivityPackTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ProductivityPackTests_{Guid.NewGuid():N}");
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
    public async Task GetPendingReplyCorrespondencesAsync_FiltersCorrectly_OrdersOldestFirst_GuardsLegacyDates_AndExcludesReplied()
    {
        var dbPath = Path.Combine(_tempRoot, "pending_correspondences.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        var today = DateTime.Today;
        var oldestSentDate = today.AddDays(-16);
        var midSentDate = today.AddDays(-8);
        var recentSentDate = today.AddDays(-2);

        int case1Id;
        string case1Number;
        int oldestCorrId;
        int whitespaceCorrId;
        int legacyDateCorrId;

        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);
            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var case1 = await service.CreateCaseAsync(new Case
            {
                CustomerName = "كريم محمود",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Urgent,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            case1Id = case1.Id;
            case1Number = case1.CaseNumber!;

            // 1. Pending (oldest, 16 days waiting)
            var oldest = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                ManualReferenceNumber = "REF-101",
                Sender = "خدمة العملاء",
                Receiver = "الفحص الفني",
                Subject = "طلب معاينة عاجلة",
                MessageContent = "يرجى سرعة المعاينة",
                SentDate = oldestSentDate,
                CreatedById = employee.Id
            });
            oldestCorrId = oldest.Id;

            // 2. Pending (recent, 2 days waiting) — inserted BEFORE mid to prove ordering uses SentDate, not Id
            await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                Sender = "المتابعة",
                Receiver = "الشبكات",
                Subject = "استفسار حديث",
                MessageContent = "استفسار ثاني",
                SentDate = recentSentDate,
                CreatedById = employee.Id
            });

            // 3. Pending with raw whitespace-only ResponseContent ("\t\r\n   ") directly stored in DB
            var whitespaceCorr = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                Sender = "خدمة العملاء",
                Receiver = "المراجعة",
                Subject = "رد مسافات فقط",
                MessageContent = "مراسلة بانتظار الرد",
                SentDate = midSentDate,
                CreatedById = employee.Id
            });
            whitespaceCorrId = whitespaceCorr.Id;

            // Simulate legacy/raw whitespace (spaces + tab + newline) in ResponseContent
            var trackedWhitespace = await setupContext.Correspondences.SingleAsync(c => c.Id == whitespaceCorrId);
            trackedWhitespace.ResponseContent = "  \t\r\n  ";
            await setupContext.SaveChangesAsync();

            // 4. Replied via ResponseContent only (must be EXCLUDED)
            await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                Sender = "خدمة العملاء",
                Receiver = "الفواتير",
                Subject = "مراسلة تم الرد عليها نصياً",
                MessageContent = "مراجعة الفاتورة",
                ResponseContent = "تمت المراجعة والتعديل",
                ResponseDate = null,
                SentDate = today.AddDays(-20),
                CreatedById = employee.Id
            });

            // 5. Replied via ResponseDate only (must be EXCLUDED)
            await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = case1Id,
                Sender = "خدمة العملاء",
                Receiver = "التحصيل",
                Subject = "مراسلة بتاريخ رد فقط",
                MessageContent = "إيقاف التحصيل مؤقتاً",
                ResponseContent = null,
                ResponseDate = today.AddDays(-1),
                SentDate = today.AddDays(-19),
                CreatedById = employee.Id
            });

            // 6. Legacy correspondence with invalid SentDate (Year <= 1900) — WaitingDays must safely return 0
            var legacyRow = new Correspondence
            {
                CaseId = case1Id,
                CaseSequenceNumber = 99,
                YearlySequenceNumber = "0001-0001",
                Sender = "أرشيف قديم",
                Subject = "مراسلة قديمة بدون تاريخ",
                MessageContent = "بيانات قديمة",
                SentDate = DateTime.MinValue,
                ResponseDate = null,
                ResponseContent = null,
                CreatedById = employee.Id,
                CreatedDate = DateTime.Now
            };
            setupContext.Correspondences.Add(legacyRow);
            await setupContext.SaveChangesAsync();
            legacyDateCorrId = legacyRow.Id;
        }

        // Verify query results from a fresh context
        await using (var readContext = CreateContext(dbPath))
        {
            var service = new CaseService(readContext);
            var pending = await service.GetPendingReplyCorrespondencesAsync();

            Assert.Equal(4, pending.Count);

            // Ordered oldest SentDate ascending: MinValue (0001) -> -16d -> -8d -> -2d
            Assert.Equal(legacyDateCorrId, pending[0].CorrespondenceId);
            Assert.Equal(0, pending[0].WaitingDays);

            Assert.Equal(oldestCorrId, pending[1].CorrespondenceId);
            Assert.Equal(case1Id, pending[1].CaseId);
            Assert.Equal(case1Number, pending[1].CaseNumber);
            Assert.Equal("كريم محمود", pending[1].CustomerName);
            Assert.Equal("01/09/15/15/01/01/00", pending[1].SubscriberNumber);
            Assert.Equal("REF-101", pending[1].ManualReferenceNumber);
            Assert.Equal("خدمة العملاء", pending[1].Sender);
            Assert.Equal("الفحص الفني", pending[1].Receiver);
            Assert.Equal("طلب معاينة عاجلة", pending[1].Subject);
            Assert.Equal(16, pending[1].WaitingDays);
            Assert.Equal("Critical", pending[1].WaitingSeverity);
            Assert.Equal(CaseStatuses.InProgress, pending[1].CaseStatus);
            Assert.Equal(CasePriorities.Urgent, pending[1].CasePriority);

            Assert.Equal(whitespaceCorrId, pending[2].CorrespondenceId);
            Assert.Equal(8, pending[2].WaitingDays);
            Assert.Equal("Warning", pending[2].WaitingSeverity);

            Assert.Equal(2, pending[3].WaitingDays);
            Assert.Equal("Normal", pending[3].WaitingSeverity);

            // Record a reply on oldestCorrId and verify immediate exclusion
            await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = oldestCorrId,
                Sender = "خدمة العملاء",
                Receiver = "الفحص الفني",
                Subject = "طلب معاينة عاجلة",
                MessageContent = "يرجى سرعة المعاينة",
                ResponseContent = "تمت المعاينة بنجاح",
                ResponseDate = today
            }, modifierId: 1);

            var pendingAfterReply = await service.GetPendingReplyCorrespondencesAsync();
            Assert.Equal(3, pendingAfterReply.Count);
            Assert.DoesNotContain(pendingAfterReply, x => x.CorrespondenceId == oldestCorrId);
        }
    }

    [Fact]
    public async Task AddCorrespondenceAsync_WithBackDatedSentDate_GeneratesMatchingYearSequence_AndUpdatePreservesBoth()
    {
        var dbPath = Path.Combine(_tempRoot, "backdated_sentdate.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int caseId;
        int backDatedCorrId;
        var backDatedSentDate = new DateTime(2025, 11, 15);
        var currentYearSentDate = new DateTime(2026, 2, 10);

        await using (var setupContext = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);
            var employee = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(setupContext);

            var createdCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "نادية إبراهيم",
                SubscriberNumber = "02/04/06/08/10/12/14",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = createdCase.Id;

            // Create a 2026 correspondence first
            var corr2026First = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "خدمة العملاء",
                MessageContent = "مراسلة عام 2026 الأولى",
                SentDate = currentYearSentDate,
                CreatedById = employee.Id
            });
            Assert.Equal("2026-0001", corr2026First.YearlySequenceNumber);

            // Create a back-dated 2025 correspondence — must use 2025-0001 (NOT 2026-0002)
            var corr2025First = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "الأرشيف",
                MessageContent = "مراسلة مؤرخة لعام 2025",
                SentDate = backDatedSentDate,
                CreatedById = employee.Id
            });
            backDatedCorrId = corr2025First.Id;
            Assert.Equal(backDatedSentDate, corr2025First.SentDate);
            Assert.Equal("2025-0001", corr2025First.YearlySequenceNumber);

            // A second 2025 correspondence increments 2025 sequence independently
            var corr2025Second = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "الأرشيف",
                MessageContent = "مراسلة ثانية لعام 2025",
                SentDate = new DateTime(2025, 12, 20),
                CreatedById = employee.Id
            });
            Assert.Equal("2025-0002", corr2025Second.YearlySequenceNumber);

            // Next 2026 correspondence still continues cleanly from 2026-0002
            var corr2026Second = await service.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = caseId,
                Sender = "خدمة العملاء",
                MessageContent = "مراسلة عام 2026 الثانية",
                SentDate = new DateTime(2026, 3, 1),
                CreatedById = employee.Id
            });
            Assert.Equal("2026-0002", corr2026Second.YearlySequenceNumber);
        }

        // Update back-dated correspondence with tampered SentDate/YearlySequenceNumber and verify immutability
        await using (var editContext = CreateContext(dbPath))
        {
            var service = new CaseService(editContext);
            var updated = await service.UpdateCorrespondenceAsync(new Correspondence
            {
                Id = backDatedCorrId,
                YearlySequenceNumber = "2030-9999",
                SentDate = new DateTime(2030, 5, 5),
                Sender = "الأرشيف المركزي",
                MessageContent = "مراسلة مؤرخة لعام 2025 بعد إضافة الرد",
                ResponseContent = "تم استلام الرد",
                ResponseDate = new DateTime(2025, 11, 20)
            }, modifierId: 1);

            Assert.Equal(backDatedSentDate, updated.SentDate);
            Assert.Equal("2025-0001", updated.YearlySequenceNumber);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var persisted = await verifyContext.Correspondences.SingleAsync(c => c.Id == backDatedCorrId);
            Assert.Equal(backDatedSentDate, persisted.SentDate);
            Assert.Equal("2025-0001", persisted.YearlySequenceNumber);
            Assert.Equal("الأرشيف المركزي", persisted.Sender);
            Assert.Equal("تم استلام الرد", persisted.ResponseContent);
        }
    }

    [Fact]
    public async Task BatchAttachments_CopyWithCollisionsAndLink_PersistsUniqueManagedPathsAndAccurateFileSizes()
    {
        var dbPath = Path.Combine(_tempRoot, "batch_attachments.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var attachmentsRoot = Path.Combine(_tempRoot, "ManagedAttachments");
        var sourceDirA = Path.Combine(_tempRoot, "SourceA");
        var sourceDirB = Path.Combine(_tempRoot, "SourceB");
        Directory.CreateDirectory(sourceDirA);
        Directory.CreateDirectory(sourceDirB);

        var fileA = Path.Combine(sourceDirA, "meter_report.pdf");
        var fileB = Path.Combine(sourceDirB, "meter_report.pdf"); // same filename to test collision safety
        var linkedFile = Path.Combine(sourceDirA, "original_invoice.txt");

        var bytesA = new byte[1024];
        var bytesB = new byte[2048];
        Array.Fill(bytesA, (byte)'A');
        Array.Fill(bytesB, (byte)'B');
        await File.WriteAllBytesAsync(fileA, bytesA);
        await File.WriteAllBytesAsync(fileB, bytesB);
        await File.WriteAllTextAsync(linkedFile, "Linked invoice content 12345");
        long expectedLinkedSize = new FileInfo(linkedFile).Length;

        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));
        var fileManager = new FileManagerService(attachmentsRoot);

        int caseId;
        await using (var context = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(context, backupDir);
            var employee = await context.Employees.SingleAsync(e => e.Id == 1);
            var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(context, fileManager);

            var createdCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "سامي عبد العزيز",
                SubscriberNumber = "03/05/07/09/11/13/15",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            caseId = createdCase.Id;

            // Batch copy two files with colliding filenames
            foreach (var sourcePath in new[] { fileA, fileB })
            {
                var copiedPath = fileManager.CopyFileToCaseFolder(sourcePath, caseId, "دفعة مرفقات");
                Assert.True(File.Exists(copiedPath));
                var info = fileManager.GetFileInfo(copiedPath);
                Assert.NotNull(info);

                await service.AddAttachmentAsync(new Attachment
                {
                    CaseId = caseId,
                    FileName = Path.GetFileName(copiedPath),
                    FilePath = copiedPath,
                    FileType = Path.GetExtension(copiedPath),
                    FileSize = info!.Length,
                    Description = "دفعة مرفقات",
                    UploadDate = DateTime.Now,
                    UploadedById = employee.Id
                });
            }

            // Plus one linked file in the same case
            var linkedInfo = fileManager.GetFileInfo(linkedFile);
            Assert.NotNull(linkedInfo);
            await service.AddAttachmentAsync(new Attachment
            {
                CaseId = caseId,
                FileName = Path.GetFileName(linkedFile),
                FilePath = Path.GetFullPath(linkedFile),
                FileType = Path.GetExtension(linkedFile),
                FileSize = linkedInfo!.Length,
                Description = "ملف مرتبط",
                UploadDate = DateTime.Now,
                UploadedById = employee.Id
            });
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var attachments = await verifyContext.Attachments
                .AsNoTracking()
                .Where(a => a.CaseId == caseId)
                .OrderBy(a => a.Id)
                .ToListAsync();

            Assert.Equal(3, attachments.Count);

            var copiedAttachments = attachments.Where(a => fileManager.IsManagedAttachmentPath(a.FilePath)).ToList();
            Assert.Equal(2, copiedAttachments.Count);
            Assert.NotEqual(copiedAttachments[0].FileName, copiedAttachments[1].FileName, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual(copiedAttachments[0].FilePath, copiedAttachments[1].FilePath, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(1024L, copiedAttachments[0].FileSize);
            Assert.Equal(2048L, copiedAttachments[1].FileSize);
            Assert.Equal(bytesA, await File.ReadAllBytesAsync(fileManager.ResolveAttachmentPath(copiedAttachments[0].FilePath)));
            Assert.Equal(bytesB, await File.ReadAllBytesAsync(fileManager.ResolveAttachmentPath(copiedAttachments[1].FilePath)));

            var linkedAttachment = Assert.Single(attachments, a => !fileManager.IsManagedAttachmentPath(a.FilePath));
            Assert.Equal(Path.GetFullPath(linkedFile), linkedAttachment.FilePath);
            Assert.Equal(expectedLinkedSize, linkedAttachment.FileSize);
            Assert.True(File.Exists(linkedAttachment.FilePath));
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
